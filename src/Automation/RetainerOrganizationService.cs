using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum OrganizationExecStatus
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,
    Aborted = 4,
}

/// <summary>
/// 雇员分仓整理执行器：支持「背包材料一键归位」与「跨雇员自动重整」。
/// 纯非破坏性 MoveItemSlot 执行，支持同规则多雇员满仓自动顺延、背包安全余量分批中转，
/// 并保护未被选中的玩家背包同类槽位不被误存。
/// </summary>
public sealed class RetainerOrganizationService : IDisposable
{
    private const double InterRetainerDelaySeconds = 0.35d;
    private const double ActionThrottleSeconds = 0.25d;
    private const double MoveCooldownSeconds = 0.30d;
    private const double MoveVerifyTimeoutSeconds = 3.5d;
    private const double CloseFallbackTriggerSeconds = 0.75d;
    private const double RetainerMutationSettleSeconds = 0.40d;
    private const double RetainerSortSettleSeconds = 0.80d;
    private const double RetainerSortWaitTimeoutSeconds = 4.5d;
    private const double StepTimeoutSeconds = 12.0d;
    private const double BellLostGraceSeconds = 1.8d;
    private const int BagEmptySlotReserve = 1;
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
    private readonly Func<bool> isOtherTaskRunning;
    private readonly List<string> recentLogs = [];
    private readonly List<string> skippedDetails = [];
    private readonly HashSet<string> sortedRetainerKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> retainersAwaitingSort = new(StringComparer.Ordinal);

    private OrganizationPlanMode activeMode;
    private ExecState state = ExecState.Idle;
    private List<OrgItemTask> tasks = [];
    private Dictionary<string, AutoScanRetainerTarget> liveRetainerMap = new(StringComparer.Ordinal);
    private Dictionary<string, int> initialRetainerOccupancy = new(StringComparer.Ordinal);
    private List<RetainerVisit> currentRoundVisits = [];
    private int currentVisitIndex;
    private int retainerTaskIndex;
    private bool isDepositPhase;
    private bool hitBagSpaceReserve;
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
    private bool autoSortRetainers;
    private bool mutatedInCurrentVisit;
    private DateTime sortSentAtUtc;
    private string sortCommandSummary = string.Empty;
    private ActiveMoveContext? activeMove;

