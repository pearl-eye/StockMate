using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using StockMate.Rules;

namespace StockMate.Automation;

/// <summary>通过玩家背包中转，逐格核验两名雇员的整仓对换。</summary>
public sealed class RetainerSwapService : IDisposable
{
    private const double InterRetainerDelaySeconds = 0.35d;
    private const double ActionThrottleSeconds = 0.25d;
    private const double MenuActionRetrySeconds = 1.5d;
    private const double MoveCooldownSeconds = 0.30d;
    private const double MoveVerifyTimeoutSeconds = 3.5d;
    private const double NoPendingSettleSeconds = 0.15d;
    private const double CloseFallbackTriggerSeconds = 0.75d;
    private const double RetainerMutationSettleSeconds = 0.40d;
    private const double RetainerSortSettleSeconds = 0.80d;
    private const double RetainerSortWaitTimeoutSeconds = 4.5d;
    private const double RetainerLoadGraceSeconds = 2.0d;
    private const double StepTimeoutSeconds = 12.0d;
    private const double BellLostGraceSeconds = 1.8d;
    private const int MaxRecentLogs = 100;

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly IDataManager dataManager;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly RetainerOrganizationStore organizationRules;
    private readonly Action saveConfiguration;
    private readonly Func<bool> isOtherTaskRunning;
    private readonly List<string> recentLogs = [];
    private readonly List<string> skippedDetails = [];

    private enum ExecState
    {
        Idle,
        ClosingUnrelatedRetainer,
        SelectingRetainer,
        WaitingForRetainerMenu,
        OpeningRetainerInventory,
        RetainerExecuteStep,
        RetainerWaitMoveVerified,
        RetainerSorting,
        RetainerSettleAndRefresh,
        ClosingRetainer,
    }

    private sealed class RetainerVisitState(AutoScanRetainerTarget target, string originalComment)
    {
        public AutoScanRetainerTarget Target { get; } = target;
        public string OriginalComment { get; } = originalComment;
        public List<SwapItemSnapshot>? InitialItems { get; set; }
        public Dictionary<SwapSlotRef, SwapItemSnapshot> PendingSource { get; } = [];
        public Dictionary<SwapSlotRef, SwapItemSnapshot> BagTransit { get; } = [];
        public HashSet<SwapSlotRef> FinalizedSlots { get; } = [];
        public int KnownEmpty { get; set; }
        public bool EverMutated { get; set; }
        public bool SortedAfterFinalMutation { get; set; }
    }

    private sealed record ActiveMove(SwapStepDecision Step, SwapItemSnapshot Item, string Description, int ReturnCode)
    {
        public bool IsPull => this.Step.Kind == SwapStepActionKind.PullToBag;
        public bool PendingObserved { get; set; }
    }

    private RetainerVisitState sideA = null!;
    private RetainerVisitState sideB = null!;
    private RetainerVisitState current = null!;
    private RetainerVisitState Other => this.current == this.sideA ? this.sideB : this.sideA;
    private Dictionary<uint, string> initialPlayerHeldUniques = [];
    private ExecState state;
    private DateTime stateEnteredAtUtc;
    private DateTime lastActionAtUtc;
    private DateTime bellLostSinceUtc;
    private DateTime closingListSinceUtc;
    private DateTime retainerInventoryReadySinceUtc;
    private DateTime retainerListReadySinceUtc;
    private bool selectRetainerSent;
    private bool openInventorySent;
    private bool closePrimarySent;
    private bool closeFallbackSent;
    private bool preflightComplete;
    private bool completeAfterClose;
    private bool stopRequested;
    private bool disposed;
    private int noProgressVisits;
    private int pendingAtVisitStart;
    private int movesAtVisitStart;
    private ulong startContentId;
    private string characterKey = string.Empty;
    private bool swapComments;
    private bool swapOrganizationRules;
    private bool autoSortRetainers;
    private bool sortCommandSent;
    private bool sortBusyObserved;
    private DateTime sortSentAtUtc;
    private string sortCommandSummary = string.Empty;
    private ActiveMove? activeMove;

    public RetainerSwapService(
        IFramework framework,
        IGameGui gameGui,
        IDataManager dataManager,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
        RetainerOrganizationStore organizationRules,
        Action saveConfiguration,
        Func<bool> isOtherTaskRunning)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.dataManager = dataManager;
        this.condition = condition;
        this.clientState = clientState;
        this.playerState = playerState;
        this.chatGui = chatGui;
        this.log = log;
        this.inventory = inventory;
        this.organizationRules = organizationRules;
        this.saveConfiguration = saveConfiguration;
        this.isOtherTaskRunning = isOtherTaskRunning;

