using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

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
public sealed partial class RetainerOrganizationService : IDisposable
{
    private const double RetainerSortSettleSeconds = 0.80d;
    private const double RetainerSortWaitTimeoutSeconds = 4.5d;
    private const int BagEmptySlotReserve = 1;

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
    private readonly AutomationTaskLog taskLog = new();
    private readonly RetainerNavigationDriver navigation;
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
    private DateTime nextMoveReadyAtUtc;
    private DateTime bellLostSinceUtc;
    private bool autoSortRetainers;
    private bool mutatedInCurrentVisit;
    private DateTime sortSentAtUtc;
    private string sortCommandSummary = string.Empty;
    private ActiveSlotMove<OrgItemTask, MoveKind>? activeMove;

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
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.PreferName);
        this.isOtherTaskRunning = isOtherTaskRunning;

        this.framework.Update += this.OnFrameworkUpdate;
    }

    private enum ExecState
    {
        Idle = 0,
        NavigatingToRetainer = 1,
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

    public string LastSummaryMessage { get; private set; } = "暂无分仓整理记录。";

    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;

    public IReadOnlyList<string> SkippedDetails => this.taskLog.SkippedDetails;

    public string ModeDisplayName => this.activeMode == OrganizationPlanMode.BagToRetainers
        ? "一键将背包物品存入雇员仓库"
        : "在雇员仓库之间整理物品";

    public unsafe int GetLivePlayerBagEmptySlots()
    {
        return AutomationGuards.GetLivePlayerBagEmptySlots(this.clientState, this.playerState);
    }

    public unsafe bool CanStart(IReadOnlyList<OrganizationMoveEntry> selectedEntries, out string reason)
    {
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning, this.isOtherTaskRunning, out reason))
        {
            return false;
        }

        var actionable = selectedEntries.Where(static e => e.CanExecute).ToList();
        if (actionable.Count == 0)
        {
            reason = "请勾选需要移动的物品。";
            return false;
        }

        if (actionable.All(InvolvesSaddleBag))
        {
            reason = "所选物品涉及陆行鸟鞍囊，当前自动执行仅处理背包与雇员仓库之间的搬运。";
            return false;
        }

        if (!this.navigation.IsBellInterfaceAvailable())
        {
            reason = "请打开传唤铃，停留在雇员列表或雇员界面。";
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

        this.taskLog.SkippedDetails.Clear();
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
            .Where(static e => e.SourceScope == InventoryScope.PlayerBag && !InvolvesSaddleBag(e))
            .Select(static e => (e.ItemId, e.IsHq))
            .ToHashSet();

        // 按 (ItemId, IsHq, TargetRetainerKey) 聚合待搬运任务；同一物品有多个来源雇员时合并成一个任务跟踪。
        var taskMap = new Dictionary<(uint ItemId, bool IsHq, string TargetKey), OrgItemTask>();
        var plannedEntryCount = 0;

        foreach (var entry in actionable)
        {
            if (InvolvesSaddleBag(entry))
            {
                this.RecordSkipped($"{entry.DisplayName}[{(entry.IsHq ? "HQ" : "NQ")}]", "当前自动执行仅处理背包与雇员仓库之间的搬运，已跳过陆行鸟鞍囊相关项");
                continue;
            }

            if (string.IsNullOrEmpty(entry.TargetRetainerKey)
                || !this.liveRetainerMap.TryGetValue(entry.TargetRetainerKey, out var liveTarget)
                || !liveTarget.IsAvailable)
            {
                this.RecordSkipped($"{entry.DisplayName}[{(entry.IsHq ? "HQ" : "NQ")}]", $"当前无法将物品存入雇员“{entry.TargetRetainerName}”的仓库");
                continue;
            }

            if (entry.SourceScope == InventoryScope.Retainer)
            {
                if (string.IsNullOrEmpty(entry.SourceRetainerKey)
                    || !this.liveRetainerMap.TryGetValue(entry.SourceRetainerKey, out var liveSource)
                    || !liveSource.IsAvailable)
                {
                    this.RecordSkipped($"{entry.DisplayName}[{(entry.IsHq ? "HQ" : "NQ")}]", $"当前无法从雇员“{entry.SourceName}”的仓库取出物品");
                    continue;
                }
            }

            // 构造以预演推荐目标为首位、同规则其余可用雇员为自动顺延备选的目标队列
            var orderedCandidates = new List<string> { entry.TargetRetainerKey };
            foreach (var cand in entry.RuleCandidateRetainerKeys)
            {
                if (!string.Equals(cand, entry.TargetRetainerKey, StringComparison.Ordinal)
                    && !OrganizationStorageKeys.IsAnySaddleBagKey(cand)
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
            message = "当前没有可移动的物品，请核对物品位置和雇员状态。";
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
        this.nextMoveReadyAtUtc = now;
        this.Status = OrganizationExecStatus.Running;
        this.inventory.SuspendPassiveRetainerScan = true;

        this.AppendLog($"开始分仓整理（{this.ModeDisplayName}），共 {this.TotalPlannedEntries} 项，预计需要打开雇员仓库 {this.TotalPlannedVisits} 次。");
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
            $"已手动停止分仓整理，已移动 {this.CompletedMoves} 次，节省 {this.StackedSaves} 格。",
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
            case ExecState.NavigatingToRetainer:
                this.TickNavigatingToRetainer(now);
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
        var requireBell = true;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now,
                this.state is ExecState.NavigatingToRetainer or ExecState.ClosingRetainer
                    ? this.navigation.PhaseEnteredAtUtc : this.stateEnteredAtUtc,
                ref this.bellLostSinceUtc,
                requireBell, this.state is not (ExecState.RetainerExecuteMove or ExecState.RetainerWaitMoveVerified),
                this.CurrentStepDescription, out var reason))
        {
            this.Finish(OrganizationExecStatus.Aborted, reason, printChat: true);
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
                $"已移动 {this.CompletedMoves} 次，节省 {this.StackedSaves} 格。背包空位不足，请腾出空间后继续整理。",
                printChat: true);
            return;
        }

        var summary = this.CompletedMoves > 0
            ? $"分仓整理完成（{this.ModeDisplayName}），已移动 {this.CompletedMoves} 次，节省 {this.StackedSaves} 格。"
            : "检查完成，所选物品无需移动。";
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

    private void Finish(OrganizationExecStatus finalStatus, string summary, bool printChat)
    {
        if (finalStatus == OrganizationExecStatus.Completed && this.SortedRetainerCount > 0)
        {
            summary += $"已自动整理 {this.SortedRetainerCount} 名雇员的仓库。";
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
    }

    private void RecordSkipped(string label, string reason) => this.taskLog.RecordSkipped($"{label}：{reason}");

    private void AppendLog(string message) => this.taskLog.AppendLog(message);

    private static bool InvolvesSaddleBag(OrganizationMoveEntry entry) =>
        entry.SourceScope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag
        || entry.TargetScope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag
        || OrganizationStorageKeys.IsAnySaddleBagKey(entry.TargetRetainerKey);
}
