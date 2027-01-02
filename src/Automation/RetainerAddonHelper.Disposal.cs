using System;
using System.Collections.Generic;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using StockMate.Inventory;

namespace StockMate.Automation;

internal static unsafe partial class RetainerAddonHelper
{
    internal static bool TryCloseBoundWarehouse(IGameGui gui, DisposalWindow source)
    {
        // 关闭可以同步切换布局。只向重新取得的同一实例发一次指令。
        return TryGetReadyRetainerInventoryAddon(gui, out var warehouse) && (nint)warehouse == source.Address
            && warehouse->Id == source.Id && warehouse->Close(true);
    }

    internal static bool IsRetainerMainMenu(IGameGui gui) => TryReadManagementMenu(gui, out _, out _);

    internal static bool TryOpenDisposalWarehouse(IGameGui gui) =>
        TryReadManagementMenu(gui, out var menu, out var index) && SelectStringIndex(menu, index);

    private static bool TryReadManagementMenu(IGameGui gui, out AtkUnitBase* menu, out int index)
    {
        index = -1;
        if (!TryGetReadyAddon(gui, SelectStringAddon, out menu) || menu->Id == 0) return false;
        var popup = &((AddonSelectString*)menu)->PopupMenu.PopupMenu;
        if (popup->Owner != menu || popup->EntryNames is null || popup->List is null
            || popup->EntryCount <= 0 || popup->EntryCount != popup->List->GetItemCount()) return false;
        for (var i = 0; i < popup->EntryCount; i++)
        {
            var name = popup->EntryNames[i];
            if (!name.HasValue) return false;
            var text = MemoryHelper.ReadSeStringNullTerminated((nint)name.Value).TextValue.Trim();
            if (text.Length == 0) return false;
            if (text is not ("道具管理" or "管理道具" or "管理物品" or "雇员仓库")) continue;
            if (index >= 0) return false;
            index = i;
        }
        if (index < 0) return false;
        var renderer = popup->List->GetItemRenderer(index);
        return renderer != null && renderer->IsEnabled;
    }

    internal static bool TryReadDisposalTalk(IGameGui gui, long revision, out DisposalWindow window)
    {
        window = default;
        if (!TryGetReadyAddon(gui, TalkAddon, out var talk) || talk->Id == 0) return false;
        window = new((nint)talk, talk->Id, revision);
        return true;
    }

    internal static void AdvanceTalkSafely(IGameGui gui, DisposalWindow expected, Func<bool> mayContinue)
    {
        if (TryGetReadyAddon(gui, TalkAddon, out var talk) && talk->Id == expected.Id && (nint)talk == expected.Address)
            ClickTalk(talk, gui, mayContinue);
    }

    internal static bool TryDiscardLiveSlot(DisposalCell expected, uint owner)
    {
        var manager = InventoryManager.Instance();
        var agent = AgentInventoryContext.Instance();
        if (manager is null || agent is null || owner == 0 || agent->IsAgentActive()
            || agent->BlockingAddonId != 0 || HasPendingInventoryOperations()) return false;
        var page = manager->GetInventoryContainer(expected.Container);
        if (page is null || !page->IsLoaded || page->Type != expected.Container || page->Items is null
            || expected.Slot < 0 || expected.Slot >= page->Size) return false;
        var item = manager->GetInventorySlot(expected.Container, expected.Slot);
        if (item is null || item->IsEmpty() || item->IsSymbolic || item->Container != expected.Container || item->Slot != expected.Slot
            || item->GetBaseItemId() != expected.Id || item->Quantity != expected.Quantity
            || item->IsHighQuality() != expected.Hq || item->IsCollectable() != expected.Collectable) return false;
        // 走物品上下文的游戏丢弃流程，保留客户端自身的确认要求。此调用不能证明最终结果。
        agent->DiscardItem(item, expected.Container, expected.Slot, owner);
        return true;
    }

    internal static bool InventoryContextActive()
    {
        var context = AgentInventoryContext.Instance();
        return context is null || context->IsAgentActive();
    }

    internal static bool HasDisposalPrompt(IGameGui gui)
    {
        // 连未加载完的窗口也要保留。阻塞编号只能证明游戏仍有其他交互，不能授权自动确认。
        var other = gui.GetAddonByName(SelectYesnoAddon, 2);
        if (IsAddonVisible(gui, SelectYesnoAddon) || !other.IsNull && other.IsVisible) return true;
        var agent = AgentInventoryContext.Instance();
        return agent is null || agent->BlockingAddonId != 0;
    }

