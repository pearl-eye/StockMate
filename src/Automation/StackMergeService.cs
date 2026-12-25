using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

/// <summary>
/// 跨雇员 / 跨容器「半自动分散堆叠合并助手」执行器。
/// 移动仅合并同物品同品质的堆叠，降质仅适用于明确选中的降质项；
/// 支持背包空位余量保护与自动分批中转，以及「仅取回至背包并停在主存雇员」半自动交接模式。
/// </summary>
public sealed partial class StackMergeService : IDisposable
{
    private const int BagEmptySlotReserve = 1;

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly Func<bool> isOtherTaskRunning;
    private readonly Func<uint, bool> isItemProtected;
    private readonly AutomationTaskLog taskLog = new();
    private readonly RetainerNavigationDriver navigation;
    private readonly Func<bool> isAutoSaddleBagEnabled;
    private readonly BellInteractService? bellInteract;
    private readonly Func<bool> isAutoBellEnabled;

    private StackMergeMode activeMode;
    private bool openTargetAfterRetrieve;
    private bool useBellFlow;
    private bool useSaddleBagFlow;
    private ExecState state = ExecState.Idle;
    private List<MergeItemState> items = [];
    private Dictionary<string, AutoScanRetainerTarget> liveRetainerMap = new(StringComparer.Ordinal);
    private List<RetainerVisit> currentRoundVisits = [];
    private int currentVisitIndex;
    private int directItemIndex;
    private int retainerItemIndex;
    private bool isDepositPhase;
    private readonly HashSet<MergeItemState> deferredTargetHq = [];
    private bool retryingTargetHq;
    private bool freedBagSlotThisPass;
    private bool hitBagSpaceReserve;
    private int retrievedMovesThisRound;
    private int depositedMovesThisRound;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime nextMoveReadyAtUtc;
    private DateTime bellLostSinceUtc;
    private ActiveSlotMove<MergeItemState, MoveEffectKind>? activeMove;
    private ActiveLowerQualityContext? activeLowerQuality;

