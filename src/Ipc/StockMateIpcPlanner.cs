using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Market;

namespace StockMate.Ipc;

public readonly record struct IpcLiveContainerCounts(
    int BagNq,
    int BagHq,
    bool HasLiveBag,
    int Armory,
    int SaddleBagNq,
    int SaddleBagHq,
    bool HasLiveSaddleBag,
    bool HasLivePremiumSaddleBag,
    bool LiveRetainerEquipped,
    bool GlamourOrArmoire,
    bool HasLiveArmory = true,
    bool HasLiveRetainerEquipped = false,
    string? LiveRetainerEquippedKey = null);

public sealed record IpcLiveRetainerOverride(
    string RetainerKey,
    string RetainerName,
    int SortOrder,
    IReadOnlyDictionary<uint, (int Nq, int Hq)> ItemCounts);

/// <summary>
/// StockMate IPC 的纯托管查询汇总与提取任务规划逻辑，脱离游戏界面框架以便独立单元测试。
/// </summary>
public static class StockMateIpcPlanner
{
    public static List<IpcWithdrawItemRequest> NormalizeRequests(IReadOnlyList<IpcWithdrawItemRequest>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return [];
        }

        var merged = new List<IpcWithdrawItemRequest>();
        var indexByKey = new Dictionary<(uint ItemId, bool RequireHq), int>();
        foreach (var item in raw)
        {
            if (item is null || item.ItemId <= 19 || item.Quantity <= 0)
            {
                continue;
            }

            var key = (item.ItemId, item.RequireHq);
            if (!indexByKey.TryGetValue(key, out var idx))
            {
                indexByKey[key] = merged.Count;
                merged.Add(new IpcWithdrawItemRequest
                {
                    ItemId = item.ItemId,
                    Quantity = item.Quantity,
                    RequireHq = item.RequireHq,
                    IncludeSaddleBag = item.IncludeSaddleBag,
                });
            }
            else
            {
                var existing = merged[idx];
                existing.Quantity = (int)Math.Min((long)existing.Quantity + item.Quantity, int.MaxValue);
                existing.IncludeSaddleBag |= item.IncludeSaddleBag;
            }
        }

