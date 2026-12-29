using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
public sealed partial class ItemKnowledgeService : IAsyncDisposable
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

    private static readonly VerdictResult Pending = new(RuleVerdict.PendingReview, null, [], [], []);
    private static readonly ItemEvaluationResult Unconfirmed = new(Pending, false, Pending, null, false);
    private static readonly ItemEvaluationResult ProtectedWeapon =
        Unconfirmed with { Verdict = Pending with { Verdict = RuleVerdict.HighDifficulty } };

    private readonly ExcelModule excel;
    private readonly Lazy<ExcelSheet<Item>> items;
    private readonly IPluginLog log;
    private readonly string configDirectory;
    private readonly SpecialWeaponCatalog specialWeapons;
    private readonly BackgroundIndex<KnowledgeIndexState> index;
    private readonly BackgroundIndex<CatalogSnapshot> catalog;

    public ItemKnowledgeService(
        IDataManager dataManager,
        IPluginLog log,
        string configDirectory,
        SpecialWeaponCatalog? specialWeapons = null)
    {
        // 后台只读取本地 Excel 表、内嵌资源和配置目录中的数据文件。
        this.excel = dataManager.Excel;
        this.items = new(() => this.excel.GetSheet<Item>());
        this.log = log;
        this.configDirectory = configDirectory;
        this.specialWeapons = specialWeapons ?? SpecialWeaponCatalog.Empty;
        this.index = new(this.BuildIndex, ex => log.Error(ex, "[StockMate] 加载材料和获取来源失败。"));
        this.catalog = new(this.BuildCatalog, ex => log.Error(ex, "[StockMate] 加载物品目录和白名单预设失败。"));
    }

    public bool IsReady => this.index.Status == IndexBuildStatus.Ready;
    public bool IsBuilding => this.index.Status == IndexBuildStatus.Building;
    public bool HasFailed => this.index.Status == IndexBuildStatus.Failed;

    public long IndexRevision => this.index.Status switch
    {
        IndexBuildStatus.Ready => 1,
        IndexBuildStatus.Failed => -1,
        _ => 0,
    };

    public KnowledgeIndexStats Stats => this.index.Value?.Stats ?? EmptyStats;

    private ExcelSheet<Item> ItemSheet => this.items.Value;

    internal void Start() => _ = this.index.Start();

    public async ValueTask DisposeAsync()
    {
        // 目录依赖已发布的配方。停止新的目录请求，待正在读取的目录任务退出后再释放依赖。
        try
        {
            await this.catalog.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await this.index.DisposeAsync().ConfigureAwait(false);
        }
    }

    public ItemEvaluationResult EvaluateItem(uint itemId, RulePolicy policy)
    {
        if (this.index.Value is { } state)
        {
            return state.RecursiveEvaluator.Evaluate(itemId, policy);
        }

        return this.specialWeapons.IsSpecialWeapon(itemId) ? ProtectedWeapon : Unconfirmed;
    }

    public IReadOnlyList<CraftingRecipeInfo> GetCraftingRecipes(uint itemId) =>
        this.index.Value?.RecipesByResultItem.TryGetValue(itemId, out var list) == true ? list : Array.Empty<CraftingRecipeInfo>();

    internal uint? GetRestockRecipeId(uint itemId) => this.index.Value?.Products.GetRestockRecipeId(itemId);

    public ItemKnowledgeProfile GetProfile(uint itemId) =>
        this.index.Value is { } state
            ? this.GetProfileFromState(state, itemId)
            : new ItemKnowledgeProfile
            {
                ItemId = itemId,
                SpecialWeapon = this.specialWeapons.TryClassify(itemId, out var weapon) ? weapon : null,
            };

    private ItemKnowledgeProfile GetProfileFromState(KnowledgeIndexState state, uint itemId)
    {
        if (state.ProfileCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var isIngredient = state.RecipeIngredientIds.Contains(itemId);
        var isCraftable = state.Products.IsCraftable(itemId);
        var known = this.ItemSheet.TryGetRow(itemId, out var row);
        string? reason;
        if (known && itemId != 0)
        {
            ClassifyItemScope(row, isIngredient, out reason);
        }
        else
        {
            reason = itemId == 0 ? "未知物品" : IsCrystal(itemId, 0) ? "水晶" : !isIngredient ? "其他物品" : null;
        }

        state.Sources.TryGetValue(itemId, out var sources);
        var specialWeapon = this.specialWeapons.TryClassify(itemId, out var sw) ? sw : null;
        var profile = new ItemKnowledgeProfile
        {
            ItemId = itemId,
            IsRecipeIngredient = isIngredient,
            IsMaterialInScope = reason is null,
            IsCraftable = isCraftable,
            ExclusionReason = reason,
            Evidences = sources?.Evidences ?? [],
            LowestNpcBuyPrice = sources?.LowestNpcBuyPrice,
            LowestNpcBuyPriceHasGate = sources?.LowestNpcBuyPriceHasGate ?? false,
            DistinctSources = sources?.DistinctSources ?? [],
            IsUnobtainable = state.UnobtainableItemIds.Contains(itemId),
            PrimaryGreyHintTag = state.PrimaryGreyTagByItem.TryGetValue(itemId, out var greyTag) ? greyTag : null,
            SupplementalNotes = state.SupplementalNotesByItem.TryGetValue(itemId, out var notes) ? notes : [],
            Usage = state.UsageByItem.TryGetValue(itemId, out var usage) ? usage : MaterialUsageSummary.Empty,
            SpecialWeapon = specialWeapon,
        };

        // 手动输入的不存在编号不进入长期缓存。
        return known ? state.ProfileCache.GetOrAdd(itemId, profile) : profile;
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

    private bool IsCrystalItem(uint itemId) =>
        IsCrystal(itemId, 0) || (this.ItemSheet.TryGetRow(itemId, out var row) && row.ItemUICategory.RowId == CrystalUiCategoryId);

    private KnowledgeIndexState BuildIndex(CancellationToken token)
    {
        var startedAt = Environment.TickCount64;
        var built = new KnowledgeIndexState();
        var rawCollectors = new Dictionary<uint, RawItemEvidenceCollector>();
        this.BuildRecipeIndex(built, token);
        var shopGraph = this.BuildActiveShopGraph(token);
        this.IndexGilShops(shopGraph, rawCollectors, token);
        this.IndexSpecialShops(shopGraph, rawCollectors, token);
        this.IndexGcScripShops(rawCollectors, token);
        this.IndexGatheringPoints(rawCollectors, token);
        this.IndexSpearfishing(rawCollectors, token);
        this.IndexRodFishing(rawCollectors, token);
        this.IndexMonsterDrops(rawCollectors, token);
        this.IndexSubmarineAndAirshipDrops(rawCollectors, token);
        this.IndexRetainerVentures(built, rawCollectors, token);
        this.IndexDungeonDrops(rawCollectors, token);
        this.IndexDesynthAndReduction(rawCollectors, token);
        this.IndexGardening(rawCollectors, token);
        this.IndexGreyHints(built, token);
        var counts = FinalizeEvidences(built, rawCollectors, token);

        var materialCount = 0;
        foreach (var id in built.RecipeIngredientIds)
        {
            token.ThrowIfCancellationRequested();
            if (this.ItemSheet.TryGetRow(id, out var row)
                ? ClassifyItemScope(row, true, out _).IsMaterialInScope
                : !IsCrystal(id, 0))
            {
                materialCount++;
            }
        }

        built.RecursiveEvaluator = new RecursiveRecipeEvaluator(
            id => this.GetProfileFromState(built, id),
            id => built.RecipesByResultItem.TryGetValue(id, out var list) ? list : Array.Empty<CraftingRecipeInfo>(),
            this.GetItemDisplayName);

        var elapsedMs = Environment.TickCount64 - startedAt;
        var stats = new KnowledgeIndexStats(
            built.RecipeIngredientIds.Count,
            materialCount,
            built.RecipesByResultItem.Count,
            counts[(int)AcquisitionSourceType.NpcGilPurchase],
            counts[(int)AcquisitionSourceType.SpecialCurrencyExchange],
            counts[(int)AcquisitionSourceType.AnyTimeGathering],
            counts[(int)AcquisitionSourceType.TimedGathering],
            counts[(int)AcquisitionSourceType.MonsterDrop],
            counts[(int)AcquisitionSourceType.SubmarineAirship],
            counts[(int)AcquisitionSourceType.RetainerVenture],
            counts[(int)AcquisitionSourceType.DungeonDrop],
            counts[(int)AcquisitionSourceType.DesynthOrReduction],
            counts[(int)AcquisitionSourceType.Gardening],
            built.UnobtainableItemIds.Count,
            elapsedMs);

        built.Stats = stats;
        token.ThrowIfCancellationRequested();
        this.log.Information(
            $"[StockMate] 知识索引后台加载完成（{elapsedMs} ms）：配方原料 {stats.RecipeIngredientCount}（范围材料 {stats.MaterialInScopeCount}，可递归子配方 {stats.CraftableRecipeItemCount}），"
            + $"金币直购 {stats.GilShopItemCount}、随时采集 {stats.AnyTimeGatheringItemCount}、限时采集 {stats.TimedGatheringItemCount}、"
            + $"特殊货币 {stats.SpecialCurrencyItemCount}、怪物掉落 {stats.MonsterDropItemCount}、潜水艇/飞空艇 {stats.SubmarineAirshipItemCount}、"
            + $"雇员18h探索 {stats.RetainerVentureItemCount}、副本 {stats.DungeonDropItemCount}、分解/精选 {stats.DesynthOrReductionItemCount}、"
            + $"园艺 {stats.GardeningItemCount}、绝版标记 {stats.UnobtainableItemCount}。");
        return built;
    }

    private string GetRawItemName(Item row) =>
        this.index.Value?.RecipeNames.TryGetValue(row.RowId, out var name) == true ? name : row.Name.ToString().Trim();

    private string GetItemDisplayName(uint itemId)
    {
        if (this.catalog.Value?.ById.TryGetValue(itemId, out var entry) == true)
        {
            return entry.Name;
        }

        var name = this.ItemSheet.TryGetRow(itemId, out var row) ? this.GetRawItemName(row) : null;
        return InventoryKeys.ResolveItemDisplayName(itemId, name);
    }

    private sealed class KnowledgeIndexState
    {
        public KnowledgeIndexStats Stats { get; set; } = EmptyStats;

        public Dictionary<uint, string> RecipeNames { get; } = [];

        public HashSet<uint> RecipeIngredientIds { get; } = [];

        public RecipeProductIndex Products { get; } = new();

        public HashSet<uint> UnobtainableItemIds { get; } = [];

        public Dictionary<uint, List<CraftingRecipeInfo>> RecipesByResultItem { get; } = [];

        public Dictionary<uint, MaterialUsageSummary> UsageByItem { get; set; } = [];

        public Dictionary<uint, ItemSources> Sources { get; } = [];

        public Dictionary<uint, List<string>> SupplementalNotesByItem { get; } = [];

        public Dictionary<uint, string> PrimaryGreyTagByItem { get; } = [];

        public ConcurrentDictionary<uint, ItemKnowledgeProfile> ProfileCache { get; } = [];

        public RecursiveRecipeEvaluator RecursiveEvaluator { get; set; } = null!;
    }
}
