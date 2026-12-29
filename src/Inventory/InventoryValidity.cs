using System;
using System.Collections.Generic;
using System.Linq;

namespace StockMate.Inventory;

/// <summary>
/// 逻辑容器在当前登录态下的可用性分类。
/// </summary>
public enum InventoryContainerAvailability
{
    /// <summary>当前角色确认可用的容器（背包、普通陆行鸟鞍囊、已开通的高级陆行鸟鞍囊、可用雇员）。</summary>
    Available = 0,

    /// <summary>可用性尚未得到游戏运行态确认（例如雇员列表或角色状态尚未加载完成）。</summary>
    Unconfirmed = 1,

    /// <summary>当前不可访问但仍归属于角色的历史容器（例如停用的高级陆行鸟鞍囊、未续费雇员）。</summary>
    Unavailable = 2,

    /// <summary>已从当前角色移除的残留记录（例如已解雇雇员）。</summary>
    Removed = 3,
}

/// <summary>
/// 逻辑容器或条目在本次登录会话中的确认状态。
/// </summary>
public enum InventoryDataFreshness
{
    /// <summary>所属逻辑容器的全部页面均已在本次登录中完整读取，且收藏品字段完整。</summary>
    Current = 0,

    /// <summary>仅部分页面在本次登录中读取，其余页面缺失或沿用历史记录。</summary>
    Partial = 1,

    /// <summary>本次登录尚未读取，当前使用历史缓存。</summary>
    Historical = 2,

    /// <summary>容器可用性或旧版收藏品元数据尚未确认。</summary>
    Unconfirmed = 3,
}

public readonly record struct LiveRetainerState(
    string RetainerKey,
    string Name,
    int SortOrder,
    bool IsAvailable,
    int ExpectedItemCount = 0);

/// <summary>
/// 统一描述当前角色运行态的纯 C# 上下文，供库存展示、备料、分仓、堆叠体检与 IPC 共享。
/// </summary>
public sealed class InventoryLiveContext
{
    public DateTime? SessionStartedAtUtc { get; init; }

    /// <summary>游戏雇员列表是否已就绪；为 false 时不把缓存雇员判定为已解雇。</summary>
    public bool RetainerListReady { get; init; }

    public IReadOnlyDictionary<string, LiveRetainerState>? LiveRetainers { get; init; }

    /// <summary>
    /// 高级陆行鸟鞍囊开通状态：true 为已开通，false 为已停用，null 为尚未加载。
    /// </summary>
    public bool? PremiumSaddleBagAvailable { get; init; }

    public static InventoryLiveContext FromRetainerMap(
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? retainerMap,
        DateTime? sessionStartedAtUtc = null,
        bool retainerListReady = false,
        bool? premiumSaddleBagAvailable = null)
    {
        Dictionary<string, LiveRetainerState>? live = null;
        if (retainerMap is not null)
        {
            live = new Dictionary<string, LiveRetainerState>(retainerMap.Count, StringComparer.Ordinal);
            foreach (var (key, info) in retainerMap)
            {
                if (!string.IsNullOrEmpty(key))
                {
                    live[key] = new LiveRetainerState(key, info.Name, info.SortOrder, IsAvailable: true);
                }
            }
        }

        return new InventoryLiveContext
        {
            SessionStartedAtUtc = sessionStartedAtUtc,
            RetainerListReady = retainerListReady,
            LiveRetainers = live,
            PremiumSaddleBagAvailable = premiumSaddleBagAvailable,
        };
    }
}

/// <summary>
/// 单个逻辑容器（4 页背包、2 页鞍囊、2 页高级鞍囊或 7 页雇员仓库）的可用性与新鲜度评估结果。
/// </summary>
public sealed record LogicalContainerStatus(
    InventoryScope Scope,
    string? RetainerKey,
    string DisplayName,
    int SortOrder,
    InventoryContainerAvailability Availability,
    InventoryDataFreshness Freshness,
    int ExpectedPageCount,
    int PresentPageCount,
    int FreshPageCount,
    int StalePageCount,
    bool HasCollectableMetadata,
    DateTime? OldestScannedAtUtc,
    DateTime? LatestScannedAtUtc,
    int CachedItemCount)
{
    public bool IsScannedThisSession =>
        this.Availability == InventoryContainerAvailability.Available
        && this.Freshness == InventoryDataFreshness.Current;
}

