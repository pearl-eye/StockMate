using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private void EnsureRowsCache(CharacterInventorySnapshot snapshot, InventoryScanService inventory)
    {
        var charKey = snapshot.CharacterKey;
        var snapRev = inventory.SnapshotRevision;
        var policyRev = this.plugin.Policy.Revision;
        var overrideRev = this.plugin.ManualOverrides.Revision;
        var knowledgeRev = this.plugin.Knowledge.IndexRevision;

        if (string.Equals(this.cachedCharKey, charKey, StringComparison.Ordinal)
            && this.cachedSnapshotRev == snapRev
            && this.cachedPolicyRev == policyRev
            && this.cachedOverrideRev == overrideRev
            && this.cachedKnowledgeRev == knowledgeRev)
        {
            return;
        }

        var scopeContainers = snapshot.Containers
            .Where(container => container.Scope == this.scope)
            .OrderBy(static container => container.RetainerOrder ?? int.MaxValue)
            .ThenBy(static container => container.RetainerName ?? string.Empty, StringComparer.CurrentCulture)
            .ThenBy(static container => container.Page)
            .ToList();

        var allRows = this.BuildRows(scopeContainers, inventory, out var totalStacks, out var totalQuantity);

        var freshContainers = scopeContainers.Count(c => c.LastScannedAtUtc >= inventory.SessionStartedAtUtc);
        var staleContainers = scopeContainers.Count - freshContainers;

        var matCount = 0;
        var matLow = 0;
        var matHigh = 0;
        var matPending = 0;
        var allLow = 0;
        var allHigh = 0;
        var allPending = 0;
        foreach (var row in allRows)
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
            else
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
                else
                {
                    matPending++;
                }
            }
        }

        this.cachedScopeContainers = scopeContainers;
        this.cachedAllRows = allRows;
        this.cachedTotalStacks = totalStacks;
        this.cachedTotalQuantity = totalQuantity;
        this.cachedFreshContainers = freshContainers;
        this.cachedStaleContainers = staleContainers;
        this.cachedMaterialCount = matCount;
        this.cachedNonMaterialCount = allRows.Count - matCount;
        this.cachedMatLowCount = matLow;
        this.cachedMatHighCount = matHigh;
        this.cachedMatPendingCount = matPending;
        this.cachedAllLowCount = allLow;
        this.cachedAllHighCount = allHigh;
        this.cachedAllPendingCount = allPending;

        this.cachedRetainerOptions = this.scope == InventoryScope.Retainer
            ? allRows
                .Where(static row => !string.IsNullOrEmpty(row.RetainerKey))
                .GroupBy(static row => row.RetainerKey!, StringComparer.Ordinal)
                .Select(static group => (
                    Key: group.Key,
                    Name: group.First().RetainerName,
                    Order: group.Min(static r => r.RetainerOrder)))
                .OrderBy(static item => item.Order)
                .ThenBy(static item => item.Name, StringComparer.CurrentCulture)
                .ToList()
            : [];

        this.cachedCharKey = charKey;
        this.cachedSnapshotRev = snapRev;
        this.cachedPolicyRev = policyRev;
        this.cachedOverrideRev = overrideRev;
        this.cachedKnowledgeRev = knowledgeRev;
        this.cachedAllRowsVersion++;
        this.hasVisibleCache = false;
        this.cachedSelectionSummaryRowsVersion = -1;

        this.PruneSelection(allRows);
    }

    private List<InventoryRowViewModel> GetVisibleRows()
    {
        var signature = new InventoryFilterSignature(
            this.cachedAllRowsVersion,
            this.searchText,
            this.selectedRetainerKey,
            this.qualityFilter,
            this.verdictFilter,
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

        if (this.hasVisibleCache && this.cachedFilterSig.Equals(signature))
        {
            return this.cachedVisibleRows;
        }

        this.cachedVisibleRows = this.ApplyFilterAndSort(this.cachedAllRows);
        this.cachedFilterSig = signature;
        this.hasVisibleCache = true;
        return this.cachedVisibleRows;
    }

    private void EnsureSelectionSummaryCache()
    {
        if (this.cachedSelectionSummaryRowsVersion == this.cachedAllRowsVersion
            && this.cachedSelectionSummaryRev == this.selectionRevision)
        {
            return;
        }

        if (this.selectedKeys.Count == 0)
        {
            this.cachedSelectedRows = [];
            this.cachedSelectedQty = 0;
            this.cachedEstimatedGil = 0;
            this.cachedSelectedRetainers = 0;
        }
        else
        {
            var selectedRows = new List<InventoryRowViewModel>(this.selectedKeys.Count);
            var selectedQty = 0;
            long estimatedGil = 0;
            HashSet<string>? retainerKeys = this.scope == InventoryScope.Retainer
                ? new HashSet<string>(StringComparer.Ordinal)
                : null;

            foreach (var row in this.cachedAllRows)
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

            this.cachedSelectedRows = selectedRows;
            this.cachedSelectedQty = selectedQty;
            this.cachedEstimatedGil = estimatedGil;
            this.cachedSelectedRetainers = retainerKeys?.Count ?? 0;
        }

        this.cachedSelectionSummaryRowsVersion = this.cachedAllRowsVersion;
        this.cachedSelectionSummaryRev = this.selectionRevision;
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

    private List<InventoryRowViewModel> BuildRows(
        IReadOnlyList<ContainerSnapshot> containers,
        InventoryScanService inventory,
        out int totalStacks,
        out int totalQuantity)
    {
        totalStacks = 0;
        totalQuantity = 0;

        Dictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null;
        if (this.scope == InventoryScope.Retainer)
        {
            liveRetainerMap = inventory.GetRetainers()
                .ToDictionary(
                    static r => r.RetainerKey,
                    static r => (r.SortOrder, r.Name),
                    StringComparer.Ordinal);
        }

        var auditReport = inventory.GetStackFragmentationReport();
        var map = new Dictionary<string, InventoryRowViewModel>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            var containerFresh = container.LastScannedAtUtc >= inventory.SessionStartedAtUtc;
            var retainerKey = container.RetainerKey;
            var retainerName = container.RetainerName ?? retainerKey ?? "未知雇员";
            var retainerOrder = container.RetainerOrder ?? int.MaxValue;

            if (liveRetainerMap is not null
                && !string.IsNullOrEmpty(retainerKey)
                && liveRetainerMap.TryGetValue(retainerKey, out var liveInfo))
            {
                retainerOrder = liveInfo.SortOrder;
                if (!string.IsNullOrWhiteSpace(liveInfo.Name))
                {
                    retainerName = liveInfo.Name;
                }
            }

            foreach (var stack in container.Items)
            {
                if (stack.Quantity <= 0)
                {
                    continue;
                }

                totalStacks++;
                totalQuantity += stack.Quantity;

                var key = InventoryRowViewModel.BuildSelectionKey(this.scope, retainerKey, stack.ItemId, stack.IsHq);
                if (!map.TryGetValue(key, out var row))
                {
                    var meta = inventory.GetItemMetadata(stack.ItemId);
                    var displayName = UiFormat.ResolveItemDisplayName(stack.ItemId, meta.Name, stack.ItemName);
                    var profile = this.plugin.Knowledge.GetProfile(stack.ItemId);
                    var evaluation = this.plugin.Knowledge.EvaluateItem(stack.ItemId, this.plugin.Policy);
                    var manualEntry = this.plugin.ManualOverrides.Get(stack.ItemId);
                    var applied = ManualOverrideEvaluator.Apply(evaluation, profile, manualEntry, displayName);

                    row = new InventoryRowViewModel
                    {
                        SelectionKey = key,
                        Scope = this.scope,
                        RetainerKey = retainerKey,
                        RetainerName = retainerName,
                        RetainerOrder = retainerOrder,
                        ItemId = stack.ItemId,
                        ItemName = displayName,
                        IconId = meta.IconId,
                        IsHq = stack.IsHq,
                        NpcSellPrice = meta.NpcSellPrice,
                        IsIndisposable = meta.IsIndisposable,
                        LastScannedAtUtc = container.LastScannedAtUtc,
                        IsFreshThisSession = containerFresh,
                        IsMaterialInScope = profile.IsMaterialInScope,
                        IsCraftable = profile.IsCraftable,
                        IsUnobtainable = profile.IsUnobtainable,
                        IsProtected = applied.IsProtected,
                        ManualVerdict = applied.ManualVerdict,
                        ManualNote = applied.ManualNote,
                        ResolvedViaSubRecipe = evaluation.ResolvedViaSubRecipe,
                        ExclusionReason = profile.ExclusionReason,
                        Evidences = profile.Evidences,
                        Verdict = applied.EffectiveVerdict,
                        CompactVerdictLabel = applied.CompactVerdictLabel,
                        SourceSummary = applied.DetailedTooltip,
                        Usage = profile.Usage,
                        UsageTooltip = profile.Usage.FormatUsageTooltip(),
                        MergeGroup = auditReport.FindMergeGroup(stack.ItemId, stack.IsHq),
                        MixedQualityGroup = auditReport.FindMixedQualityGroup(stack.ItemId),
                    };
                    map.Add(key, row);
                }

                row.TotalQuantity += stack.Quantity;
                row.FirstPage = Math.Min(row.FirstPage, container.Page);
                if (container.LastScannedAtUtc > row.LastScannedAtUtc)
                {
                    row.LastScannedAtUtc = container.LastScannedAtUtc;
                }

                row.IsFreshThisSession |= containerFresh;
                row.QuantityByPage.TryGetValue(container.Page, out var existingPageQty);
                row.QuantityByPage[container.Page] = existingPageQty + stack.Quantity;
                row.Slots.Add(new InventorySlotRef(
                    this.scope,
                    retainerKey,
                    retainerName,
                    container.Page,
                    stack.Slot,
                    stack.ItemId,
                    stack.IsHq,
                    stack.Quantity));
            }
        }

        return map.Values.ToList();
    }

    private List<InventoryRowViewModel> ApplyFilterAndSort(IReadOnlyList<InventoryRowViewModel> rows)
    {
        IEnumerable<InventoryRowViewModel> query = rows;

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

        query = this.verdictFilter switch
        {
            VerdictFilter.LowDifficulty => query.Where(static row => row.Verdict.Verdict == RuleVerdict.LowDifficulty),
            VerdictFilter.HighDifficulty => query.Where(static row => row.Verdict.Verdict == RuleVerdict.HighDifficulty),
            VerdictFilter.PendingReview => query.Where(static row => row.Verdict.Verdict == RuleVerdict.PendingReview),
            _ => query,
        };

        if (this.sourceFilterCode == 100)
        {
            query = query.Where(static row => row.IsUnobtainable);
        }
        else if (this.sourceFilterCode == 101)
        {
            query = query.Where(static row => row.Evidences.Count == 0 && !row.ResolvedViaSubRecipe && !row.IsUnobtainable);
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

        if (this.scope == InventoryScope.Retainer && !string.IsNullOrEmpty(this.selectedRetainerKey))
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
            InventorySortField.RetainerOrPageOrder => this.scope == InventoryScope.Retainer
                ? CompareRetainerOrder(left, right)
                : left.FirstPage.CompareTo(right.FirstPage),
            InventorySortField.ItemName => StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName),
            InventorySortField.Importance => CompareImportance(left, right),
            InventorySortField.SaveableSlots => CompareSaveableSlots(left, right),
            InventorySortField.MaxUsageLevel => CompareUsageLevel(left, right),
            InventorySortField.UsageRecipeCount => CompareUsageCount(left, right),
            InventorySortField.Quantity => left.TotalQuantity.CompareTo(right.TotalQuantity),
            InventorySortField.NpcSellPrice => left.NpcSellPrice.CompareTo(right.NpcSellPrice),
            _ => 0,
        };

        if (cmp != 0)
        {
            return this.sortDescending ? -cmp : cmp;
        }

        // 次级稳定排序：名称 -> 物品 ID -> NQ 在前 HQ 在后 -> 雇员顺序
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

    private static string GetSourceFilterLabel(int code) => code switch
    {
        -1 => "全部来源",
        100 => "绝版物品",
        101 => "未识别来源",
        _ when Enum.IsDefined((AcquisitionSourceType)code) => RulePolicy.GetShortName((AcquisitionSourceType)code),
        _ => "全部来源",
    };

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
        return cmp != 0 ? cmp : left.Usage.DirectMaxLevel.CompareTo(right.Usage.DirectMaxLevel);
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

    private void PruneSelection(IReadOnlyList<InventoryRowViewModel> allRows)
    {
        if (this.selectedKeys.Count == 0)
        {
            return;
        }

        var before = this.selectedKeys.Count;
        var validKeys = allRows
            .Where(static row => !row.IsProtected)
            .Select(static row => row.SelectionKey)
            .ToHashSet(StringComparer.Ordinal);
        this.selectedKeys.IntersectWith(validKeys);
        if (this.selectedKeys.Count != before)
        {
            this.selectionRevision++;
        }
    }
}