    internal static bool TryGetDisposalWindow(IGameGui gui, InventoryScope scope, long revision, out DisposalWindow result)
    {
        result = default;
        if (scope == InventoryScope.Retainer)
        {
            if (IsAddonVisible(gui, InventoryRetainerAddon) == IsAddonVisible(gui, InventoryRetainerLargeAddon)
                || !TryGetReadyRetainerInventoryAddon(gui, out var warehouse) || warehouse->Id == 0) return false;
            result = new((nint)warehouse, warehouse->Id, revision);
            return true;
        }
        var saddle = scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag;
        var state = GetInventoryWindow(gui, saddle);
        if (state.MultipleVisible || !state.Visible || !state.Ready || !state.AgentActive) return false;
        result = new(state.Window.Address, state.Window.Id, revision);
        return result.Id != 0 && result.Address != 0;
    }

    internal static bool TryGetDisposalMenu(IGameGui gui, long revision, out DisposalWindow result)
    {
        result = default;
        if (!TryGetReadyAddon(gui, ContextMenuAddon, out var menu) || menu->Id == 0) return false;
        result = new((nint)menu, menu->Id, revision);
        return true;
    }

    private static bool DisposalSorting(InventoryScope scope)
    {
        var module = ItemOrderModule.Instance();
        if (module is null) return true;
        var sorter = scope switch
        {
            InventoryScope.PlayerBag => module->InventorySorter,
            InventoryScope.SaddleBag => module->SaddleBagSorter,
            InventoryScope.PremiumSaddleBag => module->PremiumSaddleBagSorter,
            InventoryScope.Retainer => module->GetActiveRetainerSorter(),
            _ => null,
        };
        return sorter is null || sorter->SortFunctionIndex != -1;
    }

    internal static bool DisposalPageLoaded(InventoryType type)
    {
        var manager = InventoryManager.Instance();
        if (manager is null) return false;
        var page = manager->GetInventoryContainer(type);
        return page != null && page->Type == type && page->Items != null && page->IsLoaded;
    }

    internal static bool TryReadDisposalStock(InventoryScope scope, out DisposalCell[] cells)
    {
        cells = [];
        var manager = InventoryManager.Instance();
        if (manager is null || HasPendingInventoryOperations()) return false;
        var data = new List<DisposalCell>();
        var complete = ReadDisposalPages(manager, scope, data);
        // 两端独立读取，缺页只阻止发送或累计，不能掩盖其他可读格位的变化。
        if (scope != InventoryScope.PlayerBag) complete &= ReadDisposalPages(manager, InventoryScope.PlayerBag, data);
        if (HasPendingInventoryOperations()) return false;
        cells = data.ToArray();
        return complete;
    }

    private static bool ReadDisposalPages(InventoryManager* manager, InventoryScope scope, List<DisposalCell> result)
    {
        if (DisposalSorting(scope)) return false;
        var start = result.Count;
        var size = scope == InventoryScope.Retainer ? OrganizationStorageKeys.RetainerMaxSlots / InventoryValidityEvaluator.RetainerPageCount
            : InventoryValidityEvaluator.LocalPageSize;
        var pages = GetScopeInventoryTypes(scope);
        if (pages.Length != InventoryValidityEvaluator.GetExpectedPageCount(scope)) return false;
        foreach (var type in pages)
        {
            var container = manager->GetInventoryContainer(type);
            if (container is null || container->Items is null || container->Type != type || !container->IsLoaded || container->Size != size)
                continue;
            for (var i = 0; i < size; i++)
            {
                var item = manager->GetInventorySlot(type, i);
                if (item is null) continue;
                if (item->IsEmpty()) result.Add(new(type, i, 0, 0, false, false));
                else if (!item->IsSymbolic && item->Container == type && item->Slot == i && item->Quantity > 0 && item->GetBaseItemId() != 0)
                    result.Add(new(type, i, item->GetBaseItemId(), item->Quantity, item->IsHighQuality(), item->IsCollectable()));
            }
        }
        if (DisposalSorting(scope))
        {
            result.RemoveRange(start, result.Count - start);
            return false;
        }
        return result.Count - start == size * pages.Length;
    }

    internal static bool TryReadSaleBalance(out DisposalMoney money)
    {
        money = default;
        var manager = InventoryManager.Instance();
        var agent = AgentRetainer.Instance();
        if (manager is null || agent is null || agent->ShopEventHandler is null || HasPendingInventoryOperations()) return false;
        var shop = agent->ShopEventHandler;
        if (IsShopTransactionPending() || shop->StartingBuy || shop->WaitingForSellConfirm || shop->UpdatingBuybackItems
            || shop->BuybackTabActive) return false;
        money = new(manager->GetGil(), manager->GetRetainerGil());
        return true;
    }
}
