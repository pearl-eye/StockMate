using System;
using System.Collections.Generic;
using StockMate.Inventory;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

internal readonly record struct OrganizationSession(string? CharacterKey, DateTime StartedAtUtc)
{
    internal bool Matches(OrganizationSession current) => !string.IsNullOrEmpty(this.CharacterKey) && this == current;
}

internal readonly partial record struct OrganizationSlot(LiveSlotSpec Spec, uint ItemId, bool Hq, bool Collectable)
{
    internal (int Page, int Slot) Position => (this.Spec.Page, this.Spec.Slot);
}

// 区分本次登录完整读到的空仓与缺页、旧缓存、损坏的格子。每个参与仓库仅建一次索引。
internal sealed class StoragePages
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
