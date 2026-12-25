using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum BatchDisposalAction
{
    SellToNpcForGil = 0,
    Discard = 1,
}

public enum BatchDisposalStatus
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,
    Aborted = 4,
}

/// <summary>
/// 单个待处置槽位的请求信息（不含原始 RetainerId）。
/// </summary>
public sealed record BatchDisposalSlotRequest(
    InventoryScope Scope,
    string? RetainerKey,
    string RetainerName,
    int Page,
    int Slot,
    uint ItemId,
    string ItemName,
    bool IsHq,
    int ExpectedQuantity,
    uint NpcSellPrice,
    bool IsIndisposable);

/// <summary>
/// npc商店售卖（NPC 回收价）与四类容器批量丢弃执行器。
/// 雇员库存采用方案 B（跨雇员全自动按顺序切换执行），并严格落实四重防误操作保护。
/// </summary>
public sealed partial class BatchDisposalService : IDisposable
{
    private const double SlotCooldownSeconds = 0.28d;
    private const double SlotVerifyTimeoutSeconds = 3.5d;
    private const double ContextMenuTimeoutSeconds = 3.0d;

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly Func<bool> isAutoScanRunning;
    private readonly Func<uint, bool> isItemProtected;
    private readonly AutomationTaskLog taskLog = new();
    private readonly RetainerNavigationDriver navigation;

    private BatchDisposalAction activeAction;
    private InventoryScope activeScope;
    private ExecState state = ExecState.Idle;
    private List<RetainerSlotGroup> retainerGroups = [];
    private List<PlannedSlot> directSlots = [];
    private int currentGroupIndex;
    private int currentSlotIndex;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime nextSlotReadyAtUtc;
    private DateTime bellLostSinceUtc;
    private bool confirmYesSent;
    private int beforeSlotQuantity;
    private bool activeSlotCleared;

