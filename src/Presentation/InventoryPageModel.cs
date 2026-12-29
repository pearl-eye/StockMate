using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.Windows;

namespace StockMate.Presentation;

internal readonly record struct InventoryRetainerOption(string Key, string Name, int Order);

internal readonly record struct InventorySummaryStats(
    int ContainerCount,
    int FreshContainers,
    int StaleContainers,
    int TotalStacks,
    int TotalQuantity,
    int TotalRows,
    int MaterialCount,
    int NonMaterialCount,
    int MaterialLowCount,
    int MaterialHighCount,
    int MaterialPendingCount,
    int AllLowCount,
    int AllHighCount,
    int AllPendingCount);

internal readonly record struct InventorySelectionSummary(
    IReadOnlyList<InventoryRowViewModel> Rows,
    int TotalQuantity,
    long EstimatedNpcGil,
    int RetainerCount);

/// <summary>
/// 通用库存页纯 C# 表现模型（无界面框架依赖）：
/// 管理 4 类容器视图的筛选条件、二级行缓存、勾选集合与选中汇总。
/// </summary>
internal sealed partial class InventoryPageModel
{
    public const int SourceFilterUnobtainable = 100;
    public const int SourceFilterUnidentified = 101;
    public const int SourceFilterSpecialWeapon = 102;

    private readonly HashSet<string> selectedKeys = new(StringComparer.Ordinal);
    private readonly HashSet<uint> selectedCategories = [];
    private DateTime sessionStartedAt;
    private long countedSelectionRevision = -1;
    private int hiddenSelectionCount;
    private readonly HashSet<UsageExpansionBand> selectedExpansions = [];

    private string searchText = string.Empty;
    private string selectedRetainerKey = string.Empty;
    private QualityFilter qualityFilter = QualityFilter.All;
    private VerdictFilter verdictFilter = VerdictFilter.All;
    private int sourceFilterCode = -1;
    private string usageLevelMinText = string.Empty;
    private string usageLevelMaxText = string.Empty;
    private RecipeFeatureFilter recipeFeatureFilter = RecipeFeatureFilter.All;
    private ManualMarkFilter manualMarkFilter = ManualMarkFilter.All;
    private StackStatusFilter stackStatusFilter = StackStatusFilter.All;
    private bool onlyCraftingMaterials = true;
    private bool onlySelected;
    private InventorySortField sortField = InventorySortField.RetainerOrPageOrder;
    private bool sortDescending;

    // 1 级缓存（由上游绑定器按快照/规则/白名单/知识索引版本号更新）
    private string? cachedCharKey;
    private long cachedSnapshotRev = -1;
    private int cachedPolicyRev = -1;
    private long cachedOverrideRev = -1;
    private long cachedKnowledgeRev = -1;
    private bool cachedAutoProtectSpecialWeapons = true;
    private int cachedLiveContextHash;
    private long allRowsVersion;
    private List<ContainerSnapshot> scopeContainers = [];
    private List<InventoryRowViewModel> allRows = [];
    private List<InventoryRetainerOption> retainerOptions = [];
    private InventorySummaryStats stats;

    // 2 级缓存（筛选/排序结果）
    private long filterRevision;
    private long selectionRevision;
    private bool hasVisibleCache;
    private FilterSignature cachedFilterSignature;
    private List<InventoryRowViewModel> visibleRows = [];

    // 选中汇总缓存
    private long cachedSummaryRowsVersion = -1;
    private long cachedSummarySelectionRev = -1;
    private InventorySelectionSummary cachedSelectionSummary = new([], 0, 0, 0);

    private readonly record struct FilterSignature(
        long AllRowsVersion,
        string SearchText,
        string SelectedRetainerKey,
        QualityFilter QualityFilter,
        VerdictFilter VerdictFilter,
        string Minimum, string Maximum, MarketRowFilter MarketFilter,
        int SourceFilterCode,
        int ExpansionsMask,
        string UsageLevelMinText,
        string UsageLevelMaxText,
        RecipeFeatureFilter RecipeFeatureFilter,
        ManualMarkFilter ManualMarkFilter,
        StackStatusFilter StackStatusFilter,
        bool OnlyCraftingMaterials,
        bool OnlySelected,
        long SelectionRevision,
        InventorySortField SortField,
        bool SortDescending);

    public InventoryPageModel(InventoryScope scope)
    {
        this.Scope = scope;
    }

    public InventoryScope Scope { get; }

