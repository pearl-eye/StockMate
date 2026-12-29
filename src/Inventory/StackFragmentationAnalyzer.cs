using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace StockMate.Inventory;

/// <summary>
/// 分散堆叠体检发现的空间浪费类型。
/// </summary>
public enum StackAuditIssueKind
{
    /// <summary>
    /// 同物品同品质分散在多个雇员或不同容器（如雇员 + 背包/陆行鸟鞍囊），合并可省格。
    /// </summary>
    CrossLocationFragmented = 1,

    /// <summary>
    /// 同物品同品质位于同一雇员或同一容器内的多格未满堆叠，直接整理/合并即可省格。
    /// </summary>
    SameLocationFragmented = 2,

    /// <summary>
    /// 同物品同时占用 NQ 与 HQ 格子，且降质合并后可额外省出至少 1 格。
    /// </summary>
    MixedQualitySplit = 3,
}

/// <summary>
/// 单个逻辑位置（某个雇员、背包、陆行鸟鞍囊或高级陆行鸟鞍囊）上的堆叠分布切片。
/// </summary>
public sealed record StackLocationSlice(
    InventoryScope Scope,
    string LocationKey,
    string LocationName,
    int SortOrder,
    int SlotCount,
    int TotalQuantity,
    string PageSummary,
    int PartialSlotCount = 0,
    int PartialQuantity = 0)
{
    public string BaseLocationKey
    {
        get
        {
            var sep = this.LocationKey.IndexOf('|');
            return sep >= 0 ? this.LocationKey[..sep] : this.LocationKey;
        }
    }

    public string BaseLocationName
    {
        get
        {
            if (this.LocationName.EndsWith("[HQ]", StringComparison.Ordinal)
                || this.LocationName.EndsWith("[NQ]", StringComparison.Ordinal))
            {
                return this.LocationName[..^4];
            }

            return this.LocationName;
        }
    }

    public bool? QualitySuffix => this.LocationKey.EndsWith("|HQ", StringComparison.Ordinal)
        ? true
        : this.LocationKey.EndsWith("|NQ", StringComparison.Ordinal)
            ? false
            : null;

    public string? RetainerKey
    {
        get
        {
            if (this.Scope != InventoryScope.Retainer)
            {
                return null;
            }

            var baseKey = this.BaseLocationKey;
            return baseKey.StartsWith("ret:", StringComparison.Ordinal)
                ? baseKey[4..]
                : null;
        }
    }
}

/// <summary>
/// 单条分散堆叠或 NQ+HQ 双占格体检项。
/// </summary>
public sealed class StackMergeGroup
{
    public required uint ItemId { get; init; }

    public required string DisplayName { get; init; }

    public required uint IconId { get; init; }

    /// <summary>
    /// false = NQ，true = HQ，null = NQ + HQ 双占格体检项。
    /// </summary>
    public bool? IsHq { get; init; }

    public required StackAuditIssueKind IssueKind { get; init; }

    public required uint StackSize { get; init; }

    public required int TotalQuantity { get; init; }

    public required int CurrentSlotCount { get; init; }

    public required int MinSlotsNeeded { get; init; }

    /// <summary>
    /// 同品质合并直接可省格数；对 MixedQualitySplit 则表示在同品质合并之后降质合并可额外再省的格数。
    /// </summary>
    public required int SaveableSlots { get; init; }

    public required int DistinctLocationCount { get; init; }

    public required string RecommendedTargetKey { get; init; }

    public required InventoryScope RecommendedTargetScope { get; init; }

    public required string RecommendedTargetName { get; init; }

    public required IReadOnlyList<StackLocationSlice> Locations { get; init; }

    public required IReadOnlySet<InventoryScope> InvolvedScopes { get; init; }

    public int NqQuantity { get; init; }

    public int NqSlotCount { get; init; }

    public int HqQuantity { get; init; }

    public int HqSlotCount { get; init; }

    public bool IsAutoMergeSupported => this.IssueKind != StackAuditIssueKind.MixedQualitySplit && this.IsHq.HasValue;

    public string QualityLabel => this.IsHq switch
    {
        false => "NQ",
        true => "HQ",
        _ => "NQ+HQ",
    };

