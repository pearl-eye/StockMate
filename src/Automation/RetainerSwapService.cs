using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using StockMate.Rules;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

/// <summary>通过玩家背包中转，逐格核验两名雇员的整仓对换。</summary>
public sealed partial class RetainerSwapService : IDisposable
{
    private const double NoPendingSettleSeconds = 0.15d;
    private const double RetainerSortSettleSeconds = 0.80d;
    private const double RetainerSortWaitTimeoutSeconds = 4.5d;
    private const double RetainerLoadGraceSeconds = 2.0d;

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
    private readonly AutomationTaskLog taskLog = new();
    private readonly RetainerNavigationDriver navigation;

    private enum ExecState
    {
        Idle,
        NavigatingToRetainer,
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
        public HashSet<uint>? OtherHeldUniqueIds { get; set; }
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
    private DateTime bellLostSinceUtc;
    private DateTime retainerInventoryReadySinceUtc;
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
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.Swap);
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
    public string LastSummaryMessage { get; private set; } = "暂无雇员仓库对换记录。";
    public bool CommentsSwappedInLastRun { get; private set; }
    public bool RulesSwappedInLastRun { get; private set; }
    public IReadOnlyList<string> RecentLogs => this.taskLog.RecentLogs;
    public IReadOnlyList<string> SkippedDetails => this.taskLog.SkippedDetails;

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
            blocked = "请在「功能」页点击「一键扫描全部雇员」，再预览对换结果。";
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

        var equippedUniqueA = ReadCachedEquippedUniqueIds(snapshot!, retainerKeyA);
        var equippedUniqueB = ReadCachedEquippedUniqueIds(snapshot!, retainerKeyB);
        return RetainerSwapPlanner.BuildPreview(
            retainerKeyA, a!.Name, a.Comment, this.ReadCachedSlots(snapshot!, retainerKeyA),
            retainerKeyB, b!.Name, b.Comment, this.ReadCachedSlots(snapshot!, retainerKeyB),
            RetainerAddonHelper.ReadPlayerHeldUniqueItemLocations(this.inventory.GetItemMetadata), bagEmpty, swapComments,
            equippedUniqueA, equippedUniqueB);
    }

    private HashSet<uint>? ReadCachedEquippedUniqueIds(CharacterInventorySnapshot snapshot, string retainerKey)
    {
        if (!snapshot.RetainerEquippedByKey.TryGetValue(retainerKey, out var equipped) || equipped.ItemIds.Count == 0)
        {
            return null;
        }

        HashSet<uint>? uniqueIds = null;
        foreach (var itemId in equipped.ItemIds)
        {
            if (itemId != 0 && this.inventory.GetItemMetadata(itemId).IsUnique)
            {
                uniqueIds ??= [];
                uniqueIds.Add(itemId);
            }
        }

        return uniqueIds;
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
        this.taskLog.RecentLogs.Clear();
        this.taskLog.SkippedDetails.Clear();
        this.activeMove = null;
        this.preflightComplete = false;
        this.completeAfterClose = false;
        this.stopRequested = false;
        this.noProgressVisits = 0;
        this.navigation.LastActionAtUtc = default;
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
        message = $"开始对换雇员仓库：{a.Name} ↔ {b.Name}。";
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
            this.Finish(RetainerSwapStatus.Stopped, "已手动停止对换雇员仓库。");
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
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.disposed || this.IsRunning, this.isOtherTaskRunning, out reason))
        {
            return false;
        }

        if (!AreDistinctKeys(keyA, keyB))
        {
            reason = "请选择两名不同的雇员。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(this.inventory.ActiveCharacterKey))
        {
            reason = "请在角色登录、地图加载完成且脱离战斗后对换仓库。";
            return false;
        }

        if (!this.navigation.IsBellInterfaceAvailable())
        {
            reason = "请打开传唤铃，进入雇员列表或雇员仓库。";
            return false;
        }

        var targets = this.inventory.GetRetainerTargetsForAutoScan();
        var targetA = targets.FirstOrDefault(target => target.RetainerKey == keyA && target.IsAvailable);
        var targetB = targets.FirstOrDefault(target => target.RetainerKey == keyB && target.IsAvailable);
        if (targetA is null || targetB is null)
        {
            reason = "请确认可以在雇员列表中选择这两名雇员。";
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
                this.Finish(RetainerSwapStatus.Aborted, "对换仓库时出错，任务已停止。请核对背包和雇员库存。");
            }
        }
    }

    private void Tick(DateTime now)
    {
        var requireBell = true;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now,
                this.state is ExecState.NavigatingToRetainer or ExecState.ClosingRetainer
                    ? this.navigation.PhaseEnteredAtUtc : this.stateEnteredAtUtc,
                ref this.bellLostSinceUtc,
                requireBell, true,
                this.CurrentStepDescription, out var reason))
        {
            this.Finish(RetainerSwapStatus.Aborted, reason);
            return;
        }

        switch (this.state)
        {
            case ExecState.NavigatingToRetainer:
                this.TickNavigatingToRetainer(now);
                break;
            case ExecState.ClosingRetainer:
                this.TickClosing(now);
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

    private void Complete()
    {
        var summary = "雇员仓库对换完成。";
        if (this.autoSortRetainers && this.SortedRetainerCount > 0)
        {
            summary += $"已自动整理 {this.SortedRetainerCount} 名雇员的仓库。";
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
            summary += this.RulesSwappedInLastRun ? "两名雇员的分仓规则已对换。" : "两名雇员都没有分仓规则。";
            try
            {
                this.saveConfiguration();
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[StockMate] 保存对换后的分仓规则失败。");
                summary += "保存分仓规则失败。";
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
                this.AppendLog("请检查两名雇员的备注是否已恢复。");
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
            && this.playerState.ContentId == this.startContentId && !AutomationGuards.IsZoningOrInCombat(this.condition) && this.IsCurrentInventoryReady()
            && !RetainerAddonHelper.HasPendingInventoryOperations())
        {
            this.inventory.TryRefreshActiveRetainerAfterMutation(this.current.Target.RetainerId);
        }

        this.inventory.RequestImmediateRefresh();
        this.inventory.FlushSaveNow();

        summary += $"已移动 {this.CompletedMoves} 次，打开雇员仓库 {this.CompletedVisits} 次，跳过 {this.taskLog.SkippedDetails.Count} 项。";
        if (transitCount > 0 || unverified is not null)
        {
            summary += unverified is null
                ? $"背包中还有 {transitCount} 格待存入仓库的物品。"
                : $"有一次移动结果待确认。上次核对时，背包中有 {transitCount} 格待存入的物品。请检查背包和当前雇员的仓库。";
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

    private void RecordSkipped(string detail) => this.taskLog.RecordSkipped(detail);

    private void AppendLog(string message) => this.taskLog.AppendLog(message);

    private void EnterState(ExecState next, DateTime now, string description)
    {
        this.log.Debug($"[StockMate] 整仓对换状态：{this.state} → {next}（{description}）。");
        this.state = next;
        this.stateEnteredAtUtc = now;
        this.sortCommandSent = false;
        this.sortBusyObserved = false;
        this.sortSentAtUtc = default;
        this.sortCommandSummary = string.Empty;
        this.CurrentStepDescription = description;
    }
}
