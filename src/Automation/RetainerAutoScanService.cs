using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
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
/// 玩家手动打开传唤铃雇员列表（RetainerList）后手动触发，自动依次打开每个可用雇员、
/// 读取 7 页仓库写入缓存、关闭当前雇员并返回传唤铃列表，直至全部扫描完成。
/// </summary>
public sealed class RetainerAutoScanService : IDisposable
{
    private const double InterRetainerDelaySeconds = 0.35d;
    private const double ActionThrottleSeconds = 0.25d;
    private const double MenuSettleSeconds = 0.35d;
    private const double InventoryFallbackOpenSeconds = 1.6d;
    private const double CaptureFallbackGraceSeconds = 2.4d;
    private const double CloseFallbackTriggerSeconds = 0.75d;
    private const double StepTimeoutSeconds = 12.0d;
    private const double BellLostGraceSeconds = 1.8d;
    private const int MaxRecentLogs = 60;

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly List<string> recentLogs = [];

    private List<AutoScanRetainerTarget> queue = [];
    private ScanState state = ScanState.Idle;
    private int currentIndex;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime lastActionAtUtc;
    private DateTime bellLostSinceUtc;
    private DateTime retainerListReadySinceUtc;
    private DateTime closingRetainerListSinceUtc;
    private bool selectRetainerSent;
    private bool closePrimarySent;
    private bool closeFallbackSent;
    private bool fallbackInventoryOpened;

    public RetainerAutoScanService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.condition = condition;
        this.clientState = clientState;
        this.playerState = playerState;
        this.chatGui = chatGui;
        this.log = log;
        this.inventory = inventory;

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ScanState
    {
        Idle = 0,
        SelectingRetainer = 1,
        WaitingForRetainerMenu = 2,
        ScanningRetainer = 3,
        OpeningInventoryFallback = 4,
        ClosingRetainer = 5,
    }

    public AutoScanStatus Status { get; private set; } = AutoScanStatus.Idle;

    public Func<bool>? IsOtherTaskRunning { get; set; }

    public bool IsRunning => this.Status == AutoScanStatus.Running;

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

    public string LastSummaryMessage { get; private set; } = "尚未执行过自动全量扫描。";

    public IReadOnlyList<string> RecentLogs => this.recentLogs;

    public unsafe bool CanStart(out string reason)
    {
        if (this.IsRunning)
        {
            reason = "自动扫描正在进行中。";
            return false;
        }

        if (this.IsOtherTaskRunning?.Invoke() == true)
        {
            reason = "当前有其他批量处置或堆叠合并任务正在运行，请先等待完成或停止。";
            return false;
        }

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded || this.inventory.CurrentSnapshot is null)
        {
            reason = "请先登录角色并等待本地库存加载完成。";
            return false;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            reason = "请先与传唤铃交互并停留在雇员列表（RetainerList）界面。";
            return false;
        }

        var targets = this.inventory.GetRetainerTargetsForAutoScan();
        if (targets.Count == 0)
        {
            reason = "未读取到雇员列表，请重新打开传唤铃后再试。";
            return false;
        }

