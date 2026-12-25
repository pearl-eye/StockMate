using System;
using System.Collections.Generic;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;

namespace StockMate.Automation;

public sealed class BagContextMenuService : IDisposable
{
    private readonly IContextMenu contextMenu;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;
    private readonly Plugin plugin;
    private readonly Action<uint> openUsageModalForItem;
    private readonly Action<uint> locateItemInBagView;
    private bool disposed;

    public BagContextMenuService(
        IContextMenu contextMenu,
        IClientState clientState,
        IPlayerState playerState,
        IPluginLog log,
        Plugin plugin,
        Action<uint> openUsageModalForItem,
        Action<uint> locateItemInBagView)
    {
        this.contextMenu = contextMenu;
        this.clientState = clientState;
        this.playerState = playerState;
        this.log = log;
        this.plugin = plugin;
        this.openUsageModalForItem = openUsageModalForItem;
        this.locateItemInBagView = locateItemInBagView;
        contextMenu.OnMenuOpened += this.OnMenu;
    }

    public void Dispose()
    {
        this.disposed = true;
        this.contextMenu.OnMenuOpened -= this.OnMenu;
    }

    private bool Ready => !this.disposed && this.plugin.Configuration.EnableBagContextMenu
        && !this.plugin.IsAnyAutomationRunning && this.clientState.IsLoggedIn && this.playerState.IsLoaded;

    private void OnMenu(IMenuOpenedArgs args)
    {
        if (!this.Ready || args.Target is not MenuTargetInventory { TargetItem: { } item }
            || item.IsEmpty || item.BaseItemId == 0
            || item.ContainerType is < GameInventoryType.Inventory1 or > GameInventoryType.Inventory4)
        {
            return;
        }

        var owner = this.playerState.ContentId;
        var itemId = item.BaseItemId;
        void Invoke(Action action)
        {
            if (!this.Ready || owner != this.playerState.ContentId)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex)
            {
                this.log.Error(ex, $"[StockMate] 背包菜单操作失败，物品 {itemId}");
                this.plugin.PrintNotice("背包菜单操作失败，请重新打开菜单后重试。");
            }
        }

        args.AddMenuItem(new MenuItem
        {
            UseDefaultPrefix = true,
            Name = "StockMate",
            IsSubmenu = true,
            OnClicked = click => Invoke(() =>
            {
                var isProtected = this.plugin.ManualOverrides.IsProtected(itemId);
                var label = isProtected ? "取消永久保护" : "开启永久保护";
                List<IMenuItem> choices =
                [
                    new MenuItem
                    {
                        Name = label,
                        OnClicked = _ => Invoke(() =>
                        {
                            this.plugin.ManualOverrides.SetProtected(itemId, !isProtected);
                            this.plugin.SaveConfiguration();
                            this.plugin.PrintNotice($"已{label}（物品编号 {itemId}）。");
                        }),
                    },
                    new MenuItem
                    {
                        Name = "查看材料来源与用途",
                        OnClicked = _ => Invoke(() => this.openUsageModalForItem(itemId)),
                    },
                    new MenuItem
                    {
                        Name = "在 StockMate 的【背包】中查看此物品",
                        OnClicked = _ => Invoke(() => this.locateItemInBagView(itemId)),
                    },
                ];
                click.OpenSubmenu("StockMate", choices);
            }),
        });
    }
}