        return merged;
    }

    public static List<SaddleBagWithdrawTask> BuildSaddleBagTasks(
        IReadOnlyList<IpcWithdrawItemRequest> requests,
        CharacterInventorySnapshot? snapshot,
        Func<uint, ItemMetadata> resolveMetadata,
        IReadOnlyDictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>? liveSaddleOverrides = null,
        InventoryLiveContext? liveContext = null,
        IReadOnlySet<InventoryScope>? liveOverriddenScopes = null)
    {
        var tasks = new List<SaddleBagWithdrawTask>();
        if (requests.Count == 0)
        {
            return tasks;
        }

        var saddleCounts = CollectSaddleCounts(snapshot, liveSaddleOverrides, liveContext, liveOverriddenScopes);
        // 优先规划 RequireHq == true 的请求并扣减库存，避免同一物品同时存在 HQ 与不限品质请求时重复分配同一批 HQ。
        var orderedRequests = OrderRequestsHqFirst(requests);
        foreach (var req in orderedRequests)
        {
            if (!req.IncludeSaddleBag || req.ItemId <= 19 || req.Quantity <= 0)
            {
                continue;
            }

            var meta = resolveMetadata(req.ItemId);
            var itemName = string.IsNullOrWhiteSpace(meta.Name) ? $"物品 #{req.ItemId}" : meta.Name;
            var stackSize = Math.Max(1u, meta.StackSize);
            var remaining = req.Quantity;

            foreach (var scope in new[] { InventoryScope.SaddleBag, InventoryScope.PremiumSaddleBag })
            {
                if (remaining <= 0)
                {
                    continue;
                }

                if (liveContext is not null
                    && !InventoryValidityEvaluator.CanIncludeInActiveStock(
                        InventoryValidityEvaluator.EvaluateAvailability(scope, null, liveContext)))
                {
                    continue;
                }

                if (!saddleCounts.TryGetValue((scope, req.ItemId), out var counts))
                {
                    continue;
                }

                var available = req.RequireHq
                    ? Math.Max(0, counts.Hq)
                    : SaturateAdd(Math.Max(0, counts.Nq), Math.Max(0, counts.Hq));
                if (available <= 0)
                {
                    continue;
                }

                var take = Math.Min(remaining, available);
                tasks.Add(new SaddleBagWithdrawTask(scope, req.ItemId, itemName, stackSize, take, req.RequireHq));
                saddleCounts[(scope, req.ItemId)] = ConsumeQualityCounts(counts, take, req.RequireHq);
                remaining -= take;
            }
        }

        return tasks;
    }

    public static List<RecipeWithdrawTask> BuildRetainerTasks(
        IReadOnlyList<IpcWithdrawItemRequest> requests,
        CharacterInventorySnapshot? snapshot,
        Func<uint, ItemMetadata> resolveMetadata,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null,
        IReadOnlyDictionary<(uint ItemId, bool RequireHq), int>? satisfiedQuantities = null,
        IpcLiveRetainerOverride? liveActiveRetainer = null,
        InventoryLiveContext? liveContext = null)
    {
        var tasks = new List<RecipeWithdrawTask>();
        if (requests.Count == 0)
        {
            return tasks;
        }

        var retainerStock = CollectRetainerCounts(snapshot, liveRetainerMap, liveActiveRetainer, filterIds: null, liveContext);
        var orderedRequests = OrderRequestsHqFirst(requests);
        foreach (var req in orderedRequests)
        {
            if (req.ItemId <= 19 || req.Quantity <= 0)
            {
                continue;
            }

            var satisfied = satisfiedQuantities is not null
                && satisfiedQuantities.TryGetValue((req.ItemId, req.RequireHq), out var done)
                ? Math.Max(0, done)
                : 0;
            var remaining = Math.Max(0, req.Quantity - satisfied);
            if (remaining <= 0)
            {
                continue;
            }

            var meta = resolveMetadata(req.ItemId);
            var itemName = string.IsNullOrWhiteSpace(meta.Name) ? $"物品 #{req.ItemId}" : meta.Name;
            var stackSize = Math.Max(1u, meta.StackSize);

            var sources = retainerStock
                .Where(entry => entry.ItemCounts.TryGetValue(req.ItemId, out var c)
                    && (req.RequireHq
                        ? Math.Max(0, c.Hq)
                        : SaturateAdd(Math.Max(0, c.Nq), Math.Max(0, c.Hq))) > 0)
                .Select(entry =>
                {
                    var c = entry.ItemCounts[req.ItemId];
                    var available = req.RequireHq
                        ? Math.Max(0, c.Hq)
                        : SaturateAdd(Math.Max(0, c.Nq), Math.Max(0, c.Hq));
                    return (Entry: entry, Available: available);
                })
                .OrderByDescending(static x => x.Available)
                .ThenBy(static x => x.Entry.SortOrder)
                .ToList();

            foreach (var source in sources)
            {
                var take = Math.Min(remaining, source.Available);
                tasks.Add(new RecipeWithdrawTask(
                    source.Entry.RetainerKey,
                    source.Entry.Name,
                    req.ItemId,
                    itemName,
                    stackSize,
                    take,
                    req.RequireHq));
                var currentCounts = source.Entry.ItemCounts[req.ItemId];
                source.Entry.ItemCounts[req.ItemId] = ConsumeQualityCounts(currentCounts, take, req.RequireHq);
                remaining -= take;
                if (remaining == 0)
                {
                    break;
                }
            }
        }

        return tasks;
    }

    /// <summary>
    /// 按物品的背包 NQ/HQ 增量计算各提取请求的已满足数量：
    /// 优先用新增 HQ 满足 RequireHq == true 的请求，剩余 HQ 再与新增 NQ 合并满足不限品质请求，避免同一批新增 HQ 被重复计入。
    /// </summary>
    public static Dictionary<(uint ItemId, bool RequireHq), int> ComputeSatisfiedFromBagDelta(
        IReadOnlyList<IpcWithdrawItemRequest> requests,
        IReadOnlyDictionary<uint, (int Nq, int Hq)> beforeBagByItem,
        IReadOnlyDictionary<uint, (int Nq, int Hq)> afterBagByItem)
    {
        var satisfied = new Dictionary<(uint ItemId, bool RequireHq), int>();
        if (requests.Count == 0)
        {
            return satisfied;
        }

        var remainingDelta = new Dictionary<uint, (int Nq, int Hq)>();
        foreach (var req in requests)
        {
            if (req.ItemId <= 19 || remainingDelta.ContainsKey(req.ItemId))
            {
                continue;
            }

            var before = beforeBagByItem.GetValueOrDefault(req.ItemId);
            var after = afterBagByItem.GetValueOrDefault(req.ItemId);
            remainingDelta[req.ItemId] = (
                Math.Max(0, after.Nq - before.Nq),
                Math.Max(0, after.Hq - before.Hq));
        }

        foreach (var req in OrderRequestsHqFirst(requests))
        {
            if (req.ItemId <= 19 || req.Quantity <= 0)
            {
                continue;
            }

            var key = (req.ItemId, req.RequireHq);
            if (!remainingDelta.TryGetValue(req.ItemId, out var delta))
            {
                satisfied[key] = 0;
                continue;
            }

            var available = req.RequireHq
                ? delta.Hq
                : SaturateAdd(delta.Nq, delta.Hq);
            var used = Math.Min(req.Quantity, available);
            satisfied[key] = used;
            remainingDelta[req.ItemId] = ConsumeQualityCounts(delta, used, req.RequireHq);
        }

        return satisfied;
    }

    public static bool ComputeHasFreshRetainerScan(
        CharacterInventorySnapshot? snapshot,
        InventoryLiveContext? liveContext)
    {
        if (snapshot is null || liveContext is not { RetainerListReady: true, RetainerListComplete: true, LiveRetainers: not null })
        {
            return false;
        }

        foreach (var retainer in liveContext.LiveRetainers.Values)
        {
            if (!retainer.IsAvailable)
            {
                continue;
            }

            if (!InventoryValidityEvaluator.EvaluateLogicalContainer(
                    snapshot,
                    InventoryScope.Retainer,
                    retainer.RetainerKey,
                    liveContext).IsScannedThisSession)
            {
                return false;
            }
        }

        return true;
    }

    public static bool ComputeHasFreshRetainerScan(
        CharacterInventorySnapshot? snapshot,
        IReadOnlyList<RetainerScanInfo> liveRetainers,
        DateTime sessionStartedAtUtc,
        bool retainerListReady = false)
    {
        if (snapshot is null)
        {
            return false;
        }

        if (liveRetainers.Count > 0 || retainerListReady)
        {
            var available = liveRetainers.Where(static r => r.IsAvailable).ToList();
            if (available.Count == 0)
            {
                return true;
            }

            var liveMap = liveRetainers.ToDictionary(
                static r => r.RetainerKey,
                static r => new LiveRetainerState(r.RetainerKey, r.Name, r.SortOrder, r.IsAvailable),
                StringComparer.Ordinal);
            var ctx = new InventoryLiveContext
            {
                SessionStartedAtUtc = sessionStartedAtUtc,
                RetainerListReady = true,
                LiveRetainers = liveMap,
            };

            return available.All(r =>
                r.IsScannedThisSession
                && InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.Retainer, r.RetainerKey, ctx).IsScannedThisSession);
        }

        var retainerKeys = snapshot.Containers
            .Where(static c => c.Scope == InventoryScope.Retainer && !string.IsNullOrEmpty(c.RetainerKey))
            .Select(static c => c.RetainerKey!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (retainerKeys.Count == 0)
        {
            return false;
        }

        // 雇员列表尚未就绪前，历史雇员的可用性与新鲜度均处于未确认状态。
        return false;
    }

    public static IpcQueryItemsResponse BuildQueryItemsResponse(
        bool characterReady,
        bool hasFreshRetainerScan,
        IReadOnlyList<uint> requestedItemIds,
        CharacterInventorySnapshot? snapshot,
        Func<uint, IpcLiveContainerCounts> getLiveCounts,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null,
        IpcLiveRetainerOverride? liveActiveRetainer = null,
        InventoryLiveContext? liveContext = null,
        bool saddleBagUnlocked = true)
    {
        if (!characterReady)
        {
            return new IpcQueryItemsResponse(false, false, []);
        }

        var uniqueIds = new List<uint>();
        var seen = new HashSet<uint>();
        foreach (var id in requestedItemIds)
        {
            if (id != 0 && seen.Add(id))
            {
                uniqueIds.Add(id);
            }
        }

        if (uniqueIds.Count == 0)
        {
            return new IpcQueryItemsResponse(true, hasFreshRetainerScan, []);
        }

        var bagSnap = new Dictionary<uint, (int Nq, int Hq)>();
        var saddleSnap = new Dictionary<uint, (int Nq, int Hq)>();
        var premiumSaddleSnap = new Dictionary<uint, (int Nq, int Hq)>();
        var armorySnap = new HashSet<uint>();
        var retainerEquippedSnapByKey = new Dictionary<string, HashSet<uint>>(StringComparer.Ordinal);

        if (snapshot is not null)
        {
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

                var target = container.Scope switch
                {
                    InventoryScope.PlayerBag => bagSnap,
                    InventoryScope.SaddleBag => saddleSnap,
                    InventoryScope.PremiumSaddleBag => premiumSaddleSnap,
                    _ => null,
                };
                if (target is null)
                {
                    continue;
                }

                foreach (var stack in container.Items)
                {
                    if (stack.Quantity <= 0 || !seen.Contains(stack.ItemId))
                    {
                        continue;
                    }

                    AddCounts(target, stack.ItemId, stack.IsHq, stack.Quantity);
                }
            }

            if (snapshot.ArmoryScannedAtUtc != default)
            {
                foreach (var armoryId in snapshot.ArmoryAndEquippedItemIds)
                {
                    if (seen.Contains(armoryId))
                    {
                        armorySnap.Add(armoryId);
                    }
                }
            }

            foreach (var (retKey, equipped) in snapshot.RetainerEquippedByKey)
            {
                if (liveContext is not null)
                {
                    var availability = InventoryValidityEvaluator.EvaluateAvailability(
                        InventoryScope.Retainer,
                        retKey,
                        liveContext);
                    if (!InventoryValidityEvaluator.CanIncludeInActiveStock(availability))
                    {
                        continue;
                    }
                }

                HashSet<uint>? set = null;
                foreach (var itemId in equipped.ItemIds)
                {
                    if (seen.Contains(itemId))
                    {
                        set ??= [];
                        set.Add(itemId);
                    }
                }

                if (set is not null)
                {
                    retainerEquippedSnapByKey[retKey] = set;
                }
            }
        }

        var retainers = CollectRetainerCounts(snapshot, liveRetainerMap, liveActiveRetainer, seen, liveContext);
        var entries = new List<IpcQueryItemEntry>(uniqueIds.Count);
        foreach (var itemId in uniqueIds)
        {
            var live = getLiveCounts(itemId);
            var (bagNq, bagHq) = live.HasLiveBag
                ? (live.BagNq, live.BagHq)
                : bagSnap.GetValueOrDefault(itemId);

            var armory = live.HasLiveArmory
                ? live.Armory
                : (armorySnap.Contains(itemId) ? 1 : 0);

            var includePremiumSaddle = liveContext is null
                || InventoryValidityEvaluator.CanIncludeInActiveStock(
                    InventoryValidityEvaluator.EvaluateAvailability(InventoryScope.PremiumSaddleBag, null, liveContext));

            int saddleNq;
            int saddleHq;
            if (!saddleBagUnlocked)
            {
                saddleNq = saddleHq = 0;
            }
            else if (live.HasLiveSaddleBag && (live.HasLivePremiumSaddleBag || !includePremiumSaddle))
            {
                saddleNq = live.SaddleBagNq;
                saddleHq = live.SaddleBagHq;
            }
            else if (live.HasLiveSaddleBag)
            {
                var prem = includePremiumSaddle ? premiumSaddleSnap.GetValueOrDefault(itemId) : default;
                saddleNq = live.SaddleBagNq + prem.Nq;
                saddleHq = live.SaddleBagHq + prem.Hq;
            }
            else if (live.HasLivePremiumSaddleBag && includePremiumSaddle)
            {
                var std = saddleSnap.GetValueOrDefault(itemId);
                saddleNq = std.Nq + live.SaddleBagNq;
                saddleHq = std.Hq + live.SaddleBagHq;
            }
            else
            {
                var std = saddleSnap.GetValueOrDefault(itemId);
                var prem = includePremiumSaddle ? premiumSaddleSnap.GetValueOrDefault(itemId) : default;
                saddleNq = std.Nq + prem.Nq;
                saddleHq = std.Hq + prem.Hq;
            }

            var retainerNq = 0;
            var retainerHq = 0;
            var retainerEntries = new List<IpcRetainerItemEntry>();
            foreach (var ret in retainers)
            {
                if (!ret.ItemCounts.TryGetValue(itemId, out var c) || (c.Nq <= 0 && c.Hq <= 0))
                {
                    continue;
                }

                retainerNq += c.Nq;
                retainerHq += c.Hq;
                retainerEntries.Add(new IpcRetainerItemEntry(ret.Name, c.Nq, c.Hq));
            }

            var skipEquippedKey = live.HasLiveRetainerEquipped
                ? (live.LiveRetainerEquippedKey ?? liveActiveRetainer?.RetainerKey)
                : null;
            var cachedEquipped = false;
            foreach (var (retKey, ids) in retainerEquippedSnapByKey)
            {
                if (!string.IsNullOrEmpty(skipEquippedKey)
                    && string.Equals(retKey, skipEquippedKey, StringComparison.Ordinal))
                {
                    continue;
                }

                if (ids.Contains(itemId))
                {
                    cachedEquipped = true;
                    break;
                }
            }

            var retainerEquipped = live.LiveRetainerEquipped || cachedEquipped;
            entries.Add(new IpcQueryItemEntry(
                itemId,
                bagNq,
                bagHq,
                armory,
                saddleNq,
                saddleHq,
                retainerNq,
                retainerHq,
                retainerEquipped,
                retainerEntries,
                live.GlamourOrArmoire));
        }

        return new IpcQueryItemsResponse(true, hasFreshRetainerScan, entries);
    }

    public static IpcQueryMarketPricesResponse BuildQueryMarketPricesResponse(
        bool marketEnabled,
        bool refreshing,
        IReadOnlyList<uint> requestedItemIds,
        Func<uint, MarketPriceSnapshot?> tryGetSnapshot)
    {
        var items = new List<IpcMarketPriceEntry>();
        var seen = new HashSet<uint>();
        foreach (var itemId in requestedItemIds)
        {
            if (itemId == 0 || !seen.Add(itemId))
            {
                continue;
            }

            var snap = marketEnabled ? tryGetSnapshot(itemId) : null;
            var worldNq = Positive(snap?.Nq.World?.MinPrice);
            var worldHq = Positive(snap?.Hq.World?.MinPrice);
            var regionNq = Positive(snap?.Nq.Region?.MinPrice);
            var regionHq = Positive(snap?.Hq.Region?.MinPrice);
            var minNq = regionNq > 0 ? regionNq : worldNq;
            var minHq = regionHq > 0 ? regionHq : worldHq;
            var updated = snap is not null ? snap.FetchedAtUtc.ToString("O") : string.Empty;
            items.Add(new IpcMarketPriceEntry(itemId, minNq, minHq, worldNq, worldHq, updated));
        }

        return new IpcQueryMarketPricesResponse(marketEnabled, refreshing, items);
    }

    private static long Positive(long? value) => value is > 0 ? value.Value : 0L;

    private static int SaturateAdd(int a, int b) => (int)Math.Min((long)a + b, int.MaxValue);

    private static List<IpcWithdrawItemRequest> OrderRequestsHqFirst(IReadOnlyList<IpcWithdrawItemRequest> requests)
    {
        var ordered = new List<IpcWithdrawItemRequest>(requests.Count);
        foreach (var req in requests)
        {
            if (req.RequireHq)
            {
                ordered.Add(req);
            }
        }

        foreach (var req in requests)
        {
            if (!req.RequireHq)
            {
                ordered.Add(req);
            }
        }

        return ordered;
    }

    private static (int Nq, int Hq) ConsumeQualityCounts((int Nq, int Hq) counts, int take, bool requireHq)
    {
        var nq = Math.Max(0, counts.Nq);
        var hq = Math.Max(0, counts.Hq);
        if (take <= 0)
        {
            return (nq, hq);
        }

        if (requireHq)
        {
            return (nq, Math.Max(0, hq - take));
        }

        var takeNq = Math.Min(take, nq);
        var takeHq = take - takeNq;
        return (nq - takeNq, Math.Max(0, hq - takeHq));
    }

    private static void AddCounts(Dictionary<uint, (int Nq, int Hq)> map, uint itemId, bool isHq, int qty)
    {
        map.TryGetValue(itemId, out var cur);
        map[itemId] = isHq
            ? (cur.Nq, SaturateAdd(cur.Hq, qty))
            : (SaturateAdd(cur.Nq, qty), cur.Hq);
    }

    private static Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)> CollectSaddleCounts(
        CharacterInventorySnapshot? snapshot,
        IReadOnlyDictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>? liveOverrides,
        InventoryLiveContext? liveContext = null,
        IReadOnlySet<InventoryScope>? liveOverriddenScopes = null)
    {
        var map = new Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>();
        var overriddenScopes = liveOverriddenScopes is not null
            ? new HashSet<InventoryScope>(liveOverriddenScopes)
            : new HashSet<InventoryScope>();
        if (liveOverrides is not null)
        {
            foreach (var (key, value) in liveOverrides)
            {
                if (liveContext is not null
                    && !InventoryValidityEvaluator.CanIncludeInActiveStock(
                        InventoryValidityEvaluator.EvaluateAvailability(key.Scope, null, liveContext)))
                {
                    continue;
                }

                overriddenScopes.Add(key.Scope);
                map[key] = value;
            }
        }

        if (snapshot is null)
        {
            return map;
        }

        foreach (var container in snapshot.Containers)
        {
            if (container.Scope is not (InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
                || overriddenScopes.Contains(container.Scope))
            {
                continue;
            }

            if (liveContext is not null
                && !InventoryValidityEvaluator.CanIncludeInActiveStock(
                    InventoryValidityEvaluator.EvaluateAvailability(container.Scope, null, liveContext)))
            {
                continue;
            }

            foreach (var stack in container.Items)
            {
                if (stack.Quantity <= 0 || stack.ItemId == 0)
                {
                    continue;
                }

                var key = (container.Scope, stack.ItemId);
                map.TryGetValue(key, out var cur);
                map[key] = stack.IsHq
                    ? (cur.Nq, SaturateAdd(cur.Hq, stack.Quantity))
                    : (SaturateAdd(cur.Nq, stack.Quantity), cur.Hq);
            }
        }

        return map;
    }

    private sealed record RetainerStockAggregate(
        string RetainerKey,
        string Name,
        int SortOrder,
        Dictionary<uint, (int Nq, int Hq)> ItemCounts);

    private static List<RetainerStockAggregate> CollectRetainerCounts(
        CharacterInventorySnapshot? snapshot,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap,
        IpcLiveRetainerOverride? liveActiveRetainer,
        HashSet<uint>? filterIds = null,
        InventoryLiveContext? liveContext = null)
    {
        var byKey = new Dictionary<string, RetainerStockAggregate>(StringComparer.Ordinal);
        if (liveActiveRetainer is not null && !string.IsNullOrEmpty(liveActiveRetainer.RetainerKey))
        {
            var counts = new Dictionary<uint, (int Nq, int Hq)>();
            foreach (var (id, c) in liveActiveRetainer.ItemCounts)
            {
                if (filterIds is null || filterIds.Contains(id))
                {
                    counts[id] = c;
                }
            }

            byKey[liveActiveRetainer.RetainerKey] = new RetainerStockAggregate(
                liveActiveRetainer.RetainerKey,
                liveActiveRetainer.RetainerName,
                liveActiveRetainer.SortOrder,
                counts);
        }

        if (snapshot is not null)
        {
            foreach (var container in snapshot.Containers)
            {
                if (container.Scope != InventoryScope.Retainer || string.IsNullOrEmpty(container.RetainerKey))
                {
                    continue;
                }

                if (liveContext is not null
                    && !InventoryValidityEvaluator.CanIncludeInActiveStock(
                        InventoryValidityEvaluator.EvaluateAvailability(InventoryScope.Retainer, container.RetainerKey, liveContext)))
                {
                    continue;
                }

                if (liveActiveRetainer is not null
                    && string.Equals(container.RetainerKey, liveActiveRetainer.RetainerKey, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!byKey.TryGetValue(container.RetainerKey, out var agg))
                {
                    var name = container.RetainerName ?? container.RetainerKey;
                    var order = container.RetainerOrder ?? int.MaxValue;
                    if (liveContext?.LiveRetainers is not null && liveContext.LiveRetainers.TryGetValue(container.RetainerKey, out var liveState))
                    {
                        order = liveState.SortOrder;
                        if (!string.IsNullOrWhiteSpace(liveState.Name))
                        {
                            name = liveState.Name;
                        }
                    }
                    else if (liveRetainerMap is not null && liveRetainerMap.TryGetValue(container.RetainerKey, out var liveInfo))
                    {
                        order = liveInfo.SortOrder;
                        if (!string.IsNullOrWhiteSpace(liveInfo.Name))
                        {
                            name = liveInfo.Name;
                        }
                    }

                    agg = new RetainerStockAggregate(container.RetainerKey, name, order, []);
                    byKey[container.RetainerKey] = agg;
                }

                foreach (var stack in container.Items)
                {
                    if (stack.Quantity <= 0 || stack.ItemId == 0)
                    {
                        continue;
                    }

                    if (filterIds is not null && !filterIds.Contains(stack.ItemId))
                    {
                        continue;
                    }

                    AddCounts(agg.ItemCounts, stack.ItemId, stack.IsHq, stack.Quantity);
                }
            }
        }

        return byKey.Values
            .OrderBy(static r => r.SortOrder)
            .ThenBy(static r => r.Name, StringComparer.CurrentCulture)
            .ToList();
    }
}
