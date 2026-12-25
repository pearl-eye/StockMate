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
    bool GlamourOrArmoire);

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
        IReadOnlyDictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>? liveSaddleOverrides = null)
    {
        var tasks = new List<SaddleBagWithdrawTask>();
        if (requests.Count == 0)
        {
            return tasks;
        }

        var saddleCounts = CollectSaddleCounts(snapshot, liveSaddleOverrides);
        foreach (var req in requests)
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
                if (remaining <= 0 || !saddleCounts.TryGetValue((scope, req.ItemId), out var counts))
                {
                    continue;
                }

                var available = req.RequireHq ? counts.Hq : counts.Nq + counts.Hq;
                if (available <= 0)
                {
                    continue;
                }

                var take = Math.Min(remaining, available);
                tasks.Add(new SaddleBagWithdrawTask(scope, req.ItemId, itemName, stackSize, take, req.RequireHq));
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
        IpcLiveRetainerOverride? liveActiveRetainer = null)
    {
        var tasks = new List<RecipeWithdrawTask>();
        if (requests.Count == 0)
        {
            return tasks;
        }

        var retainerStock = CollectRetainerCounts(snapshot, liveRetainerMap, liveActiveRetainer);
        foreach (var req in requests)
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
                    && (req.RequireHq ? c.Hq : c.Nq + c.Hq) > 0)
                .Select(entry =>
                {
                    var c = entry.ItemCounts[req.ItemId];
                    var available = req.RequireHq ? c.Hq : c.Nq + c.Hq;
                    return (entry.RetainerKey, entry.Name, entry.SortOrder, Available: available);
                })
                .OrderByDescending(static x => x.Available)
                .ThenBy(static x => x.SortOrder)
                .ToList();

            foreach (var source in sources)
            {
                var take = Math.Min(remaining, source.Available);
                tasks.Add(new RecipeWithdrawTask(
                    source.RetainerKey,
                    source.Name,
                    req.ItemId,
                    itemName,
                    stackSize,
                    take,
                    req.RequireHq));
                remaining -= take;
                if (remaining == 0)
                {
                    break;
                }
            }
        }

        return tasks;
    }

    public static bool ComputeHasFreshRetainerScan(
        CharacterInventorySnapshot? snapshot,
        IReadOnlyList<RetainerScanInfo> liveRetainers,
        DateTime sessionStartedAtUtc)
    {
        if (snapshot is null)
        {
            return false;
        }

        if (liveRetainers.Count > 0)
        {
            var available = liveRetainers.Where(static r => r.IsAvailable).ToList();
            return available.Count == 0 || available.All(static r => r.IsScannedThisSession);
        }

        var retainerContainers = snapshot.Containers
            .Where(static c => c.Scope == InventoryScope.Retainer && !string.IsNullOrEmpty(c.RetainerKey))
            .ToList();
        if (retainerContainers.Count == 0)
        {
            return false;
        }

        return retainerContainers
            .GroupBy(static c => c.RetainerKey!, StringComparer.Ordinal)
            .All(group => group.Max(static c => c.LastScannedAtUtc) >= sessionStartedAtUtc);
    }

    public static IpcQueryItemsResponse BuildQueryItemsResponse(
        bool characterReady,
        bool hasFreshRetainerScan,
        IReadOnlyList<uint> requestedItemIds,
        CharacterInventorySnapshot? snapshot,
        Func<uint, IpcLiveContainerCounts> getLiveCounts,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null,
        IpcLiveRetainerOverride? liveActiveRetainer = null)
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
        var retainerEquippedSnap = new HashSet<uint>();

        if (snapshot is not null)
        {
            foreach (var container in snapshot.Containers)
            {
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

            foreach (var (retKey, equipped) in snapshot.RetainerEquippedByKey)
            {
                if (liveActiveRetainer is not null
                    && string.Equals(retKey, liveActiveRetainer.RetainerKey, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var itemId in equipped.ItemIds)
                {
                    if (seen.Contains(itemId))
                    {
                        retainerEquippedSnap.Add(itemId);
                    }
                }
            }
        }

        var retainers = CollectRetainerCounts(snapshot, liveRetainerMap, liveActiveRetainer, seen);
        var entries = new List<IpcQueryItemEntry>(uniqueIds.Count);
        foreach (var itemId in uniqueIds)
        {
            var live = getLiveCounts(itemId);
            var (bagNq, bagHq) = live.HasLiveBag
                ? (live.BagNq, live.BagHq)
                : bagSnap.GetValueOrDefault(itemId);

            int saddleNq;
            int saddleHq;
            if (live.HasLiveSaddleBag && live.HasLivePremiumSaddleBag)
            {
                saddleNq = live.SaddleBagNq;
                saddleHq = live.SaddleBagHq;
            }
            else if (live.HasLiveSaddleBag)
            {
                var prem = premiumSaddleSnap.GetValueOrDefault(itemId);
                saddleNq = live.SaddleBagNq + prem.Nq;
                saddleHq = live.SaddleBagHq + prem.Hq;
            }
            else if (live.HasLivePremiumSaddleBag)
            {
                var std = saddleSnap.GetValueOrDefault(itemId);
                saddleNq = std.Nq + live.SaddleBagNq;
                saddleHq = std.Hq + live.SaddleBagHq;
            }
            else
            {
                var std = saddleSnap.GetValueOrDefault(itemId);
                var prem = premiumSaddleSnap.GetValueOrDefault(itemId);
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

            var retainerEquipped = live.LiveRetainerEquipped || retainerEquippedSnap.Contains(itemId);
            entries.Add(new IpcQueryItemEntry(
                itemId,
                bagNq,
                bagHq,
                live.Armory,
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

    private static void AddCounts(Dictionary<uint, (int Nq, int Hq)> map, uint itemId, bool isHq, int qty)
    {
        map.TryGetValue(itemId, out var cur);
        map[itemId] = isHq ? (cur.Nq, cur.Hq + qty) : (cur.Nq + qty, cur.Hq);
    }

    private static Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)> CollectSaddleCounts(
        CharacterInventorySnapshot? snapshot,
        IReadOnlyDictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>? liveOverrides)
    {
        var map = new Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>();
        var overriddenScopes = new HashSet<InventoryScope>();
        if (liveOverrides is not null)
        {
            foreach (var (key, value) in liveOverrides)
            {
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

            foreach (var stack in container.Items)
            {
                if (stack.Quantity <= 0 || stack.ItemId == 0)
                {
                    continue;
                }

                var key = (container.Scope, stack.ItemId);
                map.TryGetValue(key, out var cur);
                map[key] = stack.IsHq ? (cur.Nq, cur.Hq + stack.Quantity) : (cur.Nq + stack.Quantity, cur.Hq);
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
        HashSet<uint>? filterIds = null)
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

                if (liveActiveRetainer is not null
                    && string.Equals(container.RetainerKey, liveActiveRetainer.RetainerKey, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!byKey.TryGetValue(container.RetainerKey, out var agg))
                {
                    var name = container.RetainerName ?? container.RetainerKey;
                    var order = container.RetainerOrder ?? int.MaxValue;
                    if (liveRetainerMap is not null && liveRetainerMap.TryGetValue(container.RetainerKey, out var liveInfo))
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
