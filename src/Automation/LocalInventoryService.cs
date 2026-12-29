using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Inventory;

namespace StockMate.Automation;

internal sealed class LocalInventoryService(
    IFramework framework,
    IClientState client,
    IPlayerState player,
    ICondition condition,
    IGameGui gui,
    InventoryScanService inventory,
    Func<bool> otherRunning,
    IPluginLog log) : IDisposable
{
    // 任务 #66698「可靠的搭档」的 REWARD0，同时解锁陆行鸟鞍囊。
    private const uint CompanionUnlockLink = 18;
    private LocalInventoryRequest? request;
    private DateTime session;
    private bool failed;
    private long nextReadMs;

    internal bool IsRunning => this.request != null;

    internal string Ensure()
    {
        if (this.request is { } active)
        {
            this.Advance();
            if (this.request != null)
            {
                return "Pending";
            }

            if (!active.CancelledByCaller && this.session == inventory.SessionStartedAtUtc)
            {
                return this.TakeResult();
            }
        }

        if (this.failed && this.session == inventory.SessionStartedAtUtc)
        {
            return this.TakeResult();
        }

        if (!inventory.IsCurrentCharacterReady || otherRunning() || !inventory.TryCapturePlayerBag()
            || InventoryScanService.TryGetPremiumSaddleBagAvailability() is not { } premium
            || IsUnlocked() is not { } unlocked)
        {
            return "Busy";
        }

        if (!unlocked)
        {
            return "Unavailable";
        }

        if (inventory.TryCaptureSaddleBags(premium, allowCache: true))
        {
            return "Ready";
        }

        if (this.Blocked() || RetainerAddonHelper.IsAnySaddleBagOpen(gui) || RetainerAddonHelper.IsSaddleBagAgentActive())
        {
            return "Busy";
        }

        if (!RetainerAddonHelper.TryShowSaddleBag())
        {
            return "Failed";
        }

        var now = Environment.TickCount64;
        this.session = inventory.SessionStartedAtUtc;
        this.request = new LocalInventoryRequest(player.ContentId, client.TerritoryType, now);
        this.nextReadMs = now + 250;
        framework.Update += this.OnUpdate;
        return "Pending";
    }

    internal void Cancel()
    {
        this.failed = false;
        this.request?.Cancel(Environment.TickCount64);
        this.Advance();
    }

    public void Dispose()
    {
        framework.Update -= this.OnUpdate;
        if (this.request != null && framework.IsInFrameworkUpdateThread)
        {
            this.Cancel();
        }

        this.request = null;
    }

    private static unsafe bool? IsUnlocked()
    {
        var ui = UIState.Instance();
        return ui == null ? null : ui->IsUnlockLinkUnlocked(CompanionUnlockLink);
    }

    private string TakeResult()
    {
        var result = this.failed ? "Failed" : "Ready";
        this.failed = false;
        return result;
    }

    private bool Blocked() =>
        AutomationGuards.IsZoningOrInCombat(condition)
        || condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95]
        || condition[ConditionFlag.Occupied] || condition[ConditionFlag.OccupiedInEvent]
        || condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.OccupiedSummoningBell]
        || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]
        || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gui);

    private void OnUpdate(IFramework _)
    {
        try
        {
            this.Advance();
        }
        catch (Exception ex)
        {
            this.Finish(false);
            log.Error(ex, "[StockMate] 刷新陆行鸟鞍囊时出现异常。");
        }
    }

    private void Advance()
    {
        if (this.request is not { } active)
        {
            return;
        }

        if (!inventory.IsCurrentCharacterReady || this.session != inventory.SessionStartedAtUtc)
        {
            this.Finish(false);
            return;
        }

        var now = Environment.TickCount64;
        var window = this.GetWindow(out var canHide);
        var captured = false;
        if (active.Capturing && window != default && now >= this.nextReadMs)
        {
            this.nextReadMs = now + 150;
            captured = InventoryScanService.TryGetPremiumSaddleBagAvailability() is { } premium
                && inventory.TryCaptureSaddleBags(premium, allowCache: false)
                && inventory.TryCapturePlayerBag();
        }

        var action = active.Step(now, player.ContentId, client.TerritoryType, window,
            RetainerAddonHelper.IsSaddleBagAgentActive(), captured, canHide && !InventoryScanService.HasPendingInventoryOperations());
        switch (action)
        {
            case LocalInventoryAction.Hide:
                if (!RetainerAddonHelper.TryHideSaddleBag())
                {
                    this.Finish(false);
                }

                break;
            case LocalInventoryAction.Failed:
            case LocalInventoryAction.Ready:
                this.Finish(action == LocalInventoryAction.Ready);
                break;
        }
    }

    private unsafe SaddleBagWindow GetWindow(out bool canHide)
    {
        var ptr = gui.GetAddonByName(RetainerAddonHelper.InventoryBuddyAddon, 1);
        if (ptr.IsNull || !ptr.IsVisible)
        {
            ptr = gui.GetAddonByName(RetainerAddonHelper.InventoryBuddy2Addon, 1);
        }

        var visible = !ptr.IsNull && ptr.IsVisible;
        canHide = !visible || ((AtkUnitBase*)ptr.Address)->NumBlockingAddons == 0;
        return visible ? new SaddleBagWindow(ptr.Address, ptr.Id) : default;
    }

    private void Finish(bool success)
    {
        framework.Update -= this.OnUpdate;
        this.failed = !success && this.request is { CancelledByCaller: false };
        this.request = null;
    }
}
