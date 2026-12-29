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
    private OrganizationExecution? execution;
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

    public OrganizationExecStatus Status => this.execution?.Status ?? OrganizationExecStatus.Idle;
    public bool IsRunning => this.Status == OrganizationExecStatus.Running;
    internal InventoryTransferPlan? TransferPlan => this.execution?.TransferPlan;
    public OrganizationPlanMode ActiveMode { get; private set; }
    public int TotalPlannedEntries { get; private set; }
    public int CompletedMoves => this.execution?.CompletedMoves ?? 0;
    public int StackedSaves => this.execution?.StackedSaves ?? 0;
    public int SkippedCount => this.execution?.Skipped ?? 0;
    public long CompletedQuantity => this.execution?.Completed ?? 0;
    public long TotalPlannedQuantity => this.execution?.Total ?? 0;
    public float Progress => this.TotalPlannedQuantity == 0 ? 0 : (float)this.CompletedQuantity / this.TotalPlannedQuantity;
    public string CurrentStepDescription => this.execution?.Step ?? "空闲";
    public string LastSummaryMessage { get; private set; } = "暂无分仓整理记录。";
    public IReadOnlyList<string> RecentLogs => this.execution?.Log.RecentLogs ?? [];
    public IReadOnlyList<string> SkippedDetails => this.execution?.Log.SkippedDetails ?? [];
    public IReadOnlyList<string> RemainingTransitDetails => this.execution?.Remaining ?? [];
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
        if (this.inventory.CurrentSnapshot?.CharacterKey != transfer.CharacterKey
            || this.inventory.SessionStartedAtUtc != transfer.Session)
        {
            message = "角色已切换，请重新勾选物品。";
            return false;
        }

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

        this.ActiveMode = mode;
        this.TotalPlannedEntries = selectedEntries.Count;
        this.windows.Begin(access.Bell, access.Saddle, access.Premium);
        this.runtime = new Runtime(this, access, selectedEntries);
        this.execution = new OrganizationExecution(this.runtime, selectedEntries, autoSortRetainers, DateTime.UtcNow, transfer);
        this.inventory.SuspendPassiveRetainerScan = true;
        this.inventory.SuspendPassiveLocalScan = true;
        this.framework.Update += this.OnFrameworkUpdate;
        return true;
    }

    public void Stop()
    {
        if (this.IsRunning)
        {
            this.execution!.Stop();
            this.windows.CancelPendingBell();
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (this.disposed || !this.IsRunning)
        {
            return;
        }

        try
        {
            this.execution!.Tick(DateTime.UtcNow, this.shutdownToken);
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 分仓整理异常。");
            this.execution!.Abort("分仓整理中断，请核对库存。");
        }

        if (!this.IsRunning)
        {
            this.Release();
        }
    }

    private void Release()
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
            this.windows.Reset();
            this.inventory.SuspendPassiveLocalScan = false;
            this.inventory.SuspendPassiveRetainerScan = false;
            this.runtime = null;
        }

        this.LastSummaryMessage = this.CurrentStepDescription;
        var remaining = this.RemainingTransitDetails;
        if (remaining.Count > 0)
        {
            this.LastSummaryMessage += $" 请检查背包中的中转物品，共 {remaining.Count} 条，详见分仓记录。";
        }

        this.log.Information($"[StockMate] {this.LastSummaryMessage}");
        foreach (var detail in remaining)
        {
            this.log.Information($"[StockMate] {detail}");
        }

        if (canAccessGame)
        {
            this.chatGui.Print($"[StockMate] {this.LastSummaryMessage}");
            foreach (var detail in remaining.Take(3))
            {
                this.chatGui.Print($"[StockMate] {detail}");
            }
        }
    }

    public void Dispose()
    {
        this.disposed = true;
        if (this.IsRunning)
        {
            this.execution!.Abort("插件卸载，已停止分仓");
            this.Release();
        }
    }
}
