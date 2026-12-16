using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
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
/// 批量卖店换金币（NPC 回收价）与四类容器批量丢弃执行器。
/// 雇员库存采用方案 B（跨雇员全自动按顺序切换执行），并严格落实四重防误操作保护。
/// </summary>
public sealed class BatchDisposalService : IDisposable
{
    private const double InterRetainerDelaySeconds = 0.35d;
    private const double ActionThrottleSeconds = 0.25d;
    private const double SlotCooldownSeconds = 0.28d;
    private const double SlotVerifyTimeoutSeconds = 3.5d;
    private const double ContextMenuTimeoutSeconds = 3.0d;
    private const double CloseFallbackTriggerSeconds = 0.75d;
    private const double RetainerMutationSettleSeconds = 0.40d;
    private const double StepTimeoutSeconds = 12.0d;
    private const double BellLostGraceSeconds = 1.8d;
    private const int MaxRecentLogs = 80;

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
    private readonly List<string> recentLogs = [];
    private readonly List<string> skippedDetails = [];

    private BatchDisposalAction activeAction;
    private InventoryScope activeScope;
    private ExecState state = ExecState.Idle;
    private List<RetainerSlotGroup> retainerGroups = [];
    private List<PlannedSlot> directSlots = [];
    private int currentGroupIndex;
    private int currentSlotIndex;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime lastActionAtUtc;
    private DateTime nextSlotReadyAtUtc;
    private DateTime bellLostSinceUtc;
    private DateTime retainerListReadySinceUtc;
    private DateTime closingRetainerListSinceUtc;
    private bool selectRetainerSent;
    private bool openInventorySent;
    private bool closePrimarySent;
    private bool closeFallbackSent;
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
        this.isAutoScanRunning = isAutoScanRunning;
        this.isItemProtected = isItemProtected ?? (static _ => false);

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ExecState
    {
        Idle = 0,
        DirectDiscardSlot = 1,
        DirectWaitSlotCleared = 2,
        ClosingUnrelatedRetainer = 3,
        SelectingRetainer = 4,
        WaitingForRetainerMenu = 5,
        OpeningRetainerInventory = 6,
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

    public string LastSummaryMessage { get; private set; } = "尚未执行过批量卖店或丢弃任务。";

    public IReadOnlyList<string> RecentLogs => this.recentLogs;

    public IReadOnlyList<string> SkippedDetails => this.skippedDetails;

    public string ActionDisplayName => this.activeAction == BatchDisposalAction.SellToNpcForGil
        ? "卖店换金币（NPC 回收价）"
        : "批量丢弃";

    public unsafe bool CanStart(BatchDisposalAction action, InventoryScope scope, out string reason)
    {
        if (this.IsRunning)
        {
            reason = "已有批量卖店或丢弃任务正在运行。";
            return false;
        }

        if (this.isAutoScanRunning())
        {
            reason = "当前正在执行雇员自动扫描或堆叠合并任务，请先等待完成或停止。";
            return false;
        }

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded || this.inventory.CurrentSnapshot is null)
        {
            reason = "请先登录角色并等待本地库存加载完成。";
            return false;
        }

        if (this.condition[ConditionFlag.LoggingOut]
            || this.condition[ConditionFlag.BetweenAreas]
            || this.condition[ConditionFlag.BetweenAreas51])
        {
            reason = "当前正在切图或登出，无法执行批量操作。";
            return false;
        }

        if (this.condition[ConditionFlag.InCombat])
        {
            reason = "战斗状态下禁止执行批量处置操作。";
            return false;
        }

        if (action == BatchDisposalAction.SellToNpcForGil && scope != InventoryScope.Retainer)
        {
            reason = "当前仅支持在【雇员库存】通过雇员直接卖店换金币。";
            return false;
        }

        if (scope == InventoryScope.Retainer)
        {
            var hasList = RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _);
            var inRetainer = this.inventory.ActiveRetainerId != 0
                && (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
                    || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui));
            if (!hasList && !inRetainer)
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

        this.skippedDetails.Clear();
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
            this.retainerListReadySinceUtc = now;
            this.Status = BatchDisposalStatus.Running;
            this.inventory.SuspendPassiveRetainerScan = true;

