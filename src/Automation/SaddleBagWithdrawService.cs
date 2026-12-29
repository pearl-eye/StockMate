using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum SaddleBagWithdrawStatus { Idle = 0, Running = 1, Completed = 2, Stopped = 3, Aborted = 4 }

/// <summary>
/// 陆行鸟鞍囊提取状态机：自动打开普通或高级陆行鸟鞍囊，按品质要求整组移入玩家背包，结束后关闭鞍囊窗口。
/// </summary>
public sealed class SaddleBagWithdrawService : IDisposable
{
    private enum Phase { Idle, ClosingBell, OpeningSaddleBag, Moving, Verifying, ClosingSaddleBag }

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly Func<bool> isOtherTaskRunning;
    private readonly BellInteractService? bellInteract;
    private readonly RetainerNavigationDriver navigation;
    private readonly AutomationTaskLog taskLog = new();
    private readonly Queue<SaddleBagWithdrawTask> work = new();
    private readonly Dictionary<(uint ItemId, bool RequireHq), int> remaining = new();

    private ActiveSlotMove<SaddleBagWithdrawTask, Phase>? pending;
    private SaddleBagWindowGate? gate;
    private Phase phase;
    private DateTime entered;
    private DateTime lastMove;
    private DateTime bellLost;
    private ulong owner;
    private uint startZone;
    private int pulled;
    private int processed;
    private int emptySlotReserve = 2;
    private bool includePremium;
    private bool closingActiveRetainer;
    private bool disposed;
    private string label = string.Empty;

