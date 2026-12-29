using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using static StockMate.Automation.RetainerOrganizationPlanner;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

/// <summary>单目标转存。复用分仓的中转与容量检查，来源只取已勾选的格子。</summary>
internal static class InventoryTransferPlanner
{
    internal static InventoryTransferPlan Build(
        CharacterInventorySnapshot snapshot,
        DateTime session,
        OrganizationPlanningContext context,
        IReadOnlyList<OrganizationStorageTarget> targets,
        OrganizationStorageTarget destination,
        IReadOnlyList<InventoryTransferSelection> selected)
    {
        var warehouses = targets.ToDictionary(t => t.StorageKey, StringComparer.Ordinal);
        var storage = new StorageSimState(destination);
        var player = new PlayerState(context, snapshot.ArmoryAndEquippedItemIds);
        var pages = new Dictionary<string, StoragePages>(StringComparer.Ordinal);

        StoragePages Read(string key)
        {
            if (!pages.TryGetValue(key, out var result))
            {
                pages[key] = result = new StoragePages(snapshot, key, session);
            }

            return result;
        }

        var bag = Read(OrganizationTransfer.Bag);
        foreach (var stack in bag.Slots.Values)
        {
            player.AddStack(stack.ItemId);
        }

        var target = Read(destination.StorageKey);
        var items = selected.DistinctBy(s => s.Item.ItemId).ToDictionary(s => s.Item.ItemId, s => s.Item);
        var mergeRoom = new Dictionary<(uint, bool), long>();
        foreach (var stack in target.Slots.Values)
        {
            storage.CurrentUsedSlots++;
            storage.ItemIds.Add(stack.ItemId);
            if (!stack.IsCollectable && items.TryGetValue(stack.ItemId, out var item) && stack.Quantity < item.StackSize)
            {
                storage.AddStackSpace(stack, item.StackSize);
                var key = (stack.ItemId, stack.IsHq);
                mergeRoom[key] = mergeRoom.GetValueOrDefault(key) + item.StackSize - stack.Quantity;
            }
        }

        snapshot.RetainerEquippedByKey.TryGetValue(destination.StorageKey, out var equipped);
        if (equipped != null)
        {
            storage.ItemIds.UnionWith(equipped.ItemIds);
        }

        var targetIssue = string.IsNullOrEmpty(destination.StorageKey)
            || !warehouses.TryGetValue(destination.StorageKey, out var current) || current != destination
            || destination.Scope != ResolveScope(destination.StorageKey) || destination.MaxSlots != GetMaxSlots(destination.Scope)
            ? "目标仓库已变化，请重新选择"
            : !destination.CanExecute ? destination.UnavailableReason
            : !target.IsCurrent ? "目标仓库尚未完整扫描"
            : !bag.IsCurrent || !context.PlayerBagReady ? "背包尚未完整扫描"
            : string.Empty;

        var seen = new HashSet<(string, int, int)>();
        var lines = new List<InventoryTransferLine>(selected.Count);
        foreach (var row in selected)
        {
            var source = Read(row.SourceKey);
            var issue = targetIssue;
            if (issue.Length == 0)
            {
                issue = CheckSource(row, source, warehouses, destination, seen);
            }

            var fact = row.Item;
            if (issue.Length == 0 && fact.IsUnique && destination.Scope == InventoryScope.Retainer
                && (equipped == null || equipped.ScannedAtUtc < session))
            {
                issue = "请重新扫描目标雇员的装备";
            }

            if (issue.Length != 0)
            {
                lines.Add(new(row, null, 0, issue));
                continue;
            }

            var origin = row.Scope == InventoryScope.PlayerBag ? null : new StorageSimState(warehouses[row.SourceKey]);
            var group = new SourceGroup(origin, fact, row.IsHq);
            issue = player.CheckRoute(group, storage);
            if (issue.Length != 0)
            {
                lines.Add(new(row, null, 0, issue));
                continue;
            }

            var reasons = new HashSet<string>();
            var addedSlots = 0;
            foreach (var slot in row.Slots)
            {
                if (source.Slots[(slot.Page, slot.Slot)].IsCollectable)
                {
                    reasons.Add("收藏品无法转存");
                }
                else if (fact.IsUnique && storage.ItemIds.Contains(fact.ItemId))
                {
                    reasons.Add("目标仓库或雇员装备中已有同款珍稀物品");
                }
                else if (!storage.TryReceive(group, slot.Quantity, out var added))
                {
                    reasons.Add("目标空间不足，无法放下整组物品");
                }
                else
                {
                    group.Slots.Add(slot);
                    addedSlots += added;
                }
            }

            var move = group.Slots.Count == 0 ? null : CreateMove(row, group, destination, addedSlots);
            var quality = (fact.ItemId, row.IsHq);
            var room = mergeRoom.GetValueOrDefault(quality);
            var merged = (int)Math.Min(room, move?.TotalQuantity ?? 0);
            mergeRoom[quality] = room - merged;
            lines.Add(new(row, move, merged, string.Join("、", reasons)));
        }

        var contents = target.Slots.OrderBy(s => s.Key).Select(s => new InventoryTransferStack(
            s.Key.Page, s.Key.Slot, s.Value.ItemId, s.Value.IsHq, s.Value.IsCollectable, s.Value.Quantity)).ToArray();
        return new(snapshot.CharacterKey, session, destination, contents, lines);
    }