    public StackMergeService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
        Func<bool> isOtherTaskRunning,
        Func<uint, bool>? isItemProtected = null,
        Func<bool>? isAutoSaddleBagEnabled = null,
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
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.PreferName);
        this.isOtherTaskRunning = isOtherTaskRunning;
        this.isItemProtected = isItemProtected ?? (static _ => false);
        this.isAutoSaddleBagEnabled = isAutoSaddleBagEnabled ?? (static () => false);
        this.bellInteract = bellInteract;
        this.isAutoBellEnabled = isAutoBellEnabled ?? (static () => false);

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ExecState
    {
        Idle = 0,
        DirectExecuteMove = 1,
        DirectWaitMoveVerified = 2,
        DirectWaitLowerQuality = 3,
        NavigatingToRetainer = 4,
        RetainerExecuteMove = 8,
        RetainerWaitMoveVerified = 9,
        RetainerWaitLowerQuality = 10,
        RetainerSettleAndRefresh = 11,
        ClosingRetainer = 12,
        OpeningSaddleBag,
        ClosingBellForSaddleBag,
        ClosingSaddleBagForBell,
        OpeningBellFromSaddleBag,
    }

    public StackMergeStatus Status { get; private set; } = StackMergeStatus.Idle;

    public bool IsRunning => this.Status == StackMergeStatus.Running;

    public StackMergeMode ActiveMode => this.activeMode;

    public int TotalPlannedItems { get; private set; }

    public int EstimatedSaveableSlots { get; private set; }

    public int CompletedMoves { get; private set; }

    public int LoweredStacksCount { get; private set; }

    public int ActualSlotsSaved { get; private set; }

    public int CompletedVisits { get; private set; }

    public int TotalPlannedVisits { get; private set; }

    public float Progress
    {
        get
        {
            if (!this.IsRunning)
            {
                return this.Status == StackMergeStatus.Completed ? 1f : 0f;
            }

            if (this.useBellFlow && this.TotalPlannedVisits > 0)
            {
                return Math.Clamp((float)this.CompletedVisits / Math.Max(1, this.TotalPlannedVisits), 0.05f, 0.95f);
            }

            if (this.TotalPlannedItems > 0)
            {
                return Math.Clamp((float)this.directItemIndex / Math.Max(1, this.TotalPlannedItems), 0.05f, 0.95f);
            }

            return 0f;
        }
    }

    public string CurrentStepDescription { get; private set; } = "空闲";

    public string LastSummaryMessage { get; private set; } = "尚未执行过分散堆叠合并任务。";

    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;

    public IReadOnlyList<string> SkippedDetails => this.taskLog.SkippedDetails;

    public string ModeDisplayName => this.activeMode == StackMergeMode.FullConsolidate
        ? "自动合并汇入"
        : "仅取回至背包";

    public unsafe int GetLivePlayerBagEmptySlots()
    {
        return AutomationGuards.GetLivePlayerBagEmptySlots(this.clientState, this.playerState);
    }

    public unsafe bool CanStart(
        IReadOnlyList<StackMergeItemRequest> requests,
        out string reason)
    {
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning, this.isOtherTaskRunning, out reason))
        {
            return false;
        }

        if (requests.Count == 0)
        {
            reason = "请先勾选至少一条可合并的分散堆叠或同容器碎格项。";
            return false;
        }

        var (sourceRetainers, targetRetainers, hasSaddleBag) = StackMergePlanner.AnalyzeInvolvedRetainers(requests);
        var needsRetainers = sourceRetainers.Count > 0 || targetRetainers.Count > 0;
        var atBell = this.navigation.IsBellInterfaceAvailable();
        var atSaddleBag = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);

        if (needsRetainers && !atBell)
        {
            if (hasSaddleBag && atSaddleBag)
            {
                reason = string.Empty;
                return true;
            }

            reason = "所选条目涉及雇员仓库，请先与传唤铃交互打开雇员列表（RetainerList）或停留在雇员界面后再执行。";
            return false;
        }

        if (!needsRetainers && hasSaddleBag && !atSaddleBag && !this.isAutoSaddleBagEnabled())
        {
            reason = "所选条目涉及陆行鸟包，请先在游戏内打开陆行鸟鞍囊窗口后再执行。";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public unsafe bool TryStart(
        StackMergeMode mode,
        IReadOnlyList<StackMergeItemRequest> requests,
        bool openTargetRetainerAfterRetrieve,
        out string message)
    {
        if (!this.CanStart(requests, out message))
        {
            return false;
        }

        this.ResetWindowSwitch();
        this.taskLog.SkippedDetails.Clear();
        this.activeMode = mode;
        this.openTargetAfterRetrieve = openTargetRetainerAfterRetrieve;
        this.CompletedMoves = 0;
        this.LoweredStacksCount = 0;
        this.ActualSlotsSaved = 0;
        this.CompletedVisits = 0;
        this.TotalPlannedVisits = 0;
        this.currentRoundVisits = [];
        this.currentVisitIndex = 0;
        this.directItemIndex = 0;
        this.retainerItemIndex = 0;
        this.isDepositPhase = false;
        this.hitBagSpaceReserve = false;
        this.retrievedMovesThisRound = 0;
        this.depositedMovesThisRound = 0;
        this.activeMove = null;
        this.activeLowerQuality = null;

        var atBell = this.navigation.IsBellInterfaceAvailable();
        var atSaddleBag = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);
        var (sourceRetainers, targetRetainers, hasSaddleBag) = StackMergePlanner.AnalyzeInvolvedRetainers(requests);
        var needsRetainers = sourceRetainers.Count > 0 || targetRetainers.Count > 0;

        this.useBellFlow = needsRetainers && atBell;
        this.useSaddleBagFlow = !this.useBellFlow && hasSaddleBag;
        var autoSaddleBag = hasSaddleBag && this.isAutoSaddleBagEnabled();

        this.liveRetainerMap = this.inventory.GetRetainerTargetsForAutoScan()
            .ToDictionary(static t => t.RetainerKey, StringComparer.Ordinal);

        var plannedItems = new List<MergeItemState>();
        foreach (var req in requests)
        {
            if (req.ItemId == 0 || req.StackSize <= 1u)
            {
                continue;
            }

            if (req.LowerQualityToNq && this.isItemProtected(req.ItemId))
            {
                this.RecordSkipped($"{req.ItemName}[NQ+HQ]", "已加入永久保护白名单，严格禁止降低品质，已自动跳过");
                continue;
            }

            var itemSources = new HashSet<string>(StringComparer.Ordinal);
            var itemHasSaddleSlice = req.Target.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag;

            foreach (var loc in req.KnownLocations)
            {
                if (loc.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
                {
                    itemHasSaddleSlice = true;
                    continue;
                }

                if (!this.useBellFlow || loc.Scope != InventoryScope.Retainer || string.IsNullOrEmpty(loc.RetainerKey))
                {
                    continue;
                }

                var isTarget = req.Target.Scope == InventoryScope.Retainer
                    && string.Equals(req.Target.RetainerKey, loc.RetainerKey, StringComparison.Ordinal);
                if (isTarget)
                {
                    continue;
                }

                if (loc.PartialSlotCount <= 0 && loc.SlotCount <= 0)
                {
                    continue;
                }

                if (!this.liveRetainerMap.TryGetValue(loc.RetainerKey, out var liveSource) || !liveSource.IsAvailable)
                {
                    var tag = req.LowerQualityToNq ? "NQ+HQ" : (req.IsHq ? "HQ" : "NQ");
                    this.RecordSkipped($"{req.ItemName}[{tag}]", $"源雇员“{loc.BaseLocationName}”当前不可用，已跳过该雇员");
                    continue;
                }

                itemSources.Add(loc.RetainerKey);
            }

            if (this.useBellFlow && itemHasSaddleSlice && !autoSaddleBag)
            {
                var tag = req.LowerQualityToNq ? "NQ+HQ" : (req.IsHq ? "HQ" : "NQ");
                this.RecordSkipped(
                    $"{req.ItemName}[{tag}]",
                    "该项另有部分位于陆行鸟包，传唤铃与陆行鸟鞍囊无法同时打开，已先处理雇员与背包部分");
            }

            if (this.useBellFlow
                && req.Target.Scope == InventoryScope.Retainer
                && !string.IsNullOrEmpty(req.Target.RetainerKey)
                && (!this.liveRetainerMap.TryGetValue(req.Target.RetainerKey, out var liveTarget) || !liveTarget.IsAvailable))
            {
                var tag = req.LowerQualityToNq ? "NQ+HQ" : (req.IsHq ? "HQ" : "NQ");
                this.RecordSkipped($"{req.ItemName}[{tag}]", $"目标雇员“{req.Target.DisplayName}”当前不可用，已跳过");
                continue;
            }

            var itemState = new MergeItemState
            {
                Request = req,
                RemainingSourceRetainers = itemSources,
                TargetIntraMerged = req.Target.Scope != InventoryScope.Retainer,
                TargetHqLowered = !req.LowerQualityToNq || req.Target.Scope != InventoryScope.Retainer,
            };

            // 扫描玩家背包当前槽位：保护原有满组不被误存入目标雇员（降质模式下满组 HQ 也绝不降质）。
            var effectiveQuality = req.LowerQualityToNq ? false : req.IsHq;
            var bagSlots = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, req.ItemId, effectiveQuality);
            foreach (var bagSlot in bagSlots)
            {
                var isFull = bagSlot.Quantity >= req.StackSize;
                if (isFull)
                {
                    itemState.ProtectedPlayerBagSlots.Add(((int)bagSlot.InventoryType, bagSlot.Slot));
                }
                else if (req.Target.Scope == InventoryScope.Retainer)
                {
                    if (req.IncludePlayerBagPartials)
                    {
                        itemState.PendingDepositQuantity += bagSlot.Quantity;
                    }
                    else
                    {
                        itemState.ProtectedPlayerBagSlots.Add(((int)bagSlot.InventoryType, bagSlot.Slot));
                    }
                }
            }

            if (req.LowerQualityToNq)
            {
                var bagHqSlots = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, req.ItemId, isHq: true);
                foreach (var hqSlot in bagHqSlots)
                {
                    if (hqSlot.Quantity >= req.StackSize)
                    {
                        itemState.ProtectedPlayerBagSlots.Add(((int)hqSlot.InventoryType, hqSlot.Slot));
                    }
                    else if (req.Target.Scope == InventoryScope.Retainer)
                    {
                        itemState.PendingDepositQuantity += hqSlot.Quantity;
                    }
                }
            }

            this.pendingSaddleBagPhase |= this.useBellFlow && autoSaddleBag && itemHasSaddleSlice;
            plannedItems.Add(itemState);
        }

        if (plannedItems.Count == 0)
        {
            message = "所选条目中没有当前可执行的合并项（请查看跳过明细）。";
            return false;
        }

        this.items = plannedItems;
        this.openTargetAfterRetrieve &= !this.pendingSaddleBagPhase;
        this.includePremium = plannedItems.Any(static i => i.Request.Target.Scope == InventoryScope.PremiumSaddleBag
            || i.Request.KnownLocations.Any(static l => l.Scope == InventoryScope.PremiumSaddleBag));
        this.TotalPlannedItems = plannedItems.Count;
        this.EstimatedSaveableSlots = plannedItems.Sum(static i => i.Request.EstimatedSaveableSlots);

        if (this.useBellFlow)
        {
            var distinctSources = plannedItems.SelectMany(static i => i.RemainingSourceRetainers).Distinct(StringComparer.Ordinal).Count();
            var distinctTargets = mode == StackMergeMode.FullConsolidate
                ? plannedItems
                    .Where(static i => i.Request.Target.Scope == InventoryScope.Retainer && !string.IsNullOrEmpty(i.Request.Target.RetainerKey))
                    .Select(static i => i.Request.Target.RetainerKey!)
                    .Distinct(StringComparer.Ordinal)
                    .Count()
                : (this.openTargetAfterRetrieve && this.PickHandoffTargetRetainer() is not null ? 1 : 0);
            this.TotalPlannedVisits = Math.Max(1, distinctSources + distinctTargets);
        }

        var now = DateTime.UtcNow;
        this.startContentId = this.playerState.ContentId;
        this.startZone = this.clientState.TerritoryType;
        this.bellLostSinceUtc = default;
        this.nextMoveReadyAtUtc = now;
        this.Status = StackMergeStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = this.useBellFlow;

        this.AppendLog(
            $"开始堆叠合并（{this.ModeDisplayName}）：共 {this.TotalPlannedItems} 项，预计最多省 {this.EstimatedSaveableSlots} 格。");
        if (this.useSaddleBagFlow && !atSaddleBag)
        {
            this.BeginSaddleBagPhase(now);
        }
        else
        {
            this.CurrentStepDescription = "准备执行本地容器原地合并……";
            this.EnterState(ExecState.DirectExecuteMove, now);
        }
        message = string.Empty;
        return true;
    }

    public void Stop()
    {
        if (!this.IsRunning)
        {
            return;
        }

        this.Finish(
            StackMergeStatus.Stopped,
            $"已手动停止堆叠合并（已完成 {this.CompletedMoves} 次移动，实际腾出 {this.ActualSlotsSaved} 格）。",
            printChat: true);
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.ResetWindowSwitch();
        this.inventory.SuspendPassiveRetainerScan = false;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!this.IsRunning)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (!this.CheckRuntimeSafety(now))
        {
            return;
        }

        switch (this.state)
        {
            case ExecState.ClosingBellForSaddleBag:
            case ExecState.OpeningSaddleBag:
            case ExecState.ClosingSaddleBagForBell:
            case ExecState.OpeningBellFromSaddleBag:
                this.TickWindowSwitch(now);
                break;

            case ExecState.DirectExecuteMove:
                this.TickDirectExecuteMove(now);
                break;

            case ExecState.DirectWaitMoveVerified:
                this.TickDirectWaitMoveVerified(now);
                break;

            case ExecState.DirectWaitLowerQuality:
                this.TickWaitLowerQuality(now, isDirectState: true);
                break;

            case ExecState.NavigatingToRetainer:
                this.TickNavigatingToRetainer(now);
                break;

            case ExecState.RetainerExecuteMove:
                this.TickRetainerExecuteMove(now);
                break;

            case ExecState.RetainerWaitMoveVerified:
                this.TickRetainerWaitMoveVerified(now);
                break;

            case ExecState.RetainerWaitLowerQuality:
                this.TickWaitLowerQuality(now, isDirectState: false);
                break;

            case ExecState.RetainerSettleAndRefresh:
                this.TickRetainerSettleAndRefresh(now);
                break;

            case ExecState.ClosingRetainer:
                this.TickClosingRetainer(now);
                break;
        }
    }

    private unsafe bool CheckRuntimeSafety(DateTime now)
    {
        var requireBell = this.useBellFlow && this.state >= ExecState.NavigatingToRetainer && this.state <= ExecState.ClosingRetainer;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now,
                this.state is ExecState.NavigatingToRetainer or ExecState.ClosingRetainer
                    ? this.navigation.PhaseEnteredAtUtc : this.stateEnteredAtUtc,
                ref this.bellLostSinceUtc,
                requireBell, requireBell && this.state is not (ExecState.RetainerExecuteMove or ExecState.RetainerWaitMoveVerified or ExecState.RetainerWaitLowerQuality),
                this.CurrentStepDescription, out var reason))
        {
            this.Finish(StackMergeStatus.Aborted, reason, printChat: true);
            return false;
        }

        if (this.useSaddleBagFlow
            && this.state is (ExecState.DirectExecuteMove or ExecState.DirectWaitMoveVerified or ExecState.DirectWaitLowerQuality)
            && !RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
        {
            this.Finish(StackMergeStatus.Aborted, "检测到陆行鸟鞍囊窗口已关闭，已自动中止堆叠合并。", printChat: true);
            return false;
        }

        return true;
    }

    private void BeginNextRetainerRound(DateTime now)
    {
        // 1) 优先安排仍需取回的源雇员
        if (!this.hitBagSpaceReserve)
        {
            var sourceVisits = this.BuildSourceRetainerVisits();
            if (sourceVisits.Count > 0)
            {
                this.isDepositPhase = false;
                this.retrievedMovesThisRound = 0;
                this.currentRoundVisits = sourceVisits;
                this.currentVisitIndex = 0;
                this.StartCurrentRetainerVisit(now);
                return;
            }
        }

        // 2) FullConsolidate 模式：安排需要原地整理或接收背包暂存件的目标雇员
        if (this.activeMode == StackMergeMode.FullConsolidate)
        {
            var targetVisits = this.BuildTargetRetainerVisits();
            if (targetVisits.Count > 0)
            {
                this.isDepositPhase = true;
                this.depositedMovesThisRound = 0;
                this.currentRoundVisits = targetVisits;
                this.currentVisitIndex = 0;
                this.StartCurrentRetainerVisit(now);
                return;
            }

            if (this.pendingSaddleBagPhase)
            {
                this.BeginSaddleBagPhase(now);
                return;
            }

            if (this.hitBagSpaceReserve && this.HasPendingSourceRetainers())
            {
                this.Finish(
                    StackMergeStatus.Completed,
                    $"已完成 {this.CompletedMoves} 次移动并实际腾出 {this.ActualSlotsSaved} 格；背包空位达到安全余量且暂无可释放暂存项，请先清理背包空位后再次执行剩余项。",
                    printChat: true);
                return;
            }

            var pendingHint = this.retriedBellAfterSaddleBag && this.items.Any(static i => i.PendingDepositQuantity > 0)
                ? "仍有物品留在背包，请检查目标雇员是否可用及仓库空位。"
                : string.Empty;
            this.CompleteTask(pendingHint);
            return;
        }

        // 3) RetrieveToBagOnly 模式：先整理纯同雇员碎格，再按需自动打开主存雇员交接给玩家
        var sameRetainerVisits = this.BuildSameRetainerOnlyTidyVisits();
        if (sameRetainerVisits.Count > 0)
        {
            this.isDepositPhase = true;
            this.currentRoundVisits = sameRetainerVisits;
            this.currentVisitIndex = 0;
            this.StartCurrentRetainerVisit(now);
            return;
        }

        if (this.pendingSaddleBagPhase)
        {
            this.BeginSaddleBagPhase(now);
            return;
        }

        if (this.openTargetAfterRetrieve)
        {
            var handoff = this.PickHandoffTargetRetainer();
            if (handoff is not null)
            {
                this.isDepositPhase = true;
                this.currentRoundVisits = [new RetainerVisit(RetainerVisitKind.TargetHandoffOpen, handoff)];
                this.currentVisitIndex = 0;
                this.StartCurrentRetainerVisit(now);
                return;
            }
        }

        var bagHint = this.hitBagSpaceReserve && this.HasPendingSourceRetainers()
            ? "（因背包空位已达安全余量，仅取出部分零散堆叠；存入目标雇员后可再次继续）"
            : "（已全部取回并合并到玩家背包，可在传唤铃打开目标雇员核对放入）";
        this.CompleteTask(bagHint);
    }

    private List<RetainerVisit> BuildSameRetainerOnlyTidyVisits()
    {
        var handoffKey = this.openTargetAfterRetrieve
            ? this.PickHandoffTargetRetainer()?.RetainerKey
            : null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in this.items)
        {
            if (item.Request.Target.Scope == InventoryScope.Retainer
                && !string.IsNullOrEmpty(item.Request.Target.RetainerKey)
                && (!item.TargetIntraMerged || (item.Request.LowerQualityToNq && !item.TargetHqLowered)))
            {
                if (!string.IsNullOrEmpty(handoffKey)
                    && string.Equals(item.Request.Target.RetainerKey, handoffKey, StringComparison.Ordinal))
                {
                    continue;
                }

                var needsTargetHqLower = item.Request.LowerQualityToNq && !item.TargetHqLowered;
                var targetSlice = item.Request.KnownLocations.FirstOrDefault(
                    l => l.Scope == InventoryScope.Retainer
                        && string.Equals(l.RetainerKey, item.Request.Target.RetainerKey, StringComparison.Ordinal));
                if (needsTargetHqLower || (targetSlice is not null && targetSlice.PartialSlotCount >= 2))
                {
                    keys.Add(item.Request.Target.RetainerKey);
                }
                else
                {
                    item.TargetIntraMerged = true;
                }
            }
        }

        var targets = new List<AutoScanRetainerTarget>();
        foreach (var key in keys)
        {
            if (this.liveRetainerMap.TryGetValue(key, out var target) && target.IsAvailable)
            {
                targets.Add(target);
            }
        }

        return this.OrderTargetsPreferActive(targets)
            .Select(static t => new RetainerVisit(RetainerVisitKind.TargetDeposit, t))
            .ToList();
    }

    private AutoScanRetainerTarget? PickHandoffTargetRetainer()
    {
        var rankedKey = this.items
            .Where(static i => i.Request.Target.Scope == InventoryScope.Retainer
                && !string.IsNullOrEmpty(i.Request.Target.RetainerKey)
                && (i.RetrievedQuantity > 0
                    || i.PendingDepositQuantity > 0
                    || (i.Request.LowerQualityToNq && !i.TargetHqLowered)))
            .GroupBy(static i => i.Request.Target.RetainerKey!, StringComparer.Ordinal)
            .OrderByDescending(static g => g.Count())
            .ThenBy(g => this.liveRetainerMap.TryGetValue(g.Key, out var t) ? t.SortOrder : int.MaxValue)
            .Select(static g => g.Key)
            .FirstOrDefault();

        if (string.IsNullOrEmpty(rankedKey))
        {
            return null;
        }

        return this.liveRetainerMap.TryGetValue(rankedKey, out var target) && target.IsAvailable
            ? target
            : null;
    }

    private bool HasPendingSourceRetainers()
    {
        return this.items.Any(static i => i.RemainingSourceRetainers.Count > 0);
    }

    private void CompleteTask(string extraHint)
    {
        var lowerPart = this.LoweredStacksCount > 0 ? $"已降低品质 {this.LoweredStacksCount} 组，" : string.Empty;
        var summary = (this.CompletedMoves > 0 || this.LoweredStacksCount > 0)
            ? $"堆叠合并完成（{this.ModeDisplayName}）：{lowerPart}共执行 {this.CompletedMoves} 次移动，实际腾出 {this.ActualSlotsSaved} 格。{extraHint}"
            : $"堆叠合并检查完成：所选条目当前无需移动或均已达最优堆叠。{extraHint}";
        this.Finish(StackMergeStatus.Completed, summary.Trim(), printChat: true);
    }

    private void Finish(StackMergeStatus finalStatus, string summary, bool printChat)
    {
        this.Status = finalStatus;
        this.state = ExecState.Idle;
        this.ResetWindowSwitch();
        this.activeMove = null;
        this.activeLowerQuality = null;
        this.CurrentStepDescription = "空闲";
        this.LastSummaryMessage = summary;
        this.inventory.SuspendPassiveRetainerScan = false;
        this.inventory.RequestImmediateRefresh();
        this.inventory.FlushSaveNow();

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

    private void RecordSkipped(string label, string reason) => this.taskLog.RecordSkipped($"{label}：{reason}");

    private void AppendLog(string message) => this.taskLog.AppendLog(message);
}