            var firstGroup = this.retainerGroups[0];
            var activeId = this.inventory.ActiveRetainerId;
            if (activeId == firstGroup.RetainerId)
            {
                this.EnterState(ExecState.OpeningRetainerInventory, now);
            }
            else if (activeId != 0)
            {
                this.EnterState(ExecState.ClosingUnrelatedRetainer, now);
            }
            else
            {
                this.EnterState(ExecState.SelectingRetainer, now);
            }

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

            if ((now - this.stateEnteredAtUtc).TotalSeconds > StepTimeoutSeconds)
            {
                this.Finish(
                    BatchDisposalStatus.Aborted,
                    $"步骤超时（状态：{this.state}，已处理 {this.CompletedSlots} 格、跳过 {this.SkippedSlots} 格），已安全中止。",
                    printChat: true);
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

                case ExecState.ClosingUnrelatedRetainer:
                    this.TickClosingUnrelatedRetainer(now);
                    break;

                case ExecState.SelectingRetainer:
                    this.TickSelectingRetainer(now);
                    break;

                case ExecState.WaitingForRetainerMenu:
                    this.TickWaitingForRetainerMenu(now);
                    break;

                case ExecState.OpeningRetainerInventory:
                    this.TickOpeningRetainerInventory(now);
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
        if (!this.clientState.IsLoggedIn
            || !this.playerState.IsLoaded
            || this.condition[ConditionFlag.LoggingOut]
            || this.condition[ConditionFlag.BetweenAreas]
            || this.condition[ConditionFlag.BetweenAreas51])
        {
            this.Finish(BatchDisposalStatus.Aborted, "检测到切图或角色登出，已自动中止批量操作。", printChat: true);
            return true;
        }

        if (this.playerState.ContentId != this.startContentId)
        {
            this.Finish(BatchDisposalStatus.Aborted, "检测到角色切换，已自动中止批量操作。", printChat: true);
            return true;
        }

        if (this.condition[ConditionFlag.InCombat])
        {
            this.Finish(BatchDisposalStatus.Aborted, "进入战斗状态，已自动中止批量操作。", printChat: true);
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

        if (this.activeScope == InventoryScope.Retainer)
        {
            var inBell = this.condition[ConditionFlag.OccupiedSummoningBell]
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.RetainerListAddon)
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
                || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)
                || this.inventory.ActiveRetainerId != 0;

            if (inBell)
            {
                this.bellLostSinceUtc = default;
            }
            else
            {
                if (this.bellLostSinceUtc == default)
                {
                    this.bellLostSinceUtc = now;
                }
                else if ((now - this.bellLostSinceUtc).TotalSeconds >= BellLostGraceSeconds)
                {
                    this.Finish(BatchDisposalStatus.Aborted, "已离开传唤铃交互界面，批量操作已自动中止。", printChat: true);
                    return true;
                }
            }
        }
        else if (this.activeScope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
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
            or ExecState.ClosingUnrelatedRetainer;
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

    private void TickDirectDiscardSlot(DateTime now)
    {
        if (this.currentSlotIndex >= this.directSlots.Count)
        {
            this.CompleteDirectTask();
            return;
        }

        if (now < this.nextSlotReadyAtUtc)
        {
            return;
        }

        var slotTask = this.directSlots[this.currentSlotIndex];
        this.CurrentStepDescription =
            $"正在丢弃 ({this.ProcessedSlots + 1}/{this.TotalPlannedSlots})：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]";

        if (this.isItemProtected(slotTask.ItemId))
        {
            this.SkipCurrentDirectSlot("已加入个人永久保护名单，自动跳过");
            return;
        }

        if (!RetainerAddonHelper.TryReadLiveSlot(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var isLoaded)
            || !isLoaded)
        {
            this.SkipCurrentDirectSlot("容器未就绪，已跳过防止误操作");
            return;
        }

        if (liveQty <= 0 || liveItemId != slotTask.ItemId || liveIsHq != slotTask.IsHq)
        {
            this.SkipCurrentDirectSlot("槽位物品已变动或已为空，已跳过防止误操作");
            return;
        }

        this.beforeSlotQuantity = liveQty;
        this.confirmYesSent = false;
        this.activeSlotCleared = false;
        if (!RetainerAddonHelper.TryDiscardLiveSlot(slotTask.InventoryType, slotTask.Slot))
        {
            this.SkipCurrentDirectSlot("调用丢弃接口失败");
            return;
        }

        this.lastActionAtUtc = now;
        this.EnterState(ExecState.DirectWaitSlotCleared, now);
    }

    private unsafe void TickDirectWaitSlotCleared(DateTime now)
    {
        var slotTask = this.directSlots[this.currentSlotIndex];

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo))
        {
            if (!this.HandleSafeConfirmYesno(yesNo, slotTask, now))
            {
                return;
            }
        }

