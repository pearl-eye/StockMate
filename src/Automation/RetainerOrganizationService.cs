using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Dalamud.Plugin.Services;
using StockMate.Inventory;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

/// <summary>校验选中计划并在 Framework 线程执行，未运行时不订阅每帧更新。</summary>
public sealed partial class RetainerOrganizationService : IDisposable
{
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
    private readonly RetainerNavigationDriver navigation;
    private readonly OrganizationWindows windows;
    private readonly CancellationToken shutdownToken;
    private readonly Lock executionLock = new();
    private OrganizationRun? run;
    private Runtime? runtime;
    private bool disposed;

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
        Func<bool> isOtherTaskRunning,
        BellInteractService bell,
        CancellationToken shutdownToken)
    {
        this.framework = framework;
        this.shutdownToken = shutdownToken;
        this.gameGui = gameGui;
        this.dataManager = dataManager;
        this.condition = condition;
        this.clientState = clientState;
        this.playerState = playerState;
        this.chatGui = chatGui;
        this.log = log;
        this.inventory = inventory;
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.PreferName);
        this.windows = new OrganizationWindows(gameGui, condition, clientState, playerState,
            inventory, this.navigation, bell, log);
        this.isOtherTaskRunning = isOtherTaskRunning;
    }

    private OrganizationSession CurrentSession => this.inventory.IsCurrentCharacterReady
        ? new(this.inventory.ActiveCharacterKey, this.inventory.SessionStartedAtUtc) : default;

    // 互斥、停止和释放使用真实运行态。所有页面只读取本次登录的任务。
    public bool IsRunning => this.run?.IsRunning == true;
    internal OrganizationRun? CurrentRun => this.disposed ? null : this.run?.ForSession(this.CurrentSession);
    public OrganizationExecStatus Status => this.CurrentRun?.Progress.Status ?? OrganizationExecStatus.Idle;
    public OrganizationPlanMode ActiveMode => this.CurrentRun?.Mode ?? default;
    public int TotalPlannedEntries => this.CurrentRun?.EntryCount ?? 0;
    public int CompletedMoves => this.CurrentRun?.Progress.CompletedMoves ?? 0;
    public int StackedSaves => this.CurrentRun?.Progress.StackedSaves ?? 0;
    public int SkippedCount => this.CurrentRun?.Progress.Skipped ?? 0;
    public long CompletedQuantity => this.CurrentRun?.Progress.Completed ?? 0;
    public long TotalPlannedQuantity => this.CurrentRun?.Total ?? 0;
    public float Progress => this.CurrentRun is { Total: > 0 } current ? (float)current.Progress.Completed / current.Total : 0;
    public string CurrentStepDescription => this.CurrentRun?.Progress.Step ?? "空闲";
    public string LastSummaryMessage => this.CurrentRun?.Summary ?? "暂无分仓整理记录。";
    public IReadOnlyList<string> RecentLogs => this.CurrentRun?.Log.RecentLogs ?? [];
    public IReadOnlyList<string> SkippedDetails => this.CurrentRun?.Log.SkippedDetails ?? [];
    public IReadOnlyList<string> RemainingTransitDetails => this.CurrentRun?.Remaining ?? [];
    public string ModeDisplayName => this.ActiveMode == OrganizationPlanMode.BagToRetainers ? "背包物品入仓" : "跨仓整理";

    public int GetLivePlayerBagEmptySlots() => this.framework.IsInFrameworkUpdateThread
        ? AutomationGuards.GetLivePlayerBagEmptySlots(this.clientState, this.playerState) : 0;

    public bool CanStart(IReadOnlyList<OrganizationMoveEntry> selectedEntries, out string reason) =>
        this.Validate(selectedEntries, out _, out reason);

    private bool Validate(IReadOnlyList<OrganizationMoveEntry> entries, out OrganizationAccess access, out string reason)
    {
        access = default;
        if (this.disposed || this.shutdownToken.IsCancellationRequested || !this.framework.IsInFrameworkUpdateThread)
        {
            reason = "请在游戏内启动分仓整理。";
            return false;
        }

        if (!AutomationGuards.CheckCommonStartPreconditions(this.clientState, this.playerState, this.inventory,
                this.condition, this.IsRunning, this.isOtherTaskRunning, out reason)
            || !OrganizationTransfer.Validate(entries, out reason))
        {
            return false;
        }

        var keys = entries.SelectMany(e => new[] { e.SourceRetainerKey, e.TargetRetainerKey })
            .OfType<string>().Where(k => k.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
        access = OrganizationAccess.For(keys);
        if (!this.windows.CanStart(access.Bell, access.Saddle, access.Premium, out reason))
        {
            return false;
        }

        var targets = this.inventory.GetOrganizationStorageTargets().ToDictionary(t => t.StorageKey);
        foreach (var key in keys)
        {
            if (!targets.TryGetValue(key, out var storage) || !storage.CanExecute)
            {
                reason = storage == null ? "仓库不可用，请重新预览。" : $"{storage.Name} {storage.UnavailableReason}";
                return false;
            }
        }

        if (!this.inventory.GetOrganizationPlanningContext().PlayerBagReady)
        {
            reason = "请等待玩家背包完成扫描。";
            return false;
        }

        if (entries.All(e => e.SourceScope != InventoryScope.PlayerBag)
            && entries.Any(e => e.SourceScope == InventoryScope.Retainer || e.TargetScope == InventoryScope.Retainer)
            && this.GetLivePlayerBagEmptySlots() <= OrganizationTransfer.BagReserve)
        {
            reason = "背包中转至少需要 2 格空位，其中 1 格保留。";
            return false;
        }

        return true;
    }

    public bool TryStart(OrganizationPlanMode mode, IReadOnlyList<OrganizationMoveEntry> selectedEntries,
        out string message, bool autoSortRetainers = true)
        => this.TryStartCore(mode, selectedEntries, out message, autoSortRetainers, null);

    internal bool TryStart(InventoryTransferPlan transfer, out string message)
    {
        var mode = transfer.Moves.All(e => e.SourceScope == InventoryScope.PlayerBag)
            ? OrganizationPlanMode.BagToRetainers : OrganizationPlanMode.CrossRetainerReorganize;
        return this.TryStartCore(mode, transfer.Moves, out message, false, transfer);
    }

    private bool TryStartCore(OrganizationPlanMode mode, IReadOnlyList<OrganizationMoveEntry> selectedEntries,
        out string message, bool autoSortRetainers, InventoryTransferPlan? transfer)
    {
        if (!this.Validate(selectedEntries, out var access, out message))
        {
            return false;
        }

        var owner = this.CurrentSession;
        if (string.IsNullOrEmpty(owner.CharacterKey) || (transfer != null
            && !owner.Matches(new(transfer.CharacterKey, transfer.Session))))
        {
            message = "登录状态已变化，请重新预览。";
            return false;
        }

        lock (this.executionLock)
        {
            if (this.disposed || this.shutdownToken.IsCancellationRequested)
            {
                message = "插件正在卸载。";
                return false;
            }

            this.windows.Begin(access.Bell, access.Saddle, access.Premium);
            this.runtime = new Runtime(this, access, selectedEntries);
            var execution = new OrganizationExecution(this.runtime, selectedEntries, autoSortRetainers, DateTime.UtcNow, transfer);
            this.run = new OrganizationRun(owner, execution, mode, selectedEntries.Count);
            this.inventory.SuspendPassiveRetainerScan = true;
            this.inventory.SuspendPassiveLocalScan = true;
            this.framework.Update += this.OnFrameworkUpdate;
            return true;
        }
    }

    public void Stop()
    {
        lock (this.executionLock)
        {
            if (this.run?.Active is { Status: OrganizationExecStatus.Running } active)
            {
                active.Stop();
                this.windows.CancelPendingBell();
            }
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        // 异步卸载可能在 Framework 线程外执行，避免与终止和释放交错。
        lock (this.executionLock)
        {
            if (this.disposed || this.run is not { IsRunning: true, Active: { } active } current)
            {
                return;
            }

            try
            {
                current.Tick(this.shutdownToken.IsCancellationRequested ? default : this.CurrentSession,
                    DateTime.UtcNow, this.shutdownToken);
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[StockMate] 分仓整理异常。");
                active.Abort("分仓整理中断，请核对库存。");
            }

            if (!current.IsRunning)
            {
                this.Release(current);
            }
        }
    }

    private void Release(OrganizationRun result)
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        var canAccessGame = this.framework.IsInFrameworkUpdateThread && !this.framework.IsFrameworkUnloading;
        try
        {
            if (canAccessGame)
            {
                this.runtime?.Reconcile();
            }
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, "[StockMate] 分仓结束时未能核对库存。");
        }
        finally
        {
            this.inventory.SuspendPassiveLocalScan = false;
            this.inventory.SuspendPassiveRetainerScan = false;
            this.runtime = null;
            try
            {
                this.windows.Reset();
            }
            finally
            {
                result.Finish(line => this.log.Information($"[StockMate] {line}"));
            }
        }

        if (this.disposed || this.shutdownToken.IsCancellationRequested || !canAccessGame)
        {
            this.run = null;
            return;
        }

        // 角色编号短暂不可读时不播报。若仍是同一次登录，恢复就绪后可继续核对中转物品。
        if (this.CurrentRun != result)
        {
            return;
        }

        this.chatGui.Print($"[StockMate] {result.Summary}");
        foreach (var detail in result.Remaining.Take(3))
        {
            this.chatGui.Print($"[StockMate] {detail}");
        }
    }

    public void Dispose()
    {
        lock (this.executionLock)
        {
            this.disposed = true;
            if (this.run is { Active: { } active } current)
            {
                if (current.IsRunning)
                {
                    active.Abort("插件卸载，已停止分仓");
                }

                this.Release(current);
            }

            this.run = null;
        }
    }
}
