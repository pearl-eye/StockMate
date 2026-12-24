using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;

namespace StockMate.Automation;

/// <summary>
/// 跨雇员 / 跨容器「半自动分散堆叠合并助手」执行器。
/// 仅执行纯非破坏性的同物品同品质 MoveItemSlot 合并移动，绝不丢弃、绝不卖店、绝不降质；
/// 支持背包空位余量保护与自动分批中转，以及「仅取回至背包并停在主存雇员」半自动交接模式。
/// </summary>
public sealed class StackMergeService : IDisposable
{
    private const double InterRetainerDelaySeconds = 0.35d;
    private const double ActionThrottleSeconds = 0.25d;
    private const double MoveCooldownSeconds = 0.30d;
    private const double MoveVerifyTimeoutSeconds = 3.5d;
    private const double CloseFallbackTriggerSeconds = 0.75d;
    private const double RetainerMutationSettleSeconds = 0.40d;
    private const double StepTimeoutSeconds = 12.0d;
    private const double BellLostGraceSeconds = 1.8d;
    private const int BagEmptySlotReserve = 1;
    private const int MaxRecentLogs = 80;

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
    private readonly List<string> recentLogs = [];
    private readonly List<string> skippedDetails = [];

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
    private bool hitBagSpaceReserve;
    private int retrievedMovesThisRound;
    private int depositedMovesThisRound;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime lastActionAtUtc;
    private DateTime nextMoveReadyAtUtc;
    private DateTime bellLostSinceUtc;
    private DateTime retainerListReadySinceUtc;
    private DateTime closingRetainerListSinceUtc;
    private bool selectRetainerSent;
    private bool openInventorySent;
    private bool closePrimarySent;
    private bool closeFallbackSent;
    private ActiveMoveContext? activeMove;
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
        this.isOtherTaskRunning = isOtherTaskRunning;
        this.isItemProtected = isItemProtected ?? (static _ => false);

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ExecState
    {
        Idle = 0,
        DirectExecuteMove = 1,
        DirectWaitMoveVerified = 2,
        DirectWaitLowerQuality = 3,
        ClosingUnrelatedRetainer = 4,
        SelectingRetainer = 5,
        WaitingForRetainerMenu = 6,
        OpeningRetainerInventory = 7,
        RetainerExecuteMove = 8,
        RetainerWaitMoveVerified = 9,
        RetainerWaitLowerQuality = 10,
        RetainerSettleAndRefresh = 11,
        ClosingRetainer = 12,
    }

    private enum RetainerVisitKind
    {
        SourceRetrieve = 1,
        TargetDeposit = 2,
        TargetHandoffOpen = 3,
    }

    private enum MoveEffectKind
    {
        IntraMerge = 0,
        RetrieveToBag = 1,
        DepositFromBag = 2,
    }

    private sealed class MergeItemState
    {
        public required StackMergeItemRequest Request { get; init; }

        public required HashSet<string> RemainingSourceRetainers { get; init; }

        public HashSet<(int ContainerKey, int Slot)> ProtectedPlayerBagSlots { get; } = [];

        public int PendingDepositQuantity { get; set; }

        public int RetrievedQuantity { get; set; }

        public int DepositedQuantity { get; set; }

        public bool TargetIntraMerged { get; set; }

        public bool TargetHqLowered { get; set; }

        public bool TargetRetainerFull { get; set; }

        public bool TimedOutInCurrentStep { get; set; }

        public string DisplayLabel => this.Request.LowerQualityToNq
            ? $"{this.Request.ItemName}[降质→NQ]"
            : $"{this.Request.ItemName}[{(this.Request.IsHq ? "HQ" : "NQ")}]";
    }

    private sealed record RetainerVisit(
        RetainerVisitKind Kind,
        AutoScanRetainerTarget Retainer);

    private sealed record ActiveMoveContext(
        MergeItemState Item,
        bool MoveIsHq,
        MoveEffectKind EffectKind,
        InventoryType SrcContainer,
        int SrcSlot,
        int SrcPage,
        InventoryType DstContainer,
        int DstSlot,
        int DstPage,
        int BeforeSrcQty,
        int BeforeDstQty,
        string Description);

    private sealed class ActiveLowerQualityContext
    {
        public required MergeItemState Item { get; init; }

        public required InventoryType BagContainer { get; init; }

        public required int BagSlot { get; init; }

        public required int BagPage { get; init; }

        public required int BeforeQuantity { get; init; }

        public required int BeforeTotalBagNqQuantity { get; init; }

        public required string Description { get; init; }

        public bool YesnoConfirmed { get; set; }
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

    public IReadOnlyList<string> RecentLogs => this.recentLogs;

    public IReadOnlyList<string> SkippedDetails => this.skippedDetails;

    public string ModeDisplayName => this.activeMode == StackMergeMode.FullConsolidate
        ? "自动合并汇入"
        : "仅取回至背包";

    public unsafe int GetLivePlayerBagEmptySlots()
    {
        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            return 0;
        }