/// <summary>
/// 统一的库存有效性、页面完整度与旧版收藏品兼容判定器（纯 C#）。
/// </summary>
public static class InventoryValidityEvaluator
{
    public const int PlayerBagPageCount = 4;
    public const int SaddleBagPageCount = 2;
    public const int PremiumSaddleBagPageCount = 2;
    public const int RetainerPageCount = 7;

    // 背包和两种鞍囊每页均有 35 个物品格，清空后格子仍然存在。
    internal const int LocalPageSize = 35;

    internal static bool IsLocalPageReady(bool isLoaded, bool hasItemsBuffer, int slotCount) =>
        isLoaded && hasItemsBuffer && slotCount == LocalPageSize;

    public static int GetExpectedPageCount(InventoryScope scope) => scope switch
    {
        InventoryScope.PlayerBag => PlayerBagPageCount,
        InventoryScope.SaddleBag => SaddleBagPageCount,
        InventoryScope.PremiumSaddleBag => PremiumSaddleBagPageCount,
        InventoryScope.Retainer => RetainerPageCount,
        _ => 1,
    };

    public static InventoryContainerAvailability EvaluateAvailability(
        InventoryScope scope,
        string? retainerKey,
        InventoryLiveContext? context)
    {
        switch (scope)
        {
            case InventoryScope.PlayerBag:
            case InventoryScope.SaddleBag:
                return InventoryContainerAvailability.Available;

            case InventoryScope.PremiumSaddleBag:
                if (context?.PremiumSaddleBagAvailable is true)
                {
                    return InventoryContainerAvailability.Available;
                }

                if (context?.PremiumSaddleBagAvailable is false)
                {
                    return InventoryContainerAvailability.Unavailable;
                }

                return InventoryContainerAvailability.Unconfirmed;

            case InventoryScope.Retainer:
                if (string.IsNullOrEmpty(retainerKey))
                {
                    return InventoryContainerAvailability.Removed;
                }

                if (context is null || !context.RetainerListReady || context.LiveRetainers is null)
                {
                    return InventoryContainerAvailability.Unconfirmed;
                }

                if (context.LiveRetainers.TryGetValue(retainerKey, out var live))
                {
                    return live.IsAvailable
                        ? InventoryContainerAvailability.Available
                        : InventoryContainerAvailability.Unavailable;
                }

                return InventoryContainerAvailability.Removed;

            default:
                return InventoryContainerAvailability.Unavailable;
        }
    }

    public static bool CanIncludeInActiveStock(InventoryContainerAvailability availability) =>
        availability is InventoryContainerAvailability.Available or InventoryContainerAvailability.Unconfirmed;

    public static bool CanIncludeInInventoryView(InventoryContainerAvailability availability) =>
        availability != InventoryContainerAvailability.Removed;

    public static bool CanIncludeInOwnership(InventoryContainerAvailability availability) =>
        availability != InventoryContainerAvailability.Removed;

    public static bool CanExecuteDisposalOrWithdraw(InventoryContainerAvailability availability) =>
        availability is InventoryContainerAvailability.Available or InventoryContainerAvailability.Unconfirmed;

    public static LogicalContainerStatus EvaluateLogicalContainer(
        CharacterInventorySnapshot? snapshot,
        InventoryScope scope,
        string? retainerKey,
        InventoryLiveContext? context)
    {
        var pages = new List<ContainerSnapshot>();
        if (snapshot is not null)
        {
            foreach (var container in snapshot.Containers)
            {
                if (container.Scope != scope)
                {
                    continue;
                }

                if (scope == InventoryScope.Retainer
                    && !string.Equals(container.RetainerKey, retainerKey, StringComparison.Ordinal))
                {
                    continue;
                }

                pages.Add(container);
            }
        }

        return EvaluateLogicalContainerPages(scope, retainerKey, pages, context);
    }

