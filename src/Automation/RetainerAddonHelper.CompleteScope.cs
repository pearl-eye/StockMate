using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

internal static unsafe partial class RetainerAddonHelper
{
    // 分仓和降质都需要完整的原生页面。保留空格，使移动前后的格位可以逐一比较。
    internal static bool TryReadCompleteScope(InventoryScope scope, out OrganizationSlot[] slots)
    {
        slots = [];
        var manager = InventoryManager.Instance();
        if (manager == null || HasPendingInventoryOperations())
        {
            return false;
        }

        var types = RetainerAddonHelper.GetScopeInventoryTypes(scope);
        var expected = scope == InventoryScope.PlayerBag ? InventoryValidityEvaluator.PlayerBagPageCount * InventoryValidityEvaluator.LocalPageSize : GetMaxSlots(scope);
        var live = new OrganizationSlot[expected];
        var index = 0;
        for (var page = 0; page < types.Length; page++)
        {
            var type = types[page];
            var container = manager->GetInventoryContainer(type);
            if (container == null || container->Type != type || !container->IsLoaded || container->Items == null
                || container->Size != expected / types.Length)
            {
                return false;
            }

            for (var i = 0; i < container->Size; i++)
            {
                var item = manager->GetInventorySlot(type, i);
                if (item == null)
                {
                    return false;
                }

                var empty = item->IsEmpty();
                var id = empty ? 0u : item->GetBaseItemId();
                var quantity = empty ? 0 : item->Quantity;
                if (!empty && (id == 0 || quantity <= 0))
                {
                    return false;
                }

                live[index++] = new(new((int)type, page + 1, i, quantity), id,
                    !empty && item->IsHighQuality(), !empty && item->IsCollectable());
            }
        }

        slots = live;
        return true;
    }
}
