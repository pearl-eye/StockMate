using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed record KnowledgeIndexStats(
    int RecipeIngredientCount,
    int MaterialInScopeCount,
    int CraftableRecipeItemCount,
    int GilShopItemCount,
    int SpecialCurrencyItemCount,
    int AnyTimeGatheringItemCount,
    int TimedGatheringItemCount,
    int MonsterDropItemCount,
    int SubmarineAirshipItemCount,
    int RetainerVentureItemCount,
    int DungeonDropItemCount,
    int DesynthOrReductionItemCount,
    int GardeningItemCount,
    int UnobtainableItemCount,
    long BuildElapsedMs);

/// <summary>
/// 基于本地 Lumina 游戏表与内置掉落索引构建制作材料过滤器与五大获取来源证据库。
/// 全程只读本地数据，不发送网络请求。
/// </summary>
public sealed class ItemKnowledgeService : IDisposable
{
    private const uint GilItemId = 1u;
    private const uint CrystalUiCategoryId = 59u;
    private const uint MedicineUiCategoryId = 44u;
    private const uint MealUiCategoryId = 46u;
    private const uint MaxValidGameItemId = 1_999_999u;
    private const string EmbeddedMobDropResourceName = "StockMate.Data.mob-drops.csv";
    private const string EmbeddedSubmarineResourceName = "StockMate.Data.submarine-drops.csv";
    private const string EmbeddedAirshipResourceName = "StockMate.Data.airship-drops.csv";
    private const string EmbeddedRetainerVentureResourceName = "StockMate.Data.retainer-ventures.csv";
    private const string EmbeddedDungeonDropResourceName = "StockMate.Data.dungeon-drops.csv";
    private const string EmbeddedDesynthReductionResourceName = "StockMate.Data.desynth-reduction.csv";
    private const string EmbeddedGardeningResourceName = "StockMate.Data.gardening.csv";
    private const string EmbeddedGreyHintsResourceName = "StockMate.Data.grey-hints.csv";

    private static readonly KnowledgeIndexStats EmptyStats = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly string configDirectory;
    private readonly Task indexBuildTask;
    private readonly object catalogBuildLock = new();

    private volatile KnowledgeIndexState currentState;
    private volatile ExcelSheet<Item>? itemSheet;
    private volatile bool disposed;
    private long indexRevision;

    private bool catalogBuilt;
    private List<CatalogItemEntry> catalogItems = [];
    private Dictionary<uint, CatalogItemEntry> catalogById = [];
    private IReadOnlyList<WhitelistPresetDefinition> whitelistPresets = [];

    public ItemKnowledgeService(IDataManager dataManager, IPluginLog log, string configDirectory)
    {
        this.dataManager = dataManager;
        this.log = log;
        this.configDirectory = configDirectory;
        this.itemSheet = dataManager.GetExcelSheet<Item>();
        this.currentState = this.CreateEmptyState(isReady: false);

        // 启动时放到后台线程异步构建知识索引，避免加载插件时阻塞游戏主线程 300~400 ms。
        this.indexBuildTask = Task.Run(this.BuildIndexBackground);
    }

    public bool IsReady => this.currentState.IsReady;

    public bool IsBuilding => !this.currentState.IsReady && !this.indexBuildTask.IsCompleted;

    public long IndexRevision => Volatile.Read(ref this.indexRevision);

    public KnowledgeIndexStats Stats => this.currentState.Stats;

    public void Dispose()
    {
        this.disposed = true;
    }

    /// <summary>
    /// 结合直接获取来源与半成品子配方递归查询，按当前策略评估物品结论。
    /// 结果按策略 Revision 缓存，后台索引就绪或修改规则后自动实时重算。
    /// </summary>
    public ItemEvaluationResult EvaluateItem(uint itemId, RulePolicy policy)
    {
        return this.currentState.RecursiveEvaluator.Evaluate(itemId, policy);
    }

    public IReadOnlyList<CraftingRecipeInfo> GetCraftingRecipes(uint itemId)
    {
        var state = this.currentState;
        return state.RecipesByResultItem.TryGetValue(itemId, out var list) ? list : [];
    }

    public IReadOnlyList<WhitelistPresetDefinition> GetWhitelistPresets()
    {
        this.EnsureCatalogAndPresetsBuilt();
        return this.whitelistPresets;
    }

    public CatalogItemEntry? GetCatalogItem(uint itemId)
    {
        this.EnsureCatalogAndPresetsBuilt();
        return this.catalogById.TryGetValue(itemId, out var entry) ? entry : null;
    }

    public uint GetItemUiCategoryId(uint itemId)
    {
        if (itemId == 0)
        {
            return 0u;
        }

        if (this.catalogBuilt && this.catalogById.TryGetValue(itemId, out var cached))
        {
            return cached.UiCategoryId;
        }

        this.itemSheet ??= this.dataManager.GetExcelSheet<Item>();
        return this.itemSheet is not null && this.itemSheet.TryGetRow(itemId, out var row)
            ? row.ItemUICategory.RowId
            : 0u;
    }

    public int GetCatalogItemCount()
    {
        this.EnsureCatalogAndPresetsBuilt();
        return this.catalogItems.Count;
    }

    /// <summary>
    /// 在本地全量游戏物品目录中按名称或 ID 模糊检索（支持搜索玩家尚未持有的物品）。
    /// </summary>
    public List<CatalogItemEntry> SearchCatalogItems(
        string query,
        CatalogSearchCategory category,
        int maxResults = 250)
    {
        this.EnsureCatalogAndPresetsBuilt();

        var term = (query ?? string.Empty).Trim();
        var hasTerm = term.Length > 0;
        var parsedId = uint.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var idVal)
            ? idVal
            : 0u;

        var matched = new List<(CatalogItemEntry Item, int Score)>();
        foreach (var item in this.catalogItems)
        {
            if (!MatchesCatalogCategory(item, category))
            {
                continue;
            }

            if (hasTerm)
            {
                var score = ScoreCatalogMatch(item, term, parsedId);
                if (score < 0)
                {
                    continue;
                }

                matched.Add((item, score));
            }
            else
            {
                // 空搜索时按版本装等由新到旧展示热门/当前版本条目，方便直接浏览。
                matched.Add((item, 0));
            }
        }