    public BatchDisposalService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
        Func<bool> isAutoScanRunning,
        Func<uint, bool>? isItemProtected = null)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.condition = condition;
        this.clientState = clientState;
        this.playerState = playerState;
        this.chatGui = chatGui;
        this.log = log;
        this.inventory = inventory;
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.ActiveOnly)
        {
            HandlePopup = this.HandleBuybackPopup,
        };
        this.isAutoScanRunning = isAutoScanRunning;
        this.isItemProtected = isItemProtected ?? (static _ => false);

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ExecState
    {
        Idle = 0,
        DirectDiscardSlot = 1,
        DirectWaitSlotCleared = 2,
        NavigatingToRetainer = 3,
        RetainerExecuteSlot = 7,
        RetainerSelectSellMenu = 8,
        RetainerWaitSlotCleared = 9,
        RetainerSettleAndRefresh = 10,
        ClosingRetainer = 11,
    }

    private sealed record PlannedSlot(
        InventoryScope Scope,
        InventoryType InventoryType,
        int Page,
        int Slot,
        uint ItemId,
        string ItemName,
        bool IsHq,
        int ExpectedQuantity,
        uint NpcSellPrice,
        bool IsIndisposable,
        string RetainerName);

    private sealed record RetainerSlotGroup(
        int SortOrder,
        ulong RetainerId,
        string RetainerKey,
        string Name,
        List<PlannedSlot> Slots);

    public BatchDisposalStatus Status { get; private set; } = BatchDisposalStatus.Idle;

    public bool IsRunning => this.Status == BatchDisposalStatus.Running;

    public BatchDisposalAction ActiveAction => this.activeAction;

    public InventoryScope ActiveScope => this.activeScope;

    public int TotalPlannedSlots { get; private set; }

    public int CompletedSlots { get; private set; }

    public int SkippedSlots { get; private set; }

    public int ProcessedSlots => this.CompletedSlots + this.SkippedSlots;

    public long EstimatedGilGained { get; private set; }

    public float Progress => this.TotalPlannedSlots > 0
        ? Math.Clamp((float)this.ProcessedSlots / this.TotalPlannedSlots, 0f, 1f)
        : 0f;

    public string CurrentStepDescription { get; private set; } = "空闲";

    public string LastSummaryMessage { get; private set; } = "尚未执行过npc商店售卖或丢弃任务。";

    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;

    public IReadOnlyList<string> SkippedDetails => this.taskLog.SkippedDetails;

    public string ActionDisplayName => this.activeAction == BatchDisposalAction.SellToNpcForGil
        ? "npc商店售卖"
        : "批量丢弃";

    public unsafe bool CanStart(BatchDisposalAction action, InventoryScope scope, out string reason)
    {
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning, this.isAutoScanRunning, out reason))
        {
            return false;
        }

        if (action == BatchDisposalAction.SellToNpcForGil && scope != InventoryScope.Retainer)
        {
            reason = "当前仅支持在【雇员库存】通过雇员直接卖店换金币。";
            return false;
        }

        if (scope == InventoryScope.Retainer)
        {
            if (!this.navigation.IsBellInterfaceAvailable())
            {
                reason = "请先与传唤铃交互打开雇员列表（RetainerList）或停留在雇员界面后再执行。";
                return false;
            }
        }
        else if (scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
        {
            if (!RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
            {
                reason = "请先在游戏内打开陆行鸟鞍囊窗口后再执行丢弃。";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    public bool TryStart(
        BatchDisposalAction action,
        InventoryScope scope,
        IReadOnlyList<BatchDisposalSlotRequest> requests,
        out string message)
    {
        if (!this.CanStart(action, scope, out message))
        {
            return false;
        }

        if (requests.Count == 0)
        {
            message = "未勾选任何待处理槽位。";
            return false;
        }

        this.taskLog.SkippedDetails.Clear();
        this.activeAction = action;
        this.activeScope = scope;
        this.CompletedSlots = 0;
        this.SkippedSlots = 0;
        this.EstimatedGilGained = 0;
        this.retainerGroups = [];
        this.directSlots = [];
        this.currentGroupIndex = 0;
        this.currentSlotIndex = 0;

        var preSkipped = 0;
        var validSlots = new List<(BatchDisposalSlotRequest Request, InventoryType InventoryType)>();
        foreach (var req in requests)
        {
            if (req.Scope != scope || !RetainerAddonHelper.TryMapInventoryType(req.Scope, req.Page, out var invType))
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "容器页码无效");
                continue;
            }

            if (this.isItemProtected(req.ItemId))
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "已加入个人永久保护名单，自动跳过");
                continue;
            }

            if (action == BatchDisposalAction.SellToNpcForGil && req.NpcSellPrice == 0)
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "不可卖店（NPC 回收价为 0）");
                continue;
            }

            if (action == BatchDisposalAction.Discard && req.IsIndisposable)
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "不可丢弃物品");
                continue;
            }

            validSlots.Add((req, invType));
        }

        var now = DateTime.UtcNow;

        if (scope == InventoryScope.Retainer)
        {
            var liveRetainers = this.inventory.GetRetainerTargetsForAutoScan()
                .ToDictionary(static t => t.RetainerKey, StringComparer.Ordinal);
            var groupMap = new Dictionary<string, RetainerSlotGroup>(StringComparer.Ordinal);

            foreach (var (req, invType) in validSlots)
            {
                if (string.IsNullOrEmpty(req.RetainerKey)
                    || !liveRetainers.TryGetValue(req.RetainerKey, out var target)
                    || !target.IsAvailable)
                {
                    preSkipped++;
                    this.RecordSkipped(
                        $"{req.RetainerName} · {req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]",
                        "所属雇员当前不可用或未在列表中找到");
                    continue;
                }

                if (!groupMap.TryGetValue(target.RetainerKey, out var group))
                {
                    group = new RetainerSlotGroup(target.SortOrder, target.RetainerId, target.RetainerKey, target.Name, []);
                    groupMap.Add(target.RetainerKey, group);
                }

                group.Slots.Add(new PlannedSlot(
                    req.Scope,
                    invType,
                    req.Page,
                    req.Slot,
                    req.ItemId,
                    req.ItemName,
                    req.IsHq,
                    req.ExpectedQuantity,
                    req.NpcSellPrice,
                    req.IsIndisposable,
                    target.Name));
            }

            foreach (var group in groupMap.Values)
            {
                group.Slots.Sort(static (a, b) =>
                {
                    var cmp = a.Page.CompareTo(b.Page);
                    return cmp != 0 ? cmp : a.Slot.CompareTo(b.Slot);
                });
            }

            this.retainerGroups = groupMap.Values
                .OrderBy(static g => g.SortOrder)
                .ThenBy(static g => g.Name, StringComparer.CurrentCulture)
                .ToList();

            var actionableCount = this.retainerGroups.Sum(static g => g.Slots.Count);
            if (actionableCount == 0)
            {
                message = "所选条目中没有可执行的雇员仓库物品（已全部跳过，例如不可卖店或雇员不可用）。";
                return false;
            }

            this.SkippedSlots = preSkipped;
            this.TotalPlannedSlots = preSkipped + actionableCount;
            this.startContentId = this.playerState.ContentId;
            this.bellLostSinceUtc = default;
            this.Status = BatchDisposalStatus.Running;
            this.inventory.SuspendPassiveRetainerScan = true;

            this.BeginGroupNavigation(now);

            this.AppendLog(
                $"开始【{this.ActionDisplayName}】：待处理 {actionableCount} 格（涉及 {this.retainerGroups.Count} 名雇员）"
                + (preSkipped > 0 ? $"，预先自动跳过 {preSkipped} 格" : string.Empty)
                + "。");
            this.log.Information(
                $"[StockMate] 启动雇员批量处置（{this.ActionDisplayName}）：{actionableCount} 格，{this.retainerGroups.Count} 名雇员。");
            message = $"已启动{this.ActionDisplayName}任务（待处理 {actionableCount} 格）。";
            return true;
        }
        else
        {
            this.directSlots = validSlots
                .Select(static pair => new PlannedSlot(
                    pair.Request.Scope,
                    pair.InventoryType,
                    pair.Request.Page,
                    pair.Request.Slot,
                    pair.Request.ItemId,
                    pair.Request.ItemName,
                    pair.Request.IsHq,
                    pair.Request.ExpectedQuantity,
                    pair.Request.NpcSellPrice,
                    pair.Request.IsIndisposable,
                    string.Empty))
                .OrderBy(static s => s.Page)
                .ThenBy(static s => s.Slot)
                .ToList();

            if (this.directSlots.Count == 0)
            {
                message = "所选条目均不可丢弃，未启动任务。";
                return false;
            }

            this.SkippedSlots = preSkipped;
            this.TotalPlannedSlots = preSkipped + this.directSlots.Count;
            this.startContentId = this.playerState.ContentId;
            this.Status = BatchDisposalStatus.Running;
            this.nextSlotReadyAtUtc = now;
            this.EnterState(ExecState.DirectDiscardSlot, now);

            this.AppendLog(
                $"开始【{this.ActionDisplayName}】：容器 {scope}，待丢弃 {this.directSlots.Count} 格"
                + (preSkipped > 0 ? $"，预先自动跳过 {preSkipped} 格" : string.Empty)
                + "。");
            this.log.Information($"[StockMate] 启动容器批量丢弃（{scope}）：{this.directSlots.Count} 格。");
            message = $"已启动批量丢弃任务（待处理 {this.directSlots.Count} 格）。";
            return true;
        }
    }

    public void Stop(string reason = "已手动停止当前批量处置任务。")
    {
        if (!this.IsRunning)
        {
            return;
        }

        RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
        this.Finish(BatchDisposalStatus.Stopped, reason, printChat: true);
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

            switch (this.state)
            {
                case ExecState.DirectDiscardSlot:
                    this.TickDirectDiscardSlot(now);
                    break;

                case ExecState.DirectWaitSlotCleared:
                    this.TickDirectWaitSlotCleared(now);
                    break;

                case ExecState.NavigatingToRetainer:
                    this.TickNavigatingToRetainer(now);
                    break;

                case ExecState.RetainerExecuteSlot:
                    this.TickRetainerExecuteSlot(now);
                    break;

                case ExecState.RetainerSelectSellMenu:
                    this.TickRetainerSelectSellMenu(now);
                    break;

                case ExecState.RetainerWaitSlotCleared:
                    this.TickRetainerWaitSlotCleared(now);
                    break;

                case ExecState.RetainerSettleAndRefresh:
                    this.TickRetainerSettleAndRefresh(now);
                    break;

                case ExecState.ClosingRetainer:
                    this.TickClosingRetainer(now);
                    break;
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 批量处置状态机发生异常。");
            this.Finish(BatchDisposalStatus.Aborted, $"批量处置发生异常已安全中止：{ex.Message}", printChat: true);
        }
    }

    private bool CheckAbortConditions(DateTime now)
    {
        var requireBell = this.activeScope == InventoryScope.Retainer;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now,
                this.state is ExecState.NavigatingToRetainer or ExecState.ClosingRetainer
                    ? this.navigation.PhaseEnteredAtUtc : this.stateEnteredAtUtc,
                ref this.bellLostSinceUtc,
                requireBell, true,
                this.CurrentStepDescription, out var reason, this.inventory.ActiveRetainerId != 0))
        {
            this.Finish(BatchDisposalStatus.Aborted, reason, printChat: true);
            return true;
        }

        // 硬性市场板保护：卖店模式下任何时刻若意外弹出了市场上架窗口（RetainerSell），立即关闭并中止！
        if (this.activeAction == BatchDisposalAction.SellToNpcForGil
            && RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.RetainerSellAddon))
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.RetainerSellAddon);
            this.Finish(
                BatchDisposalStatus.Aborted,
                "安全拦截：检测到市场上架窗口（RetainerSell）被打开，已立即关闭并中止任务，防止误挂市场板！",
                printChat: true);
            return true;
        }

        if (this.activeScope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
        {
            if (!RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
            {
                this.Finish(BatchDisposalStatus.Aborted, "检测到陆行鸟鞍囊窗口已关闭，批量丢弃已自动中止。", printChat: true);
                return true;
            }
        }

        // 非预期确认弹窗阶段若意外出现 SelectYesno，立即安全中止并记录文案，绝不盲点确认。
        var expectingConfirmPopup = this.state is ExecState.DirectWaitSlotCleared
            or ExecState.RetainerWaitSlotCleared
            or ExecState.ClosingRetainer
            || (this.state == ExecState.NavigatingToRetainer && this.navigation.IsClosingUnrelated);
        if (!expectingConfirmPopup && RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectYesnoAddon))
        {
            var prompt = this.TryReadVisibleYesnoPrompt();
            var detail = string.IsNullOrWhiteSpace(prompt) ? string.Empty : $"（{prompt}）";
            this.Finish(
                BatchDisposalStatus.Aborted,
                $"检测到未预期的确认弹窗（SelectYesno）{detail}，为防止误操作已自动中止。",
                printChat: true);
            return true;
        }

        return false;
    }

    private void CompleteDirectTask()
    {
        this.inventory.RequestImmediateRefresh();
        var summary = $"【{this.ActionDisplayName}】完成：成功 {this.CompletedSlots} 格"
            + (this.SkippedSlots > 0 ? $"，自动跳过 {this.SkippedSlots} 格" : string.Empty)
            + "。";
        this.Finish(BatchDisposalStatus.Completed, summary, printChat: true);
    }

    private void CompleteRetainerTask()
    {
        this.inventory.FlushSaveNow();
        var gilPart = this.activeAction == BatchDisposalAction.SellToNpcForGil
            ? $"，按基础回收价预计获得约 {this.EstimatedGilGained.ToString("N0", CultureInfo.InvariantCulture)} Gil"
            : string.Empty;
        var summary = $"【{this.ActionDisplayName}】完成：成功 {this.CompletedSlots} 格{gilPart}"
            + (this.SkippedSlots > 0 ? $"，自动跳过 {this.SkippedSlots} 格（可在功能页查看明细）" : string.Empty)
            + "。";
        this.Finish(BatchDisposalStatus.Completed, summary, printChat: true);
    }

    private void Finish(BatchDisposalStatus status, string summary, bool printChat)
    {
        this.Status = status;
        this.state = ExecState.Idle;
        this.inventory.SuspendPassiveRetainerScan = false;
        this.CurrentStepDescription = status switch
        {
            BatchDisposalStatus.Completed => "已完成",
            BatchDisposalStatus.Stopped => "已手动停止",
            BatchDisposalStatus.Aborted => "已安全中止",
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

    private void EnterState(ExecState nextState, DateTime now)
    {
        this.state = nextState;
        this.stateEnteredAtUtc = now;
    }

    private unsafe string TryReadVisibleYesnoPrompt()
    {
        return RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo)
            ? RetainerAddonHelper.ReadSelectYesnoPrompt(yesNo)
            : string.Empty;
    }

    private void RecordSkipped(string label, string reason) => this.taskLog.RecordSkipped($"{label}：{reason}");

    private void AppendLog(string message) => this.taskLog.AppendLog(message);
}