    public RetainerOrganizationService(
        IFramework framework,
        IGameGui gameGui,
        IDataManager dataManager,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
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
        this.isOtherTaskRunning = isOtherTaskRunning;

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ExecState
    {
        Idle = 0,
        ClosingUnrelatedRetainer = 1,
        SelectingRetainer = 2,
        WaitingForRetainerMenu = 3,
        OpeningRetainerInventory = 4,
        RetainerExecuteMove = 5,
        RetainerWaitMoveVerified = 6,
        RetainerSettleAndRefresh = 7,
        ClosingRetainer = 8,
        RetainerSorting = 9,
    }

    private enum VisitKind
    {
        SourceRetrieve = 1,
        TargetDeposit = 2,
        SortOnly = 3,
    }

    private enum MoveKind
    {
        RetrieveToBag = 1,
        DepositToTarget = 2,
    }

    private sealed class OrgItemTask
    {
        public required uint ItemId { get; init; }

        public required string ItemName { get; init; }

        public required bool IsHq { get; init; }

        public required uint StackSize { get; init; }

        public required string MatchedRuleName { get; init; }

        public required List<string> CandidateTargetKeys { get; init; }

        public int ActiveTargetIndex { get; set; }

        public required HashSet<string> RemainingSourceRetainers { get; init; }

        public HashSet<(int ContainerKey, int Slot)> ProtectedPlayerBagSlots { get; } = [];

        public int PendingDepositQuantity { get; set; }

        public bool AllTargetsFull { get; set; }

        public bool TimedOutInCurrentStep { get; set; }

        public string? ActiveTargetKey => this.ActiveTargetIndex >= 0 && this.ActiveTargetIndex < this.CandidateTargetKeys.Count
            ? this.CandidateTargetKeys[this.ActiveTargetIndex]
            : null;

        public string DisplayLabel => $"{this.ItemName}[{(this.IsHq ? "HQ" : "NQ")}]";
    }

    private sealed record RetainerVisit(VisitKind Kind, AutoScanRetainerTarget Retainer);

    private sealed record ActiveMoveContext(
        OrgItemTask Task,
        MoveKind Kind,
        InventoryType SrcContainer,
        int SrcSlot,
        int SrcPage,
        InventoryType DstContainer,
        int DstSlot,
        int DstPage,
        int BeforeSrcQty,
        int BeforeDstQty,
        string Description);

    public OrganizationExecStatus Status { get; private set; } = OrganizationExecStatus.Idle;

    public bool IsRunning => this.Status == OrganizationExecStatus.Running;

    public OrganizationPlanMode ActiveMode => this.activeMode;

    public int TotalPlannedEntries { get; private set; }

    public int CompletedMoves { get; private set; }
    public int SortedRetainerCount => this.sortedRetainerKeys.Count;

    public int StackedSaves { get; private set; }

    public int CompletedVisits { get; private set; }

    public int TotalPlannedVisits { get; private set; }

    public float Progress => this.IsRunning
        ? Math.Clamp((float)this.CompletedVisits / Math.Max(1, this.TotalPlannedVisits), 0.05f, 0.95f)
        : (this.Status == OrganizationExecStatus.Completed ? 1f : 0f);

    public string CurrentStepDescription { get; private set; } = "空闲";

    public string LastSummaryMessage { get; private set; } = "尚未执行过分仓归位或跨雇员重整任务。";

    public IReadOnlyList<string> RecentLogs => this.recentLogs;

    public IReadOnlyList<string> SkippedDetails => this.skippedDetails;

    public string ModeDisplayName => this.activeMode == OrganizationPlanMode.BagToRetainers
        ? "背包一键归位"
        : "跨雇员自动重整";

    public unsafe int GetLivePlayerBagEmptySlots()
    {
        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            return 0;
        }

        return RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out _);
    }

    public unsafe bool CanStart(IReadOnlyList<OrganizationMoveEntry> selectedEntries, out string reason)
    {
        if (this.IsRunning)
        {
            reason = "已有分仓归位或跨雇员重整任务正在运行。";
            return false;
        }

        if (this.isOtherTaskRunning())
        {
            reason = "当前有其他自动扫描、堆叠合并或批量处置任务正在运行，请先等待完成或停止。";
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
            reason = "当前正在切图或登出，无法执行分仓整理。";
            return false;
        }

        if (this.condition[ConditionFlag.InCombat])
        {
            reason = "战斗状态下禁止执行分仓整理。";
            return false;
        }

        if (!selectedEntries.Any(static e => e.CanExecute))
        {
            reason = "当前没有勾选可执行的待归位/待搬运条目。";
            return false;
        }

        if (!this.IsBellInterfaceAvailable())
        {
            reason = "请先与传唤铃交互打开雇员列表（RetainerList）或停留在雇员界面后再执行。";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public unsafe bool TryStart(
        OrganizationPlanMode mode,
        IReadOnlyList<OrganizationMoveEntry> selectedEntries,
        out string message,
        bool autoSortRetainers = true)
    {
        if (!this.CanStart(selectedEntries, out message))
        {
            return false;
        }

        this.skippedDetails.Clear();
        this.sortedRetainerKeys.Clear();
        this.retainersAwaitingSort.Clear();
        this.autoSortRetainers = autoSortRetainers;
        this.activeMode = mode;
        this.CompletedMoves = 0;
        this.StackedSaves = 0;
        this.CompletedVisits = 0;
        this.currentRoundVisits = [];
        this.currentVisitIndex = 0;
        this.retainerTaskIndex = 0;
        this.isDepositPhase = false;
        this.hitBagSpaceReserve = false;
        this.depositedMovesThisRound = 0;
        this.activeMove = null;

        this.liveRetainerMap = this.inventory.GetRetainerTargetsForAutoScan()
            .ToDictionary(static t => t.RetainerKey, StringComparer.Ordinal);
        this.initialRetainerOccupancy = this.inventory.GetRetainers()
            .ToDictionary(static r => r.RetainerKey, static r => r.CachedItemCount, StringComparer.Ordinal);

        var actionable = selectedEntries.Where(static e => e.CanExecute).ToList();
        var bagSelectedItemQualities = actionable
            .Where(static e => e.SourceScope == InventoryScope.PlayerBag)
            .Select(static e => (e.ItemId, e.IsHq))
            .ToHashSet();

        // 按 (ItemId, IsHq, TargetRetainerKey) 聚合待搬运任务；同一物品有多个来源雇员时合并成一个任务跟踪。
        var taskMap = new Dictionary<(uint ItemId, bool IsHq, string TargetKey), OrgItemTask>();
        var plannedEntryCount = 0;

        foreach (var entry in actionable)
        {
            if (string.IsNullOrEmpty(entry.TargetRetainerKey)
                || !this.liveRetainerMap.TryGetValue(entry.TargetRetainerKey, out var liveTarget)
                || !liveTarget.IsAvailable)
            {
                this.RecordSkipped($"{entry.DisplayName}[{(entry.IsHq ? "HQ" : "NQ")}]", $"目标雇员“{entry.TargetRetainerName}”当前不可用，已跳过");
                continue;
            }

            if (entry.SourceScope == InventoryScope.Retainer)
            {
                if (string.IsNullOrEmpty(entry.SourceRetainerKey)
                    || !this.liveRetainerMap.TryGetValue(entry.SourceRetainerKey, out var liveSource)
                    || !liveSource.IsAvailable)
                {
                    this.RecordSkipped($"{entry.DisplayName}[{(entry.IsHq ? "HQ" : "NQ")}]", $"源雇员“{entry.SourceName}”当前不可用，已跳过");
                    continue;
                }
            }

            // 构造以预演推荐目标为首位、同规则其余可用雇员为自动顺延备选的目标队列
            var orderedCandidates = new List<string> { entry.TargetRetainerKey };
            foreach (var cand in entry.RuleCandidateRetainerKeys)
            {
                if (!string.Equals(cand, entry.TargetRetainerKey, StringComparison.Ordinal)
                    && this.liveRetainerMap.TryGetValue(cand, out var candTarget)
                    && candTarget.IsAvailable)
                {
                    orderedCandidates.Add(cand);
                }
            }

            var taskKey = (entry.ItemId, entry.IsHq, entry.TargetRetainerKey);
            if (!taskMap.TryGetValue(taskKey, out var task))
            {
                task = new OrgItemTask
                {
                    ItemId = entry.ItemId,
                    ItemName = entry.DisplayName,
                    IsHq = entry.IsHq,
                    StackSize = Math.Max(1u, entry.StackSize),
                    MatchedRuleName = entry.MatchedRuleName,
                    CandidateTargetKeys = orderedCandidates,
                    RemainingSourceRetainers = new HashSet<string>(StringComparer.Ordinal),
                };

                // 若该 (ItemId, IsHq) 在玩家背包中原本已有物品但玩家并未勾选“背包归位”，保护原有背包槽位不被误存或污染！
                if (!bagSelectedItemQualities.Contains((entry.ItemId, entry.IsHq)))
                {
                    foreach (var bagSlot in RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, entry.ItemId, entry.IsHq))
                    {
                        task.ProtectedPlayerBagSlots.Add(((int)bagSlot.InventoryType, bagSlot.Slot));
                    }
                }

                taskMap[taskKey] = task;
            }

            if (entry.SourceScope == InventoryScope.PlayerBag)
            {
                var liveBagQty = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, entry.ItemId, entry.IsHq)
                    .Sum(static s => s.Quantity);
                if (liveBagQty > 0)
                {
                    task.PendingDepositQuantity += liveBagQty;
                    plannedEntryCount++;
                }
            }
            else if (entry.SourceScope == InventoryScope.Retainer && !string.IsNullOrEmpty(entry.SourceRetainerKey))
            {
                if (task.RemainingSourceRetainers.Add(entry.SourceRetainerKey))
                {
                    plannedEntryCount++;
                }
            }
        }

        var validTasks = taskMap.Values
            .Where(static t => t.PendingDepositQuantity > 0 || t.RemainingSourceRetainers.Count > 0)
            .ToList();

        if (validTasks.Count == 0)
        {
            message = "所选条目在当前背包或雇员中已无需搬运（可能已被移动或目标不可用）。";
            return false;
        }

        this.tasks = validTasks;
        this.TotalPlannedEntries = plannedEntryCount;

        var distinctSources = validTasks.SelectMany(static t => t.RemainingSourceRetainers).Distinct(StringComparer.Ordinal).Count();
        var distinctTargets = validTasks
            .Select(static t => t.ActiveTargetKey)
            .Where(static k => !string.IsNullOrEmpty(k))
            .Distinct(StringComparer.Ordinal)
            .Count();
        this.TotalPlannedVisits = Math.Max(1, distinctSources + distinctTargets);

        var now = DateTime.UtcNow;
        this.startContentId = this.playerState.ContentId;
        this.bellLostSinceUtc = default;
        this.retainerListReadySinceUtc = default;
        this.nextMoveReadyAtUtc = now;
        this.Status = OrganizationExecStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = true;

        this.AppendLog($"开始分仓整理（{this.ModeDisplayName}）：共 {this.TotalPlannedEntries} 项计划搬运，涉及约 {this.TotalPlannedVisits} 次雇员访问。");
        this.BeginNextRound(now);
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
            OrganizationExecStatus.Stopped,
            $"已手动停止分仓整理（已完成 {this.CompletedMoves} 次移动，其中直接叠加省格 {this.StackedSaves} 次）。",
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

            case ExecState.RetainerSorting:
                this.TickRetainerSorting(now);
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
            this.Finish(OrganizationExecStatus.Aborted, "角色状态变化或已退出登录，已自动中止分仓整理。", printChat: true);
            return false;
        }

        if (this.condition[ConditionFlag.LoggingOut]
            || this.condition[ConditionFlag.BetweenAreas]
            || this.condition[ConditionFlag.BetweenAreas51])
        {
            this.Finish(OrganizationExecStatus.Aborted, "检测到切图或登出，已自动中止分仓整理。", printChat: true);
            return false;
        }

        if (this.condition[ConditionFlag.InCombat])
        {
            this.Finish(OrganizationExecStatus.Aborted, "检测到进入战斗，已自动中止分仓整理。", printChat: true);
            return false;
        }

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
                    OrganizationExecStatus.Aborted,
                    "检测到已离开传唤铃交互状态，已自动中止分仓整理（所有物品均安全保留在背包或雇员仓库中）。",
                    printChat: true);
                return false;
            }
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds
            && this.state != ExecState.RetainerExecuteMove
            && this.state != ExecState.RetainerWaitMoveVerified)
        {
            this.Finish(
                OrganizationExecStatus.Aborted,
                $"步骤超时（{this.CurrentStepDescription}），已自动中止分仓整理。",
                printChat: true);
            return false;
        }

        return true;
    }

    private void BeginNextRound(DateTime now)
    {
        // 1) 如果背包里已经有待存入目标雇员的物品，先执行存入轮次以最大化释放背包中转空间！
        var depositVisits = this.BuildDepositVisits();
        if (depositVisits.Count > 0 && (this.hitBagSpaceReserve || !this.HasPendingSourceRetainers() || this.activeMode == OrganizationPlanMode.BagToRetainers || this.HasInitialBagDepositsOnly()))
        {
            this.isDepositPhase = true;
            this.depositedMovesThisRound = 0;
            this.currentRoundVisits = depositVisits;
            this.currentVisitIndex = 0;
            this.StartCurrentVisit(now);
            return;
        }

        // 2) 从源雇员取出错位物品到背包（优先取出同时作为高占用目标的雇员，提前腾出目标格位！）
        if (!this.hitBagSpaceReserve)
        {
            var sourceVisits = this.BuildSourceVisits();
            if (sourceVisits.Count > 0)
            {
                this.isDepositPhase = false;
                this.currentRoundVisits = sourceVisits;
                this.currentVisitIndex = 0;
                this.StartCurrentVisit(now);
                return;
            }
        }

        // 3) 再检查是否还有待存入（例如全自动顺延到了同规则下一名备用雇员）
        if (depositVisits.Count > 0)
        {
            this.isDepositPhase = true;
            this.depositedMovesThisRound = 0;
            this.currentRoundVisits = depositVisits;
            this.currentVisitIndex = 0;
            this.StartCurrentVisit(now);
            return;
        }

        // 备用目标可能始终未被使用，收尾时补整理因此延后的仓库。
        if (this.retainersAwaitingSort.Count > 0)
        {
            var sortVisits = this.liveRetainerMap.Values
                .Where(retainer => this.retainersAwaitingSort.Contains(retainer.RetainerKey))
                .OrderBy(static retainer => retainer.SortOrder)
                .Select(static retainer => new RetainerVisit(VisitKind.SortOnly, retainer))
                .ToList();
            if (sortVisits.Count > 0)
            {
                this.currentRoundVisits = sortVisits;
                this.currentVisitIndex = 0;
                this.TotalPlannedVisits = Math.Max(this.TotalPlannedVisits, this.CompletedVisits + sortVisits.Count);
                this.StartCurrentVisit(now);
                return;
            }
        }

        if (this.hitBagSpaceReserve && this.HasPendingSourceRetainers())
        {
            this.Finish(
                OrganizationExecStatus.Completed,
                $"已完成 {this.CompletedMoves} 次安全搬运（直接叠加省格 {this.StackedSaves} 次）；背包空位已达安全余量且暂无可继续释放的暂存项，请清理部分背包空位后再次继续。",
                printChat: true);
            return;
        }

        var summary = this.CompletedMoves > 0
            ? $"分仓整理完成（{this.ModeDisplayName}）：共完成 {this.CompletedMoves} 次安全移动（其中直接叠加省格 {this.StackedSaves} 次）。"
            : $"分仓整理检查完成：所选条目当前均已在目标位置或无需移动。";
        this.Finish(OrganizationExecStatus.Completed, summary, printChat: true);
    }

    private bool HasInitialBagDepositsOnly()
    {
        // 只要存在背包已有待存件且本轮尚未开始拉取源雇员，优先清完背包再拉雇员，防死锁且最大化中转空间！
        return this.CompletedVisits == 0 && this.tasks.Any(static t => t.PendingDepositQuantity > 0 && !t.AllTargetsFull);
    }

    private bool HasPendingSourceRetainers()
    {
        return this.tasks.Any(static t => t.RemainingSourceRetainers.Count > 0 && !t.AllTargetsFull);
    }

    private List<RetainerVisit> BuildSourceVisits()
    {
        var activeId = this.inventory.ActiveRetainerId;
        var targetKeys = this.tasks
            .Where(static t => !t.AllTargetsFull && !string.IsNullOrEmpty(t.ActiveTargetKey))
            .Select(static t => t.ActiveTargetKey!)
            .ToHashSet(StringComparer.Ordinal);

        var sourceKeys = this.tasks
            .Where(static t => !t.AllTargetsFull)
            .SelectMany(static t => t.RemainingSourceRetainers)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var targets = new List<AutoScanRetainerTarget>();
        foreach (var key in sourceKeys)
        {
            if (this.liveRetainerMap.TryGetValue(key, out var target) && target.IsAvailable)
            {
                targets.Add(target);
            }
        }

        return targets
            .OrderBy(t => activeId != 0 && t.RetainerId == activeId ? 0 : 1)
            .ThenByDescending(t => targetKeys.Contains(t.RetainerKey)
                ? (this.initialRetainerOccupancy.TryGetValue(t.RetainerKey, out var occ) ? occ : 0)
                : -1)
            .ThenBy(static t => t.SortOrder)
            .Select(static t => new RetainerVisit(VisitKind.SourceRetrieve, t))
            .ToList();
    }

    private List<RetainerVisit> BuildDepositVisits()
    {
        var activeId = this.inventory.ActiveRetainerId;
        var keys = this.tasks
            .Where(static t => !t.AllTargetsFull && t.PendingDepositQuantity > 0 && !string.IsNullOrEmpty(t.ActiveTargetKey))
            .Select(static t => t.ActiveTargetKey!)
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

        return targets
            .OrderBy(t => activeId != 0 && t.RetainerId == activeId ? 0 : 1)
            .ThenBy(static t => t.SortOrder)
            .Select(static t => new RetainerVisit(VisitKind.TargetDeposit, t))
            .ToList();
    }

    private unsafe void StartCurrentVisit(DateTime now)
    {
        this.mutatedInCurrentVisit = false;
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.retainerTaskIndex = 0;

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
        var label = visit.Kind switch
        {
            VisitKind.SourceRetrieve => "取出错位材料",
            VisitKind.SortOnly => "自动整理仓库",
            _ => "归位存入材料",
        };
        this.CurrentStepDescription = $"正在打开雇员（{label}）：{visit.Retainer.Name}";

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

        if ((now - this.retainerListReadySinceUtc).TotalSeconds < InterRetainerDelaySeconds || !this.CanFireAction(now))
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
            var idx = RetainerAddonHelper.FindManageItemsEntryIndex(selectString, out _);
            if (idx >= 0 && RetainerAddonHelper.SelectStringIndex(selectString, idx))
            {
                this.openInventorySent = true;
                this.lastActionAtUtc = now;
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
                this.Finish(OrganizationExecStatus.Aborted, $"雇员“{retainer.Name}”仓库窗口未就绪，已中止分仓整理。", printChat: true);
            }

            return;
        }

        if (RetainerAddonHelper.HasPendingInventoryOperations())
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
            {
                this.Finish(OrganizationExecStatus.Aborted, "库存操作长时间未完成，已中止分仓整理。", printChat: true);
            }

            return;
        }

        if (now < this.nextMoveReadyAtUtc)
        {
            return;
        }

        if (visit.Kind == VisitKind.SortOnly)
        {
            this.EndRetainerVisit(now, retainer, allowSort: true);
            return;
        }

        while (this.retainerTaskIndex < this.tasks.Count)
        {
            var task = this.tasks[this.retainerTaskIndex];
            if (task.TimedOutInCurrentStep)
            {
                task.TimedOutInCurrentStep = false;
                if (visit.Kind == VisitKind.SourceRetrieve)
                {
                    task.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
                else
                {
                    task.PendingDepositQuantity = 0;
                }

                this.retainerTaskIndex++;
                continue;
            }

            if (task.AllTargetsFull)
            {
                this.retainerTaskIndex++;
                continue;
            }

            if (visit.Kind == VisitKind.SourceRetrieve)
            {
                if (task.RemainingSourceRetainers.Contains(retainer.RetainerKey))
                {
                    var launched = this.TryLaunchTransfer(
                        task,
                        InventoryScope.Retainer,
                        retainer.Name,
                        InventoryScope.PlayerBag,
                        "背包",
                        MoveKind.RetrieveToBag,
                        maxTransferQuantity: int.MaxValue,
                        emptySlotReserve: BagEmptySlotReserve,
                        excludedDstSlots: task.ProtectedPlayerBagSlots,
                        excludedSrcSlots: null,
                        now,
                        out var needSpace);
                    if (launched)
                    {
                        return;
                    }

                    if (needSpace)
                    {
                        this.hitBagSpaceReserve = true;
                        this.AppendLog($"背包空位已达安全余量（保留 {BagEmptySlotReserve} 格），暂缓从“{retainer.Name}”取出，先切去目标雇员存入腾出空间。");
                        this.EndRetainerVisit(now, retainer, allowSort: false);
                        return;
                    }

                    task.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
            }
            else if (visit.Kind == VisitKind.TargetDeposit)
            {
                if (string.Equals(task.ActiveTargetKey, retainer.RetainerKey, StringComparison.Ordinal)
                    && task.PendingDepositQuantity > 0)
                {
                    var launched = this.TryLaunchTransfer(
                        task,
                        InventoryScope.PlayerBag,
                        "背包",
                        InventoryScope.Retainer,
                        retainer.Name,
                        MoveKind.DepositToTarget,
                        maxTransferQuantity: task.PendingDepositQuantity,
                        emptySlotReserve: 0,
                        excludedDstSlots: null,
                        excludedSrcSlots: task.ProtectedPlayerBagSlots,
                        now,
                        out var needSpace);
                    if (launched)
                    {
                        return;
                    }

                    if (needSpace)
                    {
                        // 目标雇员满仓：若同规则下还有下一名可用雇员，自动无缝顺延！
                        if (task.ActiveTargetIndex + 1 < task.CandidateTargetKeys.Count)
                        {
                            task.ActiveTargetIndex++;
                            var nextKey = task.ActiveTargetKey!;
                            var nextName = this.liveRetainerMap.TryGetValue(nextKey, out var nextRet) ? nextRet.Name : nextKey;
                            this.AppendLog($"雇员“{retainer.Name}”已满，规则【{task.MatchedRuleName}】中的 {task.DisplayLabel} 自动顺延至下一名雇员“{nextName}”。");
                        }
                        else
                        {
                            task.AllTargetsFull = true;
                            this.RecordSkipped(
                                task.DisplayLabel,
                                $"规则【{task.MatchedRuleName}】下所有雇员均已满仓，剩余 {task.PendingDepositQuantity} 个已安全保留在背包");
                        }
                    }
                    else
                    {
                        task.PendingDepositQuantity = 0;
                    }
                }
            }

            this.retainerTaskIndex++;
        }

        this.EndRetainerVisit(now, retainer, allowSort: !this.hitBagSpaceReserve && !this.HasFutureWorkForRetainer(retainer.RetainerKey));
    }

    private bool HasFutureWorkForRetainer(string retainerKey)
    {
        return this.tasks.Any(task => !task.AllTargetsFull
            && (task.RemainingSourceRetainers.Contains(retainerKey)
                || ((task.PendingDepositQuantity > 0 || task.RemainingSourceRetainers.Count > 0)
                    && task.CandidateTargetKeys.IndexOf(retainerKey) >= task.ActiveTargetIndex)));
    }

    private void EndRetainerVisit(DateTime now, AutoScanRetainerTarget retainer, bool allowSort)
    {
        var key = retainer.RetainerKey;
        if (this.autoSortRetainers && this.mutatedInCurrentVisit)
        {
            this.retainersAwaitingSort.Add(key);
        }

        if (allowSort && this.retainersAwaitingSort.Remove(key) && !this.sortedRetainerKeys.Contains(key)
            && RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out _) < RetainerSwapPlanner.RetainerTotalSlots)
        {
            this.EnterState(ExecState.RetainerSorting, now);
            return;
        }

        this.EnterState(ExecState.RetainerSettleAndRefresh, now);
    }

    private unsafe void TickRetainerSorting(DateTime now)
    {
        var retainer = this.currentRoundVisits[this.currentVisitIndex].Retainer;
        this.CurrentStepDescription = $"正在自动整理雇员仓库：{retainer.Name}";
        if (this.sortSentAtUtc == default)
        {
            var elapsed = (now - this.stateEnteredAtUtc).TotalSeconds;
            if (elapsed < RetainerMutationSettleSeconds)
            {
                return;
            }

            if (elapsed < RetainerSortWaitTimeoutSeconds
                && this.inventory.ActiveRetainerId == retainer.RetainerId
                && !RetainerAddonHelper.HasPendingInventoryOperations()
                && !RetainerAddonHelper.IsActiveRetainerSorting()
                && RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(this.gameGui, out _))
            {
                if (RetainerAddonHelper.TryExecuteNativeRetainerSort(this.gameGui, this.dataManager, out this.sortCommandSummary))
                {
                    this.sortSentAtUtc = now;
                    this.lastActionAtUtc = now;
                    this.sortedRetainerKeys.Add(retainer.RetainerKey);
                    var started = $"已触发游戏自带整理：{retainer.Name}。";
                    this.AppendLog(started);
                    RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var startIdx, out var startPct);
                    this.log.Debug($"[StockMate] {started} {this.sortCommandSummary}，sortIdx={startIdx}，pct={startPct}。");
                    return;
                }
            }
            else if (elapsed < RetainerSortWaitTimeoutSeconds)
            {
                return;
            }

            var message = $"未能触发自动整理：{retainer.Name}，已跳过并继续。";
            this.AppendLog(message);
            this.log.Debug($"[StockMate] {message} {this.sortCommandSummary}");
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
            return;
        }

        var sinceSent = (now - this.sortSentAtUtc).TotalSeconds;
        if (sinceSent >= RetainerSortWaitTimeoutSeconds
            || (sinceSent >= RetainerSortSettleSeconds && !RetainerAddonHelper.IsActiveRetainerSorting()
                && !RetainerAddonHelper.HasPendingInventoryOperations()))
        {
            RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var sortIdx, out var sortPct);
            this.log.Debug($"[StockMate] 分仓整理等待结束：{retainer.Name}，{this.sortCommandSummary}，elapsedMs={sinceSent * 1000:F0}，sortIdx={sortIdx}，pct={sortPct}。");
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
        }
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
            if (RetainerAddonHelper.HasPendingInventoryOperations())
            {
                this.Finish(OrganizationExecStatus.Aborted, "库存操作超时，移动结果尚未核实，已中止分仓整理。", printChat: true);
                return;
            }

            this.activeMove.Task.TimedOutInCurrentStep = true;
            this.RecordSkipped(this.activeMove.Task.DisplayLabel, $"移动超时未生效（{this.activeMove.Description}），已安全跳过");
            this.activeMove = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteMove, now);
        }
    }

    private void TickRetainerSettleAndRefresh(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.CurrentStepDescription = $"正在刷新雇员仓库缓存：{visit.Retainer.Name}";

        if ((now - this.stateEnteredAtUtc).TotalSeconds < RetainerMutationSettleSeconds
            || RetainerAddonHelper.HasPendingInventoryOperations())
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

        if (visit.Kind != VisitKind.SortOnly && !this.isDepositPhase && this.hitBagSpaceReserve)
        {
            this.BeginNextRound(now);
            return;
        }

        this.currentVisitIndex++;
        if (this.currentVisitIndex < this.currentRoundVisits.Count)
        {
            this.StartCurrentVisit(now);
            return;
        }

        if (visit.Kind != VisitKind.SortOnly && this.isDepositPhase && this.hitBagSpaceReserve && this.HasPendingSourceRetainers() && this.depositedMovesThisRound > 0)
        {
            this.hitBagSpaceReserve = false;
            this.AppendLog($"已完成一批目标归位（{this.depositedMovesThisRound} 次存入），自动继续拉取剩余错位材料……");
        }

        this.BeginNextRound(now);
    }

    private unsafe bool TryLaunchTransfer(
        OrgItemTask task,
        InventoryScope srcScope,
        string srcLabel,
        InventoryScope dstScope,
        string dstLabel,
        MoveKind kind,
        int maxTransferQuantity,
        int emptySlotReserve,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedDstSlots,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSrcSlots,
        DateTime now,
        out bool needMoreSpace)
    {
        needMoreSpace = false;

        var srcSpecs = RetainerAddonHelper.FindLiveItemSlots(srcScope, task.ItemId, task.IsHq)
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();
        if (srcSpecs.Count == 0)
        {
            return false;
        }

        var dstSpecs = RetainerAddonHelper.FindLiveItemSlots(dstScope, task.ItemId, task.IsHq)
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
            task.StackSize,
            partialSrcOnly: false,
            maxTransferQuantity: maxTransferQuantity,
            emptySlotReserve: emptySlotReserve,
            currentDstEmptyCount: emptyCount,
            excludedDstSlots: excludedDstSlots,
            excludedSrcSlots: excludedSrcSlots);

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

        var dstText = dst.Quantity > 0 ? $"页{dst.Page}×{dst.Quantity}" : $"页{dst.Page}空格";
        var desc = $"{srcLabel} → {dstLabel}：{task.DisplayLabel}（页{src.Page}×{src.Quantity} → {dstText}）";
        this.CurrentStepDescription = $"正在搬运：{desc}";
        this.activeMove = new ActiveMoveContext(
            task,
            kind,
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
        this.EnterState(ExecState.RetainerWaitMoveVerified, now);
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

        if (RetainerAddonHelper.HasPendingInventoryOperations() || !RetainerAddonHelper.TryReadLiveSlotDetailed(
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

        var itemId = move.Task.ItemId;
        var isHq = move.Task.IsHq;
        var srcEmptied = srcItemId == 0 || srcQty == 0;
        var srcReduced = srcEmptied || (srcItemId == itemId && srcIsHq == isHq && srcQty < move.BeforeSrcQty);
        var dstIncreased = dstItemId == itemId && dstIsHq == isHq && dstQty > move.BeforeDstQty;

        if (srcReduced && dstIncreased)
        {
            var actualMoved = srcEmptied ? move.BeforeSrcQty : Math.Max(0, move.BeforeSrcQty - srcQty);
            this.CompletedMoves++;
            this.mutatedInCurrentVisit = true;
            if (srcEmptied && move.BeforeDstQty > 0)
            {
                this.StackedSaves++;
            }

            if (move.Kind == MoveKind.RetrieveToBag)
            {
                move.Task.PendingDepositQuantity += actualMoved;
            }
            else if (move.Kind == MoveKind.DepositToTarget)
            {
                move.Task.PendingDepositQuantity = Math.Max(0, move.Task.PendingDepositQuantity - actualMoved);
                this.depositedMovesThisRound++;
            }

            this.AppendLog($"已归位：{move.Description}（实移 {actualMoved}）");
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

    private void Finish(OrganizationExecStatus finalStatus, string summary, bool printChat)
    {
        if (finalStatus == OrganizationExecStatus.Completed && this.SortedRetainerCount > 0)
        {
            summary += $"已自动整理 {this.SortedRetainerCount} 名雇员仓库。";
        }

        this.Status = finalStatus;
        this.state = ExecState.Idle;
        this.activeMove = null;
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
        this.sortSentAtUtc = default;
        this.sortCommandSummary = string.Empty;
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