        return matched
            .OrderByDescending(static m => m.Score)
            .ThenByDescending(static m => m.Item.ItemLevel)
            .ThenByDescending(static m => m.Item.IsMaterialInScope)
            .ThenBy(static m => m.Item.Name.Length)
            .ThenBy(static m => m.Item.Name, StringComparer.CurrentCulture)
            .Take(Math.Max(1, maxResults))
            .Select(static m => m.Item)
            .ToList();
    }

    public List<ExpandedRecipeMaterial> ExpandRecipeMaterials(
        IReadOnlyList<WhitelistPresetItem> targets,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        this.EnsureCatalogAndPresetsBuilt();
        return WhitelistPresetExpander.Expand(
            targets,
            this.GetCraftingRecipes,
            this.ResolveCatalogExpandInfo,
            includeSubRecipeMaterials,
            leafMaterialsOnly);
    }

    public List<ExpandedRecipeMaterial> ExpandSingleItemRecipeMaterials(
        uint itemId,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        this.EnsureCatalogAndPresetsBuilt();
        if (!this.catalogById.TryGetValue(itemId, out var entry) || !entry.IsCraftable)
        {
            return [];
        }

        var target = new WhitelistPresetItem(entry.ItemId, entry.Name, entry.IconId, entry.ItemLevel, entry.EquipLevel, entry.Rarity);
        return this.ExpandRecipeMaterials([target], includeSubRecipeMaterials, leafMaterialsOnly);
    }

    private (string Name, uint IconId, bool IsCrystal) ResolveCatalogExpandInfo(uint itemId)
    {
        if (this.catalogById.TryGetValue(itemId, out var entry))
        {
            return (entry.Name, entry.IconId, entry.IsCrystal);
        }

        return (this.GetItemDisplayName(itemId), 0u, this.IsCrystalItem(itemId));
    }

    private static bool MatchesCatalogCategory(CatalogItemEntry item, CatalogSearchCategory category) => category switch
    {
        CatalogSearchCategory.CraftingMaterials => item.IsMaterialInScope,
        CatalogSearchCategory.Meals => item.IsMeal,
        CatalogSearchCategory.Medicines => item.IsMedicine,
        CatalogSearchCategory.CraftableGear => item.IsGear && item.IsCraftable,
        CatalogSearchCategory.CraftableOutputs => item.IsCraftable,
        _ => true,
    };

    private static int ScoreCatalogMatch(CatalogItemEntry item, string term, uint parsedId)
    {
        if (parsedId > 0 && item.ItemId == parsedId)
        {
            return 1000;
        }

        if (string.Equals(item.Name, term, StringComparison.OrdinalIgnoreCase))
        {
            return 900;
        }

        if (item.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase))
        {
            return 700;
        }

        if (item.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return 500;
        }

        // 支持空格分词组合搜索（例如“宫廷 爱人”“4级 宝药”）。
        if (term.Contains(' ', StringComparison.Ordinal))
        {
            var tokens = term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length >= 2 && tokens.All(t => item.Name.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                return 450;
            }
        }

        if (parsedId > 0 && item.ItemId.ToString(CultureInfo.InvariantCulture).StartsWith(term, StringComparison.Ordinal))
        {
            return 300;
        }

        return -1;
    }

    private void WaitForIndexReady()
    {
        if (this.currentState.IsReady)
        {
            return;
        }

        try
        {
            this.indexBuildTask.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, "[StockMate] 等待后台知识索引完成时发生异常。");
        }
    }

    private void EnsureCatalogAndPresetsBuilt()
    {
        if (this.catalogBuilt)
        {
            return;
        }

        this.WaitForIndexReady();

        lock (this.catalogBuildLock)
        {
            if (this.catalogBuilt)
            {
                return;
            }

            var state = this.currentState;
            var startedAt = Environment.TickCount64;
            var items = new List<CatalogItemEntry>(36000);
            var byId = new Dictionary<uint, CatalogItemEntry>(36000);

            try
            {
                var sheet = this.GetItemSheet();
                var itemFoodSheet = this.dataManager.GetExcelSheet<ItemFood>();
                var uiCategoryNameCache = new Dictionary<uint, string>();

                if (sheet is not null)
                {
                    foreach (var row in sheet)
                    {
                        var itemId = row.RowId;
                        if (itemId == 0 || itemId > MaxValidGameItemId)
                        {
                            continue;
                        }

                        var name = row.Name.ExtractText().Trim();
                        if (string.IsNullOrEmpty(name))
                        {
                            continue;
                        }

                        var uiCatId = row.ItemUICategory.RowId;
                        if (!uiCategoryNameCache.TryGetValue(uiCatId, out var uiCatName))
                        {
                            uiCatName = row.ItemUICategory.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                            uiCategoryNameCache[uiCatId] = uiCatName;
                        }

                        var isCrystal = uiCatId == CrystalUiCategoryId || itemId is >= 2u and <= 19u;
                        var isCraftable = state.RecipesByResultItem.ContainsKey(itemId);
                        var isMeal = uiCatId == MealUiCategoryId;
                        var isMedicine = uiCatId == MedicineUiCategoryId;
                        var isGear = row.EquipSlotCategory.RowId != 0
                            && !row.IsPvP
                            && !row.IsCollectable
                            && !row.AlwaysCollectable;
                        var isMaterial = !isCrystal
                            && row.EquipSlotCategory.RowId == 0
                            && !isMedicine
                            && !isMeal
                            && row.ItemAction.RowId == 0
                            && state.RecipeIngredientIds.Contains(itemId);

                        var itemLevel = row.LevelItem.RowId;
                        var gearRole = CraftedGearRole.None;
                        if (isGear && isCraftable && itemLevel >= 50u)
                        {
                            gearRole = ClassifyCraftedGearRole(row);
                        }

                        var isBurstTincture = false;
                        var isDoHlDraught = false;
                        if (isMedicine && isCraftable && row.ItemAction.RowId != 0)
                        {
                            ClassifyCraftedMedicine(row, itemFoodSheet, out isBurstTincture, out isDoHlDraught);
                        }

                        var entry = new CatalogItemEntry(
                            itemId,
                            name,
                            row.Icon,
                            itemLevel,
                            row.LevelEquip,
                            row.Rarity,
                            uiCatId,
                            uiCatName,
                            isCraftable,
                            isMaterial,
                            isMeal,
                            isMedicine,
                            isGear,
                            isCrystal,
                            isBurstTincture,
                            isDoHlDraught,
                            gearRole);

                        items.Add(entry);
                        byId[itemId] = entry;
                    }
                }
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[StockMate] 构建全物品检索目录与版本预设失败。");
            }

            this.catalogItems = items;
            this.catalogById = byId;
            this.whitelistPresets = WhitelistPresetCatalogBuilder.Build(items);
            this.catalogBuilt = true;

            var elapsed = Environment.TickCount64 - startedAt;
            this.log.Information(
                $"[StockMate] 全物品目录与版本预设构建完成（{elapsed} ms）：可检索物品 {items.Count} 种，动态识别预设 {this.whitelistPresets.Count} 个。");
        }
    }

    private static CraftedGearRole ClassifyCraftedGearRole(Item row)
    {
        for (var i = 0; i < row.BaseParam.Count; i++)
        {
            var bpId = row.BaseParam[i].RowId;
            if (bpId is 10u or 11u or 70u or 71u or 72u or 73u)
            {
                return CraftedGearRole.CrafterGatherer;
            }
        }

        var cjcNullable = row.ClassJobCategory.ValueNullable;
        if (!cjcNullable.HasValue)
        {
            return CraftedGearRole.None;
        }

        var cjc = cjcNullable.Value;
        var hasCrafter = cjc.CRP || cjc.BSM || cjc.ARM || cjc.GSM || cjc.LTW || cjc.WVR || cjc.ALC || cjc.CUL;
        var hasGatherer = cjc.MIN || cjc.BTN || cjc.FSH;
        var hasCombat = cjc.GLA || cjc.PGL || cjc.MRD || cjc.LNC || cjc.ARC || cjc.CNJ || cjc.THM
            || cjc.PLD || cjc.MNK || cjc.WAR || cjc.DRG || cjc.BRD || cjc.WHM || cjc.BLM
            || cjc.ACN || cjc.SMN || cjc.SCH || cjc.ROG || cjc.NIN || cjc.MCH || cjc.DRK
            || cjc.AST || cjc.SAM || cjc.RDM || cjc.GNB || cjc.DNC || cjc.RPR || cjc.SGE
            || cjc.VPR || cjc.PCT;

        if ((hasCrafter || hasGatherer) && !hasCombat)
        {
            return CraftedGearRole.CrafterGatherer;
        }

        if (hasCombat && !hasCrafter && !hasGatherer)
        {
            return CraftedGearRole.Combat;
        }

        return CraftedGearRole.None;
    }

    private static void ClassifyCraftedMedicine(
        Item row,
        ExcelSheet<ItemFood>? itemFoodSheet,
        out bool isCombatBurstTincture,
        out bool isCrafterGathererDraught)
    {
        isCombatBurstTincture = false;
        isCrafterGathererDraught = false;

        var actionNullable = row.ItemAction.ValueNullable;
        if (!actionNullable.HasValue)
        {
            return;
        }

        var action = actionNullable.Value;
        // Action 846 + Data[0] == 49 (强化药 Status)
        if (action.Action.RowId != 846u || action.Data.Count < 3 || action.Data[0] != 49u)
        {
            return;
        }

        var foodId = (uint)action.Data[1];
        var durationSeconds = action.Data[2];
        if (foodId == 0u || itemFoodSheet is null || !itemFoodSheet.TryGetRow(foodId, out var food))
        {
            return;
        }

        var hasCombatMainStat = false;
        var hasDoHlStat = false;
        for (var i = 0; i < food.Params.Count; i++)
        {
            var bp = food.Params[i].BaseParam.RowId;
            if (bp is 1u or 2u or 3u or 4u or 5u)
            {
                hasCombatMainStat = true;
            }
            else if (bp is 10u or 11u or 70u or 71u or 72u or 73u)
            {
                hasDoHlStat = true;
            }
        }

        if (durationSeconds <= 60 && hasCombatMainStat)
        {
            isCombatBurstTincture = true;
        }
        else if (durationSeconds >= 300 && hasDoHlStat)
        {
            isCrafterGathererDraught = true;
        }
    }

    public ItemKnowledgeProfile GetProfile(uint itemId)
    {
        return this.GetProfileFromState(this.currentState, itemId);
    }

    private ItemKnowledgeProfile GetProfileFromState(KnowledgeIndexState state, uint itemId)
    {
        if (state.ProfileCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var isIngredient = state.RecipeIngredientIds.Contains(itemId);
        var isCraftable = state.CraftableItemIds.Contains(itemId);
        var isMaterial = this.EvaluateMaterialScope(itemId, isIngredient, out var exclusionReason);

        IReadOnlyList<AcquisitionEvidence> evidences = state.EvidencesByItem.TryGetValue(itemId, out var rawList)
            ? rawList
            : [];
        IReadOnlyList<AcquisitionSourceType> distinctSources = evidences.Count == 0
            ? []
            : evidences.Select(static e => e.SourceType).Distinct().ToArray();

        var profile = new ItemKnowledgeProfile
        {
            ItemId = itemId,
            IsRecipeIngredient = isIngredient,
            IsMaterialInScope = isMaterial,
            IsCraftable = isCraftable,
            ExclusionReason = exclusionReason,
            Evidences = evidences,
            DistinctSources = distinctSources,
            IsUnobtainable = state.UnobtainableItemIds.Contains(itemId),
            PrimaryGreyHintTag = state.PrimaryGreyTagByItem.TryGetValue(itemId, out var greyTag) ? greyTag : null,
            SupplementalNotes = state.SupplementalNotesByItem.TryGetValue(itemId, out var notes) ? notes : [],
            Usage = state.UsageByItem.TryGetValue(itemId, out var usage) ? usage : MaterialUsageSummary.Empty,
        };

        state.ProfileCache.TryAdd(itemId, profile);
        return profile;
    }

    private ExcelSheet<Item>? GetItemSheet()
    {
        var sheet = this.itemSheet;
        if (sheet is null)
        {
            sheet = this.dataManager.GetExcelSheet<Item>();
            this.itemSheet = sheet;
        }

        return sheet;
    }

    private bool EvaluateMaterialScope(uint itemId, bool isIngredient, out string? exclusionReason)
    {
        if (itemId == 0)
        {
            exclusionReason = "无效物品";
            return false;
        }

        var sheet = this.GetItemSheet();
        if (sheet is not null && sheet.TryGetRow(itemId, out var item))
        {
            var uiCat = item.ItemUICategory.RowId;
            if (uiCat == CrystalUiCategoryId || itemId is >= 2u and <= 19u)
            {
                exclusionReason = "水晶";
                return false;
            }

            if (item.EquipSlotCategory.RowId != 0)
            {
                exclusionReason = "装备";
                return false;
            }

            if (uiCat is MedicineUiCategoryId or MealUiCategoryId || item.ItemAction.RowId != 0)
            {
                exclusionReason = "消耗品";
                return false;
            }
        }
        else if (itemId is >= 2u and <= 19u)
        {
            exclusionReason = "水晶";
            return false;
        }

        if (!isIngredient)
        {
            exclusionReason = "非配方原料";
            return false;
        }

        exclusionReason = null;
        return true;
    }

    private KnowledgeIndexState CreateEmptyState(bool isReady)
    {
        var state = new KnowledgeIndexState(isReady, EmptyStats);
        state.RecursiveEvaluator = new RecursiveRecipeEvaluator(
            id => this.GetProfileFromState(state, id).DistinctSources,
            id => state.RecipesByResultItem.TryGetValue(id, out var list) ? list : [],
            this.GetItemDisplayName);
        return state;
    }

    private void BuildIndexBackground()
    {
        var startedAt = Environment.TickCount64;
        var built = new KnowledgeIndexState(isReady: true, EmptyStats);
        var rawCollectors = new Dictionary<uint, RawItemEvidenceCollector>();

        try
        {
            _ = this.GetItemSheet();
            this.BuildRecipeIndex(built);
            var shopGraph = this.BuildActiveShopGraph();
            this.IndexGilShops(shopGraph, rawCollectors);
            this.IndexSpecialShops(shopGraph, rawCollectors);
            this.IndexGcScripShops(rawCollectors);
            this.IndexGatheringPoints(rawCollectors);
            this.IndexSpearfishing(rawCollectors);
            this.IndexRodFishing(rawCollectors);
            this.IndexMonsterDrops(rawCollectors);
            this.IndexSubmarineAndAirshipDrops(rawCollectors);
            this.IndexRetainerVentures(built, rawCollectors);
            this.IndexDungeonDrops(rawCollectors);
            this.IndexDesynthAndReduction(rawCollectors);
            this.IndexGardening(rawCollectors);
            this.IndexGreyHints(built);
            FinalizeEvidences(built, rawCollectors);
        }
        catch (Exception ex)
        {
            if (!this.disposed)
            {
                this.log.Error(ex, "[StockMate] 后台构建本地材料与获取来源知识索引时发生异常。");
            }
        }

        var materialCount = 0;
        foreach (var id in built.RecipeIngredientIds)
        {
            if (this.EvaluateMaterialScope(id, isIngredient: true, out _))
            {
                materialCount++;
            }
        }

        var gilCount = 0;
        var specialCount = 0;
        var anytimeCount = 0;
        var timedCount = 0;
        var mobCount = 0;
        var submarineCount = 0;
        var ventureCount = 0;
        var dungeonCount = 0;
        var desynthCount = 0;
        var gardeningCount = 0;

        foreach (var list in built.EvidencesByItem.Values)
        {
            var seen = new HashSet<AcquisitionSourceType>();
            foreach (var ev in list)
            {
                if (!seen.Add(ev.SourceType))
                {
                    continue;
                }

                switch (ev.SourceType)
                {
                    case AcquisitionSourceType.NpcGilPurchase:
                        gilCount++;
                        break;
                    case AcquisitionSourceType.AnyTimeGathering:
                        anytimeCount++;
                        break;
                    case AcquisitionSourceType.TimedGathering:
                        timedCount++;
                        break;
                    case AcquisitionSourceType.SpecialCurrencyExchange:
                        specialCount++;
                        break;
                    case AcquisitionSourceType.MonsterDrop:
                        mobCount++;
                        break;
                    case AcquisitionSourceType.SubmarineAirship:
                        submarineCount++;
                        break;
                    case AcquisitionSourceType.RetainerVenture:
                        ventureCount++;
                        break;
                    case AcquisitionSourceType.DungeonDrop:
                        dungeonCount++;
                        break;
                    case AcquisitionSourceType.DesynthOrReduction:
                        desynthCount++;
                        break;
                    case AcquisitionSourceType.Gardening:
                        gardeningCount++;
                        break;
                }
            }
        }

        var elapsedMs = Environment.TickCount64 - startedAt;
        var stats = new KnowledgeIndexStats(
            built.RecipeIngredientIds.Count,
            materialCount,
            built.RecipesByResultItem.Count,
            gilCount,
            specialCount,
            anytimeCount,
            timedCount,
            mobCount,
            submarineCount,
            ventureCount,
            dungeonCount,
            desynthCount,
            gardeningCount,
            built.UnobtainableItemIds.Count,
            elapsedMs);

        built.Stats = stats;
        built.RecursiveEvaluator = new RecursiveRecipeEvaluator(
            id => this.GetProfileFromState(built, id).DistinctSources,
            id => built.RecipesByResultItem.TryGetValue(id, out var list) ? list : [],
            this.GetItemDisplayName);

        // 原子切换完整状态并递增修订号，所有 UI 视图下一帧自动刷新。
        this.currentState = built;
        Interlocked.Increment(ref this.indexRevision);

        if (!this.disposed)
        {
            this.log.Information(
                $"[StockMate] 知识索引后台加载完成（{elapsedMs} ms）：配方原料 {stats.RecipeIngredientCount}（范围材料 {stats.MaterialInScopeCount}，可递归子配方 {stats.CraftableRecipeItemCount}），"
                + $"金币直购 {stats.GilShopItemCount}、随时采集 {stats.AnyTimeGatheringItemCount}、限时采集 {stats.TimedGatheringItemCount}、"
                + $"特殊货币 {stats.SpecialCurrencyItemCount}、怪物掉落 {stats.MonsterDropItemCount}、潜水艇/飞空艇 {stats.SubmarineAirshipItemCount}、"
                + $"雇员18h探索 {stats.RetainerVentureItemCount}、副本 {stats.DungeonDropItemCount}、分解/精选 {stats.DesynthOrReductionItemCount}、"
                + $"园艺 {stats.GardeningItemCount}、绝版标记 {stats.UnobtainableItemCount}。");
        }
    }

    private void BuildRecipeIndex(KnowledgeIndexState target)
    {
        var recipeSheet = this.dataManager.GetExcelSheet<Recipe>();
        if (recipeSheet is null)
        {
            return;
        }

        var sheet = this.GetItemSheet();
        var rawUsages = new List<RawRecipeUsageRecord>(32768);
        var craftJobNameCache = new Dictionary<uint, string>();
        var resultMetaCache = new Dictionary<uint, (string Name, uint IconId)>();

        foreach (var recipe in recipeSheet)
        {
            var resultId = recipe.ItemResult.RowId;
            if (resultId > 0)
            {
                target.CraftableItemIds.Add(resultId);
            }

            var ingredientCount = Math.Min(recipe.Ingredient.Count, recipe.AmountIngredient.Count);
            Dictionary<uint, int>? nonCrystalIngredients = null;
            var isQuestExclusive = recipe.Quest.RowId != 0;

            for (var i = 0; i < ingredientCount; i++)
            {
                var amount = recipe.AmountIngredient[i];
                if (amount == 0)
                {
                    continue;
                }

                var ingredientId = recipe.Ingredient[i].RowId;
                if (ingredientId == 0)
                {
                    continue;
                }

                target.RecipeIngredientIds.Add(ingredientId);

                if (resultId > 0 && !this.IsCrystalItem(ingredientId))
                {
                    nonCrystalIngredients ??= [];
                    nonCrystalIngredients.TryGetValue(ingredientId, out var existingAmount);
                    nonCrystalIngredients[ingredientId] = existingAmount + amount;
                }
            }

            if (resultId == 0 || nonCrystalIngredients is not { Count: > 0 })
            {
                continue;
            }

            // 反向用途记录：包含秘籍/高难/任务标志与配方等级，用于反查材料用途与版本筛选。
            var rlt = recipe.RecipeLevelTable.ValueNullable;
            var recipeLevel = rlt.HasValue ? (int)rlt.Value.ClassJobLevel : 0;
            var stars = rlt.HasValue ? (int)rlt.Value.Stars : 0;
            var requiresMasterBook = recipe.SecretRecipeBook.RowId != 0;
            var isExpert = recipe.IsExpert;

            var craftTypeId = recipe.CraftType.RowId;
            if (!craftJobNameCache.TryGetValue(craftTypeId, out var craftJobName))
            {
                craftJobName = recipe.CraftType.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                craftJobNameCache[craftTypeId] = craftJobName;
            }

            if (!resultMetaCache.TryGetValue(resultId, out var resultMeta))
            {
                if (sheet is not null && sheet.TryGetRow(resultId, out var resultItemRow))
                {
                    resultMeta = (resultItemRow.Name.ExtractText().Trim(), resultItemRow.Icon);
                }
                else
                {
                    resultMeta = (string.Empty, 0u);
                }

                resultMetaCache[resultId] = resultMeta;
            }

            foreach (var (ingredientId, totalAmount) in nonCrystalIngredients)
            {
                rawUsages.Add(new RawRecipeUsageRecord(
                    ingredientId,
                    resultId,
                    resultMeta.Name,
                    resultMeta.IconId,
                    recipeLevel,
                    stars,
                    totalAmount,
                    craftJobName,
                    requiresMasterBook,
                    isExpert,
                    isQuestExclusive));
            }

            if (!isQuestExclusive)
            {
                if (!target.RecipesByResultItem.TryGetValue(resultId, out var list))
                {
                    list = [];
                    target.RecipesByResultItem[resultId] = list;
                }

                var entries = nonCrystalIngredients
                    .Select(static pair => new RecipeIngredientEntry(pair.Key, pair.Value))
                    .ToArray();

                // 去重完全一致的配方原料组合（例如锻铁匠与铸甲匠同配方的金属锭）。
                var alreadyExists = list.Any(existing =>
                    existing.Ingredients.Count == entries.Length
                    && existing.Ingredients.All(e => nonCrystalIngredients.TryGetValue(e.ItemId, out var amt) && amt == e.Amount));
                if (!alreadyExists)
                {
                    list.Add(new CraftingRecipeInfo(
                        recipe.RowId,
                        resultId,
                        Math.Max(1, (int)recipe.AmountResult),
                        requiresMasterBook,
                        entries));
                }
            }
        }

        target.UsageByItem = MaterialUsageIndexBuilder.Build(rawUsages);
    }

    private bool IsCrystalItem(uint itemId)
    {
        if (itemId is >= 2u and <= 19u)
        {
            return true;
        }

        var sheet = this.GetItemSheet();
        return sheet is not null
            && sheet.TryGetRow(itemId, out var row)
            && row.ItemUICategory.RowId == CrystalUiCategoryId;
    }

    private ActiveShopGraph BuildActiveShopGraph()
    {
        var graph = new ActiveShopGraph();

        var gilShopSheet = this.dataManager.GetExcelSheet<GilShop>();
        var specialShopSheet = this.dataManager.GetExcelSheet<SpecialShop>();
        var topicSelectSheet = this.dataManager.GetExcelSheet<TopicSelect>();
        var preHandlerSheet = this.dataManager.GetExcelSheet<PreHandler>();
        var customTalkSheet = this.dataManager.GetExcelSheet<CustomTalk>();
        var customTalkNestSheet = this.dataManager.GetSubrowExcelSheet<CustomTalkNestHandlers>();
        var inclusionShopSheet = this.dataManager.GetExcelSheet<InclusionShop>();
        var inclusionSeriesSheet = this.dataManager.GetSubrowExcelSheet<InclusionShopSeries>();
        var fateShopSheet = this.dataManager.GetExcelSheet<FateShop>();
        var enpcSheet = this.dataManager.GetExcelSheet<ENpcBase>();

        if (gilShopSheet is not null)
        {
            foreach (var row in gilShopSheet)
            {
                if (row.RowId != 0)
                {
                    graph.AllGilShopIds.Add(row.RowId);
                }
            }
        }

        if (specialShopSheet is not null)
        {
            foreach (var row in specialShopSheet)
            {
                if (row.RowId != 0)
                {
                    graph.AllSpecialShopIds.Add(row.RowId);
                }
            }
        }

        // 双色宝石商店（FateShop -> SpecialShop）
        if (fateShopSheet is not null)
        {
            foreach (var fateShop in fateShopSheet)
            {
                foreach (var ssRef in fateShop.SpecialShop)
                {
                    if (ssRef.RowId != 0)
                    {
                        graph.FateShopSpecialIds.Add(ssRef.RowId);
                        graph.ReachableSpecialShops.Add(ssRef.RowId);
                    }
                }
            }
        }

        // InclusionShop -> Category -> InclusionShopSeries -> SpecialShop（工票/神典石/特殊交换）
        if (inclusionShopSheet is not null && inclusionSeriesSheet is not null)
        {
            foreach (var incShop in inclusionShopSheet)
            {
                var shopName = incShop.ShopName.ExtractText().Trim();
                foreach (var catRef in incShop.Category)
                {
                    if (catRef.RowId == 0)
                    {
                        continue;
                    }

                    var cat = catRef.ValueNullable;
                    if (!cat.HasValue)
                    {
                        continue;
                    }

                    var catName = cat.Value.Name.ExtractText().Trim();
                    var seriesRowId = cat.Value.InclusionShopSeries.RowId;
                    if (seriesRowId == 0 || !inclusionSeriesSheet.TryGetRow(seriesRowId, out var seriesSubrows))
                    {
                        continue;
                    }

                    var label = !string.IsNullOrEmpty(shopName) && !string.IsNullOrEmpty(catName)
                        ? $"{shopName}·{catName}"
                        : !string.IsNullOrEmpty(catName)
                            ? catName
                            : shopName;

                    foreach (var series in seriesSubrows)
                    {
                        var ssId = series.SpecialShop.RowId;
                        if (ssId == 0)
                        {
                            continue;
                        }

                        graph.ReachableSpecialShops.Add(ssId);
                        if (!string.IsNullOrEmpty(label))
                        {
                            graph.SpecialShopNameOverrides.TryAdd(ssId, label);
                        }
                    }
                }
            }
        }

        if (enpcSheet is not null)
        {
            var visitedHandlers = new HashSet<uint>();
            foreach (var npc in enpcSheet)
            {
                foreach (var dataRef in npc.ENpcData)
                {
                    var handlerId = dataRef.RowId;
                    if (handlerId == 0)
                    {
                        continue;
                    }

                    ResolveShopHandler(
                        handlerId,
                        depth: 0,
                        visitedHandlers,
                        graph,
                        topicSelectSheet,
                        preHandlerSheet,
                        customTalkSheet,
                        customTalkNestSheet,
                        fateShopSheet);
                }
            }
        }

        return graph;
    }

    private static void ResolveShopHandler(
        uint handlerId,
        int depth,
        HashSet<uint> visitedHandlers,
        ActiveShopGraph graph,
        ExcelSheet<TopicSelect>? topicSelectSheet,
        ExcelSheet<PreHandler>? preHandlerSheet,
        ExcelSheet<CustomTalk>? customTalkSheet,
        SubrowExcelSheet<CustomTalkNestHandlers>? customTalkNestSheet,
        ExcelSheet<FateShop>? fateShopSheet)
    {
        if (handlerId == 0 || depth > 4)
        {
            return;
        }

        if (graph.AllGilShopIds.Contains(handlerId))
        {
            graph.ReachableGilShops.Add(handlerId);
            return;
        }

        if (graph.AllSpecialShopIds.Contains(handlerId))
        {
            graph.ReachableSpecialShops.Add(handlerId);
            return;
        }

        if (!visitedHandlers.Add(handlerId))
        {
            return;
        }

        if (topicSelectSheet is not null && topicSelectSheet.TryGetRow(handlerId, out var topicSelect))
        {
            foreach (var shopRef in topicSelect.Shop)
            {
                if (shopRef.RowId != 0)
                {
                    ResolveShopHandler(
                        shopRef.RowId,
                        depth + 1,
                        visitedHandlers,
                        graph,
                        topicSelectSheet,
                        preHandlerSheet,
                        customTalkSheet,
                        customTalkNestSheet,
                        fateShopSheet);
                }
            }

            return;
        }

        if (preHandlerSheet is not null && preHandlerSheet.TryGetRow(handlerId, out var preHandler))
        {
            var targetId = preHandler.Target.RowId;
            if (targetId != 0)
            {
                if (preHandler.UnlockQuest.RowId != 0)
                {
                    graph.ShopQuestGates.TryAdd(targetId, true);
                }

                ResolveShopHandler(
                    targetId,
                    depth + 1,
                    visitedHandlers,
                    graph,
                    topicSelectSheet,
                    preHandlerSheet,
                    customTalkSheet,
                    customTalkNestSheet,
                    fateShopSheet);
            }

            return;
        }

        if (fateShopSheet is not null && fateShopSheet.TryGetRow(handlerId, out var fateShop))
        {
            foreach (var ssRef in fateShop.SpecialShop)
            {
                if (ssRef.RowId != 0)
                {
                    graph.FateShopSpecialIds.Add(ssRef.RowId);
                    graph.ReachableSpecialShops.Add(ssRef.RowId);
                }
            }

            return;
        }

        if (customTalkSheet is not null && customTalkSheet.TryGetRow(handlerId, out var customTalk))
        {
            foreach (var script in customTalk.Script)
            {
                if (script.ScriptArg != 0)
                {
                    ResolveShopHandler(
                        script.ScriptArg,
                        depth + 1,
                        visitedHandlers,
                        graph,
                        topicSelectSheet,
                        preHandlerSheet,
                        customTalkSheet,
                        customTalkNestSheet,
                        fateShopSheet);
                }
            }

            var specialLinkId = customTalk.SpecialLinks.RowId;
            if (specialLinkId != 0 && customTalkNestSheet is not null && customTalkNestSheet.TryGetRow(specialLinkId, out var nestRows))
            {
                foreach (var nest in nestRows)
                {
                    if (nest.NestHandler.RowId != 0)
                    {
                        ResolveShopHandler(
                            nest.NestHandler.RowId,
                            depth + 1,
                            visitedHandlers,
                            graph,
                            topicSelectSheet,
                            preHandlerSheet,
                            customTalkSheet,
                            customTalkNestSheet,
                            fateShopSheet);
                    }
                }
            }
        }
    }

    private void IndexGilShops(ActiveShopGraph graph, Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var gilShopSheet = this.dataManager.GetExcelSheet<GilShop>();
        var gilShopItemSheet = this.dataManager.GetSubrowExcelSheet<GilShopItem>();
        if (gilShopSheet is null || gilShopItemSheet is null)
        {
            return;
        }

        var filterByReachable = graph.ReachableGilShops.Count > 0;
        foreach (var shopSubrows in gilShopItemSheet)
        {
            var shopId = shopSubrows.RowId;
            if (shopId == 0 || !gilShopSheet.TryGetRow(shopId, out var shop))
            {
                continue;
            }

            // 排除季节活动限定商店。
            if (shop.FestivalId != 0)
            {
                continue;
            }

            if (filterByReachable && !graph.ReachableGilShops.Contains(shopId))
            {
                continue;
            }

            var shopName = shop.Name.ExtractText().Trim();
            if (shopName.Length == 0)
            {
                shopName = "金币商店";
            }

            var shopHasQuestGate = shop.Quest.RowId != 0 || graph.ShopQuestGates.ContainsKey(shopId);

            foreach (var entry in shopSubrows)
            {
                var itemId = entry.Item.RowId;
                if (itemId == 0 || itemId > MaxValidGameItemId)
                {
                    continue;
                }

                var hasGate = shopHasQuestGate
                    || entry.AchievementRequired.RowId != 0
                    || entry.QuestRequired.Any(static q => q.RowId != 0);

                var buyPrice = this.GetItemBuyPrice(itemId);
                var label = buyPrice > 0
                    ? $"{shopName}（{buyPrice.ToString("N0", CultureInfo.InvariantCulture)} Gil）"
                    : shopName;

                GetCollector(collectors, itemId).AddGilShop(label, hasGate);
            }
        }
    }

    private void IndexSpecialShops(ActiveShopGraph graph, Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var specialShopSheet = this.dataManager.GetExcelSheet<SpecialShop>();
        if (specialShopSheet is null)
        {
            return;
        }

        var tomestoneSlotMap = this.BuildTomestoneSlotMap();
        var filterByReachable = graph.ReachableSpecialShops.Count > 0;

        foreach (var shop in specialShopSheet)
        {
            if (shop.RowId == 0 || shop.RequiredFestival.RowId != 0)
            {
                continue;
            }

            var isFateShop = graph.FateShopSpecialIds.Contains(shop.RowId);
            if (filterByReachable && !isFateShop && !graph.ReachableSpecialShops.Contains(shop.RowId))
            {
                continue;
            }

            var rawShopName = shop.Name.ExtractText().Trim();
            var shopName = isFateShop
                ? string.IsNullOrEmpty(rawShopName) ? "双色宝石商店" : $"双色宝石商店·{rawShopName}"
                : graph.SpecialShopNameOverrides.TryGetValue(shop.RowId, out var overrideName)
                    ? overrideName
                    : string.IsNullOrEmpty(rawShopName) ? "特殊货币商店" : rawShopName;

            var shopHasGate = shop.Quest.RowId != 0
                || shop.RequiredContentFinderCondition.RowId != 0
                || graph.ShopQuestGates.ContainsKey(shop.RowId);

            foreach (var listing in shop.Item)
            {
                var validCosts = new List<(uint ResolvedItemId, uint Count, bool IsKnownGil)>();
                foreach (var cost in listing.ItemCosts)
                {
                    if (cost.CurrencyCost == 0 || cost.ItemCost.RowId == 0)
                    {
                        continue;
                    }

                    var rawCostId = cost.ItemCost.RowId;
                    var isLiteralItemId = shop.UseCurrencyType is 0 or 16;
                    var resolvedCostId = rawCostId;
                    if (!isLiteralItemId && rawCostId <= 10 && tomestoneSlotMap.TryGetValue((int)rawCostId, out var mappedTomestone))
                    {
                        resolvedCostId = mappedTomestone;
                    }

                    var isGil = isLiteralItemId && !isFateShop && resolvedCostId == GilItemId;
                    validCosts.Add((resolvedCostId, cost.CurrencyCost, isGil));
                }

                if (validCosts.Count == 0)
                {
                    continue;
                }

                var isPureGilListing = validCosts.All(static c => c.IsKnownGil);
                var hasGate = shopHasGate
                    || listing.Quest.RowId != 0
                    || listing.AchievementUnlock.RowId != 0;

                var costText = string.Join(
                    " + ",
                    validCosts.Select(c => c.IsKnownGil
                        ? $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)} Gil"
                        : c.ResolvedItemId <= 10
                            ? $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)}×特殊货币"
                            : $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)}×{this.GetItemDisplayName(c.ResolvedItemId)}"));

                foreach (var recv in listing.ReceiveItems)
                {
                    var itemId = recv.Item.RowId;
                    if (recv.ReceiveCount == 0 || itemId <= GilItemId || itemId > MaxValidGameItemId)
                    {
                        continue;
                    }

                    var collector = GetCollector(collectors, itemId);
                    if (isPureGilListing)
                    {
                        collector.AddGilShop($"{shopName}（{costText}）", hasGate);
                    }
                    else
                    {
                        collector.AddSpecialCurrency($"{shopName}（{costText}）", hasGate);
                    }
                }
            }
        }
    }

    private void IndexGcScripShops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var gcShopSheet = this.dataManager.GetSubrowExcelSheet<GCScripShopItem>();
        if (gcShopSheet is null)
        {
            return;
        }

        foreach (var categorySubrows in gcShopSheet)
        {
            foreach (var entry in categorySubrows)
            {
                var itemId = entry.Item.RowId;
                if (entry.CostGCSeals == 0 || itemId == 0 || itemId > MaxValidGameItemId)
                {
                    continue;
                }

                var hasGate = entry.RequiredGrandCompanyRank.RowId != 0;
                var label = $"军队补给（{entry.CostGCSeals.ToString("N0", CultureInfo.InvariantCulture)} 军票）";
                GetCollector(collectors, itemId).AddSpecialCurrency(label, hasGate);
            }
        }
    }

    private void IndexGatheringPoints(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var gatherItemSheet = this.dataManager.GetExcelSheet<GatheringItem>();
        var gatherPointSheet = this.dataManager.GetExcelSheet<GatheringPoint>();
        var gatherTransientSheet = this.dataManager.GetExcelSheet<GatheringPointTransient>();
        if (gatherItemSheet is null || gatherPointSheet is null)
        {
            return;
        }

        var gatherItemMap = new Dictionary<uint, (uint ItemId, bool IsHidden)>();
        foreach (var gi in gatherItemSheet)
        {
            var itemId = gi.Item.RowId;
            if (gi.RowId != 0 && itemId > 0 && itemId <= MaxValidGameItemId)
            {
                gatherItemMap[gi.RowId] = (itemId, gi.IsHidden);
            }
        }

        // 第一遍扫描：识别所有带限时/精选/未知/传承录标记的 GatheringPointBase。
        // 同一个 GatheringPointBase 即使关联了多个 GatheringPoint 副本行，只要任一节点限时，整体就视为限时采集点。
        var timedBaseTags = new Dictionary<uint, string>();
        foreach (var gp in gatherPointSheet)
        {
            if (gp.RowId == 0 || gp.GatheringPointBase.RowId == 0)
            {
                continue;
            }

            if (TryDetectTimedGatheringPoint(gp, gatherTransientSheet, out var tag))
            {
                timedBaseTags.TryAdd(gp.GatheringPointBase.RowId, tag);
            }
        }

        // 第二遍扫描：仅纳入有效野外地图（TerritoryIntendedUse == 1）及现行苍天街云冠群岛（939），
        // 严格过滤无效 Territory（<= 1 或无 Map）、已移除的 3.x 旧空岛（IntendedUse == 26）、旧期重建空岛（901/929）及理符/任务副本，
        // 防止云杉原木、暗铁矿等未知点材料因旧空岛或共享 GatheringPointBase 的冗余节点行被误判为“随时采集”。
        foreach (var gp in gatherPointSheet)
        {
            if (gp.RowId == 0 || gp.TerritoryType.RowId <= 1)
            {
                continue;
            }

            var territory = gp.TerritoryType.ValueNullable;
            if (!territory.HasValue || territory.Value.Map.RowId == 0)
            {
                continue;
            }

            var intendedUse = territory.Value.TerritoryIntendedUse.RowId;
            var isOverworldField = intendedUse == 1;
            var isCurrentFirmamentDiadem = intendedUse == 47 && territory.Value.RowId >= 939;
            if (!isOverworldField && !isCurrentFirmamentDiadem)
            {
                continue;
            }

            var pointBase = gp.GatheringPointBase.ValueNullable;
            if (!pointBase.HasValue || pointBase.Value.RowId == 0)
            {
                continue;
            }

            var gatherTypeName = pointBase.Value.GatheringType.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
            if (gatherTypeName.Length == 0)
            {
                gatherTypeName = "采集";
            }

            var isTimed = TryDetectTimedGatheringPoint(gp, gatherTransientSheet, out var timedTag);
            if (!isTimed && timedBaseTags.TryGetValue(pointBase.Value.RowId, out var inheritedTag))
            {
                isTimed = true;
                timedTag = inheritedTag;
            }

            var placeName = gp.PlaceName.ValueNullable?.Name.ExtractText().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = territory.Value.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? "未知区域";
            }

            foreach (var itemRef in pointBase.Value.Item)
            {
                if (itemRef.RowId == 0 || !gatherItemMap.TryGetValue(itemRef.RowId, out var info))
                {
                    continue;
                }

                var hiddenSuffix = info.IsHidden ? "·隐藏" : string.Empty;
                var collector = GetCollector(collectors, info.ItemId);
                if (isTimed)
                {
                    collector.AddTimedGathering($"{gatherTypeName}（{timedTag}{hiddenSuffix}）：{placeName}");
                }
                else
                {
                    collector.AddAnyTimeGathering($"{gatherTypeName}（随时{hiddenSuffix}）：{placeName}");
                }
            }
        }
    }

    private static bool TryDetectTimedGatheringPoint(
        GatheringPoint gp,
        ExcelSheet<GatheringPointTransient>? gatherTransientSheet,
        out string timedTag)
    {
        if (gatherTransientSheet is not null && gatherTransientSheet.TryGetRow(gp.RowId, out var transient))
        {
            var isEphemeral = gp.Type != 4
                && transient.EphemeralStartTime != 65535
                && transient.EphemeralEndTime != 65535
                && transient.EphemeralStartTime != transient.EphemeralEndTime;
            if (isEphemeral)
            {
                timedTag = "限时精选";
                return true;
            }

            var rareTable = transient.GatheringRarePopTimeTable.ValueNullable;
            if (rareTable.HasValue && rareTable.Value.RowId != 0)
            {
                timedTag = gp.GatheringSubCategory.RowId != 0 ? "传说/限时" : "限时/未知";
                return true;
            }
        }

        if (gp.Type == 4)
        {
            timedTag = gp.GatheringSubCategory.RowId != 0 ? "传说/限时" : "限时/未知";
            return true;
        }

        if (gp.GatheringSubCategory.RowId != 0)
        {
            timedTag = "传说/限时";
            return true;
        }

        timedTag = string.Empty;
        return false;
    }

    private void IndexSpearfishing(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var notebookSheet = this.dataManager.GetExcelSheet<SpearfishingNotebook>();
        var spearItemSheet = this.dataManager.GetExcelSheet<SpearfishingItem>();
        var gatherItemSheet = this.dataManager.GetExcelSheet<GatheringItem>();
        if (notebookSheet is null || spearItemSheet is null)
        {
            return;
        }

        foreach (var note in notebookSheet)
        {
            if (note.RowId == 0 || note.TerritoryType.RowId == 0)
            {
                continue;
            }

            var pointBase = note.GatheringPointBase.ValueNullable;
            if (!pointBase.HasValue || pointBase.Value.RowId == 0)
            {
                continue;
            }

            var placeName = note.PlaceName.ValueNullable?.Name.ExtractText().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = note.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? "未知水域";
            }

            foreach (var itemRef in pointBase.Value.Item)
            {
                if (itemRef.RowId == 0)
                {
                    continue;
                }

                uint itemId = 0;
                if (spearItemSheet.TryGetRow(itemRef.RowId, out var spearItem))
                {
                    itemId = spearItem.Item.RowId;
                }
                else if (gatherItemSheet is not null && gatherItemSheet.TryGetRow(itemRef.RowId, out var gi))
                {
                    itemId = gi.Item.RowId;
                }

                if (itemId == 0 || itemId > MaxValidGameItemId)
                {
                    continue;
                }

                var collector = GetCollector(collectors, itemId);
                if (note.IsShadowNode)
                {
                    collector.AddTimedGathering($"刺鱼（鱼影/限时）：{placeName}");
                }
                else
                {
                    collector.AddAnyTimeGathering($"刺鱼（随时）：{placeName}");
                }
            }
        }
    }

    private void IndexRodFishing(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var fishParamSheet = this.dataManager.GetExcelSheet<FishParameter>();
        var fishingSpotSheet = this.dataManager.GetExcelSheet<FishingSpot>();
        if (fishParamSheet is null)
        {
            return;
        }

        var timedFishOverrides = this.LoadUserTimedFishOverrides();
        var spotsByItem = new Dictionary<uint, List<(string PlaceName, bool IsRareOrOcean)>>();

        if (fishingSpotSheet is not null)
        {
            foreach (var spot in fishingSpotSheet)
            {
                if (spot.RowId == 0 || spot.TerritoryType.RowId == 0)
                {
                    continue;
                }

                var placeName = spot.PlaceName.ValueNullable?.Name.ExtractText().Trim();
                if (string.IsNullOrEmpty(placeName))
                {
                    placeName = spot.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? "未知钓场";
                }

                var isRareOrOcean = spot.Rare || spot.FishingSpotCategory == 2;
                foreach (var itemRef in spot.Item)
                {
                    if (itemRef.RowId == 0 || itemRef.RowId > MaxValidGameItemId)
                    {
                        continue;
                    }

                    if (!spotsByItem.TryGetValue(itemRef.RowId, out var list))
                    {
                        list = [];
                        spotsByItem[itemRef.RowId] = list;
                    }

                    list.Add((placeName, isRareOrOcean));
                }
            }
        }

        foreach (var fp in fishParamSheet)
        {
            var itemId = fp.Item.RowId;
            if (itemId == 0 || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var hasDirectSpot = fp.FishingSpot.RowId != 0;
            var hasMappedSpots = spotsByItem.TryGetValue(itemId, out var mappedSpots) && mappedSpots.Count > 0;
            if (!hasDirectSpot && !hasMappedSpots && !fp.IsInLog)
            {
                continue;
            }

            var collector = GetCollector(collectors, itemId);

            if (timedFishOverrides.TryGetValue(itemId, out var overrideReason))
            {
                collector.AddTimedGathering($"捕鱼（{overrideReason}）", EvidenceOrigin.ImportedPack);
                continue;
            }

            if (fp.OceanStars > 0)
            {
                collector.AddTimedGathering("海钓（限时航班）");
                continue;
            }

            var spotPlace = fp.FishingSpot.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText().Trim();
            if (string.IsNullOrEmpty(spotPlace) && hasMappedSpots)
            {
                spotPlace = mappedSpots![0].PlaceName;
            }

            spotPlace = string.IsNullOrEmpty(spotPlace) ? "钓场" : spotPlace;

            var directSpotRare = fp.FishingSpot.ValueNullable is { } directSpot
                && (directSpot.Rare || directSpot.FishingSpotCategory == 2);
            var allSpotsRare = hasMappedSpots && mappedSpots!.All(static s => s.IsRareOrOcean);

            if (fp.IsHidden || fp.GatheringSubCategory.RowId != 0 || directSpotRare || allSpotsRare)
            {
                collector.AddTimedGathering($"捕鱼（特殊/传承录条件）：{spotPlace}");
            }
            else if (hasMappedSpots || hasDirectSpot)
            {
                collector.AddAnyTimeGathering($"捕鱼（普通钓场）：{spotPlace}");
            }
        }
    }

    private void IndexMonsterDrops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var bnpcSheet = this.dataManager.GetExcelSheet<BNpcName>();
        var embeddedDrops = LoadMobDropCsvFromEmbeddedResource();
        this.AttachMobDropEntries(embeddedDrops, bnpcSheet, EvidenceOrigin.DropIndex, collectors);

        var userOverridePath = Path.Combine(this.configDirectory, "monster-drops.csv");
        if (File.Exists(userOverridePath))
        {
            try
            {
                using var stream = File.OpenRead(userOverridePath);
                var userDrops = ParseMobDropCsv(stream);
                this.AttachMobDropEntries(userDrops, bnpcSheet, EvidenceOrigin.ImportedPack, collectors);
            }
            catch (Exception ex)
            {
                this.log.Warning(ex, $"[StockMate] 读取自定义怪物掉落索引失败：{userOverridePath}");
            }
        }
    }

    private void AttachMobDropEntries(
        Dictionary<uint, List<uint>> dropsByItem,
        ExcelSheet<BNpcName>? bnpcSheet,
        EvidenceOrigin origin,
        Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        foreach (var (itemId, bnpcIds) in dropsByItem)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || bnpcIds.Count == 0)
            {
                continue;
            }

            var mobNames = new List<string>();
            if (bnpcSheet is not null)
            {
                foreach (var bnpcId in bnpcIds)
                {
                    if (!bnpcSheet.TryGetRow(bnpcId, out var bnpc))
                    {
                        continue;
                    }

                    var name = bnpc.Singular.ExtractText().Trim();
                    if (name.Length > 0 && !mobNames.Contains(name, StringComparer.Ordinal))
                    {
                        mobNames.Add(name);
                    }
                }
            }

            var summary = mobNames.Count switch
            {
                0 => $"怪物掉落索引命中（{bnpcIds.Count} 种怪物）",
                <= 3 => string.Join("、", mobNames),
                _ => $"{string.Join("、", mobNames.Take(3))} 等 {mobNames.Count} 种怪物",
            };

            GetCollector(collectors, itemId).AddMonsterDrop(summary, origin);
        }
    }

    private void IndexSubmarineAndAirshipDrops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var subSheet = this.dataManager.GetExcelSheet<SubmarineExploration>();
        var subPairs = LoadTwoUintCsvFromEmbeddedResource(EmbeddedSubmarineResourceName);
        foreach (var (itemId, routeIds) in subPairs)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || routeIds.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (subSheet is not null)
            {
                foreach (var routeId in routeIds)
                {
                    if (!subSheet.TryGetRow(routeId, out var row))
                    {
                        continue;
                    }

                    var loc = row.Location.ExtractText().Trim();
                    var dest = row.Destination.ExtractText().Trim();
                    var label = !string.IsNullOrEmpty(loc) && !string.IsNullOrEmpty(dest)
                        ? $"{loc}·{dest}"
                        : !string.IsNullOrEmpty(dest)
                            ? dest
                            : loc;
                    if (label.Length > 0 && !names.Contains(label, StringComparer.Ordinal))
                    {
                        names.Add(label);
                    }
                }
            }

            var detail = names.Count switch
            {
                0 => $"潜水艇探索航线（{routeIds.Count} 处）",
                <= 3 => $"潜水艇探索：{string.Join("、", names)}",
                _ => $"潜水艇探索：{string.Join("、", names.Take(3))} 等 {names.Count} 条航线",
            };
            GetCollector(collectors, itemId).AddSubmarineAirship(detail, EvidenceOrigin.BuiltInRulePack);
        }

        var airSheet = this.dataManager.GetExcelSheet<AirshipExplorationPoint>();
        var airPairs = LoadTwoUintCsvFromEmbeddedResource(EmbeddedAirshipResourceName, allowZeroSecond: true);
        foreach (var (itemId, pointIds) in airPairs)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || pointIds.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (airSheet is not null)
            {
                foreach (var pointId in pointIds)
                {
                    if (!airSheet.TryGetRow(pointId, out var row))
                    {
                        continue;
                    }

                    var name = row.Name.ExtractText().Trim();
                    if (name.Length == 0)
                    {
                        name = row.NameShort.ExtractText().Trim();
                    }

                    if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal))
                    {
                        names.Add(name);
                    }
                }
            }

            var detail = names.Count switch
            {
                0 => $"飞空艇云海探索（{pointIds.Count} 处）",
                <= 3 => $"飞空艇探索：{string.Join("、", names)}",
                _ => $"飞空艇探索：{string.Join("、", names.Take(3))} 等 {names.Count} 条航线",
            };
            GetCollector(collectors, itemId).AddSubmarineAirship(detail, EvidenceOrigin.BuiltInRulePack);
        }
    }

    private void IndexRetainerVentures(KnowledgeIndexState state, Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        // 1. 雇员 18 小时探索委托（已剔除 30053 快速探索随机抽奖池，仅保留定向区域探索委托）。
        var randomTaskSheet = this.dataManager.GetExcelSheet<RetainerTaskRandom>();
        var venturePairs = LoadTwoUintCsvFromEmbeddedResource(EmbeddedRetainerVentureResourceName);
        foreach (var (itemId, taskIds) in venturePairs)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || taskIds.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (randomTaskSheet is not null)
            {
                foreach (var taskId in taskIds)
                {
                    if (!randomTaskSheet.TryGetRow(taskId, out var row))
                    {
                        continue;
                    }

                    var name = row.Name.ExtractText().Trim();
                    if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal))
                    {
                        names.Add(name);
                    }
                }
            }

            var detail = names.Count switch
            {
                0 => $"雇员 18 小时探索委托（{taskIds.Count} 项）",
                <= 3 => $"雇员 18 小时探索：{string.Join("、", names)}",
                _ => $"雇员 18 小时探索：{string.Join("、", names.Take(3))} 等 {names.Count} 项委托",
            };
            GetCollector(collectors, itemId).AddRetainerVenture(detail, EvidenceOrigin.BuiltInRulePack);
        }

        // 2. 纯游戏表雇员 1 小时筹集委托（RetainerTask + RetainerTaskNormal）：
        //    - 记录为“支持雇员 1 小时筹集代收”备注，不与 18 小时探索委托混淆；
        //    - 若属于战斗职业狩猎筹集且 mob-drops.csv 尚未覆盖（如新版本掉落），自动补全为游戏表怪物掉落证据。
        var taskSheet = this.dataManager.GetExcelSheet<RetainerTask>();
        var normalTaskSheet = this.dataManager.GetExcelSheet<RetainerTaskNormal>();
        if (taskSheet is null || normalTaskSheet is null)
        {
            return;
        }

        foreach (var task in taskSheet)
        {
            if (task.IsRandom || task.Task.RowId == 0)
            {
                continue;
            }

            if (!normalTaskSheet.TryGetRow(task.Task.RowId, out var normal))
            {
                continue;
            }

            var itemId = normal.Item.RowId;
            if (itemId == 0 || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var jobName = task.ClassJobCategory.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
            var isHunting = normal.GatheringLog.RowId == 0 && normal.FishingLog.RowId == 0;
            var jobTag = isHunting
                ? "狩猎"
                : normal.FishingLog.RowId != 0
                    ? "捕鱼"
                    : string.IsNullOrEmpty(jobName) ? "采集" : jobName;
            AddSupplementalNote(state, itemId, $"[游戏表] 支持雇员 1 小时筹集代收（{jobTag} Lv.{task.RetainerLevel}）");

            if (isHunting)
            {
                var collector = GetCollector(collectors, itemId);
                if (!collector.HasMonsterDrop)
                {
                    collector.AddMonsterDrop($"怪物掉落（雇员狩猎筹集 Lv.{task.RetainerLevel} 确认）", EvidenceOrigin.GameTable);
                }
            }
        }
    }

    private void IndexDungeonDrops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var cfcSheet = this.dataManager.GetExcelSheet<ContentFinderCondition>();
        var rowsByItem = new Dictionary<uint, List<(uint CfcId, char Kind)>>();

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedDungeonDropResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = trimmed.Split(',');
            if (parts.Length < 3
                || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cfcId)
                || itemId == 0
                || itemId > MaxValidGameItemId
                || cfcId == 0)
            {
                continue;
            }

            var kind = parts[2].Length > 0 ? parts[2][0] : 'D';
            if (!rowsByItem.TryGetValue(itemId, out var list))
            {
                list = [];
                rowsByItem[itemId] = list;
            }

            list.Add((cfcId, kind));
        }

        foreach (var (itemId, entries) in rowsByItem)
        {
            var dutyNames = new List<string>();
            var hasBoss = false;
            var hasChest = false;
            var hasMobDrop = false;

            foreach (var (cfcId, kind) in entries)
            {
                hasBoss |= kind == 'B';
                hasChest |= kind == 'C';
                hasMobDrop |= kind == 'D';

                if (cfcSheet is not null && cfcSheet.TryGetRow(cfcId, out var cfc))
                {
                    var name = cfc.Name.ExtractText().Trim();
                    if (name.Length > 0 && !dutyNames.Contains(name, StringComparer.Ordinal))
                    {
                        dutyNames.Add(name);
                    }
                }
            }

            var modeTag = (hasBoss, hasMobDrop, hasChest) switch
            {
                (true, _, _) => "副本首领/掉落",
                (false, true, false) => "副本掉落",
                (false, false, true) => "副本宝箱",
                _ => "副本掉落/宝箱",
            };

            var detail = dutyNames.Count switch
            {
                0 => $"{modeTag}（{entries.Count} 个副本）",
                <= 3 => $"{modeTag}：{string.Join("、", dutyNames)}",
                _ => $"{modeTag}：{string.Join("、", dutyNames.Take(3))} 等 {dutyNames.Count} 个副本",
            };
            GetCollector(collectors, itemId).AddDungeonDrop(detail, EvidenceOrigin.BuiltInRulePack);
        }
    }

    private void IndexDesynthAndReduction(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var reductionSamples = new Dictionary<uint, List<uint>>();
        var desynthSamples = new Dictionary<uint, List<uint>>();

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedDesynthReductionResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = trimmed.Split(',');
            if (parts.Length < 3
                || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sampleSrcId)
                || itemId == 0
                || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var targetDict = parts[1] == "R" ? reductionSamples : desynthSamples;
            if (!targetDict.TryGetValue(itemId, out var list))
            {
                list = [];
                targetDict[itemId] = list;
            }

            if (sampleSrcId > 0 && !list.Contains(sampleSrcId))
            {
                list.Add(sampleSrcId);
            }
        }

        foreach (var (itemId, samples) in reductionSamples)
        {
            var names = samples.Take(3).Select(this.GetItemDisplayName).Distinct(StringComparer.Ordinal).ToList();
            var detail = names.Count > 0 ? $"精选获得（如：{string.Join("、", names)}）" : "精选获得";
            GetCollector(collectors, itemId).AddDesynthOrReduction(detail, EvidenceOrigin.BuiltInRulePack);
        }

        foreach (var (itemId, samples) in desynthSamples)
        {
            var names = samples.Take(3).Select(this.GetItemDisplayName).Distinct(StringComparer.Ordinal).ToList();
            var detail = names.Count > 0 ? $"分解获得（如：{string.Join("、", names)}）" : "分解获得";
            GetCollector(collectors, itemId).AddDesynthOrReduction(detail, EvidenceOrigin.BuiltInRulePack);
        }
    }

    private void IndexGardening(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedGardeningResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                && itemId > 0
                && itemId <= MaxValidGameItemId)
            {
                GetCollector(collectors, itemId).AddGardening("房屋田地园艺栽培 / 杂交收获", EvidenceOrigin.BuiltInRulePack);
            }
        }
    }

    private void IndexGreyHints(KnowledgeIndexState target)
    {
        var fateSheet = this.dataManager.GetExcelSheet<Fate>();
        var fateNamesByItem = new Dictionary<uint, List<string>>();
        var fieldOpTagsByItem = new Dictionary<uint, List<string>>();

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedGreyHintsResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = trimmed.Split(',', 3);
            if (parts.Length < 3
                || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || itemId == 0
                || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var kind = parts[1];
            var refVal = parts[2].Trim();

            switch (kind)
            {
                case "U":
                    target.UnobtainableItemIds.Add(itemId);
                    AddSupplementalNote(target, itemId, "[内置规则包] 绝版 / 当前版本暂不可获取（请谨慎保留）");
                    break;

                case "F":
                    if (uint.TryParse(refVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fateId))
                    {
                        var fateName = fateSheet is not null && fateSheet.TryGetRow(fateId, out var fate)
                            ? fate.Name.ExtractText().Trim()
                            : string.Empty;
                        if (!fateNamesByItem.TryGetValue(itemId, out var list))
                        {
                            list = [];
                            fateNamesByItem[itemId] = list;
                        }

                        if (fateName.Length > 0 && !list.Contains(fateName, StringComparer.Ordinal))
                        {
                            list.Add(fateName);
                        }
                    }

                    break;

                case "O":
                    AddFieldOpTag(fieldOpTagsByItem, itemId, MapFieldOpLabel(refVal));
                    break;

                case "S":
                    if (int.TryParse(refVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var srcCode))
                    {
                        var label = MapSupplementHintLabel(srcCode);
                        if (!string.IsNullOrEmpty(label))
                        {
                            AddFieldOpTag(fieldOpTagsByItem, itemId, label);
                        }
                    }

                    break;
            }
        }

        foreach (var (itemId, fates) in fateNamesByItem)
        {
            var detail = fates.Count switch
            {
                0 => "[内置规则包] FATE 奖励",
                <= 2 => $"[内置规则包] FATE 奖励：{string.Join("、", fates)}",
                _ => $"[内置规则包] FATE 奖励：{string.Join("、", fates.Take(2))} 等 {fates.Count} 个",
            };
            AddSupplementalNote(target, itemId, detail);
            target.PrimaryGreyTagByItem.TryAdd(itemId, "FATE奖励");
        }

        foreach (var (itemId, tags) in fieldOpTagsByItem)
        {
            var detail = tags.Count <= 3
                ? $"[内置规则包] 特殊玩法/宝箱：{string.Join("、", tags)}"
                : $"[内置规则包] 特殊玩法/宝箱：{string.Join("、", tags.Take(3))} 等";
            AddSupplementalNote(target, itemId, detail);
            target.PrimaryGreyTagByItem.TryAdd(itemId, tags[0]);
        }
    }

    private static void AddSupplementalNote(KnowledgeIndexState target, uint itemId, string note)
    {
        if (!target.SupplementalNotesByItem.TryGetValue(itemId, out var list))
        {
            list = [];
            target.SupplementalNotesByItem[itemId] = list;
        }

        if (!list.Contains(note, StringComparer.Ordinal))
        {
            list.Add(note);
        }
    }

    private static void AddFieldOpTag(Dictionary<uint, List<string>> map, uint itemId, string tag)
    {
        if (string.IsNullOrEmpty(tag))
        {
            return;
        }

        if (!map.TryGetValue(itemId, out var list))
        {
            list = [];
            map[itemId] = list;
        }

        if (!list.Contains(tag, StringComparer.Ordinal))
        {
            list.Add(tag);
        }
    }

    private static string MapFieldOpLabel(string raw) => raw switch
    {
        "Anemos" => "优雷卡常风宝箱",
        "Pagos" => "优雷卡恒冰宝箱",
        "Pyros" => "优雷卡涌火宝箱",
        "Hydatos" => "优雷卡丰水宝箱",
        "Bozja" => "博兹雅战线宝箱",
        "OccultTreasure" or "OccultPot" or "Occult" => "新月岛宝箱",
        _ => "探索宝箱",
    };

    private static string MapSupplementHintLabel(int code) => code switch
    {
        3 or 7 => "战利品/宝箱开启",
        5 => "天穹街重建交纳",
        8 => "死者宫殿埋藏宝藏",
        9 => "天之御柱埋藏宝藏",
        10 => "正统优雷卡埋藏宝藏",
        11 => "优雷卡常风宝箱",
        12 => "优雷卡恒冰宝箱",
        13 => "优雷卡涌火宝箱",
        14 => "优雷卡丰水宝箱",
        15 or 16 => "博兹雅/碎晶鉴定",
        17 or 18 or 19 => "探索玩法宝箱",
        _ => string.Empty,
    };

    private static Dictionary<uint, List<uint>> LoadTwoUintCsvFromEmbeddedResource(
        string resourceName,
        bool allowZeroSecond = false)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName);
        return stream is null ? [] : ParseMobDropCsv(stream, allowZeroSecond);
    }

    private static void FinalizeEvidences(
        KnowledgeIndexState target,
        Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        foreach (var (itemId, collector) in collectors)
        {
            var built = collector.BuildEvidences();
            if (built.Count > 0)
            {
                target.EvidencesByItem[itemId] = built;
            }
        }
    }

    private Dictionary<int, uint> BuildTomestoneSlotMap()
    {
        var map = new Dictionary<int, uint>();
        var sheet = this.dataManager.GetExcelSheet<TomestonesItem>();
        if (sheet is null)
        {
            return map;
        }

        foreach (var row in sheet)
        {
            if (row.CurrencyInventorySlot > 0 && row.Item.RowId > 0)
            {
                map[row.CurrencyInventorySlot] = row.Item.RowId;
            }
        }

        return map;
    }

    private Dictionary<uint, string> LoadUserTimedFishOverrides()
    {
        var result = new Dictionary<uint, string>();
        var path = Path.Combine(this.configDirectory, "timed-fish.csv");
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                var parts = trimmed.Split(',', 2);
                if (uint.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId) && itemId > 0)
                {
                    var reason = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])
                        ? parts[1].Trim()
                        : "限时/特定天气";
                    result[itemId] = reason;
                }
            }
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, $"[StockMate] 读取自定义限时鱼规则失败：{path}");
        }

        return result;
    }

    private static Dictionary<uint, List<uint>> LoadMobDropCsvFromEmbeddedResource()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedMobDropResourceName);
        return stream is null ? [] : ParseMobDropCsv(stream);
    }

    private static Dictionary<uint, List<uint>> ParseMobDropCsv(Stream stream, bool allowZeroSecond = false)
    {
        var result = new Dictionary<uint, List<uint>>();
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var comma = trimmed.IndexOf(',');
            if (comma <= 0)
            {
                continue;
            }

            if (!uint.TryParse(trimmed.AsSpan(0, comma).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(trimmed.AsSpan(comma + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bnpcId)
                || itemId == 0
                || (!allowZeroSecond && bnpcId == 0))
            {
                continue;
            }

            if (!result.TryGetValue(itemId, out var list))
            {
                list = [];
                result[itemId] = list;
            }

            if (!list.Contains(bnpcId))
            {
                list.Add(bnpcId);
            }
        }

        return result;
    }

    private uint GetItemBuyPrice(uint itemId)
    {
        var sheet = this.GetItemSheet();
        return sheet is not null && sheet.TryGetRow(itemId, out var row)
            ? row.PriceMid
            : 0u;
    }

    private string GetItemDisplayName(uint itemId)
    {
        var sheet = this.GetItemSheet();
        if (sheet is not null && sheet.TryGetRow(itemId, out var row))
        {
            var name = row.Name.ExtractText().Trim();
            if (name.Length > 0)
            {
                return name;
            }
        }

        return $"物品 #{itemId}";
    }

    private sealed class KnowledgeIndexState(bool isReady, KnowledgeIndexStats stats)
    {
        public bool IsReady { get; } = isReady;

        public KnowledgeIndexStats Stats { get; set; } = stats;

        public HashSet<uint> RecipeIngredientIds { get; } = [];

        public HashSet<uint> CraftableItemIds { get; } = [];

        public HashSet<uint> UnobtainableItemIds { get; } = [];

        public Dictionary<uint, List<CraftingRecipeInfo>> RecipesByResultItem { get; } = [];

        public Dictionary<uint, MaterialUsageSummary> UsageByItem { get; set; } = [];

        public Dictionary<uint, List<AcquisitionEvidence>> EvidencesByItem { get; } = [];

        public Dictionary<uint, List<string>> SupplementalNotesByItem { get; } = [];

        public Dictionary<uint, string> PrimaryGreyTagByItem { get; } = [];

        public ConcurrentDictionary<uint, ItemKnowledgeProfile> ProfileCache { get; } = [];

        public RecursiveRecipeEvaluator RecursiveEvaluator { get; set; } = null!;
    }

    private static RawItemEvidenceCollector GetCollector(Dictionary<uint, RawItemEvidenceCollector> map, uint itemId)
    {
        if (!map.TryGetValue(itemId, out var collector))
        {
            collector = new RawItemEvidenceCollector();
            map[itemId] = collector;
        }

        return collector;
    }

    private sealed class ActiveShopGraph
    {
        public HashSet<uint> AllGilShopIds { get; } = [];

        public HashSet<uint> AllSpecialShopIds { get; } = [];

        public HashSet<uint> ReachableGilShops { get; } = [];

        public HashSet<uint> ReachableSpecialShops { get; } = [];

        public HashSet<uint> FateShopSpecialIds { get; } = [];

        public Dictionary<uint, string> SpecialShopNameOverrides { get; } = [];

        public Dictionary<uint, bool> ShopQuestGates { get; } = [];
    }

    private sealed class RawItemEvidenceCollector
    {
        private readonly List<(string Label, bool HasGate)> gilShops = [];
        private readonly List<(string Label, bool HasGate)> specialCurrencies = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> anytimeGatherings = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> timedGatherings = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> monsterDrops = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> submarineAirships = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> retainerVentures = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> dungeonDrops = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> desynthReductions = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> gardenings = [];

        public bool HasMonsterDrop => this.monsterDrops.Count > 0;

        public void AddGilShop(string label, bool hasGate) => AddUnique(this.gilShops, (label, hasGate));

        public void AddSpecialCurrency(string label, bool hasGate) => AddUnique(this.specialCurrencies, (label, hasGate));

        public void AddAnyTimeGathering(string label, EvidenceOrigin origin = EvidenceOrigin.GameTable) =>
            AddUnique(this.anytimeGatherings, (label, origin));

        public void AddTimedGathering(string label, EvidenceOrigin origin = EvidenceOrigin.GameTable) =>
            AddUnique(this.timedGatherings, (label, origin));

        public void AddMonsterDrop(string label, EvidenceOrigin origin) => AddUnique(this.monsterDrops, (label, origin));

        public void AddSubmarineAirship(string label, EvidenceOrigin origin) => AddUnique(this.submarineAirships, (label, origin));

        public void AddRetainerVenture(string label, EvidenceOrigin origin) => AddUnique(this.retainerVentures, (label, origin));

        public void AddDungeonDrop(string label, EvidenceOrigin origin) => AddUnique(this.dungeonDrops, (label, origin));

        public void AddDesynthOrReduction(string label, EvidenceOrigin origin) => AddUnique(this.desynthReductions, (label, origin));

        public void AddGardening(string label, EvidenceOrigin origin) => AddUnique(this.gardenings, (label, origin));

        public List<AcquisitionEvidence> BuildEvidences()
        {
            var list = new List<AcquisitionEvidence>();

            AppendGroupedWithGate(list, AcquisitionSourceType.NpcGilPurchase, this.gilShops);
            AppendGroupedByOrigin(list, AcquisitionSourceType.AnyTimeGathering, this.anytimeGatherings);
            AppendGroupedByOrigin(list, AcquisitionSourceType.TimedGathering, this.timedGatherings);
            AppendGroupedWithGate(list, AcquisitionSourceType.SpecialCurrencyExchange, this.specialCurrencies);
            AppendGroupedByOrigin(list, AcquisitionSourceType.MonsterDrop, this.monsterDrops);
            AppendGroupedByOrigin(list, AcquisitionSourceType.SubmarineAirship, this.submarineAirships);
            AppendGroupedByOrigin(list, AcquisitionSourceType.RetainerVenture, this.retainerVentures);
            AppendGroupedByOrigin(list, AcquisitionSourceType.DungeonDrop, this.dungeonDrops);
            AppendGroupedByOrigin(list, AcquisitionSourceType.DesynthOrReduction, this.desynthReductions);
            AppendGroupedByOrigin(list, AcquisitionSourceType.Gardening, this.gardenings);

            return list;
        }

        private static void AppendGroupedWithGate(
            List<AcquisitionEvidence> output,
            AcquisitionSourceType type,
            List<(string Label, bool HasGate)> entries)
        {
            if (entries.Count == 0)
            {
                return;
            }

            // 优先展示无前置门槛的商店，避免被带任务门槛的同价商店挤出前几条。
            var ordered = entries.OrderBy(static e => e.HasGate).ToList();
            var allGated = ordered.All(static e => e.HasGate);
            var preview = ordered.Take(3).Select(static e => e.Label).ToList();
            var detail = ordered.Count > 3
                ? $"{string.Join("；", preview)} 等（共 {ordered.Count} 处）"
                : string.Join("；", preview);
            var gateNote = allGated ? "需前置任务/成就/军衔解锁" : null;
            output.Add(new AcquisitionEvidence(type, EvidenceOrigin.GameTable, detail, gateNote));
        }

        private static void AppendGroupedByOrigin(
            List<AcquisitionEvidence> output,
            AcquisitionSourceType type,
            List<(string Label, EvidenceOrigin Origin)> entries)
        {
            if (entries.Count == 0)
            {
                return;
            }

            foreach (var group in entries.GroupBy(static e => e.Origin))
            {
                var labels = group.Select(static e => e.Label).Distinct(StringComparer.Ordinal).ToList();
                var detail = labels.Count > 3
                    ? $"{string.Join("；", labels.Take(3))} 等（共 {labels.Count} 处）"
                    : string.Join("；", labels);
                output.Add(new AcquisitionEvidence(type, group.Key, detail));
            }
        }

        private static void AddUnique<T>(List<T> list, T value)
        {
            if (!list.Contains(value))
            {
                list.Add(value);
            }
        }
    }
}