        if (this.IsLiveSlotConsumed(slotTask))
        {
            this.CompletedSlots++;
            this.AppendLog($"已丢弃：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}（页 {slotTask.Page}）。");
            this.currentSlotIndex++;
            this.nextSlotReadyAtUtc = now.AddSeconds(SlotCooldownSeconds);
            this.EnterState(ExecState.DirectDiscardSlot, now);
            return;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= SlotVerifyTimeoutSeconds)
        {
            this.SkipCurrentDirectSlot("丢弃在限定时间内未生效，已跳过");
        }
    }

    private unsafe void TickClosingUnrelatedRetainer(DateTime now)
    {
        this.CurrentStepDescription = "正在退出当前雇员，返回传唤铃列表……";
        if (this.DriveCloseRetainerToList(now))
        {
            this.retainerListReadySinceUtc = now;
            this.EnterState(ExecState.SelectingRetainer, now);
        }
    }

    private unsafe void TickSelectingRetainer(DateTime now)
    {
        if (this.currentGroupIndex >= this.retainerGroups.Count)
        {
            this.CompleteRetainerTask();
            return;
        }

        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"正在切换雇员 ({this.currentGroupIndex + 1}/{this.retainerGroups.Count})：{group.Name}";

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            if (this.selectRetainerSent)
            {
                this.EnterState(ExecState.WaitingForRetainerMenu, now);
            }

            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out var retainerList))
        {
            this.retainerListReadySinceUtc = default;
            if (this.selectRetainerSent
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon))
            {
                this.EnterState(ExecState.WaitingForRetainerMenu, now);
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
        var matchedIndex = ResolveUiListIndex(uiEntries, group);
        if (matchedIndex < 0)
        {
            foreach (var skippedSlot in group.Slots)
            {
                this.SkippedSlots++;
                this.RecordSkipped(
                    $"{group.Name} · {skippedSlot.ItemName}[{(skippedSlot.IsHq ? "HQ" : "NQ")}]",
                    "雇员在传唤铃列表中不可用");
            }

            this.currentGroupIndex++;
            this.currentSlotIndex = 0;
            this.EnterState(ExecState.SelectingRetainer, now);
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
        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"等待进入雇员菜单：{group.Name}";

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out _)
            && this.inventory.ActiveRetainerId == group.RetainerId)
        {
            this.EnterState(ExecState.OpeningRetainerInventory, now);
        }
    }

    private unsafe void TickOpeningRetainerInventory(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"正在打开雇员仓库：{group.Name}";

        if (this.inventory.ActiveRetainerId != group.RetainerId)
        {
            return;
        }

        if (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _))
        {
            this.nextSlotReadyAtUtc = now.AddSeconds(0.25d);
            this.EnterState(ExecState.RetainerExecuteSlot, now);
            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out var selectString))
        {
            if (!this.openInventorySent || (now - this.lastActionAtUtc).TotalSeconds >= 1.5d)
            {
                var manageIdx = RetainerAddonHelper.FindManageItemsEntryIndex(selectString, out var matchedText);
                if (manageIdx >= 0 && RetainerAddonHelper.SelectStringIndex(selectString, manageIdx))
                {
                    this.openInventorySent = true;
                    this.lastActionAtUtc = now;
                    this.log.Debug($"[StockMate] 打开雇员仓库：点击 SelectString[{manageIdx}]“{matchedText}”。");
                }
            }
        }
    }

    private unsafe void TickRetainerExecuteSlot(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        if (this.currentSlotIndex >= group.Slots.Count)
        {
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
            return;
        }

        if (now < this.nextSlotReadyAtUtc)
        {
            return;
        }

        if (this.inventory.ActiveRetainerId != group.RetainerId)
        {
            this.Finish(BatchDisposalStatus.Aborted, "检测到当前打开的雇员已变更，已自动中止批量操作。", printChat: true);
            return;
        }

        if (!RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out var retainerInvAddon))
        {
            this.EnterState(ExecState.OpeningRetainerInventory, now);
            return;
        }

        var slotTask = group.Slots[this.currentSlotIndex];
        this.CurrentStepDescription =
            $"{group.Name} · {(this.activeAction == BatchDisposalAction.SellToNpcForGil ? "卖店换金币" : "丢弃")} ({this.ProcessedSlots + 1}/{this.TotalPlannedSlots})：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]";

        if (this.isItemProtected(slotTask.ItemId))
        {
            this.SkipCurrentRetainerSlot("已加入个人永久保护名单，自动跳过");
            return;
        }

        // 实时核验目标槽位：只有 ItemId 与 NQ/HQ 完全匹配且非空才允许操作。
        if (!RetainerAddonHelper.TryReadLiveSlot(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var isLoaded)
            || !isLoaded)
        {
            this.SkipCurrentRetainerSlot("雇员仓库页未就绪，已跳过");
            return;
        }

        if (liveQty <= 0 || liveItemId != slotTask.ItemId || liveIsHq != slotTask.IsHq)
        {
            this.SkipCurrentRetainerSlot("槽位物品已变动或已为空，已跳过防止误操作");
            return;
        }

        this.beforeSlotQuantity = liveQty;
        this.confirmYesSent = false;
        this.activeSlotCleared = false;

        if (this.activeAction == BatchDisposalAction.Discard)
        {
            if (!RetainerAddonHelper.TryDiscardLiveSlot(slotTask.InventoryType, slotTask.Slot))
            {
                this.SkipCurrentRetainerSlot("调用丢弃接口失败");
                return;
            }

            this.lastActionAtUtc = now;
            this.EnterState(ExecState.RetainerWaitSlotCleared, now);
        }
        else
        {
            // 若残留旧右键菜单先关闭，再为当前槽位打开原生右键菜单。
            if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.ContextMenuAddon))
            {
                if (this.CanFireAction(now))
                {
                    RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
                    this.lastActionAtUtc = now;
                }

                return;
            }

            if (!RetainerAddonHelper.TryOpenItemContextMenu(slotTask.InventoryType, slotTask.Slot, retainerInvAddon->Id))
            {
                this.SkipCurrentRetainerSlot("打开物品右键菜单失败");
                return;
            }

            this.lastActionAtUtc = now;
            this.EnterState(ExecState.RetainerSelectSellMenu, now);
        }
    }

    private unsafe void TickRetainerSelectSellMenu(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        var slotTask = group.Slots[this.currentSlotIndex];

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= ContextMenuTimeoutSeconds)
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot("等待右键菜单超时，已跳过");
            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon, out var contextMenu))
        {
            return;
        }

        if (!RetainerAddonHelper.TrySelectNpcSellInContextMenu(contextMenu, out var matchedText, out var diagnostic))
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot(diagnostic);
            return;
        }

        this.log.Debug($"[StockMate] 触发雇员卖店菜单项“{matchedText}”：{slotTask.ItemName}");
        this.lastActionAtUtc = now;
        this.EnterState(ExecState.RetainerWaitSlotCleared, now);
    }

    private unsafe void TickRetainerWaitSlotCleared(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        var slotTask = group.Slots[this.currentSlotIndex];

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo))
        {
            if (!this.HandleSafeConfirmYesno(yesNo, slotTask, now))
            {
                return;
            }
        }

        if (!this.activeSlotCleared && this.IsLiveSlotConsumed(slotTask))
        {
            this.activeSlotCleared = true;
        }

        if (this.activeSlotCleared && !RetainerAddonHelper.IsShopTransactionPending())
        {
            this.CompletedSlots++;
            if (this.activeAction == BatchDisposalAction.SellToNpcForGil)
            {
                var gained = (long)this.beforeSlotQuantity * slotTask.NpcSellPrice;
                this.EstimatedGilGained += gained;
                this.AppendLog(
                    $"已卖店换金币：{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}（约 {gained.ToString("N0", CultureInfo.InvariantCulture)} Gil）。");
            }
            else
            {
                this.AppendLog(
                    $"已丢弃：{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}。");
            }

            this.currentSlotIndex++;
            this.nextSlotReadyAtUtc = now.AddSeconds(SlotCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteSlot, now);
            return;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= SlotVerifyTimeoutSeconds)
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot("操作超时未生效（可能受商店/物品限制），已跳过");
        }
    }

    private void TickRetainerSettleAndRefresh(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"正在刷新雇员仓库缓存：{group.Name}";

        if ((now - this.stateEnteredAtUtc).TotalSeconds < RetainerMutationSettleSeconds)
        {
            return;
        }

        if (this.inventory.ActiveRetainerId == group.RetainerId)
        {
            this.inventory.TryRefreshActiveRetainerAfterMutation(group.RetainerId);
        }

        this.EnterState(ExecState.ClosingRetainer, now);
    }

    private unsafe void TickClosingRetainer(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"正在关闭雇员并返回传唤铃：{group.Name}";

        if (this.DriveCloseRetainerToList(now))
        {
            this.retainerListReadySinceUtc = now;
            this.currentGroupIndex++;
            this.currentSlotIndex = 0;
            if (this.currentGroupIndex >= this.retainerGroups.Count)
            {
                this.CompleteRetainerTask();
            }
            else
            {
                this.EnterState(ExecState.SelectingRetainer, now);
            }
        }
    }

    private unsafe bool DriveCloseRetainerToList(DateTime now)
    {
        if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.ContextMenuAddon))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
                this.lastActionAtUtc = now;
            }

            return false;
        }

        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.TryCloseRetainerInventory(this.gameGui);
                this.lastActionAtUtc = now;
            }

            return false;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo))
        {
            var prompt = RetainerAddonHelper.ReadSelectYesnoPrompt(yesNo);
            var isBuybackExitPrompt = !prompt.Contains("市场", StringComparison.Ordinal)
                && (prompt.Contains("回购", StringComparison.Ordinal)
                    || prompt.Contains("买回", StringComparison.Ordinal)
                    || (prompt.Contains("返回", StringComparison.Ordinal)
                        && (prompt.Contains("出售", StringComparison.Ordinal)
                            || prompt.Contains("售卖", StringComparison.Ordinal)
                            || prompt.Contains("雇员", StringComparison.Ordinal))));

            if (!isBuybackExitPrompt)
            {
                this.Finish(
                    BatchDisposalStatus.Aborted,
                    $"安全拦截：退出雇员时出现未预期的确认弹窗（{prompt}），已自动中止。",
                    printChat: true);
                return false;
            }

            if (this.CanFireAction(now))
            {
                this.log.Debug($"[StockMate] 自动确认雇员返回不可回购提示：{prompt}");
                RetainerAddonHelper.ConfirmSelectYesno(yesNo);
                this.lastActionAtUtc = now;
            }

            return false;
        }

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

            return false;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            return false;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            if (this.closingRetainerListSinceUtc == default)
            {
                this.closingRetainerListSinceUtc = now;
            }

            if (this.inventory.ActiveRetainerId == 0
                || (now - this.closingRetainerListSinceUtc).TotalSeconds >= 0.6d)
            {
                return true;
            }
        }
        else
        {
            this.closingRetainerListSinceUtc = default;
        }

        return false;
    }

    private unsafe bool HandleSafeConfirmYesno(
        FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase* yesNo,
        PlannedSlot slotTask,
        DateTime now)
    {
        if (this.confirmYesSent && (now - this.lastActionAtUtc).TotalSeconds < 0.8d)
        {
            return true;
        }

        var prompt = RetainerAddonHelper.ReadSelectYesnoPrompt(yesNo);

        // 绝不确认任何提及“市场”的弹窗。
        if (prompt.Contains("市场", StringComparison.Ordinal))
        {
            this.Finish(
                BatchDisposalStatus.Aborted,
                $"安全拦截：确认弹窗包含“市场”字样（{prompt}），已中止任务。",
                printChat: true);
            return false;
        }

        var matchesIntent = this.activeAction == BatchDisposalAction.SellToNpcForGil
            ? prompt.Contains("出售", StringComparison.Ordinal)
                || prompt.Contains("金币", StringComparison.Ordinal)
                || prompt.Contains("卖", StringComparison.Ordinal)
                || (!string.IsNullOrEmpty(slotTask.ItemName) && prompt.Contains(slotTask.ItemName, StringComparison.Ordinal))
            : prompt.Contains("丢弃", StringComparison.Ordinal)
                || prompt.Contains("扔", StringComparison.Ordinal)
                || (!string.IsNullOrEmpty(slotTask.ItemName) && prompt.Contains(slotTask.ItemName, StringComparison.Ordinal));

        if (!matchesIntent)
        {
            this.Finish(
                BatchDisposalStatus.Aborted,
                $"安全拦截：出现与当前动作不匹配的确认弹窗（{prompt}），已中止任务。",
                printChat: true);
            return false;
        }

        if (RetainerAddonHelper.ConfirmSelectYesno(yesNo))
        {
            this.confirmYesSent = true;
            this.lastActionAtUtc = now;
        }

        return true;
    }

    private bool IsLiveSlotConsumed(PlannedSlot slotTask)
    {
        if (!RetainerAddonHelper.TryReadLiveSlot(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out _))
        {
            return false;
        }

        return liveQty <= 0
            || liveItemId != slotTask.ItemId
            || liveIsHq != slotTask.IsHq
            || liveQty < this.beforeSlotQuantity;
    }

    private void SkipCurrentDirectSlot(string reason)
    {
        var slotTask = this.directSlots[this.currentSlotIndex];
        this.SkippedSlots++;
        this.RecordSkipped($"{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]", reason);
        this.currentSlotIndex++;
        this.nextSlotReadyAtUtc = DateTime.UtcNow.AddSeconds(0.15d);
        this.EnterState(ExecState.DirectDiscardSlot, DateTime.UtcNow);
    }

    private void SkipCurrentRetainerSlot(string reason)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        var slotTask = group.Slots[this.currentSlotIndex];
        this.SkippedSlots++;
        this.RecordSkipped($"{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]", reason);
        this.currentSlotIndex++;
        this.nextSlotReadyAtUtc = DateTime.UtcNow.AddSeconds(0.18d);
        this.EnterState(ExecState.RetainerExecuteSlot, DateTime.UtcNow);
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

        if (nextState == ExecState.SelectingRetainer)
        {
            this.selectRetainerSent = false;
        }
        else if (nextState == ExecState.OpeningRetainerInventory)
        {
            this.openInventorySent = false;
        }
        else if (nextState is ExecState.ClosingRetainer or ExecState.ClosingUnrelatedRetainer)
        {
            this.closePrimarySent = false;
            this.closeFallbackSent = false;
            this.closingRetainerListSinceUtc = default;
        }
    }

    private unsafe string TryReadVisibleYesnoPrompt()
    {
        return RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo)
            ? RetainerAddonHelper.ReadSelectYesnoPrompt(yesNo)
            : string.Empty;
    }

    private bool CanFireAction(DateTime now)
    {
        return (now - this.lastActionAtUtc).TotalSeconds >= ActionThrottleSeconds;
    }

    private static int ResolveUiListIndex(IReadOnlyList<RetainerListUiEntry> entries, RetainerSlotGroup group)
    {
        foreach (var entry in entries)
        {
            if (entry.IsActive && string.Equals(entry.Name, group.Name, StringComparison.Ordinal))
            {
                return entry.ListIndex;
            }
        }

        foreach (var entry in entries)
        {
            if (entry.ListIndex == group.SortOrder && entry.IsActive)
            {
                return entry.ListIndex;
            }
        }

        return entries.Count == 0 ? group.SortOrder : -1;
    }

    private void RecordSkipped(string itemLabel, string reason)
    {
        var line = $"{itemLabel}：{reason}";
        this.skippedDetails.Add(line);
        this.AppendLog($"跳过 {line}");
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
