using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.Windows;

namespace StockMate.Presentation;

internal sealed partial class InventoryPageModel
{
    private readonly Dictionary<uint, List<InventoryRowViewModel>> rowsByMarketableItemId = [];
    private string minDifficultyScoreText = string.Empty;
    private string maxDifficultyScoreText = string.Empty;
    private MarketRowFilter marketFilter;

    public string MinDifficultyScoreText
    {
        get => this.minDifficultyScoreText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(this.minDifficultyScoreText, normalized, StringComparison.Ordinal))
            {
                this.minDifficultyScoreText = normalized;
                this.InvalidateVisibleCache();
            }
        }
    }

    public string MaxDifficultyScoreText
    {
        get => this.maxDifficultyScoreText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(this.maxDifficultyScoreText, normalized, StringComparison.Ordinal))
            {
                this.maxDifficultyScoreText = normalized;
                this.InvalidateVisibleCache();
            }
        }
    }

    public MarketRowFilter MarketFilter
    {
        get => this.marketFilter;
        set
        {
            if (this.marketFilter != value)
            {
                this.marketFilter = value;
                this.InvalidateVisibleCache();
            }
        }
    }
    public int PriorityKeepCount { get; private set; }
    public int MaterialPriorityKeepCount { get; private set; }
    public int PromotedByMarketCount { get; private set; }
    public int CheapMarketCount { get; private set; }
    internal (int Revision, int Settings, uint World) MarketSignature { get; set; }
    internal DateTimeOffset MarketExpiresAt { get; set; }

    internal bool TryGetRowsByItemId(uint itemId, out List<InventoryRowViewModel> rows)
        => this.rowsByMarketableItemId.TryGetValue(itemId, out rows!);

    internal void ApplyRowMarketCountDelta(
        bool isMaterialInScope,
        RuleVerdict oldVerdict,
        RuleVerdict newVerdict,
        bool oldPromoted,
        bool newPromoted,
        bool oldCheap,
        bool newCheap)
    {
        if (oldPromoted != newPromoted)
        {
            this.PromotedByMarketCount += newPromoted ? 1 : -1;
        }

        if (oldCheap != newCheap)
        {
            this.CheapMarketCount += newCheap ? 1 : -1;
        }

        if (oldVerdict == newVerdict)
        {
            return;
        }

        var allLow = this.stats.AllLowCount;
        var allHigh = this.stats.AllHighCount;
        var allPending = this.stats.AllPendingCount;
        var matLow = this.stats.MaterialLowCount;
        var matHigh = this.stats.MaterialHighCount;
        var matPending = this.stats.MaterialPendingCount;

        AdjustVerdictCounters(oldVerdict, -1, isMaterialInScope, ref allLow, ref allHigh, ref allPending, ref matLow, ref matHigh, ref matPending);
        AdjustVerdictCounters(newVerdict, 1, isMaterialInScope, ref allLow, ref allHigh, ref allPending, ref matLow, ref matHigh, ref matPending);

        this.stats = this.stats with
        {
            MaterialLowCount = matLow,
            MaterialHighCount = matHigh,
            MaterialPendingCount = matPending,
            AllLowCount = allLow,
            AllHighCount = allHigh,
            AllPendingCount = allPending,
        };
    }

    internal void NotifyMarketRowsUpdated(bool verdictChanged, bool marketFieldChanged, bool selectedChanged)
    {
        if (selectedChanged)
        {
            this.cachedSummaryRowsVersion = -1;
        }

        var needsFilterOrSort =
            (verdictChanged && (this.verdictFilter != VerdictFilter.All || this.sortField == InventorySortField.Importance))
            || (marketFieldChanged && (this.MarketFilter != MarketRowFilter.All || this.sortField >= InventorySortField.MarketUnitPrice));
        if (needsFilterOrSort)
        {
            this.InvalidateVisibleCache();
        }
    }

    private void RebuildMarketItemIndex(IReadOnlyList<InventoryRowViewModel> rows)
    {
        this.rowsByMarketableItemId.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!row.IsMarketable)
            {
                continue;
            }

            if (!this.rowsByMarketableItemId.TryGetValue(row.ItemId, out var list))
            {
                list = new List<InventoryRowViewModel>(1);
                this.rowsByMarketableItemId[row.ItemId] = list;
            }

            list.Add(row);
        }
    }

    private void ClearMarketItemIndex() => this.rowsByMarketableItemId.Clear();

    private void AdjustVerdictCounters(
        RuleVerdict verdict,
        int delta,
        bool isMaterialInScope,
        ref int allLow,
        ref int allHigh,
        ref int allPending,
        ref int matLow,
        ref int matHigh,
        ref int matPending)
    {
        switch (verdict)
        {
            case RuleVerdict.LowDifficulty:
                allLow += delta;
                if (isMaterialInScope)
                {
                    matLow += delta;
                }

                break;

            case RuleVerdict.HighDifficulty:
                allHigh += delta;
                if (isMaterialInScope)
                {
                    matHigh += delta;
                }

                break;

            case RuleVerdict.PendingReview:
                allPending += delta;
                if (isMaterialInScope)
                {
                    matPending += delta;
                }

                break;

            case RuleVerdict.PriorityKeep:
                this.PriorityKeepCount += delta;
                if (isMaterialInScope)
                {
                    this.MaterialPriorityKeepCount += delta;
                }

                break;
        }
    }

    public IReadOnlySet<uint> SelectedCategories => this.selectedCategories;

    // 受保护的行只在明确选择转存用途后可勾选。退出时移除这些勾选。
    public bool TransferOnly { get; private set; }

    public void SetTransferOnly(bool enabled)
    {
        this.TransferOnly = enabled;
        if (!enabled)
        {
            this.RemoveSelectionKeys(this.allRows.Where(r => r.IsProtected).Select(r => r.SelectionKey));
        }
    }

    public bool CanSelect(InventoryRowViewModel row) =>
        !row.IsUnavailableHistorical && (this.TransferOnly || !row.IsProtected);

    public static IReadOnlyList<(uint Id, string Name)> SearchCategories(
        IReadOnlyList<(uint Id, string Name)> categories, string? text)
    {
        if (categories is null || categories.Count == 0)
        {
            return [];
        }

        var term = (text ?? string.Empty).Trim();
        return term.Length == 0 ? categories
            : categories.Where(c => c.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public void SelectCategories(IReadOnlyList<(uint Id, string Name)> categories)
    {
        var count = this.selectedCategories.Count;
        foreach (var category in categories)
        {
            this.selectedCategories.Add(category.Id);
        }

        if (this.selectedCategories.Count != count)
        {
            this.InvalidateVisibleCache();
        }
    }

    public void SetCategorySelected(uint id, bool selected)
    {
        if (selected ? this.selectedCategories.Add(id) : this.selectedCategories.Remove(id))
        {
            this.InvalidateVisibleCache();
        }
    }

    public void ClearCategories()
    {
        this.selectedCategories.Clear();
        this.InvalidateVisibleCache();
    }

    public int GetHiddenSelectionCount()
    {
        var visible = this.GetVisibleRows();
        if (this.countedSelectionRevision != this.selectionRevision)
        {
            this.hiddenSelectionCount = this.SelectedCount == 0 ? 0
                : this.SelectedCount - visible.Count(row => this.IsSelected(row.SelectionKey));
            this.countedSelectionRevision = this.selectionRevision;
        }

        return this.hiddenSelectionCount;
    }

    public void UnselectHidden()
    {
        var visible = this.GetVisibleRows().Select(r => r.SelectionKey).ToHashSet(StringComparer.Ordinal);
        if (this.selectedKeys.RemoveWhere(key => !visible.Contains(key)) > 0)
        {
            this.selectionRevision++;
        }
    }

    public int UnselectDisposalHighValueWarningItems()
    {
        var before = this.SelectedCount;
        this.RemoveSelectionKeys(this.allRows.Where(x => x.IsDisposalHighValueWarning).Select(x => x.SelectionKey));
        return before - this.SelectedCount;
    }

    private void UpdateMarketCounts(IReadOnlyList<InventoryRowViewModel> rows)
    {
        this.PriorityKeepCount = rows.Count(x => x.Verdict.Verdict == RuleVerdict.PriorityKeep);
        this.MaterialPriorityKeepCount = rows.Count(x => x.IsMaterialInScope && x.Verdict.Verdict == RuleVerdict.PriorityKeep);
        this.PromotedByMarketCount = rows.Count(x => x.IsPromotedByHighMarketPrice);
        this.CheapMarketCount = rows.Count(x => x.IsCheapMarketAlternative);
    }

    private static double? ParseScore(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value : null;

    public static string GetSourceFilterLabel(int code) => code switch
    {
        -1 => "全部来源",
        SourceFilterUnobtainable => "绝版物品",
        SourceFilterUnidentified => "未识别来源",
        SourceFilterSpecialWeapon => "特殊武器",
        _ when Enum.IsDefined((AcquisitionSourceType)code) => RulePolicy.GetShortName((AcquisitionSourceType)code),
        _ => "全部来源",
    };

    private List<InventoryRowViewModel> ApplyFilterAndSort(IReadOnlyList<InventoryRowViewModel> rows)
    {
        IEnumerable<InventoryRowViewModel> query = rows;

        if (this.selectedCategories.Count != 0)
        {
            query = query.Where(row => this.selectedCategories.Contains(row.UiCategoryId));
        }

        if (this.onlyCraftingMaterials)
        {
            query = query.Where(static row => row.IsMaterialInScope);
        }

        if (this.onlySelected)
        {
            query = query.Where(row => this.selectedKeys.Contains(row.SelectionKey));
        }

        var term = this.searchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(row =>
                row.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || row.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal));
        }

        query = this.qualityFilter switch
        {
            QualityFilter.NormalOnly => query.Where(static row => !row.IsHq),
            QualityFilter.HqOnly => query.Where(static row => row.IsHq),
            _ => query,
        };

        var lower = ParseScore(this.MinDifficultyScoreText);
        var upper = ParseScore(this.MaxDifficultyScoreText);
        if (lower.HasValue || upper.HasValue)
        {
            query = query.Where(x => x.Verdict.DifficultyScore is double score && double.IsFinite(score)
                && score >= (lower ?? double.MinValue) && score <= (upper ?? double.MaxValue));
        }

        query = this.MarketFilter switch
        {
            MarketRowFilter.PromotedByHighPrice => query.Where(x => x.IsPromotedByHighMarketPrice),
            MarketRowFilter.CheapMarketAlternative => query.Where(x => x.IsCheapMarketAlternative),
            MarketRowFilter.DisposalHighValue => query.Where(x => x.IsDisposalHighValueWarning),
            MarketRowFilter.NoListingOrUnqueried => query.Where(x => x.IsMarketable && x.MarketUnitPrice == null),
            _ => query,
        };

        query = this.verdictFilter switch
        {
            VerdictFilter.LowDifficulty => query.Where(static row => row.Verdict.Verdict == RuleVerdict.LowDifficulty),
            VerdictFilter.HighDifficulty => query.Where(static row => row.Verdict.Verdict == RuleVerdict.HighDifficulty),
            VerdictFilter.PriorityKeep => query.Where(x => x.Verdict.Verdict == RuleVerdict.PriorityKeep),
            VerdictFilter.PendingReview => query.Where(static row => row.Verdict.Verdict == RuleVerdict.PendingReview),
            _ => query,
        };

        if (this.sourceFilterCode == SourceFilterUnobtainable)
        {
            query = query.Where(static row => row.IsUnobtainable);
        }
        else if (this.sourceFilterCode == SourceFilterSpecialWeapon)
        {
            query = query.Where(static row => row.IsSpecialWeapon);
        }
        else if (this.sourceFilterCode == SourceFilterUnidentified)
        {
            query = query.Where(static row => row.Evidences.Count == 0 && !row.ResolvedViaSubRecipe && !row.IsUnobtainable && !row.IsSpecialWeapon);
        }
        else if (this.sourceFilterCode >= 0 && Enum.IsDefined((AcquisitionSourceType)this.sourceFilterCode))
        {
            var targetType = (AcquisitionSourceType)this.sourceFilterCode;
            query = query.Where(row =>
                row.Evidences.Any(e => e.SourceType == targetType)
                || row.Verdict.LowShortcutHits.Contains(targetType)
                || row.Verdict.HighWeightedHits.Contains(targetType));
        }

        if (this.selectedExpansions.Count > 0 && this.selectedExpansions.Count < InventoryRowViewModel.AllExpansionBands.Length)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesExpansionFilter(row.Usage, this.selectedExpansions));
        }

        var minLevel = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMinText);
        var maxLevel = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMaxText);
        if (minLevel.HasValue || maxLevel.HasValue)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesUsageLevelRange(row.Usage, minLevel, maxLevel));
        }

        if (this.recipeFeatureFilter != RecipeFeatureFilter.All)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesRecipeFeatureFilter(row.Usage, this.recipeFeatureFilter));
        }

        if (this.manualMarkFilter != ManualMarkFilter.All)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesManualMarkFilter(
                row.IsProtected,
                row.ManualVerdict,
                row.ManualNote,
                this.manualMarkFilter));
        }

        if (this.stackStatusFilter != StackStatusFilter.All)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesStackStatusFilter(
                row.MergeGroup,
                row.MixedQualityGroup,
                this.stackStatusFilter));
        }

        if (this.Scope == InventoryScope.Retainer && !string.IsNullOrEmpty(this.selectedRetainerKey))
        {
            query = query.Where(row => string.Equals(row.RetainerKey, this.selectedRetainerKey, StringComparison.Ordinal));
        }

        var list = query.ToList();
        list.Sort(this.CompareRows);
        return list;
    }

    private int CompareRows(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = this.sortField switch
        {
            InventorySortField.RetainerOrPageOrder => this.Scope == InventoryScope.Retainer
                ? CompareRetainerOrder(left, right)
                : left.FirstPage.CompareTo(right.FirstPage),
            InventorySortField.ItemName => StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName),
            InventorySortField.Importance => CompareImportance(left, right),
            InventorySortField.SaveableSlots => CompareSaveableSlots(left, right),
            InventorySortField.MaxUsageLevel => CompareUsageLevel(left, right),
            InventorySortField.UsageRecipeCount => CompareUsageCount(left, right),
            InventorySortField.Quantity => left.TotalQuantity.CompareTo(right.TotalQuantity),
            InventorySortField.MarketUnitPrice => Nullable.Compare(left.MarketUnitPrice, right.MarketUnitPrice),
            InventorySortField.MarketTotalValue => Nullable.Compare(left.MarketTotalValue, right.MarketTotalValue),
            InventorySortField.MarketOverNpcDiff => Nullable.Compare(left.MarketOverNpcDiff, right.MarketOverNpcDiff),
            InventorySortField.DailySaleVelocity => Nullable.Compare(left.DailySaleVelocity, right.DailySaleVelocity),
            InventorySortField.NpcSellPrice => left.NpcSellPrice.CompareTo(right.NpcSellPrice),
            _ => 0,
        };

        if (cmp != 0)
        {
            return this.sortDescending ? -cmp : cmp;
        }

        cmp = StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.ItemId.CompareTo(right.ItemId);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.IsHq.CompareTo(right.IsHq);
        if (cmp != 0)
        {
            return cmp;
        }

        return CompareRetainerOrder(left, right);
    }

    private static int CompareRetainerOrder(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.RetainerOrder.CompareTo(right.RetainerOrder);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = StringComparer.CurrentCulture.Compare(left.RetainerName, right.RetainerName);
        if (cmp != 0)
        {
            return cmp;
        }

        return left.FirstPage.CompareTo(right.FirstPage);
    }

    private static int CompareImportance(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var (leftTier, leftScore) = left.ImportanceSortKey;
        var (rightTier, rightScore) = right.ImportanceSortKey;
        var cmp = leftTier.CompareTo(rightTier);
        return cmp != 0 ? cmp : leftScore.CompareTo(rightScore);
    }

    private static int CompareUsageLevel(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.Usage.DirectMaxLevel.CompareTo(right.Usage.DirectMaxLevel);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Usage.DirectMaxStars.CompareTo(right.Usage.DirectMaxStars);
        return cmp != 0 ? cmp : left.Usage.DirectRecipeCount.CompareTo(right.Usage.DirectRecipeCount);
    }

    private static int CompareUsageCount(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.Usage.DirectRecipeCount.CompareTo(right.Usage.DirectRecipeCount);
        if (cmp != 0)
        {
            return cmp;
        }

        return left.Usage.DirectMaxLevel.CompareTo(right.Usage.DirectMaxLevel);
    }

    private static int CompareSaveableSlots(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.SaveableSlots.CompareTo(right.SaveableSlots);
        if (cmp != 0)
        {
            return cmp;
        }

        var leftMixed = left.MixedQualityGroup?.SaveableSlots ?? 0;
        var rightMixed = right.MixedQualityGroup?.SaveableSlots ?? 0;
        if (leftMixed != rightMixed)
        {
            return leftMixed.CompareTo(rightMixed);
        }

        return (left.MergeGroup?.DistinctLocationCount ?? 0).CompareTo(right.MergeGroup?.DistinctLocationCount ?? 0);
    }
}