        this.framework.Update += this.OnFrameworkUpdate;
    }

    public RetainerSwapStatus Status { get; private set; }
    public bool IsRunning => this.Status == RetainerSwapStatus.Running;
    public int TotalPlannedMoves { get; private set; }
    public int CompletedMoves { get; private set; }
    public int SortedRetainerCount { get; private set; }
    public int CompletedVisits { get; private set; }
    public float Progress => this.Status == RetainerSwapStatus.Completed
        ? 1f
        : this.TotalPlannedMoves == 0 ? 0f : Math.Min(1f, (float)this.CompletedMoves / this.TotalPlannedMoves);
    public string CurrentStepDescription { get; private set; } = "空闲";
    public string LastSummaryMessage { get; private set; } = "尚未执行过雇员整仓对换任务。";
    public bool CommentsSwappedInLastRun { get; private set; }
    public bool RulesSwappedInLastRun { get; private set; }
    public IReadOnlyList<string> RecentLogs => this.recentLogs;
    public IReadOnlyList<string> SkippedDetails => this.skippedDetails;

    /// <summary>从当前角色的缓存和玩家实时库存生成预览。</summary>
    public RetainerSwapPlanPreview BuildPreview(string retainerKeyA, string retainerKeyB, bool swapComments)
    {
        var retainers = this.inventory.GetRetainers();
        var a = retainers.FirstOrDefault(retainer => retainer.RetainerKey == retainerKeyA);
        var b = retainers.FirstOrDefault(retainer => retainer.RetainerKey == retainerKeyB);
        var bagEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out _);
        var snapshot = this.inventory.CurrentSnapshot;
        var blocked = string.Empty;
        if (!AreDistinctKeys(retainerKeyA, retainerKeyB))
        {
            blocked = "请选择两名不同的雇员。";
        }
        else if (a?.LastScannedAtUtc is null || b?.LastScannedAtUtc is null || snapshot is null)
        {
            blocked = "请先扫描两名雇员的仓库快照（可在【功能 → 雇员自动扫描】一键扫描）后再预览与执行。";
        }

        if (blocked.Length > 0)
        {
            return new RetainerSwapPlanPreview
            {
                RetainerKeyA = retainerKeyA,
                RetainerNameA = a?.Name ?? string.Empty,
                CommentA = a?.Comment ?? string.Empty,
                RetainerKeyB = retainerKeyB,
                RetainerNameB = b?.Name ?? string.Empty,
                CommentB = b?.Comment ?? string.Empty,
                PlayerBagEmptySlots = bagEmpty,
                UsableBagTransitSlots = Math.Max(0, bagEmpty - RetainerSwapPlanner.BagEmptySlotReserve),
                BlockedReason = blocked,
            };
        }

        return RetainerSwapPlanner.BuildPreview(
            retainerKeyA, a!.Name, a.Comment, this.ReadCachedSlots(snapshot!, retainerKeyA),
            retainerKeyB, b!.Name, b.Comment, this.ReadCachedSlots(snapshot!, retainerKeyB),
            RetainerAddonHelper.ReadPlayerHeldUniqueItemLocations(this.inventory.GetItemMetadata), bagEmpty, swapComments);
    }

    public bool CanStart(string retainerKeyA, string retainerKeyB, bool swapComments, out string reason)
    {
        return this.TryPrepare(retainerKeyA, retainerKeyB, swapComments, out _, out _, out _, out reason);
    }

    /// <summary>使用已有预览核对当前执行条件，无需重新读取库存槽位。</summary>
    public bool CanStartFromPreview(RetainerSwapPlanPreview preview, out string reason)
    {
        if (!this.TryGetAvailableTargets(preview.RetainerKeyA, preview.RetainerKeyB, out _, out _, out reason))
        {
            return false;
        }

        reason = preview.BlockedReason;
        return preview.CanExecute;
    }

    /// <summary>启动对换。仅对换备注时直接完成，无需切换雇员。</summary>
    public bool TryStart(
        string retainerKeyA, string retainerKeyB, bool swapComments, bool swapOrganizationRules, out string message,
        bool autoSortRetainers = true)
    {
        if (!this.TryPrepare(retainerKeyA, retainerKeyB, swapComments, out var a, out var b, out var preview, out message))
        {
            return false;
        }

        this.sideA = new(a, RetainerAddonHelper.ReadRetainerComment(a.RetainerId));
        this.sideB = new(b, RetainerAddonHelper.ReadRetainerComment(b.RetainerId));
        this.initialPlayerHeldUniques = RetainerAddonHelper.ReadPlayerHeldUniqueItemLocations(this.inventory.GetItemMetadata);
        this.startContentId = this.playerState.ContentId;
        this.characterKey = this.inventory.ActiveCharacterKey!;
        this.swapComments = swapComments;
        this.swapOrganizationRules = swapOrganizationRules;
        this.autoSortRetainers = autoSortRetainers;
        this.TotalPlannedMoves = preview.TotalPlannedMoves;
        this.CompletedMoves = 0;
        this.SortedRetainerCount = 0;
        this.CompletedVisits = 0;
        this.CommentsSwappedInLastRun = false;
        this.RulesSwappedInLastRun = false;
        this.LastSummaryMessage = string.Empty;
        this.recentLogs.Clear();
        this.skippedDetails.Clear();
        this.activeMove = null;
        this.preflightComplete = false;
        this.completeAfterClose = false;
        this.stopRequested = false;
        this.noProgressVisits = 0;
        this.lastActionAtUtc = default;
        this.bellLostSinceUtc = default;

        var preferred = RetainerSwapPlanner.ChooseInitialSide(
            preview.MovableSlotsA, preview.TotalSlotsA, preview.MovableSlotsB, preview.TotalSlotsB);
        this.current = preferred == SwapSide.RetainerA ? this.sideA : this.sideB;
        var initiallyOpenRetainerId = this.inventory.ActiveRetainerId;
        if (initiallyOpenRetainerId == a.RetainerId && preview.MovableSlotsA > 0)
        {
            this.current = this.sideA;
        }
        else if (initiallyOpenRetainerId == b.RetainerId && preview.MovableSlotsB > 0)
        {
            this.current = this.sideB;
        }
        else if (initiallyOpenRetainerId != a.RetainerId && initiallyOpenRetainerId != b.RetainerId)
        {
            // 先核对另一侧，让第二次访问直接在优先取货的一侧开始搬运。
            this.current = preferred == SwapSide.RetainerA ? this.sideB : this.sideA;
        }

        this.Status = RetainerSwapStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = true;
        message = $"开始雇员整仓对换：{a.Name} ↔ {b.Name}。";
        this.AppendLog(message);
        if (preview.IsCommentOnlySwap)
        {
            this.RecordConflicts(preview.Conflicts);
            this.Complete();
            message = this.LastSummaryMessage;
        }
        else
        {
            this.BeginVisit(DateTime.UtcNow);
        }

        return true;
    }

    /// <summary>停止发出新操作，已发出的移动核验后再报告结果。</summary>
    public void Stop()
    {
        if (!this.IsRunning)
        {
            return;
        }

        this.stopRequested = true;
        if (this.activeMove is null)
        {
            this.Finish(RetainerSwapStatus.Stopped, "已手动停止雇员整仓对换。");
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.framework.Update -= this.OnFrameworkUpdate;
        this.inventory.SuspendPassiveRetainerScan = false;
        if (this.IsRunning)
        {
            this.Status = RetainerSwapStatus.Stopped;
            this.state = ExecState.Idle;
            this.activeMove = null;
        }
    }

    private bool TryPrepare(
        string keyA, string keyB, bool swapComments, out AutoScanRetainerTarget a, out AutoScanRetainerTarget b,
        out RetainerSwapPlanPreview preview, out string reason)
    {
        preview = null!;
        if (!this.TryGetAvailableTargets(keyA, keyB, out a, out b, out reason))
        {
            return false;
        }

        preview = this.BuildPreview(keyA, keyB, swapComments);
        reason = preview.BlockedReason;
        return preview.CanExecute;
    }

    private bool TryGetAvailableTargets(
        string keyA, string keyB, out AutoScanRetainerTarget a, out AutoScanRetainerTarget b, out string reason)
    {
        a = b = null!;
        if (this.disposed || this.IsRunning || this.isOtherTaskRunning())
        {
            reason = "当前无法启动整仓对换，请先结束正在运行的自动任务。";
            return false;
        }

        if (!AreDistinctKeys(keyA, keyB))
        {
            reason = "请选择两名不同的雇员。";
            return false;
        }

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded
            || string.IsNullOrWhiteSpace(this.inventory.ActiveCharacterKey) || this.IsZoningOrInCombat())
        {
            reason = "请在角色已登录、未切图且未进入战斗时执行整仓对换。";
            return false;
        }

        if (!this.IsBellInterfaceAvailable())
        {
            reason = "请先打开传唤铃雇员列表或雇员仓库。";
            return false;
        }

        var targets = this.inventory.GetRetainerTargetsForAutoScan();
        var targetA = targets.FirstOrDefault(target => target.RetainerKey == keyA && target.IsAvailable);
        var targetB = targets.FirstOrDefault(target => target.RetainerKey == keyB && target.IsAvailable);
        if (targetA is null || targetB is null)
        {
            reason = "所选雇员当前不可用，请确认两名雇员均可从传唤铃访问。";
            return false;
        }

        a = targetA;
        b = targetB;
        reason = string.Empty;
        return true;
    }

    private List<SwapItemSnapshot> ReadCachedSlots(CharacterInventorySnapshot snapshot, string retainerKey)
    {
        var slots = new List<SwapItemSnapshot>();
        foreach (var container in snapshot.Containers)
        {
            if (container.Scope != InventoryScope.Retainer || container.RetainerKey != retainerKey
                || !RetainerAddonHelper.TryMapInventoryType(container.Scope, container.Page, out var type))
            {
                continue;
            }

            foreach (var item in container.Items)
            {
                if (item.ItemId == 0 || item.Quantity <= 0)
                {
                    continue;
                }

                var metadata = this.inventory.GetItemMetadata(item.ItemId);
                var name = string.IsNullOrEmpty(metadata.Name) ? item.ItemName : metadata.Name;
                slots.Add(new((int)type, container.Page, item.Slot, item.ItemId,
                    string.IsNullOrEmpty(name) ? $"物品 #{item.ItemId}" : name, item.IsHq, item.Quantity, metadata.IsUnique));
            }
        }

        return slots;
    }

    private static bool AreDistinctKeys(string keyA, string keyB)
    {
        return !string.IsNullOrWhiteSpace(keyA) && !string.IsNullOrWhiteSpace(keyB)
            && !string.Equals(keyA, keyB, StringComparison.Ordinal);
    }

    private bool IsZoningOrInCombat()
    {
        return this.condition[ConditionFlag.LoggingOut]
            || this.condition[ConditionFlag.BetweenAreas]
            || this.condition[ConditionFlag.BetweenAreas51]
            || this.condition[ConditionFlag.InCombat];
    }

    private unsafe bool IsBellInterfaceAvailable()
    {
        return RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _)
            || (this.inventory.ActiveRetainerId != 0
                && (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
                    || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)));
    }

    private bool IsBellSessionPresent()
    {
        return this.condition[ConditionFlag.OccupiedSummoningBell]
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.RetainerListAddon)
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
            || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
            || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!this.IsRunning)
        {
            return;
        }

        try
        {
            this.Tick(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 雇员整仓对换发生异常。");
            if (this.IsRunning)
            {
                this.Finish(RetainerSwapStatus.Aborted, "雇员整仓对换发生异常，已安全中止。");
            }
        }
    }

    private void Tick(DateTime now)
    {
        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded
            || this.playerState.ContentId != this.startContentId || this.IsZoningOrInCombat())
        {
            this.Finish(RetainerSwapStatus.Aborted, "检测到角色状态变化、切图或战斗，已中止雇员整仓对换。");
            return;
        }

        if (this.IsBellSessionPresent())
        {
            this.bellLostSinceUtc = default;
        }
        else if (this.bellLostSinceUtc == default)
        {
            this.bellLostSinceUtc = now;
        }
        else if ((now - this.bellLostSinceUtc).TotalSeconds >= BellLostGraceSeconds)
        {
            this.Finish(RetainerSwapStatus.Aborted, "已离开传唤铃，雇员整仓对换已中止。");
            return;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
        {
            this.Finish(RetainerSwapStatus.Aborted, $"步骤超时（{this.CurrentStepDescription}），已中止雇员整仓对换。");
            return;
        }

        switch (this.state)
        {
            case ExecState.ClosingUnrelatedRetainer:
            case ExecState.ClosingRetainer:
                this.TickClosing(now);
                break;
            case ExecState.SelectingRetainer:
                this.TickSelecting(now);
                break;
            case ExecState.WaitingForRetainerMenu:
            case ExecState.OpeningRetainerInventory:
                this.TickOpening(now);
                break;
            case ExecState.RetainerExecuteStep:
                this.TickExecuteStep(now);
                break;
            case ExecState.RetainerWaitMoveVerified:
                this.TickVerifyMove(now);
                break;
            case ExecState.RetainerSorting:
                this.TickSorting(now);
                break;
            case ExecState.RetainerSettleAndRefresh:
                this.TickRefresh(now);
                break;
        }
    }

    private unsafe void BeginVisit(DateTime now)
    {
        this.pendingAtVisitStart = this.current.PendingSource.Count;
        this.movesAtVisitStart = this.CompletedMoves;
        if (this.inventory.ActiveRetainerId == this.current.Target.RetainerId)
        {
            if (this.IsCurrentInventoryReady())
            {
                this.EnterOpenWarehouse(now);
            }
            else
            {
                this.EnterState(ExecState.OpeningRetainerInventory, now, $"正在打开雇员仓库：{this.current.Target.Name}");
            }
        }
        else if (this.inventory.ActiveRetainerId != 0
            || !RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            this.EnterState(ExecState.ClosingUnrelatedRetainer, now, "正在退出当前雇员并返回传唤铃列表……");
        }
        else
        {
            this.retainerListReadySinceUtc = now.AddSeconds(-InterRetainerDelaySeconds);
            this.EnterState(ExecState.SelectingRetainer, now, $"正在选择雇员：{this.current.Target.Name}");
        }
    }

    private unsafe void TickSelecting(DateTime now)
    {
        var target = this.current.Target;
        var waitingDescription = $"正在进入雇员菜单：{target.Name}";
        if (this.IsCurrentInventoryReady())
        {
            this.EnterOpenWarehouse(now);
            return;
        }

        if (this.inventory.ActiveRetainerId == target.RetainerId
            && (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon)
                || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
                || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)))
        {
            this.EnterState(ExecState.WaitingForRetainerMenu, now, waitingDescription);
            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.ClickTalk(talk);
                this.lastActionAtUtc = now;
            }

            if (this.selectRetainerSent)
            {
                this.EnterState(ExecState.WaitingForRetainerMenu, now, waitingDescription);
            }

            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out var list))
        {
            this.retainerListReadySinceUtc = default;
            if (this.selectRetainerSent || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectStringAddon))
            {
                this.EnterState(ExecState.WaitingForRetainerMenu, now, waitingDescription);
            }

            return;
        }

        if (this.retainerListReadySinceUtc == default)
        {
            this.retainerListReadySinceUtc = now;
        }

        if ((now - this.retainerListReadySinceUtc).TotalSeconds < InterRetainerDelaySeconds
            || !this.CanFireAction(now)
            || (this.selectRetainerSent && (now - this.lastActionAtUtc).TotalSeconds < MenuActionRetrySeconds))
        {
            return;
        }

        var entries = RetainerAddonHelper.ReadRetainerListEntries(list);
        var listIndex = ResolveRetainerListIndex(entries, target);
        if (listIndex < 0)
        {
            this.log.Debug($"[StockMate] 整仓对换未找到雇员：{target.Name}，排序 {target.SortOrder}，列表 {entries.Count} 行。");
            this.Finish(RetainerSwapStatus.Aborted, $"无法在传唤铃列表中选择雇员“{target.Name}”，已中止雇员整仓对换。");
            return;
        }

        // 回调可能返回 false，但原生界面仍会推进。以下一帧的界面状态确认结果。
        var fired = RetainerAddonHelper.SelectRetainerInList(list, listIndex);
        this.selectRetainerSent = true;
        this.lastActionAtUtc = now;
        this.log.Debug($"[StockMate] 整仓对换选择雇员：{target.Name}，排序 {target.SortOrder}，列表 {entries.Count} 行，选中 {listIndex}，回调返回 {fired}。");
    }

    private static int ResolveRetainerListIndex(List<RetainerListUiEntry> entries, AutoScanRetainerTarget target)
    {
        var match = entries.FindIndex(entry => entry.IsActive && string.Equals(entry.Name, target.Name, StringComparison.Ordinal));
        if (match < 0)
        {
            match = entries.FindIndex(entry => string.Equals(entry.Name, target.Name, StringComparison.Ordinal));
        }

        if (match < 0)
        {
            match = entries.FindIndex(entry => entry.ListIndex == target.SortOrder && entry.IsActive);
        }

        return match >= 0 ? entries[match].ListIndex : target.IsAvailable && target.SortOrder >= 0 ? target.SortOrder : -1;
    }

    private unsafe void TickOpening(DateTime now)
    {
        if (this.IsCurrentInventoryReady())
        {
            this.EnterOpenWarehouse(now);
            return;
        }

        if (!this.CanFireAction(now))
        {
            return;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            RetainerAddonHelper.ClickTalk(talk);
            this.lastActionAtUtc = now;
            return;
        }

        if ((this.openInventorySent && (now - this.lastActionAtUtc).TotalSeconds < MenuActionRetrySeconds)
            || this.inventory.ActiveRetainerId != this.current.Target.RetainerId
            || !RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out var menu))
        {
            return;
        }

        if (this.state == ExecState.WaitingForRetainerMenu)
        {
            this.EnterState(ExecState.OpeningRetainerInventory, now, $"正在打开雇员仓库：{this.current.Target.Name}");
        }

        var index = RetainerAddonHelper.FindManageItemsEntryIndex(menu, out var text);
        if (index < 0 || text.Contains("出售", StringComparison.Ordinal) || text.Contains("市场", StringComparison.Ordinal))
        {
            this.log.Debug($"[StockMate] 整仓对换拒绝仓库菜单项：索引 {index}，文本「{text}」。");
            this.Finish(RetainerSwapStatus.Aborted, "未找到安全的道具管理菜单项，已中止雇员整仓对换。");
            return;
        }

        var fired = RetainerAddonHelper.SelectStringIndex(menu, index);
        this.openInventorySent = true;
        this.lastActionAtUtc = now;
        this.log.Debug($"[StockMate] 整仓对换打开仓库：索引 {index}，文本「{text}」，回调返回 {fired}。");
    }

    private void EnterOpenWarehouse(DateTime now)
    {
        this.retainerInventoryReadySinceUtc = now;
        this.EnterState(ExecState.RetainerExecuteStep, now, $"正在核对雇员仓库：{this.current.Target.Name}");
    }

    private unsafe bool IsCurrentInventoryReady()
    {
        return this.inventory.ActiveRetainerId == this.current.Target.RetainerId
            && RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _);
    }

    private void TickExecuteStep(DateTime now)
    {
        if (!this.IsCurrentInventoryReady() || (now - this.lastActionAtUtc).TotalSeconds < MoveCooldownSeconds
            || RetainerAddonHelper.HasPendingInventoryOperations())
        {
            return;
        }

        this.current.KnownEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out var allRetainerPagesLoaded);
        if (!allRetainerPagesLoaded
            && ((now - this.retainerInventoryReadySinceUtc).TotalSeconds < RetainerLoadGraceSeconds
                || RetainerAddonHelper.GetAvailableSlotCount(InventoryScope.Retainer) != RetainerSwapPlanner.RetainerTotalSlots
                || (this.current.InitialItems is null && this.current.Target.ExpectedItemCount > 0
                    && this.current.KnownEmpty == RetainerSwapPlanner.RetainerTotalSlots)))
        {
            return;
        }

        var bagEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out var allBagPagesLoaded);
        if (!allBagPagesLoaded)
        {
            return;
        }

        if (!this.preflightComplete && !this.ScanBeforeMoving(now, bagEmpty))
        {
            return;
        }

        var other = this.Other;
        var decision = RetainerSwapPlanner.DecideNextActionAtRetainer(
            this.current.BagTransit.Keys.ToList(), other.BagTransit.Keys.ToList(), this.current.PendingSource.Keys.ToList(),
            FindFirstEmptySlot(InventoryScope.Retainer), FindFirstEmptySlot(InventoryScope.PlayerBag),
            bagEmpty, other.PendingSource.Count, other.KnownEmpty, otherInitialized: true);
        switch (decision.Kind)
        {
            case SwapStepActionKind.DepositFromBag:
            case SwapStepActionKind.PullToBag:
                this.BeginMove(decision, now);
                break;
            case SwapStepActionKind.Complete:
                this.EndVisit(now, complete: true);
                break;
            case SwapStepActionKind.SwitchToOtherRetainer:
                if (this.CompletedMoves != this.movesAtVisitStart || this.current.PendingSource.Count != this.pendingAtVisitStart)
                {
                    this.noProgressVisits = 0;
                }
                else if (++this.noProgressVisits >= 2)
                {
                    this.Finish(RetainerSwapStatus.Aborted, "连续访问两名雇员均无法继续中转，已安全中止。");
                    return;
                }

                this.EndVisit(now, complete: false);
                break;
            case SwapStepActionKind.Stuck:
                this.Finish(RetainerSwapStatus.Aborted, decision.Reason);
                break;
        }
    }

    private bool ScanBeforeMoving(DateTime now, int bagEmpty)
    {
        // 两边都实读后才开始搬运，避免旧缓存漏掉两仓同时持有的唯一物品。
        this.current.InitialItems = RetainerAddonHelper.ReadAllLiveNonEmptySlots(InventoryScope.Retainer, this.inventory.GetItemMetadata);
        if (this.current.InitialItems.Count + this.current.KnownEmpty != RetainerSwapPlanner.RetainerTotalSlots)
        {
            return false;
        }

        if (this.Other.InitialItems is null)
        {
            this.EndVisit(now, complete: false);
            return false;
        }

        // 两次扫描之间没有移动，玩家持有快照不包含本次中转物品。
        foreach (var (itemId, location) in RetainerAddonHelper.ReadPlayerHeldUniqueItemLocations(this.inventory.GetItemMetadata))
        {
            this.initialPlayerHeldUniques.TryAdd(itemId, location);
        }

        var a = this.sideA;
        var b = this.sideB;
        var live = RetainerSwapPlanner.BuildPreview(
            a.Target.RetainerKey, a.Target.Name, a.OriginalComment, a.InitialItems!,
            b.Target.RetainerKey, b.Target.Name, b.OriginalComment, b.InitialItems!,
            this.initialPlayerHeldUniques, bagEmpty, this.swapComments);
        this.RecordConflicts(live.Conflicts);
        this.TotalPlannedMoves = live.TotalPlannedMoves;

        if (!live.CanExecute)
        {
            this.Finish(RetainerSwapStatus.Aborted, $"实时仓库核对未通过：{live.BlockedReason}");
            return false;
        }

        foreach (var side in new[] { a, b })
        {
            foreach (var item in side.InitialItems!)
            {
                if (!live.SkippedUniqueItemIds.Contains(item.ItemId))
                {
                    side.PendingSource.Add(new(item.ContainerKey, item.Page, item.Slot), item);
                }
            }
        }

        this.preflightComplete = true;
        this.pendingAtVisitStart = this.current.PendingSource.Count;
        this.AppendLog($"实时仓库核对完成：{a.Target.Name} 可搬运 {live.MovableSlotsA} 格，{b.Target.Name} 可搬运 {live.MovableSlotsB} 格。");
        if (live.IsCommentOnlySwap)
        {
            this.EndVisit(now, complete: true);
            return false;
        }

        var firstSide = RetainerSwapPlanner.ChooseInitialSide(live.MovableSlotsA, live.TotalSlotsA, live.MovableSlotsB, live.TotalSlotsB);
        var first = firstSide == SwapSide.RetainerA ? a : b;
        if (this.current != first)
        {
            this.EndVisit(now, complete: false);
            return false;
        }

        return true;
    }

    private static SwapSlotRef? FindFirstEmptySlot(InventoryScope scope)
    {
        return RetainerAddonHelper.TryFindFirstEmptySlot(scope, out var slot)
            ? new SwapSlotRef((int)slot.InventoryType, slot.Page, slot.Slot)
            : null;
    }

    private void BeginMove(SwapStepDecision decision, DateTime now)
    {
        var pull = decision.Kind == SwapStepActionKind.PullToBag;
        var expected = pull ? this.current.PendingSource[decision.Source] : this.current.BagTransit[decision.Source];
        var srcRead = TryReadSlot(decision.Source, out var src);
        var dstRead = TryReadSlot(decision.Destination, out var dst);
        var srcMatches = srcRead && src.Matches(expected);
        var dstEmpty = dstRead && dst.IsEmpty;
        var inFinalized = !pull && this.current.FinalizedSlots.Contains(decision.Destination);
        if (!srcMatches || !dstEmpty || inFinalized)
        {
            this.log.Debug($"[StockMate] 整仓对换移动前核验失败：pull={pull}，"
                + $"源第 {decision.Source.Page} 页第 {decision.Source.Slot + 1} 格，srcRead={srcRead}，srcMatches={srcMatches}，"
                + $"预期物品={expected.ItemId}×{expected.Quantity}（HQ={expected.IsHq}），实际物品={src.ItemId}×{src.Quantity}（HQ={src.IsHq}）；"
                + $"目标第 {decision.Destination.Page} 页第 {decision.Destination.Slot + 1} 格，dstRead={dstRead}，dstEmpty={dstEmpty}，"
                + $"目标物品={dst.ItemId}×{dst.Quantity}，inFinalized={inFinalized}。");
            this.Finish(RetainerSwapStatus.Aborted, "检测到源槽位或目标槽位发生变化，已安全中止雇员整仓对换。");
            return;
        }

        var retainer = this.current.Target.Name;
        var direction = pull ? $"{retainer} → 玩家背包" : $"玩家背包 → {retainer}";
        var description = $"{direction}：{expected.ItemName}×{expected.Quantity}（第 {decision.Source.Page} 页 → 第 {decision.Destination.Page} 页）";
        if (!RetainerAddonHelper.TryMoveLiveSlot(
                (InventoryType)decision.Source.ContainerKey, decision.Source.Slot,
                (InventoryType)decision.Destination.ContainerKey, decision.Destination.Slot, out var returnCode))
        {
            this.Finish(RetainerSwapStatus.Aborted, $"无法发起移动：{description}。");
            return;
        }

        var pendingNow = RetainerAddonHelper.HasPendingInventoryOperations();
        this.log.Debug($"[StockMate] 整仓对换发起移动：{description}，rc={returnCode}，pending={pendingNow}。");
        if (returnCode != 0 && !pendingNow)
        {
            this.log.Debug($"[StockMate] 整仓对换移动返回非零结果码 {returnCode}，暂未检测到待处理操作，将继续核验槽位。");
        }

        this.activeMove = new(decision, expected, description, returnCode) { PendingObserved = pendingNow };
        this.lastActionAtUtc = now;
        this.EnterState(ExecState.RetainerWaitMoveVerified, now, $"正在核验：{description}");
    }

    private readonly record struct LiveSlotContents(uint ItemId, bool IsHq, int Quantity)
    {
        public bool IsEmpty => this.ItemId == 0 || this.Quantity == 0;

        public bool Matches(SwapItemSnapshot item)
        {
            return this.ItemId == item.ItemId && this.IsHq == item.IsHq && this.Quantity == item.Quantity;
        }
    }

    private static bool TryReadSlot(SwapSlotRef slot, out LiveSlotContents contents)
    {
        var read = RetainerAddonHelper.TryReadLiveSlot((InventoryType)slot.ContainerKey, slot.Slot,
            out var itemId, out var isHq, out var quantity, out _);
        contents = new(itemId, isHq, quantity);
        return read;
    }

    private void TickVerifyMove(DateTime now)
    {
        var move = this.activeMove!;
        var elapsed = now - this.stateEnteredAtUtc;
        var hasPending = RetainerAddonHelper.HasPendingInventoryOperations();
        if (hasPending)
        {
            move.PendingObserved = true;
            if (elapsed.TotalSeconds < MoveVerifyTimeoutSeconds)
            {
                return;
            }

            this.log.Debug($"[StockMate] 整仓对换核验超时，库存操作仍在等待处理：{move.Description}，rc={move.ReturnCode}。");
        }
        else if (!move.PendingObserved && elapsed.TotalSeconds < NoPendingSettleSeconds)
        {
            return;
        }

        var src = default(LiveSlotContents);
        var dst = default(LiveSlotContents);
        var read = !hasPending && this.IsCurrentInventoryReady() && TryReadSlot(move.Step.Source, out src)
            && TryReadSlot(move.Step.Destination, out dst);
        if (read && src.IsEmpty && dst.Matches(move.Item))
        {
            if (move.IsPull)
            {
                this.current.PendingSource.Remove(move.Step.Source);
                this.Other.BagTransit.Add(move.Step.Destination, move.Item);
            }
            else
            {
                this.current.BagTransit.Remove(move.Step.Source);
                this.current.FinalizedSlots.Add(move.Step.Destination);
            }

            this.CompletedMoves++;
            this.current.EverMutated = true;
            this.current.KnownEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out _);
            this.log.Debug($"[StockMate] 整仓对换核验完成：{move.Description}（{elapsed.TotalMilliseconds:F0}ms，rc={move.ReturnCode}，pendingSeen={move.PendingObserved}）。");
            this.AppendLog($"已搬运：{move.Description}");
        }
        else if (elapsed.TotalSeconds < MoveVerifyTimeoutSeconds)
        {
            return;
        }
        else if (move.IsPull && read && src.Matches(move.Item) && dst.IsEmpty)
        {
            this.current.PendingSource.Remove(move.Step.Source);
            this.RecordSkipped($"{move.Description}，取出超时，物品仍在原雇员仓库。");
        }
        else
        {
            var unchanged = read && src.Matches(move.Item) && dst.IsEmpty;
            this.RecordSkipped($"{move.Description}，{(unchanged ? "存入超时，物品仍在玩家背包。" : "移动结果无法核实。")}");
            if (unchanged)
            {
                this.activeMove = null;
            }

            this.Finish(this.stopRequested ? RetainerSwapStatus.Stopped : RetainerSwapStatus.Aborted,
                unchanged ? "雇员整仓对换已停止。" : "移动结果无法核实，已停止雇员整仓对换。");
            return;
        }

        this.activeMove = null;
        if (this.stopRequested)
        {
            this.Finish(RetainerSwapStatus.Stopped, "已手动停止雇员整仓对换。");
        }
        else
        {
            this.EnterState(ExecState.RetainerExecuteStep, now, $"正在对换雇员仓库：{this.current.Target.Name}");
        }
    }

    private void EndVisit(DateTime now, bool complete)
    {
        this.completeAfterClose = complete;
        var isFinalVisitForCurrent = this.preflightComplete
            && this.current.PendingSource.Count == 0
            && this.current.BagTransit.Count == 0
            && this.Other.PendingSource.Count == 0;
        if (this.autoSortRetainers && isFinalVisitForCurrent && !this.current.SortedAfterFinalMutation
            && this.current.EverMutated && this.current.KnownEmpty < RetainerSwapPlanner.RetainerTotalSlots)
        {
            this.EnterState(ExecState.RetainerSorting, now, $"正在自动整理雇员仓库：{this.current.Target.Name}");
            return;
        }

        this.EnterRefresh(now);
    }

    private void TickSorting(DateTime now)
    {
        if (!this.IsCurrentInventoryReady())
        {
            return;
        }

        if (!this.sortCommandSent)
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds < RetainerMutationSettleSeconds
                || RetainerAddonHelper.HasPendingInventoryOperations()
                || RetainerAddonHelper.IsActiveRetainerSorting())
            {
                return;
            }

            var sent = RetainerAddonHelper.TryExecuteNativeRetainerSort(this.gameGui, this.dataManager, out this.sortCommandSummary);
            this.current.SortedAfterFinalMutation = true;
            if (!sent)
            {
                var message = $"未能触发自动整理：{this.current.Target.Name}，已跳过并继续。";
                this.log.Debug($"[StockMate] {message} {this.sortCommandSummary}");
                this.AppendLog(message);
                this.EnterRefresh(now);
                return;
            }

            this.sortCommandSent = true;
            this.sortSentAtUtc = now;
            this.lastActionAtUtc = now;
            this.SortedRetainerCount++;
            var started = $"已触发游戏自带整理：{this.current.Target.Name}。";
            RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var startIdx, out var startPct);
            this.log.Debug($"[StockMate] {started} {this.sortCommandSummary}，sortIdx={startIdx}，pct={startPct}。");
            this.AppendLog(started);
            return;
        }

        var busy = RetainerAddonHelper.IsActiveRetainerSorting() || RetainerAddonHelper.HasPendingInventoryOperations();
        this.sortBusyObserved |= busy;
        var elapsed = now - this.sortSentAtUtc;
        if ((!busy && elapsed.TotalSeconds >= RetainerSortSettleSeconds)
            || elapsed.TotalSeconds >= RetainerSortWaitTimeoutSeconds)
        {
            RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var sortIdx, out var sortPct);
            this.log.Debug($"[StockMate] 对换整理等待结束：{this.current.Target.Name}，{this.sortCommandSummary}，elapsedMs={elapsed.TotalMilliseconds:F0}，busy={busy}，busySeen={this.sortBusyObserved}，sortIdx={sortIdx}，pct={sortPct}。");
            this.EnterRefresh(now);
        }
    }

    private void EnterRefresh(DateTime now)
    {
        this.EnterState(ExecState.RetainerSettleAndRefresh, now, $"正在刷新雇员仓库缓存：{this.current.Target.Name}");
    }

    private void TickRefresh(DateTime now)
    {
        if ((now - this.stateEnteredAtUtc).TotalSeconds < RetainerMutationSettleSeconds
            || !this.IsCurrentInventoryReady()
            || RetainerAddonHelper.HasPendingInventoryOperations()
            || !this.inventory.TryRefreshActiveRetainerAfterMutation(this.current.Target.RetainerId))
        {
            return;
        }

        this.current.KnownEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out _);
        this.EnterState(ExecState.ClosingRetainer, now, $"正在退出雇员仓库：{this.current.Target.Name}");
    }

    private void TickClosing(DateTime now)
    {
        if (!this.DriveCloseRetainerToList(now))
        {
            return;
        }

        if (this.state == ExecState.ClosingUnrelatedRetainer)
        {
            this.retainerListReadySinceUtc = now;
            this.EnterState(ExecState.SelectingRetainer, now, $"正在选择雇员：{this.current.Target.Name}");
            return;
        }

        this.CompletedVisits++;
        if (this.completeAfterClose)
        {
            this.Complete();
        }
        else
        {
            this.current = this.Other;
            this.retainerListReadySinceUtc = now;
            this.EnterState(ExecState.SelectingRetainer, now, $"正在选择雇员：{this.current.Target.Name}");
            this.movesAtVisitStart = this.CompletedMoves;
            this.pendingAtVisitStart = this.current.PendingSource.Count;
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

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectStringAddon, out var menu))
        {
            if (!this.closePrimarySent && this.CanFireAction(now))
            {
                var fired = RetainerAddonHelper.TryExitRetainerSelectString(menu, useLastEntryFallback: false);
                this.closePrimarySent = true;
                this.lastActionAtUtc = now;
                this.log.Debug($"[StockMate] 整仓对换退出雇员菜单：返回操作，回调返回 {fired}。");
            }
            else if (this.closePrimarySent && !this.closeFallbackSent
                && (now - this.lastActionAtUtc).TotalSeconds >= CloseFallbackTriggerSeconds)
            {
                var fired = RetainerAddonHelper.TryExitRetainerSelectString(menu, useLastEntryFallback: true);
                this.closeFallbackSent = true;
                this.lastActionAtUtc = now;
                this.log.Debug($"[StockMate] 整仓对换退出雇员菜单：末项兜底，回调返回 {fired}。");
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

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            this.closingListSinceUtc = default;
            return false;
        }

        if (this.closingListSinceUtc == default)
        {
            this.closingListSinceUtc = now;
        }

        return this.inventory.ActiveRetainerId == 0 || (now - this.closingListSinceUtc).TotalSeconds >= 0.6d;
    }

    private void Complete()
    {
        var summary = "雇员整仓对换完成。";
        if (this.autoSortRetainers && this.SortedRetainerCount > 0)
        {
            summary += $"已自动整理 {this.SortedRetainerCount} 名雇员仓库。";
        }
        if (this.swapComments)
        {
            if (this.TrySwapComments())
            {
                summary += "备注已对换。";
            }
            else
            {
                summary += "备注对换失败，请核对两名雇员的备注。";
            }
        }

        if (this.swapOrganizationRules)
        {
            this.RulesSwappedInLastRun = this.organizationRules.SwapRetainerAssignments(
                this.characterKey, this.sideA.Target.RetainerKey, this.sideB.Target.RetainerKey);
            summary += this.RulesSwappedInLastRun ? "分仓规则归属已对换。" : "两名雇员均无分仓规则归属。";
            try
            {
                this.saveConfiguration();
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[StockMate] 保存对换后的分仓规则失败。");
                summary += "分仓规则配置保存失败。";
            }
        }

        this.Finish(RetainerSwapStatus.Completed, summary);
    }

    private bool TrySwapComments()
    {
        var a = this.sideA;
        var b = this.sideB;
        var idA = a.Target.RetainerId;
        var idB = b.Target.RetainerId;
        try
        {
            this.CommentsSwappedInLastRun = RetainerAddonHelper.TrySetRetainerComment(idA, b.OriginalComment)
                && RetainerAddonHelper.TrySetRetainerComment(idB, a.OriginalComment);
            if (this.CommentsSwappedInLastRun)
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 对换雇员备注失败。");
        }

        try
        {
            var restoredA = RetainerAddonHelper.TrySetRetainerComment(idA, a.OriginalComment);
            var restoredB = RetainerAddonHelper.TrySetRetainerComment(idB, b.OriginalComment);
            if (!restoredA || !restoredB)
            {
                this.AppendLog("无法确认两名雇员的备注均已恢复。");
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 恢复雇员备注失败。");
        }

        return false;
    }

    private void Finish(RetainerSwapStatus status, string summary)
    {
        var unverified = this.activeMove;
        var transitCount = this.sideA.BagTransit.Count + this.sideB.BagTransit.Count;
        this.Status = status;
        this.state = ExecState.Idle;
        this.activeMove = null;
        this.CurrentStepDescription = "空闲";
        this.inventory.SuspendPassiveRetainerScan = false;
        if (status != RetainerSwapStatus.Completed && this.clientState.IsLoggedIn && this.playerState.IsLoaded
            && this.playerState.ContentId == this.startContentId && !this.IsZoningOrInCombat() && this.IsCurrentInventoryReady()
            && !RetainerAddonHelper.HasPendingInventoryOperations())
        {
            this.inventory.TryRefreshActiveRetainerAfterMutation(this.current.Target.RetainerId);
        }

        this.inventory.RequestImmediateRefresh();
        this.inventory.FlushSaveNow();

        summary += $"已核验 {this.CompletedMoves} 次移动，访问雇员仓库 {this.CompletedVisits} 次，记录 {this.skippedDetails.Count} 条跳过详情。";
        if (transitCount > 0 || unverified is not null)
        {
            summary += unverified is null
                ? $"仍有 {transitCount} 格中转物品留在玩家背包。"
                : $"已记录 {transitCount} 格背包中转物品，另有一次移动结果待核对，请检查背包和当前雇员仓库。";
        }

        this.LastSummaryMessage = summary;
        this.AppendLog(summary);
        this.log.Information($"[StockMate] {summary}");
        this.chatGui.Print($"[StockMate] {summary}");
    }

    private void RecordConflicts(IReadOnlyList<SwapConflictEntry> conflicts)
    {
        foreach (var group in conflicts.GroupBy(static entry => (entry.Side, entry.Page, entry.Slot)))
        {
            var entry = group.First();
            var reasons = string.Join(" ", group.Select(static conflict => conflict.Reason));
            this.RecordSkipped($"{entry.RetainerName} 第 {entry.Page} 页第 {entry.Slot + 1} 格「{entry.ItemName}」：{reasons}");
        }
    }

    private void RecordSkipped(string detail)
    {
        this.skippedDetails.Add(detail);
        this.AppendLog($"已跳过：{detail}");
    }

    private void AppendLog(string message)
    {
        this.recentLogs.Add(message);
        if (this.recentLogs.Count > MaxRecentLogs)
        {
            this.recentLogs.RemoveAt(0);
        }
    }

    private void EnterState(ExecState next, DateTime now, string description)
    {
        this.log.Debug($"[StockMate] 整仓对换状态：{this.state} → {next}（{description}）。");
        this.state = next;
        this.stateEnteredAtUtc = now;
        this.selectRetainerSent = false;
        this.sortCommandSent = false;
        this.sortBusyObserved = false;
        this.sortSentAtUtc = default;
        this.sortCommandSummary = string.Empty;
        this.openInventorySent = false;
        this.closePrimarySent = false;
        this.closeFallbackSent = false;
        this.closingListSinceUtc = default;
        this.CurrentStepDescription = description;
    }

    private bool CanFireAction(DateTime now) => (now - this.lastActionAtUtc).TotalSeconds >= ActionThrottleSeconds;
}