        if (!targets.Any(static t => t.IsAvailable))
        {
            reason = "当前没有可用的雇员可供扫描。";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public bool TryStartFullScan(out string message)
    {
        if (!this.CanStart(out message))
        {
            return false;
        }

        var allRetainers = this.inventory.GetRetainerTargetsForAutoScan();
        var available = allRetainers.Where(static t => t.IsAvailable).ToList();
        var unavailableCount = allRetainers.Count - available.Count;

        var now = DateTime.UtcNow;
        this.queue = available;
        this.currentIndex = 0;
        this.CompletedCount = 0;
        this.SkippedCount = 0;
        this.startContentId = this.playerState.ContentId;
        this.bellLostSinceUtc = default;
        this.retainerListReadySinceUtc = now;
        this.Status = AutoScanStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = true;

        this.EnterState(ScanState.SelectingRetainer, now);
        this.AppendLog($"开始全量扫描：共 {available.Count} 名可用雇员"
            + (unavailableCount > 0 ? $"（已自动跳过 {unavailableCount} 名不可用雇员）" : string.Empty)
            + "。");
        this.CurrentStepDescription = $"准备打开第 1/{available.Count} 名雇员：{available[0].Name}";
        this.log.Information($"[StockMate] 启动传唤铃全量自动扫描，共 {available.Count} 名可用雇员。");

        message = $"已开始全量扫描 {available.Count} 名雇员。";
        return true;
    }

    public void Stop(string reason = "已手动停止扫描。")
    {
        if (!this.IsRunning)
        {
            return;
        }

        this.Finish(AutoScanStatus.Stopped, reason, printChat: true);
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.inventory.SuspendPassiveRetainerScan = false;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!this.IsRunning)
        {
            return;
        }

        var now = DateTime.UtcNow;

        try
        {
            if (this.CheckAbortConditions(now))
            {
                return;
            }

            if ((now - this.stateEnteredAtUtc).TotalSeconds > StepTimeoutSeconds)
            {
                var targetName = this.CurrentRetainerName ?? "未知雇员";
                this.Finish(
                    AutoScanStatus.Aborted,
                    $"步骤超时（状态：{this.state}，当前雇员：{targetName}），已安全中止自动扫描。",
                    printChat: true);
                return;
            }

            switch (this.state)
            {
                case ScanState.SelectingRetainer:
                    this.TickSelectingRetainer(now);
                    break;

                case ScanState.WaitingForRetainerMenu:
                    this.TickWaitingForRetainerMenu(now);
                    break;

                case ScanState.ScanningRetainer:
                    this.TickScanningRetainer(now);
                    break;

                case ScanState.OpeningInventoryFallback:
                    this.TickOpeningInventoryFallback(now);
                    break;

                case ScanState.ClosingRetainer:
                    this.TickClosingRetainer(now);
                    break;
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 自动扫描雇员状态机发生异常。");
            this.Finish(AutoScanStatus.Aborted, $"自动扫描发生异常已安全中止：{ex.Message}", printChat: true);
        }
    }

    private bool CheckAbortConditions(DateTime now)
    {
        if (!this.clientState.IsLoggedIn
            || !this.playerState.IsLoaded
            || this.condition[ConditionFlag.LoggingOut]
            || this.condition[ConditionFlag.BetweenAreas]
            || this.condition[ConditionFlag.BetweenAreas51])
        {
            this.Finish(AutoScanStatus.Aborted, "检测到切图或角色登出，已自动中止扫描。", printChat: true);
            return true;
        }

        if (this.playerState.ContentId != this.startContentId)
        {
            this.Finish(AutoScanStatus.Aborted, "检测到角色切换，已自动中止扫描。", printChat: true);
            return true;
        }

        if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectYesnoAddon))
        {
            this.Finish(
                AutoScanStatus.Aborted,
                "检测到未预期的确认弹窗（SelectYesno），为避免误操作已自动中止扫描。",
                printChat: true);
            return true;
        }