    public SaddleBagWithdrawService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
        Func<bool> isOtherTaskRunning,
        BellInteractService? bellInteract = null)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.condition = condition;
        this.clientState = clientState;
        this.playerState = playerState;
        this.chatGui = chatGui;
        this.log = log;
        this.inventory = inventory;
        this.isOtherTaskRunning = isOtherTaskRunning;
        this.bellInteract = bellInteract;
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.PreferName);
        this.framework.Update += this.OnUpdate;
    }

    public SaddleBagWithdrawStatus Status { get; private set; }
    public bool IsRunning => this.Status == SaddleBagWithdrawStatus.Running;
    public int CompletedMoves { get; private set; }
    public int TotalPlannedMoves { get; private set; }
    public string CurrentStepDescription { get; private set; } = "空闲";
    public string LastSummaryMessage { get; private set; } = "暂无从陆行鸟鞍囊提取物品的记录。";
    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;
    public IReadOnlyList<string> SkippedDetails => this.taskLog.SkippedDetails;

    public bool CanStart(IReadOnlyList<SaddleBagWithdrawTask> tasks, out string reason, int emptySlotReserve = 2)
    {
        var reserve = Math.Max(1, emptySlotReserve);
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning, this.isOtherTaskRunning, out reason))
        {
            return false;
        }

        if (this.disposed)
        {
            reason = "陆行鸟鞍囊提取功能已关闭。";
        }
        else if (tasks.Count == 0)
        {
            reason = "陆行鸟鞍囊中没有可提取的物品。";
        }
        else if (tasks.Any(t => t.Scope is not (InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
                     || t.ItemId <= 19 || t.QuantityNeeded <= 0 || t.StackSize == 0))
        {
            reason = "提取清单有误，请刷新库存。";
        }
        else if (AutomationGuards.GetLivePlayerBagEmptySlots(this.clientState, this.playerState) < reserve)
        {
            reason = $"请在背包中至少留出 {reserve} 格空位。";
        }

        return reason.Length == 0;
    }

    public bool TryStart(
        string taskLabel,
        IReadOnlyList<SaddleBagWithdrawTask> tasks,
        out string message,
        int emptySlotReserve = 2)
    {
        var reserve = Math.Max(1, emptySlotReserve);
        if (!this.CanStart(tasks, out message, reserve))
        {
            return false;
        }

        this.label = string.IsNullOrWhiteSpace(taskLabel) ? "陆行鸟鞍囊提取" : taskLabel.Trim();
        this.owner = this.playerState.ContentId;
        this.startZone = this.clientState.TerritoryType;
        this.emptySlotReserve = reserve;
        this.includePremium = tasks.Any(static t => t.Scope == InventoryScope.PremiumSaddleBag);
        this.work.Clear();
        this.remaining.Clear();
        foreach (var task in tasks)
        {
            this.work.Enqueue(task);
            var key = (task.ItemId, task.RequireHq);
            this.remaining[key] = (int)Math.Min((long)this.remaining.GetValueOrDefault(key) + task.QuantityNeeded, int.MaxValue);
        }

        this.taskLog.RecentLogs.Clear();
        this.taskLog.SkippedDetails.Clear();
        this.TotalPlannedMoves = tasks.Count;
        this.CompletedMoves = 0;
        this.processed = 0;
        this.pulled = 0;
        this.pending = null;
        this.gate = null;
        this.closingActiveRetainer = false;
        this.lastMove = default;
        this.bellLost = default;

        var now = DateTime.UtcNow;
        this.Status = SaddleBagWithdrawStatus.Running;
        if (this.IsBellSessionPresent())
        {
            this.Enter(Phase.ClosingBell, now, "正在退出传唤铃界面，准备打开陆行鸟鞍囊");
        }
        else
        {
            this.BeginGate(SaddleBagTarget.OpenSaddleBag, now);
        }

        message = $"{this.label}：{this.CurrentStepDescription}";
        this.taskLog.AppendLog(message);
        return true;
    }

    public void Stop()
    {
        if (this.phase != Phase.Idle)
        {
            this.Finish(SaddleBagWithdrawStatus.Stopped, "已停止从陆行鸟鞍囊提取物品。");
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.framework.Update -= this.OnUpdate;
        this.Stop();
    }

    private bool IsBellSessionPresent() =>
        this.navigation.IsBellInterfaceAvailable()
        || this.bellInteract?.IsBellEngaged == true
        || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
        || this.condition[ConditionFlag.OccupiedSummoningBell];

    private void Enter(Phase next, DateTime now, string description)
    {
        this.phase = next;
        this.entered = now;
        this.CurrentStepDescription = description;
    }

    private void BeginGate(SaddleBagTarget target, DateTime now)
    {
        this.gate = new SaddleBagWindowGate(target, this.owner, this.startZone, Environment.TickCount64);
        this.Enter(target == SaddleBagTarget.OpenSaddleBag ? Phase.OpeningSaddleBag : Phase.ClosingSaddleBag,
            now, this.gate.StatusDescription);
    }

    private void OnUpdate(IFramework _)
    {
        if (this.phase == Phase.Idle)
        {
            return;
        }

        try
        {
            this.Tick(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 陆行鸟鞍囊提取异常");
            this.Abort("从陆行鸟鞍囊提取物品时出错，请核对背包和鞍囊库存。");
        }
    }

    private void Tick(DateTime now)
    {
        var useStepTimeout = this.phase is Phase.Moving or Phase.Verifying;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.owner, now, this.entered, ref this.bellLost,
                requireBell: false, checkTimeout: useStepTimeout, this.CurrentStepDescription, out var reason))
        {
            this.Abort(reason);
            return;
        }

        if (this.clientState.TerritoryType != this.startZone)
        {
            this.Abort("场景已切换，已停止从陆行鸟鞍囊提取物品。");
            return;
        }

        if (this.isOtherTaskRunning())
        {
            this.Abort("其他自动任务正在进行，已停止从陆行鸟鞍囊提取物品。");
            return;
        }

        if (this.phase is Phase.Moving or Phase.Verifying
            && !RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
        {
            this.Abort("陆行鸟鞍囊已关闭，已停止从陆行鸟鞍囊提取物品。");
            return;
        }

        switch (this.phase)
        {
            case Phase.ClosingBell:
                this.TickClosingBell(now);
                return;
            case Phase.OpeningSaddleBag:
            case Phase.ClosingSaddleBag:
                this.TickGate(now);
                return;
            case Phase.Verifying:
                this.Verify(now);
                return;
            case Phase.Moving:
                if (RetainerAddonHelper.HasPendingInventoryOperations())
                {
                    return;
                }

                if ((now - this.lastMove).TotalSeconds >= AutomationTimings.MoveCooldownSeconds)
                {
                    this.MoveNext(now);
                }
                return;
        }
    }

    private unsafe void TickClosingBell(DateTime now)
    {
        if ((now - this.entered).TotalSeconds >= 15)
        {
            this.Abort("退出传唤铃界面超时，请手动关闭后重试。");
            return;
        }

        if (!this.IsBellSessionPresent())
        {
            this.BeginGate(SaddleBagTarget.OpenSaddleBag, now);
            return;
        }

        if (RetainerAddonHelper.HasPendingInventoryOperations()
            || !this.navigation.CanFireAction(now)
            || RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out _))
        {
            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon);
            this.navigation.LastActionAtUtc = now;
        }
        else if (this.closingActiveRetainer
            || this.navigation.IsBellInterfaceAvailable()
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon))
        {
            if (!this.closingActiveRetainer)
            {
                this.navigation.BeginClose("当前雇员", now);
                this.closingActiveRetainer = true;
            }

            this.navigation.TickClose(now, out var step);
            this.CurrentStepDescription = step;
        }
    }

    private unsafe void TickGate(DateTime now)
    {
        var currentGate = this.gate!;
        var blocked = RetainerAddonHelper.HasPendingInventoryOperations()
            || !this.navigation.CanFireAction(now)
            || RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out _);
        var visible = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);
        var active = RetainerAddonHelper.IsSaddleBagAgentActive();
        var bellOpen = this.IsBellSessionPresent();
        var loaded = currentGate.IsOpenTarget && !bellOpen && visible && active && !blocked
            && RetainerAddonHelper.AreSaddleBagContainersLoaded(this.includePremium);
        var action = currentGate.Step(Environment.TickCount64, this.playerState.ContentId, this.clientState.TerritoryType,
            bellOpen, visible, active, loaded, blocked, out var error);
        if (error.Length > 0)
        {
            this.Abort(error);
            return;
        }

        switch (action)
        {
            case SaddleBagGateAction.ShowSaddleBag:
            case SaddleBagGateAction.HideSaddleBag:
                var ok = currentGate.IsOpenTarget
                    ? RetainerAddonHelper.TryShowSaddleBag()
                    : RetainerAddonHelper.TryHideSaddleBag();
                if (!ok)
                {
                    this.Abort(currentGate.IsOpenTarget ? "无法打开陆行鸟鞍囊，请稍后重试。" : "无法关闭陆行鸟鞍囊，请手动关闭后重试。");
                    return;
                }

                this.navigation.LastActionAtUtc = now;
                break;
            case SaddleBagGateAction.Ready:
                this.gate = null;
                if (currentGate.IsOpenTarget)
                {
                    this.Enter(Phase.Moving, now, "正在从陆行鸟鞍囊提取物品");
                }
                else
                {
                    this.inventory.RequestImmediateRefresh();
                    this.Finish(SaddleBagWithdrawStatus.Completed,
                        $"陆行鸟鞍囊提取结束，已移动 {this.CompletedMoves} 次，跳过 {this.SkippedDetails.Count} 项。");
                }
                break;
        }
    }

    private void MoveNext(DateTime now)
    {
        if (!this.work.TryPeek(out var task))
        {
            this.inventory.TryRefreshPlayerAndSaddleBagsNow();
            this.BeginGate(SaddleBagTarget.CloseSaddleBag, now);
            return;
        }

        var key = (task.ItemId, task.RequireHq);
        if (this.pulled >= task.QuantityNeeded || this.remaining[key] == 0)
        {
            this.processed++;
            this.Advance(now);
            return;
        }

        var empty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out var bagReady);
        RetainerAddonHelper.CountEmptySlotsInScope(task.Scope, out var saddleReady);
        if (!bagReady || !saddleReady)
        {
            this.CurrentStepDescription = "正在等待背包和陆行鸟鞍囊加载";
            return;
        }

        if (empty < this.emptySlotReserve)
        {
            this.Abort($"背包空位不足（至少需要保留 {this.emptySlotReserve} 格），已停止提取。");
            return;
        }

        var scopeLabel = task.Scope == InventoryScope.PremiumSaddleBag ? "高级陆行鸟鞍囊" : "陆行鸟鞍囊";
        var blocked = false;
        var qualities = task.RequireHq ? new[] { true } : new[] { false, true };
        foreach (var hq in qualities)
        {
            if (RetainerAddonHelper.FindLiveItemSlots(task.Scope, task.ItemId, hq).Count == 0)
            {
                continue;
            }

            if (SlotTransferExecutor.TryLaunch(task, Phase.Moving, task.ItemId, hq, task.StackSize,
                    task.ItemName, task.Scope, scopeLabel, InventoryScope.PlayerBag, "背包",
                    partialSrcOnly: false, maxTransferQuantity: int.MaxValue, emptySlotReserve: this.emptySlotReserve,
                    excludedDstSlots: null, excludedSrcSlots: null, out this.pending, out var space))
            {
                this.Enter(Phase.Verifying, now, $"正在确认是否已取出 {task.ItemName}");
                return;
            }

            if (!space)
            {
                this.Abort($"无法取出 {task.ItemName}，请核对背包和陆行鸟鞍囊库存。");
                return;
            }

            blocked = true;
        }

        var missingReason = task.RequireHq ? $"{scopeLabel}中的高品质物品不足" : $"{scopeLabel}中的物品不足";
        this.Skip(task, blocked ? $"背包需要保留 {this.emptySlotReserve} 格空位" : missingReason);
        this.Advance(now);
    }

    private void Verify(DateTime now)
    {
        var move = this.pending!;
        var id = move.Item.ItemId;
        var key = (id, move.Item.RequireHq);
        if (!SlotTransferExecutor.TryVerifyActiveMove(move, id, now - this.entered, waitForPending: true,
                out var timedOut, out _, out var moved))
        {
            if (timedOut)
            {
                this.Abort("移动结果确认超时，请核对背包和陆行鸟鞍囊库存。");
            }

            return;
        }

        this.pulled += moved;
        this.remaining[key] = Math.Max(0, this.remaining[key] - moved);
        this.CompletedMoves++;
        if (this.pulled < move.Item.QuantityNeeded && this.remaining[key] > 0)
        {
            this.TotalPlannedMoves++;
            this.processed++;
        }

        this.taskLog.AppendLog($"{move.Description}，实际取出 {moved} 个");
        this.pending = null;
        this.lastMove = now;
        this.Enter(Phase.Moving, now, "正在检查下一项陆行鸟鞍囊物品");
    }

    private void Advance(DateTime now)
    {
        this.work.Dequeue();
        this.pulled = 0;
        this.Enter(Phase.Moving, now, "正在检查下一项陆行鸟鞍囊物品");
    }

    private void Skip(SaddleBagWithdrawTask task, string reason)
    {
        this.processed++;
        var scopeLabel = task.Scope == InventoryScope.PremiumSaddleBag ? "高级陆行鸟鞍囊" : "陆行鸟鞍囊";
        this.taskLog.RecordSkipped($"{scopeLabel} / {task.ItemName}：{reason}");
    }

    private void Abort(string reason) => this.Finish(SaddleBagWithdrawStatus.Aborted, reason);

    private void Finish(SaddleBagWithdrawStatus status, string reason)
    {
        this.phase = Phase.Idle;
        this.gate = null;
        this.pending = null;
        this.Status = status;
        this.CurrentStepDescription = reason;
        this.LastSummaryMessage = $"{this.label}：{reason}";
        this.taskLog.AppendLog(this.LastSummaryMessage);
        if (!this.disposed)
        {
            this.inventory.RequestImmediateRefresh();
            this.chatGui.Print($"[StockMate] {this.LastSummaryMessage}");
        }
    }
}
