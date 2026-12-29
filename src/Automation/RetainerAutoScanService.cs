using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum AutoScanStatus
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,
    Aborted = 4,
}

/// <summary>
/// 传唤铃全量自动扫描雇员状态机：
/// 支持从雇员列表直接开始或自动打开传唤铃，依次读取每个可用雇员的 7 页仓库并写入缓存，直至全部扫描完成。
/// </summary>
public sealed class RetainerAutoScanService : IDisposable
{
    private const double MenuSettleSeconds = 0.35d;
    private const double InventoryFallbackOpenSeconds = 1.6d;
    private const double CaptureFallbackGraceSeconds = 2.4d;

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly BellInteractService? bellInteract;
    private readonly AutomationTaskLog taskLog = new();
    private readonly RetainerNavigationDriver navigation;
    private bool captureAfterWarehouseOpen;
    private bool openedBell;
    private bool closingOwnedVisit;

    private List<AutoScanRetainerTarget> queue = [];
    private ScanState state = ScanState.Idle;
    private int currentIndex;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime bellEngagedAtUtc;
    private DateTime bellLostSinceUtc;

    public RetainerAutoScanService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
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
        this.bellInteract = bellInteract;
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.ActiveOnly);

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ScanState
    {
        Idle = 0,
        NavigatingToRetainer = 1,
        ScanningRetainer = 3,
        CapturingFallback = 4,
        ClosingRetainer = 5,
        OpeningBell = 6,
        ReturningToList = 7,
        ReleasingBell = 8,
    }

    public AutoScanStatus Status { get; private set; } = AutoScanStatus.Idle;

    public Func<bool>? IsOtherTaskRunning { get; set; }

    public bool IsRunning => this.Status == AutoScanStatus.Running;

    internal bool IsOpeningBell => this.state == ScanState.OpeningBell;

    public int TotalCount => this.queue.Count;

    public int CompletedCount { get; private set; }

    public int SkippedCount { get; private set; }

    public int ProcessedCount => this.CompletedCount + this.SkippedCount;

    public float Progress => this.TotalCount > 0
        ? Math.Clamp((float)this.ProcessedCount / this.TotalCount, 0f, 1f)
        : 0f;

    public string? CurrentRetainerName => this.IsRunning && this.currentIndex >= 0 && this.currentIndex < this.queue.Count
        ? this.queue[this.currentIndex].Name
        : null;

    public string? CurrentRetainerKey => this.IsRunning && this.currentIndex >= 0 && this.currentIndex < this.queue.Count
        ? this.queue[this.currentIndex].RetainerKey
        : null;

    public string CurrentStepDescription { get; private set; } = "空闲";

    public string LastSummaryMessage { get; private set; } = "暂无自动扫描雇员仓库的记录。";

    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;

    public unsafe bool CanStart(out string reason, bool forceAutoBell = false)
    {
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning || this.IsOpeningBell, this.IsOtherTaskRunning, out reason))
        {
            return false;
        }

        if (!this.navigation.IsListReady())
        {
            if (forceAutoBell && (this.bellInteract != null || this.navigation.IsBellInterfaceAvailable()))
            {
                reason = string.Empty;
                return true;
            }

            reason = "请打开传唤铃并停留在雇员列表。";
            return false;
        }

        var targets = this.inventory.GetRetainerTargetsForAutoScan();
        if (targets.Count == 0)
        {
            reason = "雇员列表加载失败，请重新打开传唤铃。";
            return false;
        }

        if (!targets.Any(static t => t.IsAvailable))
        {
            reason = "当前没有可用的雇员。";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public bool TryStartFullScan(out string message) => this.TryStartFullScan(out message, forceAutoBell: false);

    public bool TryStartFullScan(out string message, bool forceAutoBell)
    {
        if (!this.CanStart(out message, forceAutoBell))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        this.openedBell = this.closingOwnedVisit = false;
        this.queue = [];
        this.currentIndex = 0;
        this.CompletedCount = 0;
        this.SkippedCount = 0;
        this.startContentId = this.playerState.ContentId;
        this.bellEngagedAtUtc = default;
        this.bellLostSinceUtc = default;

        if (!this.navigation.IsListReady())
        {
            if (this.navigation.IsBellInterfaceAvailable())
            {
                this.Status = AutoScanStatus.Running;
                this.inventory.SuspendPassiveRetainerScan = true;
                this.navigation.BeginClose(this.inventory.ActiveRetainerName ?? "当前雇员", now);
                this.EnterState(ScanState.ReturningToList, now);
                this.CurrentStepDescription = "正在退出当前雇员界面以准备全量扫描";
                this.AppendLog(this.CurrentStepDescription);
                message = this.CurrentStepDescription;
                return true;
            }

            if (this.bellInteract is null || !this.bellInteract.TryStartAutoOpen(out message, overrideEnabled: true))
            {
                return false;
            }

            this.Status = AutoScanStatus.Idle;
            this.EnterState(ScanState.OpeningBell, now);
            this.CurrentStepDescription = "正在寻找并打开传唤铃";
            this.AppendLog(this.CurrentStepDescription);
            message = this.CurrentStepDescription;
            return true;
        }

        return this.BeginQueueFromReadyList(now, out message);
    }

    private bool BeginQueueFromReadyList(DateTime now, out string message)
    {
        var allRetainers = this.inventory.GetRetainerTargetsForAutoScan();
        var available = allRetainers.Where(static t => t.IsAvailable).ToList();
        var unavailableCount = allRetainers.Count - available.Count;
        if (available.Count == 0)
        {
            message = allRetainers.Count == 0
                ? "雇员列表加载失败，请重新打开传唤铃。"
                : "当前没有可用的雇员。";
            return false;
        }

        this.queue = available;
        this.currentIndex = 0;
        this.CompletedCount = 0;
        this.SkippedCount = 0;
        this.bellLostSinceUtc = default;
        this.Status = AutoScanStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = true;

        this.BeginScanNavigation(now, openWarehouse: false);
        this.AppendLog($"开始扫描仓库，共有 {available.Count} 名可用雇员"
            + (unavailableCount > 0 ? $"（已自动跳过 {unavailableCount} 名不可用雇员）" : string.Empty)
            + "。");
        this.CurrentStepDescription = $"准备召唤雇员（1/{available.Count}）：{available[0].Name}";
        this.log.Information($"[StockMate] 启动传唤铃全量自动扫描，共 {available.Count} 名可用雇员。");

        message = $"已开始扫描 {available.Count} 名雇员的仓库。";
        return true;
    }

    public void Stop(string reason = "已手动停止扫描。")
    {
        if (!this.IsRunning && !this.IsOpeningBell)
        {
            return;
        }

        this.Finish(AutoScanStatus.Stopped, reason, printChat: true);
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        if (this.IsOpeningBell && this.bellInteract?.IsPending == true)
        {
            this.bellInteract.Stop();
        }

        this.inventory.SuspendPassiveRetainerScan = false;
    }

    private void OnFrameworkUpdate(IFramework _) => this.Tick(DateTime.UtcNow);

    private void Tick(DateTime now)
    {
        if (!this.IsRunning && !this.IsOpeningBell)
        {
            return;
        }

        try
        {
            if (this.state == ScanState.OpeningBell)
            {
                this.TickOpeningBell(now);
                return;
            }

            if (this.CheckAbortConditions(now))
            {
                return;
            }

            switch (this.state)
            {
                case ScanState.ReturningToList:
                    if (this.navigation.TickClose(now, out var closeStep))
                    {
                        if (!this.BeginQueueFromReadyList(now, out var err))
                        {
                            this.Finish(AutoScanStatus.Aborted, err, printChat: true);
                        }
                    }
                    else
                    {
                        this.CurrentStepDescription = closeStep;
                    }
                    break;

                case ScanState.NavigatingToRetainer:
                    this.TickNavigatingToRetainer(now);
                    break;

                case ScanState.ScanningRetainer:
                    this.TickScanningRetainer(now);
                    break;

                case ScanState.CapturingFallback:
                    this.TickCapturingFallback(now);
                    break;

                case ScanState.ClosingRetainer:
                    this.TickClosingRetainer(now);
                    break;

                case ScanState.ReleasingBell:
                    if (this.navigation.TickBellRelease(now, this.stateEnteredAtUtc, this.BellAvailable(), out var step))
                        this.CompleteAll();
                    else
                        this.CurrentStepDescription = step;
                    break;
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 自动扫描雇员状态机发生异常。");
            this.Finish(AutoScanStatus.Aborted, "读取雇员库存时出错，扫描已停止。请稍后重试。", printChat: true);
        }
    }

    private void TickOpeningBell(DateTime now)
    {
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now, this.stateEnteredAtUtc, ref this.bellLostSinceUtc,
                requireBell: false, checkTimeout: false, this.CurrentStepDescription, out var reason))
        {
            this.Finish(AutoScanStatus.Aborted, reason, printChat: true);
            return;
        }

        var bell = this.bellInteract!;
        // 查找期间玩家手动打开列表会直接进入 Engaged，不能接管关闭权限。
        if (bell.Phase == BellPhase.Opening)
            this.openedBell = true;
        this.CurrentStepDescription = bell.StatusMessage;
        if (bell.Phase is BellPhase.Stopped or BellPhase.Idle || (now - this.stateEnteredAtUtc).TotalSeconds > 55)
        {
            this.Finish(AutoScanStatus.Aborted, $"未能打开传唤铃。{bell.StatusMessage}", printChat: true);
            return;
        }

        if (bell.IsPending)
        {
            return;
        }

        if (this.bellEngagedAtUtc == default)
        {
            this.bellEngagedAtUtc = now;
        }

        if (this.IsOtherTaskRunning?.Invoke() == true)
        {
            this.Finish(AutoScanStatus.Aborted, "其他自动任务已启动，已取消扫描。", printChat: true);
            return;
        }

        if (!this.navigation.IsListReady())
        {
            if (this.navigation.IsBellInterfaceAvailable())
            {
                this.Status = AutoScanStatus.Running;
                this.inventory.SuspendPassiveRetainerScan = true;
                this.navigation.BeginClose(this.inventory.ActiveRetainerName ?? "当前雇员", now);
                this.EnterState(ScanState.ReturningToList, now);
                return;
            }

            if ((now - this.bellEngagedAtUtc).TotalSeconds > 10)
            {
                this.Finish(AutoScanStatus.Aborted, "雇员列表未加载，扫描已停止。", printChat: true);
            }

            return;
        }

        if (!this.BeginQueueFromReadyList(now, out var err))
        {
            this.Finish(AutoScanStatus.Aborted, err, printChat: true);
        }
    }

    private bool CheckAbortConditions(DateTime now)
    {
        var requireBell = this.state != ScanState.ReleasingBell;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now,
                this.state is ScanState.NavigatingToRetainer or ScanState.ClosingRetainer or ScanState.ReturningToList
                    ? this.navigation.PhaseEnteredAtUtc : this.stateEnteredAtUtc,
                ref this.bellLostSinceUtc,
                requireBell, true,
                this.CurrentStepDescription, out var reason, this.inventory.ActiveRetainerId != 0))
        {
            this.Finish(AutoScanStatus.Aborted, reason, printChat: true);
            return true;
        }

        if (this.bellLostSinceUtc != default)
            this.openedBell = false;
        if (this.IsOtherTaskRunning?.Invoke() == true)
        {
            this.Finish(AutoScanStatus.Aborted, "其他自动任务已启动，已停止扫描。", printChat: true);
            return true;
        }

        if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectYesnoAddon))
        {
            this.Finish(
                AutoScanStatus.Aborted,
                "出现其他确认窗口，扫描已停止。请检查窗口内容。",
                printChat: true);
            return true;
        }

        return false;
    }

    private void BeginScanNavigation(DateTime now, bool openWarehouse)
    {
        var target = this.queue[this.currentIndex];
        this.captureAfterWarehouseOpen = openWarehouse;
        this.navigation.BeginOpen(target.RetainerId, target.Name, target.SortOrder, target.IsAvailable,
            openWarehouse, $"正在选择雇员 ({this.currentIndex + 1}/{this.queue.Count})", now);
        this.EnterState(ScanState.NavigatingToRetainer, now);
    }

    private void TickNavigatingToRetainer(DateTime now)
    {
        var outcome = this.navigation.TickOpen(now, out var step, out var error);
        this.CurrentStepDescription = step;
        if (outcome == NavOpenOutcome.Ready)
        {
            this.EnterState(this.captureAfterWarehouseOpen ? ScanState.CapturingFallback : ScanState.ScanningRetainer, now);
        }
        else if (outcome == NavOpenOutcome.Unavailable)
        {
            var target = this.queue[this.currentIndex];
            this.SkippedCount++;
            this.AppendLog($"已跳过雇员 {target.Name}，当前无法在列表中选择这名雇员。");
            this.AdvanceToNextRetainer(now);
        }
        else if (outcome == NavOpenOutcome.Failed)
        {
            this.Finish(AutoScanStatus.Aborted, error, printChat: true);
        }
    }

    private void TickScanningRetainer(DateTime now)
    {
        var target = this.queue[this.currentIndex];
        var elapsed = (now - this.stateEnteredAtUtc).TotalSeconds;
        this.CurrentStepDescription = $"正在扫描 7 页仓库 ({this.currentIndex + 1}/{this.queue.Count})：{target.Name}";

        if (elapsed < MenuSettleSeconds)
        {
            return;
        }

        var allowFallback = elapsed >= CaptureFallbackGraceSeconds;
        if (this.inventory.TryCaptureActiveRetainerForAutoScan(
                target.RetainerId,
                target.ExpectedItemCount,
                allowFallback,
                out var capturedStacks,
                out var usedFallback))
        {
            this.CompletedCount++;
            var fallbackNote = usedFallback ? "（按当前库存统计）" : string.Empty;
            this.AppendLog($"已扫描雇员 {target.Name}：共 {capturedStacks} 格物品{fallbackNote}。");
            this.EnterState(ScanState.ClosingRetainer, now);
            return;
        }

        // 若进入主菜单 1.6 秒后仍未能读到已加载的 7 页仓库，则点击“道具管理”以触发客户端加载仓库界面。
        if (elapsed < InventoryFallbackOpenSeconds || this.inventory.ActiveRetainerId != target.RetainerId)
        {
            return;
        }

        this.AppendLog($"雇员 {target.Name} 的库存尚未加载完成，正在打开仓库重新扫描……");
        this.BeginScanNavigation(now, openWarehouse: true);
    }

    private void TickCapturingFallback(DateTime now)
    {
        var target = this.queue[this.currentIndex];
        var elapsed = (now - this.stateEnteredAtUtc).TotalSeconds;
        this.CurrentStepDescription = $"正在重新扫描仓库 ({this.currentIndex + 1}/{this.queue.Count})：{target.Name}";

        if (!this.navigation.IsWarehouseReady(target.RetainerId))
        {
            return;
        }

        var allowFallback = elapsed >= 1.5d;
        if (this.inventory.TryCaptureActiveRetainerForAutoScan(
                target.RetainerId,
                target.ExpectedItemCount,
                allowFallback,
                out var capturedStacks,
                out var usedFallback))
        {
            this.CompletedCount++;
            var fallbackNote = usedFallback ? "（按当前库存统计）" : string.Empty;
            this.AppendLog($"已扫描雇员 {target.Name}：共 {capturedStacks} 格物品{fallbackNote}。");
            this.EnterState(ScanState.ClosingRetainer, now);
            return;
        }

        if (elapsed >= 3.5d)
        {
            this.SkippedCount++;
            this.AppendLog($"雇员 {target.Name} 的仓库加载超时，已跳过并保留上次的库存记录。");
            this.EnterState(ScanState.ClosingRetainer, now);
        }
    }

    private void TickClosingRetainer(DateTime now)
    {
        if (this.closingOwnedVisit)
        {
            if (this.navigation.TickRestockClose(now, out var conflict))
                this.AdvanceToNextRetainer(now);
            else if (conflict)
                this.Finish(AutoScanStatus.Aborted, "雇员窗口已变化，扫描已停止。", printChat: true);
            return;
        }
        var closed = this.navigation.TickClose(now, out var step);
        this.CurrentStepDescription = step;
        if (closed)
        {
            this.AdvanceToNextRetainer(now);
        }
    }

    private void AdvanceToNextRetainer(DateTime now)
    {
        this.currentIndex++;
        if (this.currentIndex >= this.queue.Count)
        {
            this.inventory.FlushSaveNow();
            if (this.openedBell && this.closingOwnedVisit && this.SkippedCount == 0
                && this.navigation.BeginBellRelease(now, afterScan: true))
            {
                this.EnterState(ScanState.ReleasingBell, now);
                this.CurrentStepDescription = "正在等待雇员列表稳定后关闭传唤铃";
                return;
            }
            this.CompleteAll();
            return;
        }

        this.BeginScanNavigation(now, openWarehouse: false);
    }

    private bool BellAvailable() => this.navigation.IsBellInterfaceAvailable() || this.bellInteract?.IsBellEngaged == true;

    private void CompleteAll()
    {
        var summary = this.SkippedCount > 0
            ? $"仓库扫描完成，已扫描 {this.CompletedCount} 名雇员，跳过 {this.SkippedCount} 名。"
            : $"仓库扫描完成，已更新 {this.CompletedCount} 名雇员的库存记录。";
        if (this.openedBell && this.BellAvailable())
            summary += "请在雇员操作结束后关闭传唤铃。";
        this.Finish(AutoScanStatus.Completed, summary, printChat: true);
    }

    private void Finish(AutoScanStatus status, string summary, bool printChat)
    {
        if (this.IsOpeningBell && this.bellInteract?.IsPending == true)
        {
            this.bellInteract.Stop();
        }

        this.Status = status;
        this.state = ScanState.Idle;
        this.inventory.SuspendPassiveRetainerScan = false;
        this.CurrentStepDescription = status switch
        {
            AutoScanStatus.Completed => "扫描完成",
            AutoScanStatus.Stopped => "已停止",
            AutoScanStatus.Aborted => "已中止",
            _ => "空闲",
        };
        this.LastSummaryMessage = summary;
        this.AppendLog(summary);
        this.log.Information($"[StockMate] {summary}");

        if (printChat)
        {
            this.chatGui.Print($"[StockMate] {summary}");
        }
    }

    private void EnterState(ScanState nextState, DateTime now)
    {
        this.state = nextState;
        this.stateEnteredAtUtc = now;
        if (nextState == ScanState.ClosingRetainer)
        {
            var target = this.queue[this.currentIndex];
            this.closingOwnedVisit = this.openedBell && this.currentIndex == this.queue.Count - 1;
            if (!this.closingOwnedVisit)
                this.navigation.BeginClose(target.Name, now);
            else if (!this.navigation.BeginScanClose(target.RetainerId, target.Name, now))
                this.Finish(AutoScanStatus.Aborted, "无法确认当前雇员窗口，扫描已停止。", printChat: true);
        }
    }

    private void AppendLog(string message) => this.taskLog.AppendLog(message);
}
