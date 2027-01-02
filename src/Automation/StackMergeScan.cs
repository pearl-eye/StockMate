using System.Collections.Generic;
using StockMate.Inventory;

namespace StockMate.Automation;

// 降质专用：七页缓存即使标为最新，也必须与同一雇员完整加载的原生仓库一致。
internal static class StackMergeScan
{
    internal static bool Matches(bool loaded, bool identified, int expected,
        IReadOnlyList<List<ItemStackSnapshot>> pages, OrganizationSlot[] actual)
    {
        if (!loaded || !identified || pages.Count != InventoryValidityEvaluator.RetainerPageCount
            || actual.Length != OrganizationStorageKeys.RetainerMaxSlots) return false;
        var size = actual.Length / pages.Count;
        var count = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            var seen = new HashSet<int>();
            foreach (var stack in pages[i])
            {
                if (stack.Slot < 0 || stack.Slot >= size || !seen.Add(stack.Slot)) return false;
                var slot = actual[i * size + stack.Slot];
                if (slot.Position != (i + 1, stack.Slot) || slot.ItemId != stack.ItemId
                    || slot.Hq != stack.IsHq || slot.Collectable != stack.IsCollectable
                    || slot.Spec.Quantity != stack.Quantity) return false;
                count++;
            }
        }
        if (expected != count) return false;
        foreach (var slot in actual)
            if (slot.ItemId != 0) count--;
        return count == 0;
    }
}