        var inBellInteraction = this.condition[ConditionFlag.OccupiedSummoningBell]
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.RetainerListAddon)
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
            || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)
            || this.inventory.ActiveRetainerId != 0;

        if (inBellInteraction)
        {
            this.bellLostSinceUtc = default;
            return false;
        }

        if (this.bellLostSinceUtc == default)
        {
            this.bellLostSinceUtc = now;
            return false;
        }

        if ((now - this.bellLostSinceUtc).TotalSeconds >= BellLostGraceSeconds)
        {
            this.Finish(AutoScanStatus.Aborted, "已离开传唤铃交互界面，自动扫描已中止。", printChat: true);
            return true;
        }

        return false;
    }

    private unsafe void TickSelectingRetainer(DateTime now)
    {
        if (this.currentIndex >= this.queue.Count)
        {
            this.CompleteAll();
            return;
        }

        var target = this.queue[this.currentIndex];
        this.CurrentStepDescription = $"正在打开雇员 ({this.currentIndex + 1}/{this.queue.Count})：{target.Name}";

        // 若已触发打开雇员并弹出欢迎对话，直接推进并进入等待雇员菜单阶段；若上一轮残留 Talk 则先点掉。
        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            if (this.selectRetainerSent)
            {
                this.EnterState(ScanState.WaitingForRetainerMenu, now);
            }

            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out var retainerList))
        {
            this.retainerListReadySinceUtc = default;
            if (this.selectRetainerSent
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon))
            {
                this.EnterState(ScanState.WaitingForRetainerMenu, now);
            }

            return;
        }

        if (this.retainerListReadySinceUtc == default)
        {
            this.retainerListReadySinceUtc = now;
        }

        if ((now - this.retainerListReadySinceUtc).TotalSeconds < InterRetainerDelaySeconds)
        {
            return;
        }

        if (this.selectRetainerSent && (now - this.lastActionAtUtc).TotalSeconds < 1.5d)
        {
            return;
        }

        var uiEntries = RetainerAddonHelper.ReadRetainerListEntries(retainerList);
        var matchedIndex = ResolveUiListIndex(uiEntries, target);
        if (matchedIndex < 0)
        {
            this.SkippedCount++;
            this.AppendLog($"跳过雇员 {target.Name}：在传唤铃列表中不可用或未找到匹配项。");
            this.AdvanceToNextRetainer(now);
            return;
        }

        if (RetainerAddonHelper.SelectRetainerInList(retainerList, matchedIndex))
        {
            this.selectRetainerSent = true;
            this.lastActionAtUtc = now;
        }
    }

    private unsafe void TickWaitingForRetainerMenu(DateTime now)
    {
        var target = this.queue[this.currentIndex];
        this.CurrentStepDescription = $"等待进入雇员菜单 ({this.currentIndex + 1}/{this.queue.Count})：{target.Name}";

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out _))
        {
            if (this.inventory.ActiveRetainerId == target.RetainerId)
            {
                this.EnterState(ScanState.ScanningRetainer, now);
            }
        }
    }

    private unsafe void TickScanningRetainer(DateTime now)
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
            var fallbackNote = usedFallback ? "（兜底读取）" : string.Empty;
            this.AppendLog($"已扫描雇员 {target.Name}：共 {capturedStacks} 格物品{fallbackNote}。");
            this.EnterState(ScanState.ClosingRetainer, now);
            return;
        }

        // 若进入主菜单 1.6 秒后仍未能读到已加载的 7 页仓库，则兜底点开“管理物品”触发客户端加载仓库界面。
        if (!this.fallbackInventoryOpened
            && elapsed >= InventoryFallbackOpenSeconds
            && RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out var selectString))
        {
            var manageIndex = RetainerAddonHelper.FindManageItemsEntryIndex(selectString);
            if (manageIndex >= 0 && RetainerAddonHelper.SelectStringIndex(selectString, manageIndex))
            {
                this.fallbackInventoryOpened = true;
                this.lastActionAtUtc = now;
                this.AppendLog($"雇员 {target.Name} 仓库尚未就绪，自动打开仓库页进行兜底读取……");
                this.EnterState(ScanState.OpeningInventoryFallback, now);
            }
        }
    }

    private void TickOpeningInventoryFallback(DateTime now)
    {
        var target = this.queue[this.currentIndex];
        var elapsed = (now - this.stateEnteredAtUtc).TotalSeconds;
        this.CurrentStepDescription = $"兜底读取雇员仓库页 ({this.currentIndex + 1}/{this.queue.Count})：{target.Name}";

        if (!RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui))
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
            var fallbackNote = usedFallback ? "（兜底容器读取）" : "（打开仓库后读取）";
            this.AppendLog($"已扫描雇员 {target.Name}：共 {capturedStacks} 格物品{fallbackNote}。");
            this.EnterState(ScanState.ClosingRetainer, now);
            return;
        }

        if (elapsed >= 3.5d)
        {
            this.SkippedCount++;
            this.AppendLog($"跳过雇员 {target.Name}：仓库页未能完成加载，保留原有缓存。");
            this.EnterState(ScanState.ClosingRetainer, now);
        }
    }

    private unsafe void TickClosingRetainer(DateTime now)
    {
        var target = this.queue[this.currentIndex];
        this.CurrentStepDescription = $"正在关闭雇员并返回传唤铃 ({this.currentIndex + 1}/{this.queue.Count})：{target.Name}";

        // 1. 若兜底打开了雇员仓库窗口，先关闭仓库窗口退回 SelectString。
        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.TryCloseRetainerInventory(this.gameGui);
                this.lastActionAtUtc = now;
            }

            return;
        }

        // 2. 退出雇员主菜单 SelectString（先尝试 -1，若超时未关闭再兜底点击最后一项退出）。
        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out var selectString))
        {
            if (!this.closePrimarySent && this.CanFireAction(now))
            {
                if (RetainerAddonHelper.TryExitRetainerSelectString(selectString, useLastEntryFallback: false))
                {
                    this.closePrimarySent = true;
                    this.lastActionAtUtc = now;
                }
            }
            else if (this.closePrimarySent
                && !this.closeFallbackSent
                && (now - this.lastActionAtUtc).TotalSeconds >= CloseFallbackTriggerSeconds)
            {
                if (RetainerAddonHelper.TryExitRetainerSelectString(selectString, useLastEntryFallback: true))
                {
                    this.closeFallbackSent = true;
                    this.lastActionAtUtc = now;
                }
            }

            return;
        }

        // 3. 点掉告别对话 Talk。
        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            return;
        }

        // 4. 确认已回到传唤铃雇员列表（RetainerList）；优先等待 ActiveRetainerId 清零，若列表持续稳定 0.6 秒也放行。
        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            if (this.closingRetainerListSinceUtc == default)
            {
                this.closingRetainerListSinceUtc = now;
            }

            if (this.inventory.ActiveRetainerId == 0
                || (now - this.closingRetainerListSinceUtc).TotalSeconds >= 0.6d)
            {
                this.retainerListReadySinceUtc = now;
                this.AdvanceToNextRetainer(now);
            }
        }
        else
        {
            this.closingRetainerListSinceUtc = default;
        }
    }

    private void AdvanceToNextRetainer(DateTime now)
    {
        this.currentIndex++;
        if (this.currentIndex >= this.queue.Count)
        {
            this.CompleteAll();
            return;
        }

        this.EnterState(ScanState.SelectingRetainer, now);
    }

    private void CompleteAll()
    {
        this.inventory.FlushSaveNow();
        var summary = this.SkippedCount > 0
            ? $"全部雇员全量扫描完成：成功 {this.CompletedCount} 名，跳过 {this.SkippedCount} 名。"
            : $"全部雇员全量扫描完成：成功刷新 {this.CompletedCount} 名雇员的 7 页仓库缓存。";
        this.Finish(AutoScanStatus.Completed, summary, printChat: true);
    }

    private void Finish(AutoScanStatus status, string summary, bool printChat)
    {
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
        if (nextState == ScanState.SelectingRetainer)
        {
            this.selectRetainerSent = false;
            this.fallbackInventoryOpened = false;
        }
        else if (nextState == ScanState.ClosingRetainer)
        {
            this.closePrimarySent = false;
            this.closeFallbackSent = false;
            this.closingRetainerListSinceUtc = default;
        }
    }

    private bool CanFireAction(DateTime now)
    {
        return (now - this.lastActionAtUtc).TotalSeconds >= ActionThrottleSeconds;
    }

    private static int ResolveUiListIndex(IReadOnlyList<RetainerListUiEntry> entries, AutoScanRetainerTarget target)
    {
        // 优先匹配精确雇员名称且处于可用状态的行。
        foreach (var entry in entries)
        {
            if (entry.IsActive && string.Equals(entry.Name, target.Name, StringComparison.Ordinal))
            {
                return entry.ListIndex;
            }
        }

        // 兜底：若按排序索引存在且可用，则使用排序索引。
        foreach (var entry in entries)
        {
            if (entry.ListIndex == target.SortOrder && entry.IsActive)
            {
                return entry.ListIndex;
            }
        }

        // 若 RetainerList 的 AtkValue 未能读出条目（极少数版本布局变动），按 SortOrder 兜底。
        return entries.Count == 0 && target.IsAvailable ? target.SortOrder : -1;
    }

    private void AppendLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        this.recentLogs.Add($"[{timestamp}] {message}");
        if (this.recentLogs.Count > MaxRecentLogs)
        {
            this.recentLogs.RemoveRange(0, this.recentLogs.Count - MaxRecentLogs);
        }
    }
}
