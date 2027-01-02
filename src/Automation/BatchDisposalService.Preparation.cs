using System;
using StockMate.Inventory;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class BatchDisposalService
{
    // 准备窗口不授予物品操作权限。每次打开清单仅尝试一次，待窗口就绪后才允许长按。
    private sealed record Preparation(BatchDisposalAction Action, InventoryScope Scope, string? Character,
        DateTime Session, uint Territory, DateTime Started, BellInteractService? Bell = null, long BellRequest = 0,
        bool Ready = false, string? Failure = null);

    private Preparation? preparation;

    internal bool PrepareSource(BatchDisposalAction action, InventoryScope scope, BellInteractService bell, out string reason)
    {
        try
        {
            if (this.preparation is { } current)
                return this.ObservePreparation(current, action, scope, out reason);
            if (!this.CanPrepare(action, scope, out reason)) return false;
            var attempt = new Preparation(action, scope, this.inventory.ActiveCharacterKey, this.inventory.SessionStartedAtUtc,
                this.clientState.TerritoryType, this.clock.GetUtcNow().UtcDateTime);
            this.preparation = attempt;
            if (this.SourceReady(scope, out reason))
            {
                this.preparation = attempt with { Ready = true };
                return true;
            }
            if (scope == InventoryScope.Retainer)
            {
                if (bell.IsPending || bell.IsBellEngaged || this.inventory.ActiveRetainerId != 0) return false;
                if (!bell.AutoOpenEnabled) return this.FailPreparation("自动打开传唤铃已关闭。", out reason);
                if (!bell.TryStartAutoOpen(out var error)) return this.FailPreparation(error, out reason);
                this.preparation = attempt with { Bell = bell, BellRequest = bell.RequestNumber };
                reason = bell.StatusMessage;
                return false;
            }
            var saddle = scope != InventoryScope.PlayerBag;
            var state = GetInventoryWindow(this.gameGui, saddle);
            if (state.MultipleVisible) return this.FailPreparation("同时显示多个库存窗口。", out reason);
            if (state.Visible || state.AgentActive) return false;
            var sent = saddle ? CanShowSaddleBag() && TryShowSaddleBag() : TryShowPlayerBag(this.gameGui, this.log);
            if (!sent) return this.FailPreparation("游戏未能打开来源窗口。", out reason);
            return false;
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 准备处置窗口失败。");
            return this.FailPreparation("准备处置窗口失败。", out reason);
        }
    }

    private bool ObservePreparation(Preparation current, BatchDisposalAction action, InventoryScope scope, out string reason)
    {
        if (current.Failure is { } failure) { reason = failure; return false; }
        if (current.Action != action || current.Scope != scope || !this.PreparationIsCurrent(current))
            return this.FailPreparation("窗口准备超时或运行环境已变化。", out reason);
        if (current.Bell is { } bell && !current.Ready)
        {
            if (bell.RequestNumber != current.BellRequest || !bell.AutoOpenEnabled)
                return this.FailPreparation("传唤铃请求已变化。", out reason);
            if (bell.IsPending) { reason = bell.StatusMessage; return false; }
            if (!bell.IsBellEngaged && !this.navigation.IsBellInterfaceAvailable())
                return this.FailPreparation("未能打开传唤铃。", out reason);
        }
        if (!this.CanPrepare(action, scope, out reason)) return false;
        if (!this.SourceReady(scope, out reason))
            return current.Ready ? this.FailPreparation("来源窗口已关闭或不可用。", out reason) : false;
        if (!current.Ready) this.preparation = current with { Ready = true };
        return true;
    }

    private bool CanUseSourceUi(InventoryScope scope) => !this.gameGui.GameUiHidden && this.clientState.TerritoryType != 0
        && (scope == InventoryScope.Retainer || this.inventory.ActiveRetainerId == 0
            && !this.condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell]
            && !IsAddonVisible(this.gameGui, RetainerListAddon) && !IsAnyRetainerInventoryOpen(this.gameGui)
            && !IsAddonVisible(this.gameGui, SelectStringAddon) && !IsAddonVisible(this.gameGui, TalkAddon));

    private bool PreparationIsCurrent(Preparation current) => !this.Unloading && !this.IsRunning && this.ValidCharacter
        && this.CanUseSourceUi(current.Scope) && !this.BlockedByWindow(out _)
        && this.clientState.IsLoggedIn && this.playerState.IsLoaded && !AutomationGuards.IsZoningOrInCombat(this.condition)
        && current.Character == this.inventory.ActiveCharacterKey && current.Session == this.inventory.SessionStartedAtUtc
        && current.Territory == this.clientState.TerritoryType && (current.Ready ||
            (this.clock.GetUtcNow().UtcDateTime - current.Started).TotalSeconds < AutomationTimings.StepTimeoutSeconds);

    private bool FailPreparation(string failure, out string reason)
    {
        reason = failure;
        if (this.preparation is { } current)
        {
            this.preparation = current with { Failure = failure, Bell = null };
            StopOwnedBell(current);
        }
        this.preview?.Cancel();
        return false;
    }

    private static void StopOwnedBell(Preparation? current)
    {
        if (current is { Bell: { IsPending: true } bell } && bell.RequestNumber == current.BellRequest) bell.Stop();
    }

    internal void EndPreparation()
    {
        var current = this.preparation;
        this.preparation = null;
        this.preview?.Cancel();
        StopOwnedBell(current);
    }
}