    public long ViewRevision => this.allRowsVersion + this.filterRevision + this.selectionRevision;

    public long TransferRevision => this.allRowsVersion + this.selectionRevision;

    public int SelectedCount => this.selectedKeys.Count;

    public IReadOnlyList<ContainerSnapshot> ScopeContainers => this.scopeContainers;

    public IReadOnlyList<InventoryRowViewModel> AllRows => this.allRows;

    public IReadOnlyList<InventoryRetainerOption> RetainerOptions => this.retainerOptions;

    public InventorySummaryStats Stats => this.stats;

    public IReadOnlySet<UsageExpansionBand> SelectedExpansions => this.selectedExpansions;

    public string SearchText
    {
        get => this.searchText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(this.searchText, normalized, StringComparison.Ordinal))
            {
                this.searchText = normalized;
                this.InvalidateVisibleCache();
            }
        }
    }

    public string SelectedRetainerKey
    {
        get => this.selectedRetainerKey;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(this.selectedRetainerKey, normalized, StringComparison.Ordinal))
            {
                this.selectedRetainerKey = normalized;
                this.InvalidateVisibleCache();
            }
        }
    }

    public QualityFilter QualityFilter
    {
        get => this.qualityFilter;
        set
        {
            if (this.qualityFilter != value)
            {
                this.qualityFilter = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public VerdictFilter VerdictFilter
    {
        get => this.verdictFilter;
        set
        {
            if (this.verdictFilter != value)
            {
                this.verdictFilter = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public int SourceFilterCode
    {
        get => this.sourceFilterCode;
        set
        {
            if (this.sourceFilterCode != value)
            {
                this.sourceFilterCode = value;
                if (value == SourceFilterSpecialWeapon)
                {
                    this.onlyCraftingMaterials = false;
                }

                this.InvalidateVisibleCache();
            }
        }
    }

    public string UsageLevelMinText
    {
        get => this.usageLevelMinText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(this.usageLevelMinText, normalized, StringComparison.Ordinal))
            {
                this.usageLevelMinText = normalized;
                this.InvalidateVisibleCache();
            }
        }
    }

    public string UsageLevelMaxText
    {
        get => this.usageLevelMaxText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(this.usageLevelMaxText, normalized, StringComparison.Ordinal))
            {
                this.usageLevelMaxText = normalized;
                this.InvalidateVisibleCache();
            }
        }
    }

    public RecipeFeatureFilter RecipeFeatureFilter
    {
        get => this.recipeFeatureFilter;
        set
        {
            if (this.recipeFeatureFilter != value)
            {
                this.recipeFeatureFilter = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public ManualMarkFilter ManualMarkFilter
    {
        get => this.manualMarkFilter;
        set
        {
            if (this.manualMarkFilter != value)
            {
                this.manualMarkFilter = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public StackStatusFilter StackStatusFilter
    {
        get => this.stackStatusFilter;
        set
        {
            if (this.stackStatusFilter != value)
            {
                this.stackStatusFilter = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public bool OnlyCraftingMaterials
    {
        get => this.onlyCraftingMaterials;
        set
        {
            if (this.onlyCraftingMaterials != value)
            {
                this.onlyCraftingMaterials = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public bool OnlySelected
    {
        get => this.onlySelected;
        set
        {
            if (this.onlySelected != value)
            {
                this.onlySelected = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public InventorySortField SortField
    {
        get => this.sortField;
        set
        {
            if (this.sortField != value)
            {
                this.sortField = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public bool SortDescending
    {
        get => this.sortDescending;
        set
        {
            if (this.sortDescending != value)
            {
                this.sortDescending = value;
                this.InvalidateVisibleCache();
            }
        }
    }

    public bool IsSourceCacheFresh(
        string charKey,
        long snapshotRev,
        int policyRev,
        long overrideRev,
        long knowledgeRev,
        bool autoProtectSpecialWeapons = true,
        int liveContextHash = 0)
        => string.Equals(this.cachedCharKey, charKey, StringComparison.Ordinal)
            && this.cachedSnapshotRev == snapshotRev
            && this.cachedPolicyRev == policyRev
            && this.cachedOverrideRev == overrideRev
            && this.cachedKnowledgeRev == knowledgeRev
            && this.cachedAutoProtectSpecialWeapons == autoProtectSpecialWeapons
            && this.cachedLiveContextHash == liveContextHash;

    public void ApplyPreparedSnapshot(
        string charKey,
        long snapshotRev,
        int policyRev,
        long overrideRev,
        long knowledgeRev,
        List<ContainerSnapshot> containers,
        List<InventoryRowViewModel> rows,
        int totalStacks,
        int totalQuantity,
        int freshContainers,
        bool autoProtectSpecialWeapons = true,
        int liveContextHash = 0,
        DateTime sessionStartedAt = default)
    {
        if (this.cachedCharKey != charKey || this.sessionStartedAt != sessionStartedAt)
        {
            this.ClearSelection();
            this.selectedRetainerKey = string.Empty;
            this.TransferOnly = false;
            this.sessionStartedAt = sessionStartedAt;
        }

        this.PruneSelection(rows);
        this.UpdateMarketCounts(rows);
        var matCount = 0;
        var matLow = 0;
        var matHigh = 0;
        var matPending = 0;
        var allLow = 0;
        var allHigh = 0;
        var allPending = 0;

        foreach (var row in rows)
        {
            var verdict = row.Verdict.Verdict;
            if (verdict == RuleVerdict.LowDifficulty)
            {
                allLow++;
            }
            else if (verdict == RuleVerdict.HighDifficulty)
            {
                allHigh++;
            }
            else if (verdict == RuleVerdict.PendingReview)
            {
                allPending++;
            }

            if (row.IsMaterialInScope)
            {
                matCount++;
                if (verdict == RuleVerdict.LowDifficulty)
                {
                    matLow++;
                }
                else if (verdict == RuleVerdict.HighDifficulty)
                {
                    matHigh++;
                }
                else if (verdict == RuleVerdict.PendingReview)
                {
                    matPending++;
                }
            }
        }

        this.scopeContainers = containers;
        this.allRows = rows;
        this.RebuildMarketItemIndex(rows);
        this.stats = new InventorySummaryStats(
            containers.Count,
            freshContainers,
            containers.Count - freshContainers,
            totalStacks,
            totalQuantity,
            rows.Count,
            matCount,
            rows.Count - matCount,
            matLow,
            matHigh,
            matPending,
            allLow,
            allHigh,
            allPending);

        this.retainerOptions = this.Scope == InventoryScope.Retainer
            ? rows
                .Where(static row => !string.IsNullOrEmpty(row.RetainerKey))
                .GroupBy(static row => row.RetainerKey!, StringComparer.Ordinal)
                .Select(static group => new InventoryRetainerOption(
                    group.Key,
                    group.First().RetainerName,
                    group.Min(static r => r.RetainerOrder)))
                .OrderBy(static item => item.Order)
                .ThenBy(static item => item.Name, StringComparer.CurrentCulture)
                .ToList()
            : [];

        if (!string.IsNullOrEmpty(this.selectedRetainerKey)
            && !this.retainerOptions.Any(opt => string.Equals(opt.Key, this.selectedRetainerKey, StringComparison.Ordinal)))
        {
            this.selectedRetainerKey = string.Empty;
            this.filterRevision++;
        }

        this.cachedCharKey = charKey;
        this.cachedSnapshotRev = snapshotRev;
        this.cachedPolicyRev = policyRev;
        this.cachedOverrideRev = overrideRev;
        this.cachedKnowledgeRev = knowledgeRev;
        this.cachedAutoProtectSpecialWeapons = autoProtectSpecialWeapons;
        this.cachedLiveContextHash = liveContextHash;
        this.allRowsVersion++;
        this.hasVisibleCache = false;
        this.cachedSummaryRowsVersion = -1;
    }

    public void ClearSnapshot()
    {
        if (this.cachedCharKey is null && this.allRows.Count == 0 && string.IsNullOrEmpty(this.selectedRetainerKey) && !this.TransferOnly)
        {
            return;
        }

        this.cachedCharKey = null;
        this.cachedSnapshotRev = -1;
        this.cachedLiveContextHash = 0;
        this.selectedRetainerKey = string.Empty;
        this.TransferOnly = false;
        this.scopeContainers = [];
        this.allRows = [];
        this.ClearMarketItemIndex();
        this.retainerOptions = [];
        this.stats = default;
        this.UpdateMarketCounts([]);
        this.allRowsVersion++;
        this.hasVisibleCache = false;
        this.cachedSummaryRowsVersion = -1;
        this.ClearSelection();
    }

    public IReadOnlyList<InventoryRowViewModel> GetVisibleRows()
    {
        var signature = new FilterSignature(
            this.allRowsVersion,
            this.searchText,
            this.selectedRetainerKey,
            this.qualityFilter,
            this.verdictFilter,
            this.MinDifficultyScoreText, this.MaxDifficultyScoreText, this.MarketFilter,
            this.sourceFilterCode,
            ComputeExpansionsMask(this.selectedExpansions),
            this.usageLevelMinText,
            this.usageLevelMaxText,
            this.recipeFeatureFilter,
            this.manualMarkFilter,
            this.stackStatusFilter,
            this.onlyCraftingMaterials,
            this.onlySelected,
            this.onlySelected ? this.selectionRevision : 0L,
            this.sortField,
            this.sortDescending);

        if (this.hasVisibleCache && this.cachedFilterSignature.Equals(signature))
        {
            return this.visibleRows;
        }

        this.visibleRows = this.ApplyFilterAndSort(this.allRows);
        this.countedSelectionRevision = -1;
        this.cachedFilterSignature = signature;
        this.hasVisibleCache = true;
        return this.visibleRows;
    }

    public InventorySelectionSummary GetSelectionSummary()
    {
        if (this.cachedSummaryRowsVersion == this.allRowsVersion
            && this.cachedSummarySelectionRev == this.selectionRevision)
        {
            return this.cachedSelectionSummary;
        }

        if (this.selectedKeys.Count == 0)
        {
            this.cachedSelectionSummary = new([], 0, 0, 0);
        }
        else
        {
            var selectedRows = new List<InventoryRowViewModel>(this.selectedKeys.Count);
            var selectedQty = 0;
            long estimatedGil = 0;
            HashSet<string>? retainerKeys = this.Scope == InventoryScope.Retainer
                ? new HashSet<string>(StringComparer.Ordinal)
                : null;

            foreach (var row in this.allRows)
            {
                if (!this.selectedKeys.Contains(row.SelectionKey))
                {
                    continue;
                }

                selectedRows.Add(row);
                selectedQty += row.TotalQuantity;
                if (row.CanSellToNpc)
                {
                    estimatedGil += row.EstimatedNpcGil;
                }

                if (retainerKeys is not null && !string.IsNullOrEmpty(row.RetainerKey))
                {
                    retainerKeys.Add(row.RetainerKey);
                }
            }

            this.cachedSelectionSummary = new(selectedRows, selectedQty, estimatedGil, retainerKeys?.Count ?? 0);
        }

        this.cachedSummaryRowsVersion = this.allRowsVersion;
        this.cachedSummarySelectionRev = this.selectionRevision;
        return this.cachedSelectionSummary;
    }

    public bool IsSelected(string selectionKey) => this.selectedKeys.Contains(selectionKey);

    public bool SetSelected(string selectionKey, bool selected)
    {
        var changed = selected ? this.selectedKeys.Add(selectionKey) : this.selectedKeys.Remove(selectionKey);
        if (changed)
        {
            this.selectionRevision++;
        }

        return changed;
    }

    public bool SelectAllVisible(IReadOnlyList<InventoryRowViewModel> rows)
    {
        var changed = false;
        foreach (var row in rows)
        {
            if (this.CanSelect(row))
            {
                changed |= this.selectedKeys.Add(row.SelectionKey);
            }
        }

        if (changed)
        {
            this.selectionRevision++;
        }

        return changed;
    }

    public bool SelectLowDifficultyVisible(IReadOnlyList<InventoryRowViewModel> rows)
    {
        var changed = false;
        foreach (var row in rows)
        {
            if (!row.IsProtected && !row.IsUnavailableHistorical && row.Verdict.Verdict == RuleVerdict.LowDifficulty)
            {
                changed |= this.selectedKeys.Add(row.SelectionKey);
            }
        }

        if (changed)
        {
            this.selectionRevision++;
        }

        return changed;
    }

    public bool InvertVisibleSelection(IReadOnlyList<InventoryRowViewModel> rows)
    {
        var changed = false;
        foreach (var row in rows)
        {
            if (!this.CanSelect(row))
            {
                changed |= this.selectedKeys.Remove(row.SelectionKey);
                continue;
            }

            if (!this.selectedKeys.Add(row.SelectionKey))
            {
                this.selectedKeys.Remove(row.SelectionKey);
            }

            changed = true;
        }

        if (changed)
        {
            this.selectionRevision++;
        }

        return changed;
    }

    public bool ClearSelection()
    {
        if (this.selectedKeys.Count == 0)
        {
            return false;
        }

        this.selectedKeys.Clear();
        this.selectionRevision++;
        return true;
    }

    public bool RemoveSelectionKeys(IEnumerable<string> keys)
    {
        var changed = false;
        foreach (var key in keys)
        {
            changed |= this.selectedKeys.Remove(key);
        }

        if (changed)
        {
            this.selectionRevision++;
        }

        return changed;
    }

    public void SetExpansionSelected(UsageExpansionBand band, bool selected)
    {
        var changed = selected ? this.selectedExpansions.Add(band) : this.selectedExpansions.Remove(band);
        if (changed)
        {
            this.InvalidateVisibleCache();
        }
    }

    public void SelectAllExpansions()
    {
        var changed = false;
        foreach (var band in InventoryRowViewModel.AllExpansionBands)
        {
            changed |= this.selectedExpansions.Add(band);
        }

        if (changed)
        {
            this.InvalidateVisibleCache();
        }
    }

    public void ClearExpansions()
    {
        if (this.selectedExpansions.Count > 0)
        {
            this.selectedExpansions.Clear();
            this.InvalidateVisibleCache();
        }
    }

    public void FocusItem(uint itemId, bool isMaterialInScope)
    {
        this.ResetRowFilters();
        this.searchText = itemId.ToString(CultureInfo.InvariantCulture);
        if (!isMaterialInScope)
        {
            this.onlyCraftingMaterials = false;
        }

        this.InvalidateVisibleCache();
    }

    public void ResetRowFilters()
    {
        this.selectedRetainerKey = string.Empty;
        this.qualityFilter = QualityFilter.All;
        this.verdictFilter = VerdictFilter.All;
        this.MinDifficultyScoreText = this.MaxDifficultyScoreText = string.Empty;
        this.MarketFilter = MarketRowFilter.All;
        this.sourceFilterCode = -1;
        this.selectedCategories.Clear();
        this.selectedExpansions.Clear();
        this.usageLevelMinText = string.Empty;
        this.usageLevelMaxText = string.Empty;
        this.recipeFeatureFilter = RecipeFeatureFilter.All;
        this.manualMarkFilter = ManualMarkFilter.All;
        this.stackStatusFilter = StackStatusFilter.All;
        this.onlySelected = false;
        this.InvalidateVisibleCache();
    }

    public void ResetAllFilters()
    {
        this.searchText = string.Empty;
        this.onlyCraftingMaterials = true;
        this.sortField = InventorySortField.RetainerOrPageOrder;
        this.sortDescending = false;
        this.ResetRowFilters();
    }

    public void SelectSortField(InventorySortField field)
    {
        this.sortField = field;
        this.sortDescending = field is InventorySortField.Importance
            or InventorySortField.MarketUnitPrice or InventorySortField.MarketTotalValue
            or InventorySortField.MarketOverNpcDiff or InventorySortField.DailySaleVelocity
            or InventorySortField.Quantity
            or InventorySortField.NpcSellPrice
            or InventorySortField.MaxUsageLevel
            or InventorySortField.UsageRecipeCount
            or InventorySortField.SaveableSlots;
        this.InvalidateVisibleCache();
    }

    private void InvalidateVisibleCache()
    {
        this.hasVisibleCache = false;
        this.filterRevision++;
    }

    private void PruneSelection(IReadOnlyList<InventoryRowViewModel> rows)
    {
        if (this.selectedKeys.Count == 0)
        {
            return;
        }

        var before = this.selectedKeys.Count;
        // 保留原格中未搬走的部分。新增、换格或数量增加都需重新勾选。
        var previous = this.GetSelectionSummary().Rows.ToDictionary(static row => row.SelectionKey);
        this.selectedKeys.Clear();
        foreach (var row in rows)
        {
            if (!this.CanSelect(row) || !previous.TryGetValue(row.SelectionKey, out var old))
            {
                continue;
            }

            if (row.HasOnlyOriginalSlots(old))
            {
                this.selectedKeys.Add(row.SelectionKey);
            }
        }
        if (this.selectedKeys.Count != before)
        {
            this.selectionRevision++;
        }
    }

    private static int ComputeExpansionsMask(HashSet<UsageExpansionBand> bands)
    {
        var mask = 0;
        foreach (var band in bands)
        {
            mask |= 1 << (int)band;
        }

        return mask;
    }
}