    public static LogicalContainerStatus EvaluateLogicalContainerPages(
        InventoryScope scope,
        string? retainerKey,
        IReadOnlyList<ContainerSnapshot> pages,
        InventoryLiveContext? context)
    {
        var expectedPages = GetExpectedPageCount(scope);
        var availability = EvaluateAvailability(scope, retainerKey, context);

        var displayName = ResolveLogicalDisplayName(scope, retainerKey, pages, context, out var sortOrder);
        var validPages = new Dictionary<int, ContainerSnapshot>();
        foreach (var page in pages)
        {
            if (page.Page < 1 || page.Page > expectedPages)
            {
                continue;
            }

            if (!validPages.TryGetValue(page.Page, out var existing)
                || page.LastScannedAtUtc > existing.LastScannedAtUtc)
            {
                validPages[page.Page] = page;
            }
        }

        var presentCount = validPages.Count;
        var sessionStart = context?.SessionStartedAtUtc;
        var freshCount = 0;
        var hasCollectableMetadata = true;
        DateTime? oldest = null;
        DateTime? latest = null;
        var itemCount = 0;

        foreach (var page in validPages.Values)
        {
            itemCount += page.Items.Count;
            if (!page.HasCollectableMetadata && page.Items.Count > 0)
            {
                hasCollectableMetadata = false;
            }

            if (page.LastScannedAtUtc != default)
            {
                if (!oldest.HasValue || page.LastScannedAtUtc < oldest.Value)
                {
                    oldest = page.LastScannedAtUtc;
                }

                if (!latest.HasValue || page.LastScannedAtUtc > latest.Value)
                {
                    latest = page.LastScannedAtUtc;
                }
            }

            if (IsPageFresh(page, sessionStart))
            {
                freshCount++;
            }
        }

        var staleCount = presentCount - freshCount;
        InventoryDataFreshness freshness;
        if (availability == InventoryContainerAvailability.Removed
            || availability == InventoryContainerAvailability.Unavailable)
        {
            freshness = InventoryDataFreshness.Historical;
        }
        else if (presentCount == 0)
        {
            freshness = availability == InventoryContainerAvailability.Unconfirmed
                ? InventoryDataFreshness.Unconfirmed
                : InventoryDataFreshness.Historical;
        }
        else if (availability == InventoryContainerAvailability.Unconfirmed)
        {
            freshness = InventoryDataFreshness.Unconfirmed;
        }
        else if (sessionStart.HasValue)
        {
            if (presentCount == expectedPages && freshCount == expectedPages && hasCollectableMetadata)
            {
                freshness = InventoryDataFreshness.Current;
            }
            else if (freshCount > 0)
            {
                freshness = InventoryDataFreshness.Partial;
            }
            else if (!hasCollectableMetadata)
            {
                freshness = InventoryDataFreshness.Unconfirmed;
            }
            else
            {
                freshness = InventoryDataFreshness.Historical;
            }
        }
        else
        {
            if (presentCount == expectedPages && hasCollectableMetadata)
            {
                freshness = InventoryDataFreshness.Current;
            }
            else if (!hasCollectableMetadata)
            {
                freshness = InventoryDataFreshness.Unconfirmed;
            }
            else
            {
                freshness = InventoryDataFreshness.Partial;
            }
        }

        return new LogicalContainerStatus(
            scope,
            scope == InventoryScope.Retainer ? retainerKey : null,
            displayName,
            sortOrder,
            availability,
            freshness,
            expectedPages,
            presentCount,
            freshCount,
            staleCount,
            hasCollectableMetadata,
            oldest,
            latest,
            itemCount);
    }

    public static Dictionary<(InventoryScope Scope, string? RetainerKey), LogicalContainerStatus> EvaluateAllLogicalContainers(
        CharacterInventorySnapshot? snapshot,
        InventoryLiveContext? context)
    {
        var result = new Dictionary<(InventoryScope Scope, string? RetainerKey), LogicalContainerStatus>();
        if (snapshot is null)
        {
            return result;
        }

        var grouped = new Dictionary<(InventoryScope Scope, string? RetainerKey), List<ContainerSnapshot>>();
        foreach (var container in snapshot.Containers)
        {
            var key = (container.Scope, container.Scope == InventoryScope.Retainer ? container.RetainerKey : null);
            if (!grouped.TryGetValue(key, out var list))
            {
                list = [];
                grouped[key] = list;
            }

            list.Add(container);
        }

        foreach (var (key, pages) in grouped)
        {
            result[key] = EvaluateLogicalContainerPages(key.Scope, key.RetainerKey, pages, context);
        }

        return result;
    }

    public static bool IsPageFresh(ContainerSnapshot page, DateTime? sessionStartedAtUtc) =>
        page.LastScannedAtUtc != default
        && page.HasCollectableMetadata
        && (!sessionStartedAtUtc.HasValue || page.LastScannedAtUtc >= sessionStartedAtUtc.Value);

