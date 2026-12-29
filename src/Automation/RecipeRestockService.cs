using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum RecipeRestockStatus { Idle = 0, Running = 1, Completed = 2, Stopped = 3, Aborted = 4 }

public sealed class RecipeRestockService : IDisposable
{
    private const double OpenTimeoutSeconds = 30;

    private enum Phase { Idle, OpeningBell, Preparing, Opening, Moving, Verifying, Settling, Closing, ReleasingBell }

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
    private readonly Func<bool>? isAutoBellEnabled;
    private readonly RetainerNavigationDriver navigation;
    private readonly AutomationTaskLog taskLog = new();
    private readonly Queue<AutoScanRetainerTarget> visits = new();
    private readonly Queue<RecipeWithdrawTask> work = new();
    private readonly Dictionary<(uint ItemId, bool RequireHq), int> remaining = new();
    private RecipeWithdrawTask[] plan = [];
    private ActiveSlotMove<RecipeWithdrawTask, Phase>? pending;
    private Phase phase;
    private DateTime entered;
    private DateTime bellLost;
    private DateTime lastMove;
    private ulong owner;
    private int pulled;
    private int processed;
    private int currentEmptySlotReserve = 1;
    private bool disposed;
    private bool previousSuspension;
    private RestockWindow initialWindow;
    private bool ipcRestock;
    private bool openedBell;

    private string recipe = string.Empty;

