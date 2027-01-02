using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using StockMate.Knowledge;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

/// <summary>
/// 跨雇员与跨容器的分散堆叠合并执行器。
/// 移动仅合并同物品同品质的堆叠，降质仅适用于明确选中的降质项；
/// 支持完整自动合并（含背包空位余量保护与分批中转）以及仅取回至背包的交接模式。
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
        Func<bool>? isAutoBellEnabled = null,
        Func<uint, UsageExpansionBand?>? getExpansion = null,
        CancellationToken shutdownToken = default)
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

        this.getExpansion = getExpansion ?? (static _ => null);
        this.shutdownToken = shutdownToken;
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

    public string LastSummaryMessage { get => this.OwnsResult ? field : "暂无合并物品的记录。"; private set; } = "暂无合并物品的记录。";

    public IReadOnlyList<string> RecentLogs => this.OwnsResult ? this.taskLog.RecentLogs : [];

    public IReadOnlyList<string> SkippedDetails => this.OwnsResult ? this.taskLog.SkippedDetails : [];

    public string ModeDisplayName => this.activeMode == StackMergeMode.FullConsolidate
        ? "自动合并并存入指定位置"
        : "仅将物品取回背包";

    public unsafe int GetLivePlayerBagEmptySlots()
    {
        return AutomationGuards.GetLivePlayerBagEmptySlots(this.clientState, this.playerState);
    }

    public unsafe bool CanStart(
        IReadOnlyList<StackMergeItemRequest> requests,
        out string reason)
    {
        if (this.Unloading)
        {
            reason = "插件正在卸载。";
            return false;
        }

        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning, this.isOtherTaskRunning, out reason))
        {
            return false;
        }

        if (requests.Count == 0)
        {
            reason = "请至少勾选一种可以合并的物品。";
            return false;
        }

        var (sourceRetainers, targetRetainers, hasSaddleBag) = StackMergePlanner.AnalyzeInvolvedRetainers(requests);
        var needsRetainers = sourceRetainers.Count > 0 || targetRetainers.Count > 0;
        var atBell = this.navigation.IsBellInterfaceAvailable();
        var atSaddleBag = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);

        if (!this.CheckLowerRoute(requests, atBell, needsRetainers, hasSaddleBag, out reason)) return false;
        if (needsRetainers && !atBell)
        {
            if (hasSaddleBag && atSaddleBag)
            {
                reason = string.Empty;
                return true;
            }

            reason = "所选物品涉及雇员仓库。请打开传唤铃，停留在雇员列表或雇员界面。";
            return false;
        }

        if (!needsRetainers && hasSaddleBag && !atSaddleBag && !this.isAutoSaddleBagEnabled())
        {
            reason = "请打开陆行鸟鞍囊后再合并其中的物品。";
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
        if (requests.Any(r => r.LowerQualityToNq))
        {
            message = "降低品质需要逐格核对清单并长按确认。";
            return false;
        }
        return this.Start(mode, requests, openTargetRetainerAfterRetrieve, null, out message);
    }

    private bool Start(StackMergeMode mode, IReadOnlyList<StackMergeItemRequest> requests,
        bool openTargetRetainerAfterRetrieve, StackMergePlan? approved, out string message, OpenWarehouse? initial = null)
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

        if (approved != null && approved.Lines.Values.Any(line =>
            (line.Request.Target.Scope == InventoryScope.Retainer && !this.AvailableRetainer(line.Request.Target.RetainerKey))
            || line.Request.KnownLocations.Any(l => l.Scope == InventoryScope.Retainer && !this.AvailableRetainer(l.RetainerKey))))
        {
            message = "雇员归属或可用状态已变化，请重新扫描并确认。";
            return false;
        }
        var plannedItems = new List<MergeItemState>();
        foreach (var req in requests)
        {
            if (req.ItemId == 0 || req.StackSize <= 1u)
            {
                continue;
            }

            if (req.LowerQualityToNq && this.isItemProtected(req.ItemId))
            {
                message = $"{req.ItemName} 已受保护，请重新核对降质清单。";
                return false;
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
                    this.RecordSkipped($"{req.ItemName}[{tag}]", $"当前无法从雇员“{loc.BaseLocationName}”的仓库取出物品");
                    continue;
                }

                itemSources.Add(loc.RetainerKey);
            }

            if (this.useBellFlow && itemHasSaddleSlice && !autoSaddleBag)
            {
                var tag = req.LowerQualityToNq ? "NQ+HQ" : (req.IsHq ? "HQ" : "NQ");
                this.RecordSkipped(
                    $"{req.ItemName}[{tag}]",
                    "使用传唤铃时无法打开陆行鸟鞍囊，当前只处理雇员仓库和背包中的物品");
            }

            if (this.useBellFlow
                && req.Target.Scope == InventoryScope.Retainer
                && !string.IsNullOrEmpty(req.Target.RetainerKey)
                && (!this.liveRetainerMap.TryGetValue(req.Target.RetainerKey, out var liveTarget) || !liveTarget.IsAvailable))
            {
                var tag = req.LowerQualityToNq ? "NQ+HQ" : (req.IsHq ? "HQ" : "NQ");
                this.RecordSkipped($"{req.ItemName}[{tag}]", $"当前无法将物品存入雇员“{req.Target.DisplayName}”的仓库");
                continue;
            }

            var itemState = new MergeItemState
            {
                Request = req,
                RemainingSourceRetainers = itemSources,
                TargetIntraMerged = req.Target.Scope != InventoryScope.Retainer,
                TargetHqLowered = !req.LowerQualityToNq || req.Target.Scope != InventoryScope.Retainer,
            };

            if (req.LowerQualityToNq)
            {
                var line = approved!.Lines[req.ItemId];
                itemState.Guard = new(line);
                if (line.Target.Length != 0)
                    itemState.PendingDepositQuantity = line.Stacks.Where(s => s.Included && s.Storage.Length == 0).Sum(s => s.Quantity);
            }
            else
            {
                // 同品质合并保留原有的背包满组和自留格。
                var targetIsExternal = req.Target.Scope is InventoryScope.Retainer
                    or InventoryScope.SaddleBag
                    or InventoryScope.PremiumSaddleBag;
                var effectiveQuality = req.IsHq;
                var bagSlots = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, req.ItemId, effectiveQuality);
                foreach (var bagSlot in bagSlots)
                {
                    var isFull = bagSlot.Quantity >= req.StackSize;
                    if (isFull)
                    {
                        itemState.ProtectedPlayerBagSlots.Add(((int)bagSlot.InventoryType, bagSlot.Slot));
                    }
                    else if (targetIsExternal)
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
            }

            this.pendingSaddleBagPhase |= this.useBellFlow && autoSaddleBag && itemHasSaddleSlice;
            plannedItems.Add(itemState);
        }

        if (plannedItems.Count == 0)
        {
            message = "所选物品当前都无法合并，请查看跳过原因。";
            return false;
        }

        this.preview?.Cancel();
        this.preview = null;
        this.plan = approved;
        this.openWarehouse = initial;
        this.resultOwner = approved?.Session;
        this.freedSlotInRound = false;
        this.verifiedOccupancy.Clear();
        this.stopping = false;
        this.ConfirmedHqQuantity = approved?.Lines.Values.Sum(l => l.PlannedQuantity) ?? 0;
        this.LoweredQuantity = 0;
        this.RemainingDetails = [];
        this.taskLog.RecentLogs.Clear();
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
            $"开始合并物品（{this.ModeDisplayName}），共 {this.TotalPlannedItems} 项，预计最多节省 {this.EstimatedSaveableSlots} 格。");
        if (this.useSaddleBagFlow && !atSaddleBag)
        {
            this.BeginSaddleBagPhase(now);
        }
        else
        {
            this.CurrentStepDescription = "准备合并背包或陆行鸟鞍囊中的物品……";
            this.EnterState(ExecState.DirectExecuteMove, now);
        }
        message = string.Empty;
        return true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!this.IsRunning || this.updating) return;
        this.updating = true;
        try
        {
            var now = DateTime.UtcNow;
            if ((this.plan != null && this.GuardUpdate(now)) || !this.CheckRuntimeSafety(now))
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
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 自动合并物品状态机发生异常。");
            if (this.IsRunning)
                this.Finish(StackMergeStatus.Aborted, "合并物品时出现异常，任务已停止，请核对背包和仓库库存。", printChat: false);
        }
        finally
        {
            this.updating = false;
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

        if (this.plan == null && this.RequiresSaddleWindow
            && !RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
        {
            this.Finish(StackMergeStatus.Aborted, "陆行鸟鞍囊已关闭，物品合并已停止。", printChat: true);
            return false;
        }

        return true;
    }

    private void BeginNextRetainerRound(DateTime now)
    {
        this.openWarehouse = null;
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
                    $"已移动 {this.CompletedMoves} 次，节省 {this.ActualSlotsSaved} 格。背包空位不足，请腾出空间后继续合并。",
                    printChat: true);
                return;
            }

            var pendingHint = this.retriedBellAfterSaddleBag && this.items.Any(static i => i.PendingDepositQuantity > 0)
                ? "背包中还有待存入的物品，请检查雇员是否可用、仓库是否有空位。"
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
            ? "背包空位不足，仅取回部分物品。请将物品存入指定的雇员仓库后继续。"
            : "物品已全部取回并在背包中合并。请打开传唤铃，核对物品后存入指定的雇员仓库。";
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
        var lowerPart = this.LoweredStacksCount > 0 ? $"已将 {this.LoweredStacksCount} 组物品降低品质，" : string.Empty;
        var summary = (this.CompletedMoves > 0 || this.LoweredStacksCount > 0)
            ? $"物品合并完成（{this.ModeDisplayName}），{lowerPart}已移动 {this.CompletedMoves} 次，节省 {this.ActualSlotsSaved} 格。{extraHint}"
            : $"检查完成，本次移动了 0 件物品。{extraHint}";
        this.Finish(StackMergeStatus.Completed, summary.Trim(), printChat: true);
    }

    private void Finish(StackMergeStatus finalStatus, string summary, bool printChat)
    {
        var guarded = this.plan != null;
        this.Status = finalStatus;
        this.state = ExecState.Idle;
        this.inventory.SuspendPassiveRetainerScan = false;
        try
        {
            if (guarded) this.FinishGuarded(ref finalStatus, ref summary);
        }
        finally
        {
            this.Status = finalStatus;
            this.plan = null;
            this.openWarehouse = null;
            this.pendingMove = null;
            this.revokedReason = null;
            this.pendingCapacity = null;
            this.activeMove = null;
            this.activeLowerQuality = null;
            this.deferredTargetHq.Clear();
            this.verifiedOccupancy.Clear();
            this.items = [];
            this.CurrentStepDescription = "空闲";
            this.LastSummaryMessage = summary;
            this.ResetWindowSwitch();
        }

        this.AppendLog(summary);
        this.log.Information($"[StockMate] {summary}");
        if (this.Unloading || !printChat || (guarded && !this.OwnsResult)) return;
        this.inventory.RequestImmediateRefresh();
        this.inventory.FlushSaveNow();
        this.chatGui.Print($"[StockMate] {summary}");
    }

    private void EnterState(ExecState nextState, DateTime now)
    {
        this.state = nextState;
        this.stateEnteredAtUtc = now;
    }

    private void RecordSkipped(string label, string reason) => this.taskLog.RecordSkipped($"{label}：{reason}");

    private void AppendLog(string message) => this.taskLog.AppendLog(message);
}