    public static bool IsStackEffectivelyCollectable(ItemStackSnapshot stack, ItemMetadata metadata) =>
        stack.IsCollectable || metadata.IsAlwaysCollectable;

    public static bool IsCollectableUncertain(ContainerSnapshot container, ItemStackSnapshot stack, ItemMetadata metadata) =>
        !container.HasCollectableMetadata
        && !stack.IsCollectable
        && metadata.CanBeCollectable
        && !metadata.IsAlwaysCollectable;

    /// <summary>
    /// 对缺少收藏品字段的旧版本容器，按物品静态表回填必定为收藏品的条目（替换容器实例以维持发布后不可变）。
    /// </summary>
    public static bool BackfillLegacyCollectables(
        CharacterInventorySnapshot snapshot,
        Func<uint, ItemMetadata> resolveMetadata)
    {
        var modified = false;
        for (var i = 0; i < snapshot.Containers.Count; i++)
        {
            var container = snapshot.Containers[i];
            if (container.HasCollectableMetadata || container.Items.Count == 0)
            {
                continue;
            }

            var containerChanged = false;
            for (var j = 0; j < container.Items.Count; j++)
            {
                var stack = container.Items[j];
                if (!stack.IsCollectable && stack.ItemId != 0 && resolveMetadata(stack.ItemId).IsAlwaysCollectable)
                {
                    containerChanged = true;
                    break;
                }
            }

            if (!containerChanged)
            {
                continue;
            }

            var updatedItems = new List<ItemStackSnapshot>(container.Items.Count);
            foreach (var stack in container.Items)
            {
                var isAlways = !stack.IsCollectable && stack.ItemId != 0 && resolveMetadata(stack.ItemId).IsAlwaysCollectable;
                updatedItems.Add(isAlways
                    ? new ItemStackSnapshot
                    {
                        ItemId = stack.ItemId,
                        ItemName = stack.ItemName,
                        Quantity = stack.Quantity,
                        IsHq = stack.IsHq,
                        IsCollectable = true,
                        Slot = stack.Slot,
                    }
                    : stack);
            }

            snapshot.Containers[i] = new ContainerSnapshot
            {
                ContainerKey = container.ContainerKey,
                Scope = container.Scope,
                Page = container.Page,
                RetainerKey = container.RetainerKey,
                RetainerName = container.RetainerName,
                RetainerOrder = container.RetainerOrder,
                LastScannedAtUtc = container.LastScannedAtUtc,
                HasCollectableMetadata = container.HasCollectableMetadata,
                Items = updatedItems,
            };
            modified = true;
        }

        return modified;
    }

    public static string FormatFreshnessLabel(
        InventoryDataFreshness freshness,
        InventoryContainerAvailability availability)
    {
        if (availability == InventoryContainerAvailability.Unavailable)
        {
            return "已停用（历史记录）";
        }

        return freshness switch
        {
            InventoryDataFreshness.Current => "本次登录已确认",
            InventoryDataFreshness.Partial => "部分页面已读取，其余沿用历史记录",
            InventoryDataFreshness.Unconfirmed => "未确认（等待游戏状态同步）",
            _ => "历史记录（本次登录尚未读取）",
        };
    }

    private static string ResolveLogicalDisplayName(
        InventoryScope scope,
        string? retainerKey,
        IReadOnlyList<ContainerSnapshot> pages,
        InventoryLiveContext? context,
        out int sortOrder)
    {
        if (scope == InventoryScope.Retainer)
        {
            if (!string.IsNullOrEmpty(retainerKey)
                && context?.LiveRetainers is not null
                && context.LiveRetainers.TryGetValue(retainerKey, out var live))
            {
                sortOrder = live.SortOrder;
                return string.IsNullOrWhiteSpace(live.Name) ? retainerKey : live.Name;
            }

            var first = pages.FirstOrDefault();
            sortOrder = first?.RetainerOrder ?? int.MaxValue;
            return !string.IsNullOrWhiteSpace(first?.RetainerName)
                ? first!.RetainerName!
                : string.IsNullOrWhiteSpace(retainerKey)
                    ? "未知雇员"
                    : retainerKey;
        }

        sortOrder = scope switch
        {
            InventoryScope.PlayerBag => 0,
            InventoryScope.SaddleBag => 1000,
            InventoryScope.PremiumSaddleBag => 1001,
            _ => 2000,
        };
        return InventoryKeys.GetScopeTitle(scope);
    }
}