    public string FormatIssueKindLabel() => this.IssueKind switch
    {
        StackAuditIssueKind.CrossLocationFragmented => $"分散在 {this.DistinctLocationCount} 处",
        StackAuditIssueKind.SameLocationFragmented => "同一位置可合并",
        StackAuditIssueKind.MixedQualitySplit => "普通与优质物品分开存放",
        _ => "堆叠情况",
    };

    public string FormatDistributionSummary()
    {
        var parts = this.Locations.Select(static loc => $"{loc.LocationName}({loc.PageSummary})");
        return string.Join("、", parts);
    }

    public string FormatTooltip()
    {
        var sb = new StringBuilder();
        if (this.IssueKind == StackAuditIssueKind.MixedQualitySplit)
        {
            sb.Append("普通物品（NQ）共 ")
                .Append(this.NqQuantity)
                .Append(" 个（")
                .Append(this.NqSlotCount)
                .Append(" 格），优质物品（HQ）共 ")
                .Append(this.HqQuantity)
                .Append(" 个（")
                .Append(this.HqSlotCount)
                .Append(" 格）。每格最多存放 ")
                .Append(this.StackSize)
                .AppendLine(" 个。");
            sb.Append("将优质物品降为普通品质后合并，可额外节省 ")
                .Append(this.SaveableSlots)
                .AppendLine(" 格。");
        }
        else
        {
            var title = this.IssueKind == StackAuditIssueKind.CrossLocationFragmented
                ? $"分散在 {this.DistinctLocationCount} 处"
                : "同一位置分开堆叠";
            sb.Append(title)
                .Append("：共 ")
                .Append(this.TotalQuantity)
                .Append(" 个，每格最多存放 ")
                .Append(this.StackSize)
                .Append(" 个。当前占用 ")
                .Append(this.CurrentSlotCount)
                .Append(" 格，合并后最少占用 ")
                .Append(this.MinSlotsNeeded)
                .Append(" 格，可节省 ")
                .Append(this.SaveableSlots)
                .AppendLine(" 格。");
            sb.Append("建议集中存放在：").AppendLine(this.RecommendedTargetName);
        }

        sb.AppendLine("存放位置：");
        foreach (var loc in this.Locations)
        {
            sb.Append("• ")
                .Append(loc.LocationName)
                .Append("（")
                .Append(loc.PageSummary)
                .Append("，占用 ")
                .Append(loc.SlotCount)
                .AppendLine(" 格）");
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// 整个角色跨越雇员仓库、玩家背包、陆行鸟鞍囊与高级陆行鸟鞍囊的分散堆叠体检报告。
/// </summary>
public sealed class StackFragmentationReport
{
    public static readonly StackFragmentationReport Empty = new([], [], new Dictionary<(uint, bool), StackMergeGroup>(), new Dictionary<uint, StackMergeGroup>());

    private readonly Dictionary<(uint ItemId, bool IsHq), StackMergeGroup> mergeByItemQuality;
    private readonly Dictionary<uint, StackMergeGroup> mixedByItem;

    public StackFragmentationReport(
        IReadOnlyList<StackMergeGroup> mergeableGroups,
        IReadOnlyList<StackMergeGroup> mixedQualityGroups,
        Dictionary<(uint ItemId, bool IsHq), StackMergeGroup> mergeByItemQuality,
        Dictionary<uint, StackMergeGroup> mixedByItem)
    {
        this.MergeableGroups = mergeableGroups;
        this.MixedQualityGroups = mixedQualityGroups;
        this.mergeByItemQuality = mergeByItemQuality;
        this.mixedByItem = mixedByItem;

        this.AllIssues = [.. mergeableGroups, .. mixedQualityGroups];
        this.CrossLocationGroupCount = mergeableGroups.Count(static g => g.IssueKind == StackAuditIssueKind.CrossLocationFragmented);
        this.SameLocationGroupCount = mergeableGroups.Count(static g => g.IssueKind == StackAuditIssueKind.SameLocationFragmented);
        this.TotalMergeableSaveableSlots = mergeableGroups.Sum(static g => g.SaveableSlots);
        this.MixedQualityGroupCount = mixedQualityGroups.Count;
        this.TotalMixedQualityExtraSaveableSlots = mixedQualityGroups.Sum(static g => g.SaveableSlots);
    }

    public IReadOnlyList<StackMergeGroup> MergeableGroups { get; }

    public IReadOnlyList<StackMergeGroup> MixedQualityGroups { get; }

    public IReadOnlyList<StackMergeGroup> AllIssues { get; }

    public int CrossLocationGroupCount { get; }

    public int SameLocationGroupCount { get; }

    public int TotalMergeableSaveableSlots { get; }

    public int MixedQualityGroupCount { get; }

    public int TotalMixedQualityExtraSaveableSlots { get; }

    public StackMergeGroup? FindMergeGroup(uint itemId, bool isHq)
    {
        return this.mergeByItemQuality.TryGetValue((itemId, isHq), out var group) ? group : null;
    }

    public StackMergeGroup? FindMixedQualityGroup(uint itemId)
    {
        return this.mixedByItem.TryGetValue(itemId, out var group) ? group : null;
    }
}

/// <summary>
/// 纯 C# 分散堆叠体检分析器：按真实物品 StackSize 精确计算可合并省格数，绝不误报已满组堆叠。
/// </summary>
public static class StackFragmentationAnalyzer
{
    public static StackFragmentationReport Analyze(
        CharacterInventorySnapshot? snapshot,
        Func<uint, ItemMetadata> resolveMetadata,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null,
        InventoryLiveContext? liveContext = null)
    {
        if (snapshot is null || snapshot.Containers.Count == 0)
        {
            return StackFragmentationReport.Empty;
        }

        var byItemQuality = new Dictionary<(uint ItemId, bool IsHq), MutableItemQualityBucket>();
        var byItem = new Dictionary<uint, MutableItemBothQualitiesBucket>();

        foreach (var container in snapshot.Containers)
        {
            if (liveContext is not null)
            {
                var availability = InventoryValidityEvaluator.EvaluateAvailability(
                    container.Scope,
                    container.RetainerKey,
                    liveContext);
                if (!InventoryValidityEvaluator.CanIncludeInActiveStock(availability))
                {
                    continue;
                }
            }

            var (locKey, locName, locOrder) = ResolveLocation(container, liveRetainerMap, liveContext);

            foreach (var stack in container.Items)
            {
                if (stack.ItemId == 0 || stack.Quantity <= 0 || stack.IsCollectable)
                {
                    continue;
                }

                var metaCheck = resolveMetadata(stack.ItemId);
                if (InventoryValidityEvaluator.IsStackEffectivelyCollectable(stack, metaCheck)
                    || InventoryValidityEvaluator.IsCollectableUncertain(container, stack, metaCheck))
                {
                    continue;
                }

                var key = (stack.ItemId, stack.IsHq);
                if (!byItemQuality.TryGetValue(key, out var qBucket))
                {
                    qBucket = new MutableItemQualityBucket(stack.ItemId, stack.IsHq, stack.ItemName);
                    byItemQuality[key] = qBucket;
                }

                qBucket.AddSlot(container.Scope, locKey, locName, locOrder, container.Page, stack.Quantity);

                if (!byItem.TryGetValue(stack.ItemId, out var itemBucket))
                {
                    itemBucket = new MutableItemBothQualitiesBucket(stack.ItemId, stack.ItemName);
                    byItem[stack.ItemId] = itemBucket;
                }

                itemBucket.AddSlot(stack.IsHq, container.Scope, locKey, locName, locOrder, container.Page, stack.Quantity);
            }
        }

        var mergeableList = new List<StackMergeGroup>();
        var mergeLookup = new Dictionary<(uint ItemId, bool IsHq), StackMergeGroup>();

        foreach (var (key, bucket) in byItemQuality)
        {
            if (bucket.TotalSlots <= 1)
            {
                continue;
            }

            var meta = resolveMetadata(key.ItemId);
            var stackSize = Math.Max(1u, meta.StackSize);
            if (stackSize <= 1u)
            {
                continue;
            }

            var minSlots = CalcMinSlots(bucket.TotalQuantity, stackSize);
            var saveable = bucket.TotalSlots - minSlots;
            if (saveable <= 0)
            {
                continue;
            }

            var slices = bucket.BuildSortedSlices(stackSize);
            var recommended = SelectRecommendedTarget(slices);
            var kind = slices.Count >= 2
                ? StackAuditIssueKind.CrossLocationFragmented
                : StackAuditIssueKind.SameLocationFragmented;
            var displayName = ResolveDisplayName(key.ItemId, meta.Name, bucket.FallbackName);

            var group = new StackMergeGroup
            {
                ItemId = key.ItemId,
                DisplayName = displayName,
                IconId = meta.IconId,
                IsHq = key.IsHq,
                IssueKind = kind,
                StackSize = stackSize,
                TotalQuantity = bucket.TotalQuantity,
                CurrentSlotCount = bucket.TotalSlots,
                MinSlotsNeeded = minSlots,
                SaveableSlots = saveable,
                DistinctLocationCount = slices.Count,
                RecommendedTargetKey = recommended.LocationKey,
                RecommendedTargetScope = recommended.Scope,
                RecommendedTargetName = recommended.LocationName,
                Locations = slices,
                InvolvedScopes = slices.Select(static s => s.Scope).ToHashSet(),
            };

            mergeableList.Add(group);
            mergeLookup[key] = group;
        }

        mergeableList.Sort(static (a, b) =>
        {
            var cmp = b.SaveableSlots.CompareTo(a.SaveableSlots);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = b.DistinctLocationCount.CompareTo(a.DistinctLocationCount);
            if (cmp != 0)
            {
                return cmp;
            }

            return StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        var mixedList = new List<StackMergeGroup>();
        var mixedLookup = new Dictionary<uint, StackMergeGroup>();

        foreach (var (itemId, bucket) in byItem)
        {
            if (bucket.NqQuantity <= 0 || bucket.HqQuantity <= 0)
            {
                continue;
            }

            var meta = resolveMetadata(itemId);
            var stackSize = Math.Max(1u, meta.StackSize);
            if (stackSize <= 1u)
            {
                continue;
            }

            var minNq = CalcMinSlots(bucket.NqQuantity, stackSize);
            var minHq = CalcMinSlots(bucket.HqQuantity, stackSize);
            var totalQtyLong = (long)bucket.NqQuantity + bucket.HqQuantity;
            var totalQty = (int)Math.Min(int.MaxValue, totalQtyLong);
            var minCombined = CalcMinSlotsLong(totalQtyLong, stackSize);
            var extraSave = (minNq + minHq) - minCombined;
            if (extraSave <= 0)
            {
                continue;
            }

            var slices = bucket.BuildSortedSlices(stackSize);
            var recommendedBase = SelectRecommendedMixedTarget(slices);
            var distinctBaseLocations = slices
                .Select(static s => s.BaseLocationKey)
                .Distinct(StringComparer.Ordinal)
                .Count();
            var displayName = ResolveDisplayName(itemId, meta.Name, bucket.FallbackName);

            var group = new StackMergeGroup
            {
                ItemId = itemId,
                DisplayName = displayName,
                IconId = meta.IconId,
                IsHq = null,
                IssueKind = StackAuditIssueKind.MixedQualitySplit,
                StackSize = stackSize,
                TotalQuantity = totalQty,
                CurrentSlotCount = bucket.NqSlots + bucket.HqSlots,
                MinSlotsNeeded = minCombined,
                SaveableSlots = extraSave,
                DistinctLocationCount = distinctBaseLocations,
                RecommendedTargetKey = recommendedBase.BaseLocationKey,
                RecommendedTargetScope = recommendedBase.Scope,
                RecommendedTargetName = recommendedBase.BaseLocationName,
                Locations = slices,
                InvolvedScopes = slices.Select(static s => s.Scope).ToHashSet(),
                NqQuantity = bucket.NqQuantity,
                NqSlotCount = bucket.NqSlots,
                HqQuantity = bucket.HqQuantity,
                HqSlotCount = bucket.HqSlots,
            };

            mixedList.Add(group);
            mixedLookup[itemId] = group;
        }

        mixedList.Sort(static (a, b) =>
        {
            var cmp = b.SaveableSlots.CompareTo(a.SaveableSlots);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = b.TotalQuantity.CompareTo(a.TotalQuantity);
            if (cmp != 0)
            {
                return cmp;
            }

            return StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        return new StackFragmentationReport(mergeableList, mixedList, mergeLookup, mixedLookup);
    }

    public static int CalcMinSlots(int totalQuantity, uint stackSize) =>
        CalcMinSlotsLong(totalQuantity, stackSize);

    private static int CalcMinSlotsLong(long totalQuantity, uint stackSize)
    {
        if (totalQuantity <= 0)
        {
            return 0;
        }

        var cap = Math.Max(1L, stackSize);
        var slots = (totalQuantity + cap - 1L) / cap;
        return slots >= int.MaxValue ? int.MaxValue : (int)slots;
    }

    private static int SaturateAdd(int left, int right)
    {
        var sum = (long)left + right;
        return sum >= int.MaxValue ? int.MaxValue : (int)sum;
    }

    private static StackLocationSlice SelectRecommendedTarget(IReadOnlyList<StackLocationSlice> slices)
    {
        // 优先选择雇员仓库，其次优先已有未满堆叠（可直接叠加、无需新空格）的位置；
        // 同类位置中优先选择物品总数最多的位置，减少需要搬运的数量。
        return slices
            .OrderByDescending(static s => s.Scope == InventoryScope.Retainer)
            .ThenByDescending(static s => s.PartialSlotCount > 0)
            .ThenByDescending(static s => s.TotalQuantity)
            .ThenBy(static s => s.SortOrder)
            .ThenBy(static s => s.LocationName, StringComparer.CurrentCulture)
            .First();
    }

    private static StackLocationSlice SelectRecommendedMixedTarget(IReadOnlyList<StackLocationSlice> slices)
    {
        // NQ+HQ 降质合并优先选择雇员仓库，其次优先已有 NQ 物品且数量较多的位置，减少搬运 NQ 堆叠。
        return slices
            .GroupBy(static s => s.BaseLocationKey, StringComparer.Ordinal)
            .Select(static g => new
            {
                Representative = g.First(),
                Scope = g.First().Scope,
                NqQuantity = g.Where(static s => s.QualitySuffix == false).Sum(static s => (long)s.TotalQuantity),
                TotalQuantity = g.Sum(static s => (long)s.TotalQuantity),
                SortOrder = g.Min(static s => s.SortOrder),
                BaseName = g.First().BaseLocationName,
            })
            .OrderByDescending(static x => x.Scope == InventoryScope.Retainer)
            .ThenByDescending(static x => x.NqQuantity > 0)
            .ThenByDescending(static x => x.NqQuantity)
            .ThenByDescending(static x => x.TotalQuantity)
            .ThenBy(static x => x.SortOrder)
            .ThenBy(static x => x.BaseName, StringComparer.CurrentCulture)
            .First()
            .Representative;
    }

    private static string ResolveDisplayName(uint itemId, string metaName, string fallbackName)
    {
        if (!string.IsNullOrEmpty(metaName))
        {
            return metaName;
        }

        return !string.IsNullOrEmpty(fallbackName) ? fallbackName : $"未知物品（编号 {itemId}）";
    }

    private static (string Key, string Name, int Order) ResolveLocation(
        ContainerSnapshot container,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap,
        InventoryLiveContext? liveContext)
    {
        if (container.Scope == InventoryScope.Retainer)
        {
            var retKey = container.RetainerKey ?? string.Empty;
            var name = container.RetainerName;
            var order = container.RetainerOrder ?? 900;
            if (!string.IsNullOrEmpty(retKey))
            {
                if (liveRetainerMap is not null && liveRetainerMap.TryGetValue(retKey, out var live))
                {
                    order = live.SortOrder;
                    if (!string.IsNullOrWhiteSpace(live.Name))
                    {
                        name = live.Name;
                    }
                }
                else if (liveContext?.LiveRetainers is not null && liveContext.LiveRetainers.TryGetValue(retKey, out var liveState))
                {
                    order = liveState.SortOrder;
                    if (!string.IsNullOrWhiteSpace(liveState.Name))
                    {
                        name = liveState.Name;
                    }
                }
            }

            return ($"ret:{retKey}", string.IsNullOrWhiteSpace(name) ? "未知雇员" : name, order);
        }

        return container.Scope switch
        {
            InventoryScope.PlayerBag => ("bag", "背包", 1000),
            InventoryScope.SaddleBag => ("saddle", "陆行鸟鞍囊", 1001),
            InventoryScope.PremiumSaddleBag => ("psaddle", "高级陆行鸟鞍囊", 1002),
            _ => ("other", "其他位置", 1003),
        };
    }

    private sealed class MutableLocationBucket
    {
        private readonly Dictionary<int, int> qtyByPage = [];
        private readonly List<int> slotQuantities = [];

        public MutableLocationBucket(InventoryScope scope, string key, string name, int sortOrder)
        {
            this.Scope = scope;
            this.Key = key;
            this.Name = name;
            this.SortOrder = sortOrder;
        }

        public InventoryScope Scope { get; }

        public string Key { get; }

        public string Name { get; }

        public int SortOrder { get; }

        public int SlotCount { get; private set; }

        public int TotalQuantity { get; private set; }

        public void Add(int page, int quantity)
        {
            this.SlotCount++;
            this.TotalQuantity = SaturateAdd(this.TotalQuantity, quantity);
            this.slotQuantities.Add(quantity);
            this.qtyByPage.TryGetValue(page, out var existing);
            this.qtyByPage[page] = SaturateAdd(existing, quantity);
        }

        public StackLocationSlice ToSlice(uint stackSize)
        {
            var partialSlots = 0;
            var partialQty = 0;
            foreach (var qty in this.slotQuantities)
            {
                if (qty > 0 && qty < stackSize)
                {
                    partialSlots++;
                    partialQty = SaturateAdd(partialQty, qty);
                }
            }

            var summary = string.Join(
                "、",
                this.qtyByPage
                    .OrderBy(static p => p.Key)
                    .Select(static p => $"第 {p.Key} 页 {p.Value.ToString(CultureInfo.InvariantCulture)} 个"));
            return new StackLocationSlice(
                this.Scope,
                this.Key,
                this.Name,
                this.SortOrder,
                this.SlotCount,
                this.TotalQuantity,
                summary,
                partialSlots,
                partialQty);
        }
    }

    private sealed class MutableItemQualityBucket
    {
        private readonly Dictionary<string, MutableLocationBucket> locations = new(StringComparer.Ordinal);

        public MutableItemQualityBucket(uint itemId, bool isHq, string fallbackName)
        {
            this.ItemId = itemId;
            this.IsHq = isHq;
            this.FallbackName = fallbackName;
        }

        public uint ItemId { get; }

        public bool IsHq { get; }

        public string FallbackName { get; }

        public int TotalSlots { get; private set; }

        public int TotalQuantity { get; private set; }

        public void AddSlot(InventoryScope scope, string locKey, string locName, int locOrder, int page, int qty)
        {
            this.TotalSlots++;
            this.TotalQuantity = SaturateAdd(this.TotalQuantity, qty);

            if (!this.locations.TryGetValue(locKey, out var loc))
            {
                loc = new MutableLocationBucket(scope, locKey, locName, locOrder);
                this.locations[locKey] = loc;
            }

            loc.Add(page, qty);
        }

        public List<StackLocationSlice> BuildSortedSlices(uint stackSize) =>
            StackFragmentationAnalyzer.BuildSortedSlices(this.locations.Values, stackSize);
    }

    private sealed class MutableItemBothQualitiesBucket
    {
        private readonly Dictionary<string, MutableLocationBucket> locations = new(StringComparer.Ordinal);

        public MutableItemBothQualitiesBucket(uint itemId, string fallbackName)
        {
            this.ItemId = itemId;
            this.FallbackName = fallbackName;
        }

        public uint ItemId { get; }

        public string FallbackName { get; }

        public int NqQuantity { get; private set; }

        public int NqSlots { get; private set; }

        public int HqQuantity { get; private set; }

        public int HqSlots { get; private set; }

        public void AddSlot(bool isHq, InventoryScope scope, string locKey, string locName, int locOrder, int page, int qty)
        {
            if (isHq)
            {
                this.HqSlots++;
                this.HqQuantity = SaturateAdd(this.HqQuantity, qty);
            }
            else
            {
                this.NqSlots++;
                this.NqQuantity = SaturateAdd(this.NqQuantity, qty);
            }

            var qSuffix = isHq ? "HQ" : "NQ";
            var key = $"{locKey}|{qSuffix}";
            var label = $"{locName}[{qSuffix}]";
            if (!this.locations.TryGetValue(key, out var loc))
            {
                loc = new MutableLocationBucket(scope, key, label, locOrder);
                this.locations[key] = loc;
            }

            loc.Add(page, qty);
        }

        public List<StackLocationSlice> BuildSortedSlices(uint stackSize) =>
            StackFragmentationAnalyzer.BuildSortedSlices(this.locations.Values, stackSize);
    }

    private static List<StackLocationSlice> BuildSortedSlices(IEnumerable<MutableLocationBucket> buckets, uint stackSize) =>
        buckets.Select(l => l.ToSlice(stackSize))
            .OrderByDescending(static s => s.TotalQuantity)
            .ThenBy(static s => s.SortOrder)
            .ThenBy(static s => s.LocationName, StringComparer.CurrentCulture)
            .ToList();
}