        return RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out _);
    }

    public unsafe bool CanStart(
        IReadOnlyList<StackMergeItemRequest> requests,
        out string reason)
    {
        if (this.IsRunning)
        {
            reason = "已有分散堆叠合并任务正在运行。";
            return false;
        }

        if (this.isOtherTaskRunning())
        {
            reason = "当前有其他自动扫描或批量处置任务正在运行，请先等待完成或停止。";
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
            reason = "当前正在切图或登出，无法执行堆叠合并。";
            return false;
        }

        if (this.condition[ConditionFlag.InCombat])
        {
            reason = "战斗状态下禁止执行堆叠合并。";
            return false;
        }

        if (requests.Count == 0)
        {
            reason = "请先勾选至少一条可合并的分散堆叠或同容器碎格项。";
            return false;
        }

        var (sourceRetainers, targetRetainers, hasSaddleBag) = StackMergePlanner.AnalyzeInvolvedRetainers(requests);
        var needsRetainers = sourceRetainers.Count > 0 || targetRetainers.Count > 0;
        var atBell = this.IsBellInterfaceAvailable();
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

        if (!needsRetainers && hasSaddleBag && !atSaddleBag)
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

        this.skippedDetails.Clear();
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

        var atBell = this.IsBellInterfaceAvailable();
        var atSaddleBag = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);
        var (sourceRetainers, targetRetainers, hasSaddleBag) = StackMergePlanner.AnalyzeInvolvedRetainers(requests);
        var needsRetainers = sourceRetainers.Count > 0 || targetRetainers.Count > 0;

        this.useBellFlow = needsRetainers && atBell;
        this.useSaddleBagFlow = !this.useBellFlow && hasSaddleBag && atSaddleBag;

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

            if (this.useBellFlow && itemHasSaddleSlice)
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

            plannedItems.Add(itemState);
        }

        if (plannedItems.Count == 0)
        {
            message = "所选条目中没有当前可执行的合并项（请查看跳过明细）。";
            return false;
        }

        this.items = plannedItems;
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
        this.bellLostSinceUtc = default;
        this.retainerListReadySinceUtc = default;
        this.nextMoveReadyAtUtc = now;
        this.Status = StackMergeStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = this.useBellFlow;

        this.AppendLog(
            $"开始堆叠合并（{this.ModeDisplayName}）：共 {this.TotalPlannedItems} 项，预计最多省 {this.EstimatedSaveableSlots} 格。");
        this.CurrentStepDescription = "准备执行本地容器原地合并……";
        this.EnterState(ExecState.DirectExecuteMove, now);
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
            case ExecState.DirectExecuteMove:
                this.TickDirectExecuteMove(now);
                break;

            case ExecState.DirectWaitMoveVerified:
                this.TickDirectWaitMoveVerified(now);
                break;

            case ExecState.DirectWaitLowerQuality:
                this.TickWaitLowerQuality(now, isDirectState: true);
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
        if (!this.clientState.IsLoggedIn
            || !this.playerState.IsLoaded
            || this.playerState.ContentId != this.startContentId)
        {
            this.Finish(StackMergeStatus.Aborted, "角色状态变化或已退出登录，已自动中止堆叠合并。", printChat: true);
            return false;
        }

        if (this.condition[ConditionFlag.LoggingOut]
            || this.condition[ConditionFlag.BetweenAreas]
            || this.condition[ConditionFlag.BetweenAreas51])
        {
            this.Finish(StackMergeStatus.Aborted, "检测到切图或登出，已自动中止堆叠合并。", printChat: true);
            return false;
        }

        if (this.condition[ConditionFlag.InCombat])
        {
            this.Finish(StackMergeStatus.Aborted, "检测到进入战斗，已自动中止堆叠合并。", printChat: true);
            return false;
        }

        if (this.useSaddleBagFlow && !RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
        {
            this.Finish(StackMergeStatus.Aborted, "检测到陆行鸟鞍囊窗口已关闭，已自动中止堆叠合并。", printChat: true);
            return false;
        }

        if (this.useBellFlow && this.state >= ExecState.ClosingUnrelatedRetainer)
        {
            if (this.IsBellSessionPresent())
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
                    this.Finish(
                        StackMergeStatus.Aborted,
                        "检测到已离开传唤铃交互状态，已自动中止堆叠合并（已搬运物品均安全保留在背包或雇员仓库中）。",
                        printChat: true);
                    return false;
                }
            }

            if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds
                && this.state != ExecState.RetainerExecuteMove
                && this.state != ExecState.RetainerWaitMoveVerified
                && this.state != ExecState.RetainerWaitLowerQuality)
            {
                this.Finish(
                    StackMergeStatus.Aborted,
                    $"步骤超时（{this.CurrentStepDescription}），已自动中止堆叠合并。",
                    printChat: true);
                return false;
            }
        }

        return true;
    }

    private void TickDirectExecuteMove(DateTime now)
    {
        if (now < this.nextMoveReadyAtUtc)
        {
            return;
        }

        while (this.directItemIndex < this.items.Count)
        {
            var item = this.items[this.directItemIndex];
            if (item.TimedOutInCurrentStep)
            {
                item.TimedOutInCurrentStep = false;
                this.directItemIndex++;
                continue;
            }

            // 0) 若允许降质合并，先把背包中未满的 HQ 槽位原地降质为 NQ（绝不触碰满组 HQ）
            if (item.Request.LowerQualityToNq
                && this.TryLaunchLowerPlayerBagQuality(item, now, isDirectState: true))
            {
                return;
            }

            // 1) 始终优先原地整理玩家背包中未受保护的同物品碎格
            if (this.TryLaunchIntraScopeMerge(item, InventoryScope.PlayerBag, "背包", item.ProtectedPlayerBagSlots, now, isDirectState: true))
            {
                return;
            }

            // 2) 若当前在陆行鸟鞍囊模式（未打开传唤铃且陆行鸟包窗口已打开），执行陆行鸟包原地整理与取回/存入
            if (this.useSaddleBagFlow)
            {
                foreach (var saddleScope in new[] { InventoryScope.SaddleBag, InventoryScope.PremiumSaddleBag })
                {
                    var scopeTitle = saddleScope == InventoryScope.SaddleBag ? "陆行鸟包" : "高级陆行鸟包";
                    var involved = item.Request.Target.Scope == saddleScope
                        || item.Request.KnownLocations.Any(l => l.Scope == saddleScope);
                    if (!involved)
                    {
                        continue;
                    }

                    // 若为降质合并项，先将陆行鸟包中的未满 HQ 取回背包以便降质为 NQ
                    if (item.Request.LowerQualityToNq)
                    {
                        var saddleHqToBag = this.TryLaunchCrossScopeTransfer(
                            item,
                            saddleScope,
                            scopeTitle,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: true,
                            out var hqNeedSpace,
                            moveIsHqOverride: true);
                        if (saddleHqToBag)
                        {
                            return;
                        }

                        if (hqNeedSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"背包空位不足（已保留 {BagEmptySlotReserve} 格安全余量），未能从{scopeTitle}取出待降质 HQ");
                        }
                    }

                    if (this.TryLaunchIntraScopeMerge(item, saddleScope, scopeTitle, excludedSlots: null, now, isDirectState: true))
                    {
                        return;
                    }

                    // 若目标就是当前陆行鸟包，且模式允许完整合并，则把背包零散件移入该陆行鸟包
                    if (item.Request.Target.Scope == saddleScope && this.activeMode == StackMergeMode.FullConsolidate)
                    {
                        var bagToSaddle = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.PlayerBag,
                            "背包",
                            saddleScope,
                            scopeTitle,
                            MoveEffectKind.DepositFromBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: 0,
                            excludedDstSlots: null,
                            excludedSrcSlots: item.ProtectedPlayerBagSlots,
                            now,
                            isDirectState: true,
                            out var needSpace);
                        if (bagToSaddle)
                        {
                            return;
                        }

                        if (needSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"{scopeTitle}空间不足，背包中的零散件已安全保留");
                        }
                    }
                    else if (item.Request.Target.Scope != saddleScope)
                    {
                        // 目标不是该陆行鸟包：把陆行鸟包中的零散件安全取到背包（方便合并或去传唤铃存入雇员）
                        var saddleToBag = this.TryLaunchCrossScopeTransfer(
                            item,
                            saddleScope,
                            scopeTitle,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: true,
                            out var needSpace);
                        if (saddleToBag)
                        {
                            return;
                        }

                        if (needSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"背包空位不足（已保留 {BagEmptySlotReserve} 格安全余量），未能从{scopeTitle}继续取出");
                        }
                    }
                }
            }

            this.directItemIndex++;
        }

        // 本地直接操作已完成
        if (!this.useBellFlow)
        {
            var extraHint = this.useSaddleBagFlow
                && this.items.Any(static i => i.Request.Target.Scope == InventoryScope.Retainer)
                ? "（已将陆行鸟包零散件整理至背包，前往传唤铃即可继续一键汇入目标雇员）"
                : string.Empty;
            this.CompleteTask(extraHint);
            return;
        }

        this.BeginNextRetainerRound(now);
    }

    private void TickDirectWaitMoveVerified(DateTime now)
    {
        if (this.activeMove is null)
        {
            this.EnterState(ExecState.DirectExecuteMove, now);
            return;
        }

        if (this.TryVerifyActiveMove(now, out var timedOut))
        {
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.DirectExecuteMove, now);
            return;
        }

        if (timedOut)
        {
            this.activeMove.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(this.activeMove.Item.DisplayLabel, $"本地移动超时未生效（{this.activeMove.Description}），已跳过");
            this.activeMove = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.DirectExecuteMove, now);
        }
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

            if (this.hitBagSpaceReserve && this.HasPendingSourceRetainers())
            {
                this.Finish(
                    StackMergeStatus.Completed,
                    $"已完成 {this.CompletedMoves} 次移动并实际腾出 {this.ActualSlotsSaved} 格；背包空位达到安全余量且暂无可释放暂存项，请先清理背包空位后再次执行剩余项。",
                    printChat: true);
                return;
            }

            this.CompleteTask(string.Empty);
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

    private List<RetainerVisit> BuildSourceRetainerVisits()
    {
        var keys = this.items
            .SelectMany(static i => i.RemainingSourceRetainers)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var targets = new List<AutoScanRetainerTarget>();
        foreach (var key in keys)
        {
            if (this.liveRetainerMap.TryGetValue(key, out var target) && target.IsAvailable)
            {
                targets.Add(target);
            }
        }

        return this.OrderTargetsPreferActive(targets)
            .Select(static t => new RetainerVisit(RetainerVisitKind.SourceRetrieve, t))
            .ToList();
    }

    private List<RetainerVisit> BuildTargetRetainerVisits()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in this.items)
        {
            if (item.Request.Target.Scope != InventoryScope.Retainer
                || string.IsNullOrEmpty(item.Request.Target.RetainerKey))
            {
                continue;
            }

            var needsDeposit = item.PendingDepositQuantity > 0 && !item.TargetRetainerFull;
            var needsIntra = !item.TargetIntraMerged;
            var needsTargetHqLower = item.Request.LowerQualityToNq && !item.TargetHqLowered;
            if (needsDeposit || needsIntra || needsTargetHqLower)
            {
                keys.Add(item.Request.Target.RetainerKey);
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

    private List<AutoScanRetainerTarget> OrderTargetsPreferActive(List<AutoScanRetainerTarget> targets)
    {
        var activeId = this.inventory.ActiveRetainerId;
        return targets
            .OrderBy(t => activeId != 0 && t.RetainerId == activeId ? 0 : 1)
            .ThenBy(static t => t.SortOrder)
            .ToList();
    }

    private bool HasPendingSourceRetainers()
    {
        return this.items.Any(static i => i.RemainingSourceRetainers.Count > 0);
    }

    private unsafe void StartCurrentRetainerVisit(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.retainerItemIndex = 0;

        if (this.inventory.ActiveRetainerId == visit.Retainer.RetainerId)
        {
            if (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _))
            {
                this.EnterState(ExecState.RetainerExecuteMove, now);
            }
            else
            {
                this.EnterState(ExecState.OpeningRetainerInventory, now);
            }

            return;
        }

        if (this.inventory.ActiveRetainerId != 0
            || !RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            this.EnterState(ExecState.ClosingUnrelatedRetainer, now);
            return;
        }

        this.retainerListReadySinceUtc = now.AddSeconds(-InterRetainerDelaySeconds);
        this.EnterState(ExecState.SelectingRetainer, now);
    }

    private unsafe void TickClosingUnrelatedRetainer(DateTime now)
    {
        this.CurrentStepDescription = "正在退出当前雇员界面以返回传唤铃列表……";
        if (this.DriveCloseRetainerToList(now))
        {
            this.retainerListReadySinceUtc = now;
            this.EnterState(ExecState.SelectingRetainer, now);
        }
    }

    private unsafe void TickSelectingRetainer(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        var phaseLabel = visit.Kind switch
        {
            RetainerVisitKind.SourceRetrieve => "取回零散堆叠",
            RetainerVisitKind.TargetHandoffOpen => "打开主存雇员交接",
            _ => "汇入目标雇员",
        };
        this.CurrentStepDescription = $"正在打开雇员（{phaseLabel}）：{visit.Retainer.Name}";

        if (this.inventory.ActiveRetainerId == visit.Retainer.RetainerId
            && (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
                || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)))
        {
            this.EnterState(ExecState.WaitingForRetainerMenu, now);
            return;
        }

        if (this.selectRetainerSent)
        {
            if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk)
                && this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
                return;
            }

            if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon))
            {
                this.EnterState(ExecState.WaitingForRetainerMenu, now);
            }

            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out var listAddon))
        {
            return;
        }

        if (this.retainerListReadySinceUtc == default)
        {
            this.retainerListReadySinceUtc = now;
            return;
        }

        if ((now - this.retainerListReadySinceUtc).TotalSeconds < InterRetainerDelaySeconds)
        {
            return;
        }

        if (!this.CanFireAction(now))
        {
            return;
        }

        var uiEntries = RetainerAddonHelper.ReadRetainerListEntries(listAddon);
        var listIndex = visit.Retainer.SortOrder;
        var matched = uiEntries.FirstOrDefault(e => string.Equals(e.Name, visit.Retainer.Name, StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(matched.Name))
        {
            listIndex = matched.ListIndex;
        }

        if (RetainerAddonHelper.SelectRetainerInList(listAddon, listIndex))
        {
            this.selectRetainerSent = true;
            this.lastActionAtUtc = now;
            this.log.Debug($"[StockMate] 堆叠合并：已选中雇员 {visit.Retainer.Name}（行 {listIndex}，{phaseLabel}）");
        }
    }

    private unsafe void TickWaitingForRetainerMenu(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.CurrentStepDescription = $"正在进入雇员菜单：{visit.Retainer.Name}";

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            return;
        }

        if (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _))
        {
            if (this.inventory.ActiveRetainerId == visit.Retainer.RetainerId)
            {
                this.EnterState(ExecState.RetainerExecuteMove, now);
            }

            return;
        }

        if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
            && this.inventory.ActiveRetainerId == visit.Retainer.RetainerId)
        {
            this.EnterState(ExecState.OpeningRetainerInventory, now);
        }
    }

    private unsafe void TickOpeningRetainerInventory(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.CurrentStepDescription = $"正在打开雇员仓库：{visit.Retainer.Name}";

        if (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _))
        {
            this.EnterState(ExecState.RetainerExecuteMove, now);
            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            return;
        }

        if (!this.openInventorySent
            && RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out var selectString)
            && this.CanFireAction(now))
        {
            var idx = RetainerAddonHelper.FindManageItemsEntryIndex(selectString, out var matchedText);
            if (idx >= 0 && RetainerAddonHelper.SelectStringIndex(selectString, idx))
            {
                this.openInventorySent = true;
                this.lastActionAtUtc = now;
                this.log.Debug($"[StockMate] 堆叠合并：进入“{matchedText}”（索引 {idx}）打开 {visit.Retainer.Name} 仓库");
            }
        }
    }

    private unsafe void TickRetainerExecuteMove(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        var retainer = visit.Retainer;

        if (this.inventory.ActiveRetainerId != retainer.RetainerId
            || !RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _))
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
            {
                this.Finish(StackMergeStatus.Aborted, $"雇员“{retainer.Name}”仓库窗口未就绪，已中止合并。", printChat: true);
            }

            return;
        }

        if (now < this.nextMoveReadyAtUtc)
        {
            return;
        }

        // 半自动交接模式：目标雇员仓库已打开，顺便处理其待降质 HQ 与内部碎格后把控制权交还给玩家！
        if (visit.Kind == RetainerVisitKind.TargetHandoffOpen)
        {
            while (this.retainerItemIndex < this.items.Count)
            {
                var item = this.items[this.retainerItemIndex];
                if (item.TimedOutInCurrentStep)
                {
                    item.TimedOutInCurrentStep = false;
                    item.TargetHqLowered = true;
                    item.TargetIntraMerged = true;
                    this.retainerItemIndex++;
                    continue;
                }

                if (item.Request.LowerQualityToNq
                    && this.TryLaunchLowerPlayerBagQuality(item, now, isDirectState: false))
                {
                    return;
                }

                if (item.Request.Target.Scope == InventoryScope.Retainer
                    && string.Equals(item.Request.Target.RetainerKey, retainer.RetainerKey, StringComparison.Ordinal))
                {
                    if (item.Request.LowerQualityToNq && !item.TargetHqLowered)
                    {
                        var pulledHq = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.Retainer,
                            retainer.Name,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: false,
                            out var hqNeedSpace,
                            moveIsHqOverride: true);
                        if (pulledHq)
                        {
                            return;
                        }

                        if (hqNeedSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"背包空位不足（已保留 {BagEmptySlotReserve} 格），未能从“{retainer.Name}”取出待降质 HQ");
                        }

                        item.TargetHqLowered = true;
                    }

                    if (item.Request.LowerQualityToNq
                        && this.TryLaunchIntraScopeMerge(item, InventoryScope.PlayerBag, "背包", item.ProtectedPlayerBagSlots, now, isDirectState: false))
                    {
                        return;
                    }

                    if (!item.TargetIntraMerged)
                    {
                        if (this.TryLaunchIntraScopeMerge(item, InventoryScope.Retainer, retainer.Name, excludedSlots: null, now, isDirectState: false))
                        {
                            return;
                        }

                        item.TargetIntraMerged = true;
                    }
                }

                this.retainerItemIndex++;
            }

            this.inventory.TryRefreshActiveRetainerAfterMutation(retainer.RetainerId);
            this.inventory.RequestImmediateRefresh();
            this.inventory.FlushSaveNow();
            this.CompletedVisits++;

            var pendingBagItems = this.items
                .Where(i => i.Request.Target.Scope == InventoryScope.Retainer
                    && string.Equals(i.Request.Target.RetainerKey, retainer.RetainerKey, StringComparison.Ordinal)
                    && (i.RetrievedQuantity > 0 || i.PendingDepositQuantity > 0))
                .Count();

            var lowerNote = this.LoweredStacksCount > 0 ? $"（已降质 {this.LoweredStacksCount} 组）" : string.Empty;
            var summary = $"半自动取回完成{lowerNote}：已执行 {this.CompletedMoves} 次移动（已省 {this.ActualSlotsSaved} 格），已为你打开主存雇员“{retainer.Name}”的仓库（待核对放入约 {pendingBagItems} 种材料）。";
            this.Finish(StackMergeStatus.Completed, summary, printChat: true);
            return;
        }

        while (this.retainerItemIndex < this.items.Count)
        {
            var item = this.items[this.retainerItemIndex];
            if (item.TimedOutInCurrentStep)
            {
                item.TimedOutInCurrentStep = false;
                if (visit.Kind == RetainerVisitKind.SourceRetrieve)
                {
                    item.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
                else
                {
                    item.TargetHqLowered = true;
                    item.TargetIntraMerged = true;
                }

                this.retainerItemIndex++;
                continue;
            }

            // 若当前条目为降质合并项且背包已有未满 HQ，立刻先在背包完成降质与原地合并（尽早释放背包格位）
            if (item.Request.LowerQualityToNq)
            {
                if (this.TryLaunchLowerPlayerBagQuality(item, now, isDirectState: false))
                {
                    return;
                }

                if (this.TryLaunchIntraScopeMerge(item, InventoryScope.PlayerBag, "背包", item.ProtectedPlayerBagSlots, now, isDirectState: false))
                {
                    return;
                }
            }

            var isThisRetainerTarget = item.Request.Target.Scope == InventoryScope.Retainer
                && string.Equals(item.Request.Target.RetainerKey, retainer.RetainerKey, StringComparison.Ordinal);

            if (visit.Kind == RetainerVisitKind.SourceRetrieve)
            {
                // 若当前源雇员同时是某条目的目标雇员，先顺便把该条目在本雇员内的碎格原地合并
                if (isThisRetainerTarget && !item.TargetIntraMerged)
                {
                    if (this.TryLaunchIntraScopeMerge(item, InventoryScope.Retainer, retainer.Name, excludedSlots: null, now, isDirectState: false))
                    {
                        return;
                    }

                    item.TargetIntraMerged = true;
                }

                if (item.RemainingSourceRetainers.Contains(retainer.RetainerKey))
                {
                    // 降质合并项：先从源雇员取出未满 HQ 到背包（下一帧立刻降为 NQ），再取出未满 NQ
                    if (item.Request.LowerQualityToNq)
                    {
                        var launchedHq = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.Retainer,
                            retainer.Name,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: false,
                            out var hqNeedSpace,
                            moveIsHqOverride: true);
                        if (launchedHq)
                        {
                            return;
                        }

                        if (hqNeedSpace)
                        {
                            this.hitBagSpaceReserve = true;
                            this.AppendLog($"背包空位已达安全余量（保留 {BagEmptySlotReserve} 格），暂缓从“{retainer.Name}”继续取回待降质 HQ，先切去汇入目标雇员释放空位。");
                            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
                            return;
                        }
                    }

                    var launched = this.TryLaunchCrossScopeTransfer(
                        item,
                        InventoryScope.Retainer,
                        retainer.Name,
                        InventoryScope.PlayerBag,
                        "背包",
                        MoveEffectKind.RetrieveToBag,
                        partialSrcOnly: true,
                        maxTransferQuantity: int.MaxValue,
                        emptySlotReserve: BagEmptySlotReserve,
                        excludedDstSlots: item.ProtectedPlayerBagSlots,
                        excludedSrcSlots: null,
                        now,
                        isDirectState: false,
                        out var needSpace);
                    if (launched)
                    {
                        return;
                    }

                    if (needSpace)
                    {
                        this.hitBagSpaceReserve = true;
                        this.AppendLog($"背包空位已达安全余量（保留 {BagEmptySlotReserve} 格），暂缓从“{retainer.Name}”继续取回，先切去汇入目标雇员释放空位。");
                        this.EnterState(ExecState.RetainerSettleAndRefresh, now);
                        return;
                    }

                    item.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
            }
            else if (visit.Kind == RetainerVisitKind.TargetDeposit)
            {
                if (isThisRetainerTarget)
                {
                    // 0) 降质合并项：目标雇员自身若持有未满 HQ，先取到背包并降质为 NQ（后续同次访问直接存回 NQ 堆叠！）
                    if (item.Request.LowerQualityToNq && !item.TargetHqLowered)
                    {
                        var pulledTargetHq = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.Retainer,
                            retainer.Name,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: false,
                            out var targetHqNeedSpace,
                            moveIsHqOverride: true);
                        if (pulledTargetHq)
                        {
                            return;
                        }

                        if (targetHqNeedSpace)
                        {
                            this.RecordSkipped(
                                item.DisplayLabel,
                                $"背包空位不足（已保留 {BagEmptySlotReserve} 格），暂未能从目标雇员“{retainer.Name}”取出待降质 HQ");
                        }

                        item.TargetHqLowered = true;
                    }

                    // 1) 先把目标雇员自己内部的碎格合并，尽可能腾出空位
                    if (!item.TargetIntraMerged)
                    {
                        if (this.TryLaunchIntraScopeMerge(item, InventoryScope.Retainer, retainer.Name, excludedSlots: null, now, isDirectState: false))
                        {
                            return;
                        }

                        item.TargetIntraMerged = true;
                    }

                    // 2) FullConsolidate 模式下，把背包暂存的对应数量汇入目标雇员
                    if (this.activeMode == StackMergeMode.FullConsolidate
                        && item.PendingDepositQuantity > 0
                        && !item.TargetRetainerFull)
                    {
                        var launched = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.PlayerBag,
                            "背包",
                            InventoryScope.Retainer,
                            retainer.Name,
                            MoveEffectKind.DepositFromBag,
                            partialSrcOnly: false,
                            maxTransferQuantity: item.PendingDepositQuantity,
                            emptySlotReserve: 0,
                            excludedDstSlots: null,
                            excludedSrcSlots: item.ProtectedPlayerBagSlots,
                            now,
                            isDirectState: false,
                            out var needSpace);
                        if (launched)
                        {
                            return;
                        }

                        if (needSpace)
                        {
                            item.TargetRetainerFull = true;
                            this.RecordSkipped(
                                item.DisplayLabel,
                                $"目标雇员“{retainer.Name}”仓库已满，剩余 {item.PendingDepositQuantity} 个已安全保留在玩家背包中");
                        }
                        else
                        {
                            item.PendingDepositQuantity = 0;
                        }
                    }
                }
            }

            this.retainerItemIndex++;
        }

        // 本雇员所有操作完成，静置刷新缓存
        this.EnterState(ExecState.RetainerSettleAndRefresh, now);
    }

    private void TickRetainerWaitMoveVerified(DateTime now)
    {
        if (this.activeMove is null)
        {
            this.EnterState(ExecState.RetainerExecuteMove, now);
            return;
        }

        if (this.TryVerifyActiveMove(now, out var timedOut))
        {
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteMove, now);
            return;
        }

        if (timedOut)
        {
            this.activeMove.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(this.activeMove.Item.DisplayLabel, $"移动超时未生效（{this.activeMove.Description}），已安全跳过");
            this.activeMove = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteMove, now);
        }
    }

    private void TickRetainerSettleAndRefresh(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.CurrentStepDescription = $"正在刷新雇员仓库缓存：{visit.Retainer.Name}";

        if ((now - this.stateEnteredAtUtc).TotalSeconds < RetainerMutationSettleSeconds)
        {
            return;
        }

        if (this.inventory.ActiveRetainerId == visit.Retainer.RetainerId)
        {
            this.inventory.TryRefreshActiveRetainerAfterMutation(visit.Retainer.RetainerId);
        }

        this.CompletedVisits++;
        this.EnterState(ExecState.ClosingRetainer, now);
    }

    private unsafe void TickClosingRetainer(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.CurrentStepDescription = $"正在关闭雇员并返回传唤铃：{visit.Retainer.Name}";

        if (!this.DriveCloseRetainerToList(now))
        {
            return;
        }

        this.retainerListReadySinceUtc = now;

        // 若本轮在源雇员取回阶段触发了背包空位余量保护，提前结束取回轮次进入目标雇员汇入轮次！
        if (!this.isDepositPhase && this.hitBagSpaceReserve)
        {
            this.BeginNextRetainerRound(now);
            return;
        }

        this.currentVisitIndex++;
        if (this.currentVisitIndex < this.currentRoundVisits.Count)
        {
            this.StartCurrentRetainerVisit(now);
            return;
        }

        // 本轮（源雇员轮或目标雇员轮）全部访问完毕
        if (this.isDepositPhase && this.hitBagSpaceReserve && this.HasPendingSourceRetainers())
        {
            if (this.depositedMovesThisRound > 0)
            {
                // 已成功向目标雇员释放背包空间，自动开启下一批分批中转！
                this.hitBagSpaceReserve = false;
                this.AppendLog($"已完成一批目标汇入（{this.depositedMovesThisRound} 次存入），自动继续取回剩余零散堆叠……");
                this.BeginNextRetainerRound(now);
                return;
            }
        }

        this.BeginNextRetainerRound(now);
    }

    private unsafe bool TryLaunchLowerPlayerBagQuality(
        MergeItemState item,
        DateTime now,
        bool isDirectState)
    {
        if (!item.Request.LowerQualityToNq || this.isItemProtected(item.Request.ItemId))
        {
            return false;
        }

        // 仅降质背包中未受保护且未满组的 HQ 槽位（满组 999 HQ 降质不省格，始终保持不动）。
        var hqSlots = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, item.Request.ItemId, isHq: true)
            .Where(s => s.Quantity > 0
                && s.Quantity < item.Request.StackSize
                && !item.ProtectedPlayerBagSlots.Contains(((int)s.InventoryType, s.Slot)))
            .OrderBy(static s => s.Quantity)
            .ThenByDescending(static s => s.Page)
            .ThenByDescending(static s => s.Slot)
            .ToList();

        if (hqSlots.Count == 0)
        {
            return false;
        }

        var target = hqSlots[0];
        var beforeTotalNq = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, item.Request.ItemId, isHq: false)
            .Sum(static s => s.Quantity);

        if (!RetainerAddonHelper.TryLowerPlayerBagItemQuality(this.gameGui, target.InventoryType, target.Slot))
        {
            return false;
        }

        var desc = $"降低品质 {item.Request.ItemName}[HQ→NQ]（背包页{target.Page}×{target.Quantity}）";
        this.CurrentStepDescription = $"正在{desc}";
        this.activeLowerQuality = new ActiveLowerQualityContext
        {
            Item = item,
            BagContainer = target.InventoryType,
            BagSlot = target.Slot,
            BagPage = target.Page,
            BeforeQuantity = target.Quantity,
            BeforeTotalBagNqQuantity = beforeTotalNq,
            Description = desc,
        };
        this.lastActionAtUtc = now;
        this.EnterState(isDirectState ? ExecState.DirectWaitLowerQuality : ExecState.RetainerWaitLowerQuality, now);
        return true;
    }

    private unsafe void TickWaitLowerQuality(DateTime now, bool isDirectState)
    {
        var resumeState = isDirectState ? ExecState.DirectExecuteMove : ExecState.RetainerExecuteMove;
        var ctx = this.activeLowerQuality;
        if (ctx is null)
        {
            this.EnterState(resumeState, now);
            return;
        }

        // 仅当 SelectYesno 严格为“降低品质”确认窗时自动确认一次。
        if (!ctx.YesnoConfirmed
            && RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesno)
            && RetainerAddonHelper.IsLowerQualityYesnoPrompt(yesno)
            && this.CanFireAction(now))
        {
            if (RetainerAddonHelper.ConfirmSelectYesno(yesno))
            {
                ctx.YesnoConfirmed = true;
                this.lastActionAtUtc = now;
            }

            return;
        }

        if (RetainerAddonHelper.TryReadLiveSlotDetailed(
                ctx.BagContainer,
                ctx.BagSlot,
                out var curItemId,
                out var curIsHq,
                out var curQty,
                out _,
                out _))
        {
            var loweredInPlace = curItemId == ctx.Item.Request.ItemId && !curIsHq && curQty > 0;
            var emptiedIntoNq = (curItemId == 0 || curQty == 0)
                && RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, ctx.Item.Request.ItemId, isHq: false)
                    .Sum(static s => s.Quantity) > ctx.BeforeTotalBagNqQuantity;

            if (loweredInPlace || emptiedIntoNq)
            {
                this.LoweredStacksCount++;
                this.AppendLog($"已降质：{ctx.Description}");
                this.activeLowerQuality = null;
                this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
                this.EnterState(resumeState, now);
                return;
            }
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= MoveVerifyTimeoutSeconds)
        {
            ctx.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(ctx.Item.DisplayLabel, $"降低品质超时未生效（{ctx.Description}），物品安全保留在背包");
            this.activeLowerQuality = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(resumeState, now);
        }
    }

    private unsafe bool TryLaunchIntraScopeMerge(
        MergeItemState item,
        InventoryScope scope,
        string scopeLabel,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSlots,
        DateTime now,
        bool isDirectState)
    {
        var effectiveQuality = item.Request.LowerQualityToNq ? false : item.Request.IsHq;
        var liveSlots = RetainerAddonHelper.FindLiveItemSlots(scope, item.Request.ItemId, effectiveQuality)
            .Where(s => excludedSlots is null || !excludedSlots.Contains(((int)s.InventoryType, s.Slot)))
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();

        var step = StackMergePlanner.PlanNextIntraScopeMerge(liveSlots, item.Request.StackSize);
        if (!step.HasValue)
        {
            return false;
        }

        var (src, dst) = step.Value;
        var srcInv = (InventoryType)src.ContainerKey;
        var dstInv = (InventoryType)dst.ContainerKey;
        if (!RetainerAddonHelper.TryMoveLiveSlot(srcInv, src.Slot, dstInv, dst.Slot))
        {
            return false;
        }

        var desc = $"{scopeLabel}内合并 {item.DisplayLabel}（页{src.Page}×{src.Quantity} → 页{dst.Page}×{dst.Quantity}）";
        this.CurrentStepDescription = $"正在{desc}";
        this.activeMove = new ActiveMoveContext(
            item,
            effectiveQuality,
            MoveEffectKind.IntraMerge,
            srcInv,
            src.Slot,
            src.Page,
            dstInv,
            dst.Slot,
            dst.Page,
            src.Quantity,
            dst.Quantity,
            desc);
        this.lastActionAtUtc = now;
        this.EnterState(isDirectState ? ExecState.DirectWaitMoveVerified : ExecState.RetainerWaitMoveVerified, now);
        return true;
    }

    private unsafe bool TryLaunchCrossScopeTransfer(
        MergeItemState item,
        InventoryScope srcScope,
        string srcLabel,
        InventoryScope dstScope,
        string dstLabel,
        MoveEffectKind effectKind,
        bool partialSrcOnly,
        int maxTransferQuantity,
        int emptySlotReserve,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedDstSlots,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSrcSlots,
        DateTime now,
        bool isDirectState,
        out bool needMoreSpace,
        bool? moveIsHqOverride = null)
    {
        needMoreSpace = false;

        var moveIsHq = moveIsHqOverride ?? (item.Request.LowerQualityToNq ? false : item.Request.IsHq);
        var srcSpecs = RetainerAddonHelper.FindLiveItemSlots(srcScope, item.Request.ItemId, moveIsHq)
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();
        if (srcSpecs.Count == 0)
        {
            return false;
        }

        var dstSpecs = RetainerAddonHelper.FindLiveItemSlots(dstScope, item.Request.ItemId, moveIsHq)
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();

        var emptyCount = RetainerAddonHelper.CountEmptySlotsInScope(dstScope, out _);
        LiveSlotSpec? firstEmptySpec = RetainerAddonHelper.TryFindFirstEmptySlot(dstScope, out var emptySlot)
            ? new LiveSlotSpec((int)emptySlot.InventoryType, emptySlot.Page, emptySlot.Slot, 0)
            : null;

        var decision = StackMergePlanner.PlanNextTransferStep(
            srcSpecs,
            dstSpecs,
            firstEmptySpec,
            item.Request.StackSize,
            partialSrcOnly,
            maxTransferQuantity,
            emptySlotReserve,
            emptyCount,
            excludedDstSlots,
            excludedSrcSlots);

        if (decision.Kind == StackTransferDecisionKind.NeedMoreSpace)
        {
            needMoreSpace = true;
            return false;
        }

        if (decision.Kind != StackTransferDecisionKind.Move)
        {
            return false;
        }

        var src = decision.Source;
        var dst = decision.Destination;
        var srcInv = (InventoryType)src.ContainerKey;
        var dstInv = (InventoryType)dst.ContainerKey;
        if (!RetainerAddonHelper.TryMoveLiveSlot(srcInv, src.Slot, dstInv, dst.Slot))
        {
            return false;
        }

        var dstDetail = dst.Quantity > 0 ? $"页{dst.Page}×{dst.Quantity}" : $"页{dst.Page}空格";
        var qTag = moveIsHq ? "HQ" : "NQ";
        var desc = $"{srcLabel} → {dstLabel}：{item.Request.ItemName}[{qTag}]（页{src.Page}×{src.Quantity} → {dstDetail}）";
        this.CurrentStepDescription = $"正在移动：{desc}";
        this.activeMove = new ActiveMoveContext(
            item,
            moveIsHq,
            effectKind,
            srcInv,
            src.Slot,
            src.Page,
            dstInv,
            dst.Slot,
            dst.Page,
            src.Quantity,
            dst.Quantity,
            desc);
        this.lastActionAtUtc = now;
        this.EnterState(isDirectState ? ExecState.DirectWaitMoveVerified : ExecState.RetainerWaitMoveVerified, now);
        return true;
    }

    private bool TryVerifyActiveMove(DateTime now, out bool timedOut)
    {
        timedOut = false;
        var move = this.activeMove;
        if (move is null)
        {
            return true;
        }

        if (!RetainerAddonHelper.TryReadLiveSlotDetailed(
                move.SrcContainer,
                move.SrcSlot,
                out var srcItemId,
                out var srcIsHq,
                out var srcQty,
                out _,
                out _)
            || !RetainerAddonHelper.TryReadLiveSlotDetailed(
                move.DstContainer,
                move.DstSlot,
                out var dstItemId,
                out var dstIsHq,
                out var dstQty,
                out _,
                out _))
        {
            timedOut = (now - this.stateEnteredAtUtc).TotalSeconds >= MoveVerifyTimeoutSeconds;
            return false;
        }

        var itemId = move.Item.Request.ItemId;
        var isHq = move.MoveIsHq;

        var srcEmptied = srcItemId == 0 || srcQty == 0;
        var srcReduced = srcEmptied
            || (srcItemId == itemId && srcIsHq == isHq && srcQty < move.BeforeSrcQty);
        var dstIncreased = dstItemId == itemId && dstIsHq == isHq && dstQty > move.BeforeDstQty;

        if (srcReduced && dstIncreased)
        {
            var actualMoved = srcEmptied ? move.BeforeSrcQty : Math.Max(0, move.BeforeSrcQty - srcQty);
            this.CompletedMoves++;

            // 数学上精确统计净省格数：每当一个源槽位完全清空并汇入非空目标槽位，总占用格数净减 1。
            if (srcEmptied && move.BeforeDstQty > 0)
            {
                this.ActualSlotsSaved++;
            }

            if (move.EffectKind == MoveEffectKind.RetrieveToBag)
            {
                move.Item.RetrievedQuantity += actualMoved;
                if (move.Item.Request.Target.Scope == InventoryScope.Retainer)
                {
                    move.Item.PendingDepositQuantity += actualMoved;
                }

                this.retrievedMovesThisRound++;
            }
            else if (move.EffectKind == MoveEffectKind.DepositFromBag)
            {
                move.Item.DepositedQuantity += actualMoved;
                move.Item.PendingDepositQuantity = Math.Max(0, move.Item.PendingDepositQuantity - actualMoved);
                this.depositedMovesThisRound++;
            }

            this.AppendLog($"已合并：{move.Description}（实移 {actualMoved}）");
            this.activeMove = null;
            return true;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= MoveVerifyTimeoutSeconds)
        {
            timedOut = true;
        }

        return false;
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
        this.selectRetainerSent = false;
        this.openInventorySent = false;
        this.closePrimarySent = false;
        this.closeFallbackSent = false;
        this.closingRetainerListSinceUtc = default;
    }

    private bool CanFireAction(DateTime now)
    {
        return (now - this.lastActionAtUtc).TotalSeconds >= ActionThrottleSeconds;
    }

    private unsafe bool IsBellInterfaceAvailable()
    {
        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            return true;
        }

        return this.inventory.ActiveRetainerId != 0
            && (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
                || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui));
    }

    private bool IsBellSessionPresent()
    {
        return this.condition[ConditionFlag.OccupiedSummoningBell]
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.RetainerListAddon)
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
            || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui);
    }

    private void RecordSkipped(string label, string reason)
    {
        var text = $"{label}：{reason}";
        if (!this.skippedDetails.Contains(text))
        {
            this.skippedDetails.Add(text);
        }

        this.AppendLog($"跳过 {text}");
    }

    private void AppendLog(string message)
    {
        var stamped = $"[{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}] {message}";
        this.recentLogs.Add(stamped);
        if (this.recentLogs.Count > MaxRecentLogs)
        {
            this.recentLogs.RemoveRange(0, this.recentLogs.Count - MaxRecentLogs);
        }
    }
}
