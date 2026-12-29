using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using StockMate.Inventory;

namespace StockMate.Automation;

internal sealed partial class OrganizationWindows
{
    internal OrganizationWindows(
        IGameGui gui, ICondition condition, IClientState client,
        IPlayerState player, InventoryScanService inventory, RetainerNavigationDriver navigation,
        BellInteractService bell, IPluginLog log)
        : this(new Runtime(gui, condition, client, player, inventory, navigation, bell, log))
    {
    }

    private sealed class Runtime(
        IGameGui gui, ICondition condition, IClientState client, IPlayerState player,
        InventoryScanService inventory, RetainerNavigationDriver navigation,
        BellInteractService bell, IPluginLog log) : IOrganizationWindowRuntime
    {
        public LocalInventorySession Session => inventory.IsCurrentCharacterReady
            ? new(player.ContentId, client.TerritoryType, inventory.SessionStartedAtUtc) : default;

        public string BlockReason
        {
            get
            {
                if (AutomationGuards.IsZoningOrInCombat(condition))
                {
                    return "正在战斗、切换地图或退出游戏。";
                }

                if (client.IsGPosing || client.IsPvP || gui.GameUiHidden
                    || condition.Any(ConditionFlag.Unconscious, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
                        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.TradeOpen, ConditionFlag.Crafting,
                        ConditionFlag.Gathering, ConditionFlag.Fishing, ConditionFlag.MeldingMateria, ConditionFlag.Casting,
                        ConditionFlag.MountOrOrnamentTransition, ConditionFlag.Performing,
                        ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56, ConditionFlag.BoundByDuty95))
                {
                    return "当前无法操作库存，请结束其他操作后重试。";
                }

                if ((!this.BellOpen && !bell.IsPending
                        && (RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.SelectStringAddon)
                            || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.TalkAddon)))
                    || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.ContextMenuAddon)
                    || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.SelectYesnoAddon)
                    || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.RetainerSellAddon)
                    || RetainerAddonHelper.IsAddonVisible(gui, "RetainerTaskAsk")
                    || RetainerAddonHelper.IsAddonVisible(gui, "RetainerTaskResult"))
                {
                    return "检测到其他操作，请关闭弹窗后重试。";
                }

                return string.Empty;
            }
        }

        public bool Unlocked => LocalInventoryRuntime.IsSaddleBagUnlocked() == true;
        public bool Premium => InventoryScanService.IsPremiumSaddleBagAvailable();
        public bool AutoBell => bell.AutoOpenEnabled;
        public bool BellOpen => bell.IsBellEngaged || navigation.IsBellInterfaceAvailable()
            || (inventory.ActiveRetainerId != 0 && RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.TalkAddon));
        public bool BellPending => bell.IsPending;
        public bool BellInteractionSent => bell.OrganizationInteractionSent;
        public bool BellCoolingDown => bell.IsCoolingDown;
        public string BellMessage => bell.StatusMessage;
        public ulong ActiveRetainer => inventory.ActiveRetainerId;
        public InventoryWindowState Saddle => RetainerAddonHelper.GetInventoryWindow(gui, true);
        public InventoryWindowState Bag => RetainerAddonHelper.GetInventoryWindow(gui, false);
        public bool CanShowSaddle => RetainerAddonHelper.CanShowSaddleBag();

        public unsafe InventoryWindow List =>
            RetainerAddonHelper.TryGetReadyAddon(gui, RetainerAddonHelper.RetainerListAddon, out var list)
            && list->NumBlockingAddons == 0
            && !RetainerAddonHelper.IsAnyRetainerInventoryOpen(gui)
            && !RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.SelectStringAddon)
            && !RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.TalkAddon)
                ? new((nint)list, list->Id) : default;

        public bool CanAct(DateTime now) =>
            navigation.CanFireAction(now) && !RetainerAddonHelper.HasPendingInventoryOperations();

        public nint FindBell(nint required, bool preview) => bell.FindReachableBell(required, preview);

        public bool StartBell(nint address, bool resume, out string reason) =>
            bell.TryOpenForOrganization(address, resume, out reason);

        public void StopBell() => bell.Stop();

        public bool ReturnToList(ulong id, DateTime now, bool begin, out string error)
        {
            error = string.Empty;
            if (begin && !navigation.BeginScanClose(id, "当前雇员", now))
            {
                error = "当前雇员窗口无法安全关闭，请返回列表后重试。";
                return false;
            }

            var done = navigation.TickRestockClose(now, out var conflict);
            if (conflict)
            {
                error = "雇员界面已切换，已停止整理。";
            }

            return done;
        }

        public void CloseList(DateTime now)
        {
            RetainerAddonHelper.TryCloseAddon(gui, RetainerAddonHelper.RetainerListAddon);
            navigation.LastActionAtUtc = now;
        }

        public bool SetSaddleOpen(bool open, DateTime now)
        {
            navigation.LastActionAtUtc = now;
            return open ? RetainerAddonHelper.TryShowSaddleBag() : RetainerAddonHelper.TryHideSaddleBag();
        }

        public bool ReadSaddle(bool premium) => inventory.TryCaptureSaddleBags(premium, allowCache: false);

        public bool RestoreTab(bool saddle, InventoryWindow original, InventoryWindow current) =>
            saddle ? RetainerAddonHelper.TryRestoreSaddleBagTab(gui, original, current)
                : RetainerAddonHelper.TryRestorePlayerBagTab(gui, original, current);

        public bool ShowBag() => RetainerAddonHelper.TryShowPlayerBag(gui, log);
    }
}
