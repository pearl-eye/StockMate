using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace StockMate.Automation;

internal static unsafe partial class RetainerAddonHelper
{
    private static readonly string[] PlayerBagLayouts = [InventoryAddon, InventoryLargeAddon, InventoryExpansionAddon];
    private static readonly string[] SaddleBagLayouts = [InventoryBuddyAddon, InventoryBuddy2Addon];

    internal static bool CanShowSaddleBag()
    {
        var agent = GetSaddleBagAgent();
        return agent != null && !agent->IsAgentActive() && agent->IsActivatable();
    }

    internal static bool TryShowPlayerBag(IGameGui gui, IPluginLog log)
    {
        var ui = UIModule.Instance();
        var agent = AgentInventory.Instance();
        if (ui == null || agent == null || gui.GameUiHidden)
        {
            log.Debug("[StockMate] 背包界面不可用或游戏界面已隐藏。");
            return false;
        }

        // 打开前再次确认三个布局均不可见，防止接管玩家刚打开的背包。
        foreach (var layout in PlayerBagLayouts)
        {
            if (IsAddonVisible(gui, layout))
            {
                log.Debug($"[StockMate] 打开背包前检测到可见窗口 {layout}，已停止操作。");
                return false;
            }
        }

        var canOpen = agent->IsActivatable();
        log.Debug($"[StockMate] 打开背包前，IsInventoryOpen={ui->IsInventoryOpen()}，IsAgentActive={agent->IsAgentActive()}，IsActivatable={canOpen}。");
        if (!canOpen)
        {
            return false;
        }

        ui->OpenInventory();
        return true;
    }

    internal static bool TryHidePlayerBag()
    {
        var ui = UIModule.Instance();
        if (ui == null || !ui->IsInventoryOpen())
        {
            return false;
        }

        ui->CloseInventory();
        return true;
    }

    internal static InventoryWindowState GetInventoryWindow(IGameGui gui, bool saddleBag)
    {
        bool active;
        bool canClose;
        if (saddleBag)
        {
            active = canClose = IsSaddleBagAgentActive();
        }
        else
        {
            var ui = UIModule.Instance();
            var agent = AgentInventory.Instance();
            canClose = ui != null && ui->IsInventoryOpen();
            active = canClose || (agent != null && agent->IsAgentActive());
        }

        var state = new InventoryWindowState(default, active, false, false);
        foreach (var layout in saddleBag ? SaddleBagLayouts : PlayerBagLayouts)
        {
            var ptr = gui.GetAddonByName(layout, 1);
            if (ptr.IsNull || !ptr.IsVisible)
            {
                continue;
            }

            if (state.Window != default)
            {
                // 布局切换期间同时可见，暂时无法确认 Agent 控制哪个窗口。
                return new InventoryWindowState(default, true, false, false, MultipleVisible: true);
            }

            var addon = (AtkUnitBase*)ptr.Address;
            var ready = IsAddonReady(addon);
            var tab = ready ? ReadInventoryTab(layout, addon) : -1;
            var window = new InventoryWindow(ptr.Address, ptr.Id, tab, layout);
            var canHide = ready && canClose && addon->NumBlockingAddons == 0;
            state = new InventoryWindowState(window, active, canHide, ready);
        }

        return state;
    }

    // 鞍囊窗口使用同一份 140 格数据。读取两类鞍囊时保留当前页签。
    private static int ReadInventoryTab(string layout, AtkUnitBase* addon) => layout switch
    {
        InventoryAddon => ((AddonInventory*)addon)->TabIndex,
        InventoryLargeAddon => ((AddonInventoryLarge*)addon)->TabIndex,
        InventoryExpansionAddon => ((AddonInventoryExpansion*)addon)->TabIndex,
        InventoryBuddyAddon => ((AddonInventoryBuddy*)addon)->TabIndex,
        _ => -1,
    };

    // 仅当跨仓整理临时退出了原有鞍囊、重新打开后页签发生变化时使用。
    internal static bool TryRestoreSaddleBagTab(IGameGui gui, InventoryWindow original, InventoryWindow current)
    {
        var state = GetInventoryWindow(gui, true);
        if (original.Layout != InventoryBuddyAddon || current.Layout != original.Layout
            || original.TabIndex is not (0 or 1) || (original.TabIndex == 1 && !StockMate.Inventory.InventoryScanService.IsPremiumSaddleBagAvailable())
            || !state.CanHide || state.Window != current)
        {
            return false;
        }

        ((AddonInventoryBuddy*)current.Address)->SetTab((byte)original.TabIndex);
        return true;
    }

    // 仅用于游戏收起鞍囊时连带关闭、随后由本次操作恢复的原背包。
    internal static bool TryRestorePlayerBagTab(IGameGui gui, InventoryWindow original, InventoryWindow current)
    {
        if (original.TabIndex < 0 || original.Layout == null || current.Layout != original.Layout
            || !TryGetReadyAddon(gui, original.Layout, out var addon)
            || (nint)addon != current.Address || addon->Id != current.Id || addon->NumBlockingAddons != 0
            || ReadInventoryTab(original.Layout, addon) != current.TabIndex)
        {
            return false;
        }

        switch (original.Layout)
        {
            case InventoryAddon:
                ((AddonInventory*)addon)->SetTab(original.TabIndex);
                break;
            case InventoryLargeAddon:
                ((AddonInventoryLarge*)addon)->SetTab(original.TabIndex);
                break;
            case InventoryExpansionAddon:
                ((AddonInventoryExpansion*)addon)->SetTab(original.TabIndex, force: false);
                break;
            default:
                return false;
        }

        return true;
    }
}