    public RecipeRestockService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
        Func<bool> isOtherTaskRunning,
        BellInteractService? bellInteract = null,
        Func<bool>? isAutoBellEnabled = null)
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
        this.isAutoBellEnabled = isAutoBellEnabled;
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.PreferName);
        framework.Update += this.OnUpdate;
    }

    public RecipeRestockStatus Status { get; private set; }
    public bool IsRunning => this.Status == RecipeRestockStatus.Running;
    internal bool IsOpeningBell => this.phase == Phase.OpeningBell;
    public int CompletedMoves { get; private set; }
    public int TotalPlannedMoves { get; private set; }
    public float Progress => this.TotalPlannedMoves == 0 ? 0 : (float)this.processed / this.TotalPlannedMoves;
    public string CurrentStepDescription { get; private set; } = "空闲";
    public string LastSummaryMessage { get; private set; } = "暂无从雇员仓库提取材料的记录。";
    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;
    public IReadOnlyList<string> SkippedDetails => this.taskLog.SkippedDetails;

    public bool CanStart(
        IReadOnlyList<RecipeWithdrawTask> tasks,
        out string reason,
        bool forceAutoBell = false,
        int emptySlotReserve = 1)
    {
        var reserve = Math.Max(1, emptySlotReserve);
        if (!AutomationGuards.CheckCommonStartPreconditions(this.clientState, this.playerState, this.inventory,
                this.condition, this.IsRunning || this.IsOpeningBell, this.isOtherTaskRunning, out reason))
            return false;

        if (this.disposed)
            reason = "提取材料的功能已关闭。";
        else if (tasks.Count == 0)
            reason = "雇员仓库中没有可提取的材料。";
        else if (tasks.Any(t => t.ItemId <= 19 || t.QuantityNeeded <= 0 || t.StackSize == 0
                     || string.IsNullOrWhiteSpace(t.RetainerKey)))
            reason = "材料清单有误，请刷新库存。";
        else if (AutomationGuards.GetLivePlayerBagEmptySlots(this.clientState, this.playerState) < reserve)
            reason = $"请在背包中至少留出 {reserve} 格空位。";
        else if (!this.BellAvailable()
                 && (this.bellInteract == null || (!forceAutoBell && this.isAutoBellEnabled?.Invoke() != true)))
            reason = "请先打开传唤铃的雇员列表或雇员仓库。";
        return reason.Length == 0;
    }

    public bool TryStart(
        string recipeName,
        IReadOnlyList<RecipeWithdrawTask> tasks,
        out string message,
        bool forceAutoBell = false,
        int emptySlotReserve = 1)
    {
        var reserve = Math.Max(1, emptySlotReserve);
        if (!this.CanStart(tasks, out message, forceAutoBell, reserve))
            return false;

        var openBell = !this.BellAvailable();
        if (openBell && !this.bellInteract!.TryStartAutoOpen(out message, overrideEnabled: forceAutoBell))
            return false;

        this.recipe = recipeName;
        this.ipcRestock = forceAutoBell;
        this.openedBell = false;
        this.initialWindow = !forceAutoBell && !openBell ? this.navigation.CurrentRestockWindow() : default;
        this.owner = this.playerState.ContentId;
        this.plan = tasks.ToArray();
        this.currentEmptySlotReserve = reserve;
        this.visits.Clear();
        this.work.Clear();
        this.remaining.Clear();
        foreach (var task in this.plan)
        {
            var key = (task.ItemId, task.RequireHq);
            this.remaining[key] = (int)Math.Min((long)this.remaining.GetValueOrDefault(key) + task.QuantityNeeded, int.MaxValue);
        }
        this.taskLog.RecentLogs.Clear();
        this.taskLog.SkippedDetails.Clear();
        this.TotalPlannedMoves = tasks.Count;
        this.processed = this.CompletedMoves = this.pulled = 0;
        this.bellLost = this.lastMove = default;
        this.pending = null;
        var now = DateTime.UtcNow;
        if (openBell)
        {
            // BellInteract checks all other services on each tick and owns the automation lock until engaged.
            this.Status = RecipeRestockStatus.Idle;
            this.Enter(Phase.OpeningBell, now, "正在寻找并打开传唤铃");
        }
        else
            this.BeginPreparation(now);
        message = $"{recipeName}：{this.CurrentStepDescription}";
        this.taskLog.AppendLog(message);
        return true;
    }

    public void Stop()
    {
        if (this.phase != Phase.Idle)
            this.Finish(RecipeRestockStatus.Stopped, "已停止提取材料。");
    }

    public void Dispose()
    {
        if (this.disposed)
            return;
        this.disposed = true;
        this.framework.Update -= this.OnUpdate;
        this.Stop();
    }

    private void Enter(Phase next, DateTime now, string description)
    {
        this.phase = next;
        this.entered = now;
        this.CurrentStepDescription = description;
    }

    private bool BellAvailable() => this.navigation.IsBellInterfaceAvailable() || this.bellInteract?.IsBellEngaged == true;

    private void BeginPreparation(DateTime now)
    {
        this.Status = RecipeRestockStatus.Running;
        this.previousSuspension = this.inventory.SuspendPassiveRetainerScan;
        this.inventory.SuspendPassiveRetainerScan = true;
        this.Enter(Phase.Preparing, now, "正在核对雇员名单");
    }

    private void OnUpdate(IFramework _)
    {
        if (this.phase == Phase.Idle)
            return;
        try
        {
            this.Tick(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 制作笔记取料异常");
            this.Abort("提取材料时出错，请核对背包和雇员库存。");
        }
    }

    private void Tick(DateTime now)
    {
        var bellWasLost = this.bellLost != default;
        if (!AutomationGuards.CheckCommonRuntimeSafety(this.clientState, this.playerState, this.condition,
                this.gameGui, this.owner, now, this.entered, ref this.bellLost, !this.IsOpeningBell && this.phase != Phase.ReleasingBell,
                !this.IsOpeningBell && this.phase != Phase.Opening, this.CurrentStepDescription, out var reason,
                allowDialogueOnly: false))
        {
            this.Abort(reason);
            return;
        }

        if (this.IsOpeningBell)
        {
            var bell = this.bellInteract!;
            // 仅记录由本次 IPC 取料实际发起的交互，玩家在查找期间打开传唤铃时保留列表。
            if (this.ipcRestock && bell.Phase == BellPhase.Opening)
                this.openedBell = true;
            this.CurrentStepDescription = bell.StatusMessage;
            if (bell.Phase is BellPhase.Stopped or BellPhase.Idle || (now - this.entered).TotalSeconds > 55)
                this.Abort($"未能打开传唤铃。{bell.StatusMessage}");
            else if (!bell.IsPending && this.isOtherTaskRunning())
                this.Abort("其他自动任务已启动，已取消提取材料。");
            else if (!bell.IsPending && this.BellAvailable())
                this.BeginPreparation(now);
            return;
        }

        if (this.isOtherTaskRunning())
        {
            this.Abort("其他自动任务正在进行，已停止提取材料。");
            return;
        }

        if (this.phase == Phase.ReleasingBell)
        {
            this.ReleaseBell(now);
            return;
        }
        if (this.bellLost != default)
            this.openedBell = false;
        if (this.bellLost != default && this.phase is Phase.Preparing or Phase.Opening)
        {
            this.initialWindow = default;
            this.navigation.WaitForRestockList();
            return;
        }

        if (this.initialWindow != default && this.navigation.CurrentRestockWindow() != this.initialWindow)
        {
            this.Abort("雇员操作冲突，开始提取时的雇员或界面已切换。");
            return;
        }

        if (this.phase == Phase.Preparing)
        {
            var live = this.inventory.GetRetainerTargetsForAutoScan();
            if (live.Count == 0)
                return;
            var active = this.inventory.ActiveRetainerId;
            foreach (var target in live.OrderByDescending(t => t.RetainerId == active).ThenBy(t => t.SortOrder))
                if (this.plan.Any(t => t.RetainerKey == target.RetainerKey))
                    this.visits.Enqueue(target);
            foreach (var task in this.plan.Where(t => !live.Any(r => r.RetainerKey == t.RetainerKey)))
                this.Skip(task, "当前角色的雇员名单中没有这名雇员");
            this.NextVisit(now);
            return;
        }

        var current = this.visits.Peek();
        if (this.phase == Phase.Opening)
        {
            // 轮转期间可能多次返回列表，同一次访问的等待期限保持不变。
            if ((now - this.entered).TotalSeconds >= OpenTimeoutSeconds)
            {
                this.Abort($"雇员操作冲突，等待 {current.Name} 的仓库超时，请在其他操作结束后重试。");
                return;
            }
            var outcome = this.navigation.TickRestockOpen(now, out var step, out var error);
            if (this.navigation.RestockWarehouseRequested)
                this.initialWindow = default;
            this.CurrentStepDescription = step;
            if (outcome == NavOpenOutcome.Ready)
                this.Enter(Phase.Moving, now, $"正在核对 {current.Name} 的仓库");
            else if (outcome is NavOpenOutcome.Unavailable or NavOpenOutcome.Failed)
                this.Abort(error);
            return;
        }

        if (this.phase == Phase.Closing)
        {
            if (this.bellLost != default)
                return;
            if (bellWasLost && !this.navigation.IsListReady())
            {
                this.Abort("雇员操作冲突，传唤铃会话已切换，请核对背包库存。");
                return;
            }
            if (this.navigation.TickRestockClose(now, out var conflict))
            {
                this.visits.Dequeue();
                this.NextVisit(now);
            }
            else if (conflict)
                this.Abort("雇员操作冲突，关闭仓库前雇员或界面已切换。");
            return;
        }

        if (!this.navigation.IsRestockWarehouseReady(current.RetainerId))
        {
            this.Abort("雇员操作冲突，雇员或仓库界面已切换，请核对背包库存。");
            return;
        }

        if (this.phase == Phase.Verifying)
        {
            this.Verify(now);
            return;
        }

        if (RetainerAddonHelper.HasPendingInventoryOperations())
            return;
        if (this.phase == Phase.Settling)
        {
            if (!AutomationGuards.CanCloseAfterMutation(this.inventory, current.RetainerId, current.Name,
                    now - this.entered, this.taskLog, this.log))
                return;
            this.navigation.BeginClose(current.Name, now);
            this.Enter(Phase.Closing, now, $"正在关闭 {current.Name} 的仓库");
            return;
        }

        if ((now - this.lastMove).TotalSeconds >= AutomationTimings.MoveCooldownSeconds)
            this.MoveNext(now, current);
    }

    private void NextVisit(DateTime now)
    {
        while (this.visits.TryPeek(out var target))
        {
            foreach (var task in this.plan.Where(t => t.RetainerKey == target.RetainerKey))
            {
                // A whole stack from an earlier visit may already cover this allocation.
                if (this.remaining[(task.ItemId, task.RequireHq)] == 0)
                    this.processed++;
                else if (!target.IsAvailable && target.RetainerId != this.inventory.ActiveRetainerId)
                    this.Skip(task, "雇员不可用");
                else
                    this.work.Enqueue(task);
            }

            if (this.work.Count == 0)
            {
                this.visits.Dequeue();
                continue;
            }
            if (this.initialWindow.RetainerId != target.RetainerId)
                this.initialWindow = default;
            this.navigation.BeginRestock(target, this.initialWindow);
            this.Enter(Phase.Opening, now, $"正在召唤雇员 {target.Name}");
            return;
        }

        if (this.openedBell && this.CompletedMoves > 0 && this.SkippedDetails.Count == 0
            && this.navigation.BeginBellRelease(now))
        {
            this.Enter(Phase.ReleasingBell, now, "正在等待雇员列表稳定后关闭传唤铃");
            return;
        }
        this.Complete();
    }

    private void ReleaseBell(DateTime now)
    {
        if (this.navigation.TickBellRelease(now, this.entered, this.BellAvailable(), out var step))
            this.Complete();
        else
            this.CurrentStepDescription = step;
    }

    private void Complete()
    {
        var hint = this.ipcRestock && this.BellAvailable() ? "请在雇员操作结束后关闭传唤铃。" : string.Empty;
        this.Finish(RecipeRestockStatus.Completed,
            $"材料提取结束，已移动 {this.CompletedMoves} 次，跳过 {this.SkippedDetails.Count} 项。{hint}");
    }

    private void MoveNext(DateTime now, AutoScanRetainerTarget target)
    {
        if (!this.work.TryPeek(out var task))
        {
            this.Enter(Phase.Settling, now, "正在刷新雇员库存");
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
        RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out var warehouseReady);
        if (!bagReady || !warehouseReady)
        {
            this.CurrentStepDescription = "正在等待背包和雇员仓库加载";
            return;
        }
        if (empty < this.currentEmptySlotReserve)
        {
            this.Abort($"背包空位不足（至少需要保留 {this.currentEmptySlotReserve} 格），已停止提取材料。");
            return;
        }

        var blocked = false;
        var qualities = task.RequireHq ? new[] { true } : new[] { false, true };
        foreach (var hq in qualities)
        {
            if (RetainerAddonHelper.FindLiveItemSlots(InventoryScope.Retainer, task.ItemId, hq).Count == 0)
                continue;
            // The executor sorts by smallest stack first and prefers an existing partial destination.
            if (SlotTransferExecutor.TryLaunch(task, Phase.Moving, task.ItemId, hq, task.StackSize,
                    task.ItemName, InventoryScope.Retainer, target.Name, InventoryScope.PlayerBag, "背包",
                    partialSrcOnly: false, maxTransferQuantity: int.MaxValue, emptySlotReserve: this.currentEmptySlotReserve,
                    excludedDstSlots: null, excludedSrcSlots: null, out this.pending, out var space))
            {
                this.Enter(Phase.Verifying, now, $"正在确认是否已取出 {task.ItemName}");
                return;
            }
            if (!space)
            {
                this.Abort($"无法取出 {task.ItemName}，请核对背包和雇员库存。");
                return;
            }
            blocked = true;
        }

        var missingReason = task.RequireHq ? "仓库中的高品质物品不足" : "仓库中的材料不足";
        this.Skip(task, blocked ? $"背包需要保留 {this.currentEmptySlotReserve} 格空位" : missingReason);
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
                this.Abort("移动结果确认超时，请核对背包和雇员库存。");
            return;
        }
        this.pulled += moved;
        this.remaining[key] = Math.Max(0, this.remaining[key] - moved);
        this.CompletedMoves++;
        if (this.pulled < move.Item.QuantityNeeded && this.remaining[key] > 0)
        {
            // Expand the estimate when the live slots require another move for this allocation.
            this.TotalPlannedMoves++;
            this.processed++;
        }
        this.taskLog.AppendLog($"{move.Description}，实际取出 {moved} 个");
        this.pending = null;
        this.lastMove = now;
        this.Enter(Phase.Moving, now, "正在核对还需要多少材料");
    }

    private void Advance(DateTime now)
    {
        this.work.Dequeue();
        this.pulled = 0;
        this.Enter(Phase.Moving, now, "正在检查下一项材料");
    }

    private void Skip(RecipeWithdrawTask task, string reason)
    {
        this.processed++;
        this.taskLog.RecordSkipped($"{task.RetainerName} / {task.ItemName}：{reason}");
    }

    private void Abort(string reason) => this.Finish(RecipeRestockStatus.Aborted, reason);

    private void Finish(RecipeRestockStatus status, string reason)
    {
        if (this.IsOpeningBell && this.bellInteract?.IsPending == true)
            this.bellInteract.Stop();
        if (this.IsRunning)
            this.inventory.SuspendPassiveRetainerScan = this.previousSuspension;
        this.phase = Phase.Idle;
        this.Status = status;
        this.CurrentStepDescription = reason;
        this.LastSummaryMessage = $"{this.recipe}：{reason}";
        this.taskLog.AppendLog(this.LastSummaryMessage);
        if (!this.disposed)
        {
            if (this.CompletedMoves > 0)
            {
                this.inventory.RequestImmediateRefresh();
            }

            this.chatGui.Print($"[StockMate] {this.LastSummaryMessage}");
        }
    }
}
