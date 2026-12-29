using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Inventory;
using StockMate.Rules;
using StockMate.SpecialWeapons;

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
/// 基于本地 Lumina 游戏表与内置数据表构建材料范围判定、配方用途反查、十类获取来源证据库与全物品检索目录。
/// 仅读取本地数据，不发送网络请求。
/// </summary>
public sealed partial class ItemKnowledgeService : IDisposable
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
    private readonly SpecialWeaponCatalog specialWeapons;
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

    public ItemKnowledgeService(
        IDataManager dataManager,
        IPluginLog log,
        string configDirectory,
        SpecialWeaponCatalog? specialWeapons = null)
    {
        this.dataManager = dataManager;
        this.log = log;
        this.configDirectory = configDirectory;
        this.specialWeapons = specialWeapons ?? SpecialWeaponCatalog.Empty;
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
    /// 结合直接获取来源、半成品子配方递归查询与特殊武器内置分类，按当前策略评估物品结论。
    /// 结果按策略 Revision 缓存，后台索引就绪或修改规则后自动实时重算。
    /// </summary>
    public ItemEvaluationResult EvaluateItem(uint itemId, RulePolicy policy)
    {
        var result = this.currentState.RecursiveEvaluator.Evaluate(itemId, policy);
        if (this.specialWeapons.IsSpecialWeapon(itemId)
            && result.Verdict.Verdict is RuleVerdict.LowDifficulty or RuleVerdict.PendingReview)
        {
            return result with { Verdict = result.Verdict with { Verdict = RuleVerdict.HighDifficulty } };
        }

        return result;
    }

    public IReadOnlyList<CraftingRecipeInfo> GetCraftingRecipes(uint itemId)
    {
        var state = this.currentState;
        return state.RecipesByResultItem.TryGetValue(itemId, out var list) ? list : [];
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

        var prices = evidences.Where(static e => e.SourceType == AcquisitionSourceType.NpcGilPurchase
            && e.NpcBuyUnitPrice > 0);
        var lowest = prices.Min(static e => e.NpcBuyUnitPrice);
        var specialWeapon = this.specialWeapons.TryClassify(itemId, out var sw) ? sw : null;
        var profile = new ItemKnowledgeProfile
        {
            ItemId = itemId,
            IsRecipeIngredient = isIngredient,
            IsMaterialInScope = isMaterial,
            IsCraftable = isCraftable,
            ExclusionReason = exclusionReason,
            Evidences = evidences,
            LowestNpcBuyPrice = lowest,
            LowestNpcBuyPriceHasGate = lowest.HasValue && prices
                .Where(e => e.NpcBuyUnitPrice == lowest).All(static e => !string.IsNullOrEmpty(e.GateNote)),
            DistinctSources = distinctSources,
            IsUnobtainable = state.UnobtainableItemIds.Contains(itemId),
            PrimaryGreyHintTag = state.PrimaryGreyTagByItem.TryGetValue(itemId, out var greyTag) ? greyTag : null,
            SupplementalNotes = state.SupplementalNotesByItem.TryGetValue(itemId, out var notes) ? notes : [],
            Usage = state.UsageByItem.TryGetValue(itemId, out var usage) ? usage : MaterialUsageSummary.Empty,
            SpecialWeapon = specialWeapon,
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
            exclusionReason = "未知物品";
            return false;
        }

        var sheet = this.GetItemSheet();
        if (sheet is not null && sheet.TryGetRow(itemId, out var item))
        {
            return ClassifyItemScope(item, isIngredient, out exclusionReason).IsMaterialInScope;
        }

        exclusionReason = IsCrystal(itemId, 0) ? "水晶" : !isIngredient ? "其他物品" : null;
        return exclusionReason is null;
    }

    private static bool IsCrystal(uint itemId, uint uiCategoryId) =>
        uiCategoryId == CrystalUiCategoryId || itemId is >= 2u and <= 19u;

    private static (bool IsCrystal, bool IsGear, bool IsConsumable, bool IsMeal, bool IsMedicine, bool IsMaterialInScope)
        ClassifyItemScope(Item row, bool isIngredient, out string? exclusionReason)
    {
        var category = row.ItemUICategory.RowId;
        var isCrystal = IsCrystal(row.RowId, category);
        var isMeal = category == MealUiCategoryId;
        var isMedicine = category == MedicineUiCategoryId;
        var isConsumable = isMeal || isMedicine || row.ItemAction.RowId != 0;
        // 目录装备过滤更严格，但所有可装备物品都排除在材料范围外。
        var equippable = row.EquipSlotCategory.RowId != 0;
        var isGear = equippable && !row.IsPvP && !row.IsCollectable && !row.AlwaysCollectable;
        exclusionReason = isCrystal ? "水晶"
            : equippable ? "装备"
            : isConsumable ? "消耗品"
            : !isIngredient ? "其他物品"
            : null;
        return (isCrystal, isGear, isConsumable, isMeal, isMedicine, exclusionReason is null);
    }

    private bool IsCrystalItem(uint itemId)
    {
        if (IsCrystal(itemId, 0))
        {
            return true;
        }

        var sheet = this.GetItemSheet();
        return sheet is not null && sheet.TryGetRow(itemId, out var row)
            && ClassifyItemScope(row, isIngredient: false, out _).IsCrystal;
    }

    private RecursiveRecipeEvaluator CreateRecursiveEvaluator(KnowledgeIndexState state) =>
        new(
            id => this.GetProfileFromState(state, id).DistinctSources,
            id => state.RecipesByResultItem.TryGetValue(id, out var list) ? list : [],
            this.GetItemDisplayName,
            getLowestNpcBuyPrice: id => this.GetProfileFromState(state, id).LowestNpcBuyPrice);

    private KnowledgeIndexState CreateEmptyState(bool isReady)
    {
        var state = new KnowledgeIndexState(isReady, EmptyStats);
        state.RecursiveEvaluator = this.CreateRecursiveEvaluator(state);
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
        built.RecursiveEvaluator = this.CreateRecursiveEvaluator(built);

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

    private string GetItemDisplayName(uint itemId)
    {
        var sheet = this.GetItemSheet();
        var name = sheet is not null && sheet.TryGetRow(itemId, out var row)
            ? row.Name.ToString().Trim()
            : null;
        return InventoryKeys.ResolveItemDisplayName(itemId, name);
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
}