    private static string CheckSource(
        InventoryTransferSelection row,
        StoragePages source,
        Dictionary<string, OrganizationStorageTarget> warehouses,
        OrganizationStorageTarget destination,
        HashSet<(string, int, int)> seen)
    {
        if (row.SourceKey == destination.StorageKey)
        {
            return "物品已在目标仓库";
        }

        if (row.Scope != InventoryScope.PlayerBag)
        {
            if (!warehouses.TryGetValue(row.SourceKey, out var origin) || origin.Scope != row.Scope
                || origin.Scope != ResolveScope(row.SourceKey))
            {
                return "来源仓库不可用";
            }

            if (!origin.CanExecute)
            {
                return origin.UnavailableReason;
            }
        }
        else if (row.SourceKey != OrganizationTransfer.Bag)
        {
            return "请重新选择来源物品";
        }

        if (!source.IsCurrent)
        {
            return "来源库存尚未完整扫描";
        }

        var item = row.Item;
        if (!item.CanOrganizeInAllItems || item.UiCategoryId == 0 || item.StackSize == 0)
        {
            return item.IsAlwaysCollectable ? "收藏品无法转存" : "该物品无法转存";
        }

        if (row.Slots.Count == 0 || row.Slots.Sum(s => (long)s.Quantity) != row.Quantity
            || row.Slots.Any(s => !seen.Add((row.SourceKey, s.Page, s.Slot))
                || !source.Slots.TryGetValue((s.Page, s.Slot), out var actual)
                || actual.ItemId != item.ItemId || actual.IsHq != row.IsHq || actual.Quantity != s.Quantity
                || s.Quantity > item.StackSize || (item.IsUnique && s.Quantity != 1)))
        {
            return "物品位置或数量已变化，请重新勾选";
        }

        return string.Empty;
    }

    private static OrganizationMoveEntry CreateMove(InventoryTransferSelection row, SourceGroup group,
        OrganizationStorageTarget destination, int addedSlots) => new()
    {
        EntryKey = group.SelectionKey,
        ItemId = row.Item.ItemId,
        DisplayName = row.Item.DisplayName,
        IconId = row.Item.IconId,
        IsHq = row.IsHq,
        IsUnique = row.Item.IsUnique,
        TotalQuantity = group.Slots.Sum(s => s.Quantity),
        SourceSlotCount = group.Slots.Count,
        SourceSlots = group.Slots,
        StackSize = row.Item.StackSize,
        SourceScope = row.Scope,
        SourceRetainerKey = group.Source?.Target.StorageKey,
        SourceName = row.SourceName,
        MatchedRuleId = string.Empty,
        MatchedRuleName = string.Empty,
        TargetScope = destination.Scope,
        TargetRetainerKey = destination.StorageKey,
        TargetRetainerName = destination.Name,
        RuleCandidateRetainerKeys = [destination.StorageKey],
        Effect = addedSlots == 0 ? OrganizationMoveEffect.StackIntoExisting : OrganizationMoveEffect.UseEmptySlot,
        EstimatedNewTargetSlots = addedSlots,
    };

    // 区分本次登录完整读到的空仓与缺页、旧缓存、损坏的格子。每个参与仓库仅建一次索引。
    private sealed class StoragePages
    {
        internal StoragePages(CharacterInventorySnapshot snapshot, string key, DateTime session)
        {
            var scope = key.Length == 0 ? InventoryScope.PlayerBag : ResolveScope(key);
            var pageCount = InventoryValidityEvaluator.GetExpectedPageCount(scope);
            var size = scope == InventoryScope.PlayerBag ? InventoryValidityEvaluator.LocalPageSize : GetMaxSlots(scope) / pageCount;
            var pages = new HashSet<int>();
            foreach (var page in snapshot.Containers)
            {
                if (page.Scope != scope || scope == InventoryScope.Retainer && page.RetainerKey != key)
                {
                    continue;
                }

                if (page.Page < 1 || page.Page > pageCount || !pages.Add(page.Page)
                    || !InventoryValidityEvaluator.IsPageFresh(page, session))
                {
                    return;
                }

                foreach (var stack in page.Items)
                {
                    if (stack.Slot < 0 || stack.Slot >= size || stack.ItemId == 0 || stack.Quantity <= 0
                        || !this.Slots.TryAdd((page.Page, stack.Slot), stack))
                    {
                        return;
                    }
                }
            }

            this.IsCurrent = pages.Count == pageCount && session != default && snapshot.CharacterKey.Length != 0;
        }

        internal bool IsCurrent { get; }
        internal Dictionary<(int Page, int Slot), ItemStackSnapshot> Slots { get; } = [];
    }
}
