using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Inventory;

public sealed partial class InventoryLifecycleCoordinator
{
    private long dirtyVersion;
    private long persistedVersion;
    private long inFlightSaveVersion;
    private DateTime firstUnsavedDirtyUtc = DateTime.MinValue;
    private DateTime firstDirtyAfterInFlightUtc = DateTime.MinValue;
    private DateTime lastDirtyUtc = DateTime.MinValue;
    private DateTime nextSaveRetryUtc = DateTime.MinValue;
    private DateTime lastFailureWarningUtc = DateTime.MinValue;
    private int consecutiveSaveFailures;
    private bool immediateSaveRequested;
    private Task<InventorySaveOutcome>? pendingSaveTask;
    private CancellationTokenSource? pendingSaveCts;

    public bool HasUnsavedChanges => this.dirtyVersion > Volatile.Read(ref this.persistedVersion);

    public int ConsecutiveSaveFailures => this.consecutiveSaveFailures;

    public DateTime NextSaveRetryUtc => this.nextSaveRetryUtc;

    public bool HasPendingSaveTask => this.pendingSaveTask is { IsCompleted: false };

    public bool HasPendingContainerCapture =>
        this.playerBagState.Needed
        || this.saddleBagState.Needed
        || this.premiumSaddleBagState.Needed
        || this.retainerRefreshRequested;

    public DateTime FirstUnsavedDirtyUtc => this.firstUnsavedDirtyUtc;

    public DateTime LastDirtyUtc => this.lastDirtyUtc;

    public long DirtyVersion => this.dirtyVersion;

    public long PersistedVersion => Volatile.Read(ref this.persistedVersion);

    /// <summary>
    /// 缓存目录变化版本号（包含历史角色与雇员记录清理）；删除非当前历史角色时仅递增本版本，不递增 SnapshotRevision。
    /// </summary>
    public long CacheCatalogRevision { get; private set; } = 1;

    public bool IsImmediateSaveRequested => this.immediateSaveRequested;

    public bool ShouldAttemptRetainerRefresh(DateTime nowUtc)
    {
        if (this.currentSnapshot is null || !this.retainerRefreshRequested)
        {
            return false;
        }

        if (this.lastRetainerAttemptUtc != DateTime.MinValue
            && (nowUtc - this.lastRetainerAttemptUtc).TotalSeconds < RetainerChangeDebounceSeconds)
        {
            return false;
        }

        if (this.retainerEventUtc != DateTime.MinValue
            && (nowUtc - this.retainerEventUtc).TotalSeconds < RetainerChangeDebounceSeconds)
        {
            return false;
        }

        return true;
    }

    public void RecordRetainerRefreshAttempt(DateTime nowUtc)
        => this.lastRetainerAttemptUtc = nowUtc;

    public void MarkDirty(DateTime nowUtc)
    {
        this.dirtyVersion = Math.Max(this.dirtyVersion, this.store.LastWrittenVersion) + 1;
        this.SnapshotRevision++;
        this.CacheCatalogRevision++;
        this.RecordDirtyTimestamp(nowUtc);
    }

    /// <summary>
    /// 执行用户主动发起的库存缓存清理，并在同一版本与写入锁序列下同步更新主备文件。
    /// 若写盘失败则回滚内存改动并返回 false；删除非当前历史角色时不改变 SnapshotRevision。
    /// </summary>
    public bool TryExecuteExplicitCleanup(
        bool affectsActiveCharacter,
        DateTime nowUtc,
        Func<bool> applyMutation,
        Action rollbackMutation,
        bool resetPremiumSaddleFreshness = false)
    {
        ArgumentNullException.ThrowIfNull(applyMutation);
        ArgumentNullException.ThrowIfNull(rollbackMutation);

        this.PollPendingSaveCompletion(nowUtc);
        if (!applyMutation())
        {
            return false;
        }

        var previousDirtyVersion = this.dirtyVersion;
        var targetVersion = Math.Max(
            Math.Max(this.dirtyVersion, this.inFlightSaveVersion),
            this.store.LastWrittenVersion) + 1;
        this.dirtyVersion = targetVersion;

        if (this.pendingSaveTask is { IsCompleted: false })
        {
            // 取消并分离旧的后台保存，避免迟到的旧快照覆盖刚刚完成的显式清理。
            this.DetachAndCancelObsoletePendingSave();
        }

        var detached = this.cache.CreateDetachedSnapshot();
        var outcome = this.store.SaveDetachedNowWithOutcome(detached, targetVersion, explicitUserCleanup: true);
        if (outcome == InventorySaveOutcome.Saved)
        {
            this.RecordSaveSuccess(targetVersion);
            this.CacheCatalogRevision++;
            if (affectsActiveCharacter)
            {
                this.SnapshotRevision++;
                if (resetPremiumSaddleFreshness)
                {
                    this.premiumSaddleBagFreshThisSession = false;
                    this.changedSaddleBags &= ~InventoryRefreshScopes.PremiumSaddleBag;
                    this.premiumSaddleBagState = default;
                }
            }

            return true;
        }

        rollbackMutation();
        this.dirtyVersion = previousDirtyVersion;
        return false;
    }

    /// <summary>
    /// 在已确认当前角色的完整实时雇员列表后，清理已解雇雇员的仓库页与装备栏残留记录。
    /// 列表未就绪、不完整、为空或不包含当前已打开雇员时一律跳过，避免误删历史缓存。
    /// </summary>
    public bool PruneRemovedRetainers(
        IReadOnlySet<string> liveRetainerKeys,
        DateTime nowUtc,
        string? confirmedActiveRetainerKey = null,
        bool retainerListComplete = true)
    {
        if (this.currentSnapshot is null
            || !retainerListComplete
            || liveRetainerKeys is null
            || liveRetainerKeys.Count == 0
            || (!string.IsNullOrEmpty(confirmedActiveRetainerKey) && !liveRetainerKeys.Contains(confirmedActiveRetainerKey)))
        {
            return false;
        }

        var removedContainers = this.currentSnapshot.Containers.RemoveAll(container =>
            container.Scope == InventoryScope.Retainer
            && !string.IsNullOrEmpty(container.RetainerKey)
            && !liveRetainerKeys.Contains(container.RetainerKey));

        var removedEquippedKeys = new List<string>();
        foreach (var key in this.currentSnapshot.RetainerEquippedByKey.Keys)
        {
            if (!liveRetainerKeys.Contains(key))
            {
                removedEquippedKeys.Add(key);
            }
        }

        for (var i = 0; i < removedEquippedKeys.Count; i++)
        {
            this.currentSnapshot.RetainerEquippedByKey.Remove(removedEquippedKeys[i]);
        }

        if (removedContainers == 0 && removedEquippedKeys.Count == 0)
        {
            return false;
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        this.currentSnapshot.UpdatedAtUtc = effectiveNow;
        this.MarkDirty(effectiveNow);
        this.logDebug?.Invoke($"[StockMate] 已清理已解雇雇员缓存：{removedContainers} 页仓库，{removedEquippedKeys.Count} 条装备记录。");
        return true;
    }

    public void PollPendingSaveCompletion(DateTime nowUtc)
    {
        var task = this.pendingSaveTask;
        if (task is null || !task.IsCompleted)
        {
            return;
        }

        var completedVersion = this.inFlightSaveVersion;
        var cts = this.pendingSaveCts;
        this.pendingSaveTask = null;
        this.pendingSaveCts = null;
        this.inFlightSaveVersion = 0;
        DisposeSafe(cts);

        var outcome = task.Status == TaskStatus.RanToCompletion
            ? task.Result
            : task.IsCanceled
                ? InventorySaveOutcome.Cancelled
                : InventorySaveOutcome.Failed;

        // 已被更新版本成功落盘覆盖的旧任务直接忽略，不误报失败也不回退已保存版本。
        if (completedVersion <= Volatile.Read(ref this.persistedVersion))
        {
            return;
        }

        if (InventoryCacheStore.IsSuccessOutcome(outcome))
        {
            this.RecordSaveSuccess(completedVersion);
        }
        else if (outcome == InventorySaveOutcome.Cancelled)
        {
            // 被新版本主动取消的旧任务不算写入失败，保留后续立即保存或按调度保存最新快照。
            if (this.dirtyVersion <= completedVersion)
            {
                this.RecordSaveFailure(nowUtc);
            }
        }
        else
        {
            this.RecordSaveFailure(nowUtc);
        }
    }

    public bool FlushSaveIfDue(DateTime nowUtc)
    {
        this.PollPendingSaveCompletion(nowUtc);

        if (!this.HasUnsavedChanges || this.pendingSaveTask is { IsCompleted: false })
        {
            return false;
        }

        if (this.consecutiveSaveFailures > 0)
        {
            if (nowUtc < this.nextSaveRetryUtc)
            {
                return false;
            }
        }
        else if (!this.immediateSaveRequested)
        {
            var quietElapsed = this.lastDirtyUtc != DateTime.MinValue
                && (nowUtc - this.lastDirtyUtc).TotalSeconds >= SaveDebounceSeconds;
            var maxDelayElapsed = this.firstUnsavedDirtyUtc != DateTime.MinValue
                && (nowUtc - this.firstUnsavedDirtyUtc).TotalSeconds >= MaxSaveDelaySeconds;
            if (!quietElapsed && !maxDelayElapsed)
            {
                return false;
            }
        }

        this.StartAsyncSave();
        return true;
    }

    /// <summary>
    /// 正常运行期的非阻塞立即保存：立即在后台线程启动落盘，不阻塞游戏主线程；
    /// 若在途保存包含旧版本，则尝试取消旧任务并在完成后紧接着写入最新快照。
    /// </summary>
    public bool RequestImmediateSave(DateTime nowUtc)
    {
        this.PollPendingSaveCompletion(nowUtc);

        if (!this.HasUnsavedChanges)
        {
            this.immediateSaveRequested = false;
            return false;
        }

        if (this.pendingSaveTask is { IsCompleted: false })
        {
            if (this.dirtyVersion <= this.inFlightSaveVersion)
            {
                return true;
            }

            this.immediateSaveRequested = true;
            CancelSafe(this.pendingSaveCts);
            return true;
        }

        this.StartAsyncSave();
        return true;
    }

    /// <summary>
    /// 退出、登出及显式同步保存：若在途任务已包含最新版本则等待其完成，否则取消过时在途任务并同步写入最新版本。
    /// </summary>
    public bool FlushSaveNow(DateTime nowUtc, TimeSpan? waitTimeout = null)
    {
        this.PollPendingSaveCompletion(nowUtc);

        var task = this.pendingSaveTask;
        if (task is { IsCompleted: false })
        {
            if (this.dirtyVersion > this.inFlightSaveVersion)
            {
                // 在途任务落盘的是已过时版本：分离并取消旧任务后直接同步写入最新快照，由存储层版本锁防止旧写覆盖。
                this.DetachAndCancelObsoletePendingSave();
            }
            else
            {
                try
                {
                    task.Wait(waitTimeout ?? TimeSpan.FromSeconds(5));
                }
                catch (Exception ex)
                {
                    this.logWarning?.Invoke($"[StockMate] 等待库存缓存落盘完成时发生异常：{ex.Message}");
                }

                this.PollPendingSaveCompletion(nowUtc);
                if (this.pendingSaveTask is { IsCompleted: false })
                {
                    // 等待超时后分离并取消在途任务，改由同步写完成本次保存，避免残留任务阻塞后续自动保存。
                    this.DetachAndCancelObsoletePendingSave();
                }
            }
        }

        if (!this.HasUnsavedChanges)
        {
            this.immediateSaveRequested = false;
            return true;
        }

        var detached = this.cache.CreateDetachedSnapshot();
        var versionToSave = this.dirtyVersion;
        var outcome = this.store.SaveDetachedNowWithOutcome(detached, versionToSave);
        if (InventoryCacheStore.IsSuccessOutcome(outcome))
        {
            this.RecordSaveSuccess(versionToSave);
            this.PollPendingSaveCompletion(nowUtc);
            return true;
        }

        this.RecordSaveFailure(nowUtc);
        return false;
    }

    internal static void RunFinalCapture(Action capture, Func<Action, Task> runOnFramework, TimeSpan timeout)
    {
        // 采集和超时只能有一方取走回调。采集一旦开始，必须等它结束才能保存最终快照。
        Action? pending = capture;
        var task = runOnFramework(() => Interlocked.Exchange(ref pending, null)?.Invoke());
        var completed = Task.WhenAny(task, Task.Delay(timeout)).GetAwaiter().GetResult();
        if (completed == task || Interlocked.Exchange(ref pending, null) is null)
        {
            task.GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 在安全条件下（当前角色一致、容器已在内存中加载）抢收尚未过防抖期的挂起容器变更，不主动打开游戏窗口。
    /// </summary>
    public int TryCapturePendingBeforeExit(
        Func<bool> canSafelyReadCurrentCharacter,
        Func<InventoryScope, bool> tryCaptureLoadedLocalScope,
        Func<bool> tryCaptureLoadedActiveRetainer)
    {
        if (this.currentSnapshot is null
            || !this.HasPendingContainerCapture
            || !canSafelyReadCurrentCharacter())
        {
            return 0;
        }

        var captured = 0;
        if (this.playerBagState.Needed && tryCaptureLoadedLocalScope(InventoryScope.PlayerBag))
        {
            captured++;
        }

        if (this.saddleBagState.Needed && tryCaptureLoadedLocalScope(InventoryScope.SaddleBag))
        {
            captured++;
        }

        if (this.premiumSaddleBagState.Needed && tryCaptureLoadedLocalScope(InventoryScope.PremiumSaddleBag))
        {
            captured++;
        }

        if (this.retainerRefreshRequested && tryCaptureLoadedActiveRetainer())
        {
            captured++;
        }

        return captured;
    }

    private void RecordDirtyTimestamp(DateTime nowUtc)
    {
        this.lastDirtyUtc = nowUtc;
        if (this.firstUnsavedDirtyUtc == DateTime.MinValue)
        {
            this.firstUnsavedDirtyUtc = nowUtc;
        }

        if (this.pendingSaveTask is { IsCompleted: false }
            && this.dirtyVersion > this.inFlightSaveVersion
            && this.firstDirtyAfterInFlightUtc == DateTime.MinValue)
        {
            this.firstDirtyAfterInFlightUtc = nowUtc;
        }
    }

    private void StartAsyncSave()
    {
        var detached = this.cache.CreateDetachedSnapshot();
        var versionToSave = this.dirtyVersion;
        var cts = new CancellationTokenSource();
        this.immediateSaveRequested = false;
        this.firstDirtyAfterInFlightUtc = DateTime.MinValue;
        this.inFlightSaveVersion = versionToSave;
        this.pendingSaveCts = cts;
        this.pendingSaveTask = this.store.SaveDetachedSnapshotWithOutcomeAsync(detached, versionToSave, cts.Token);
    }

    private void DetachAndCancelObsoletePendingSave()
    {
        var obsoleteTask = this.pendingSaveTask;
        var obsoleteCts = this.pendingSaveCts;
        this.pendingSaveTask = null;
        this.pendingSaveCts = null;
        this.inFlightSaveVersion = 0;
        CancelSafe(obsoleteCts);
        if (obsoleteCts is not null && obsoleteTask is not null)
        {
            _ = obsoleteTask.ContinueWith(
                static (_, state) => DisposeSafe((CancellationTokenSource)state!),
                obsoleteCts,
                TaskScheduler.Default);
        }
        else
        {
            DisposeSafe(obsoleteCts);
        }
    }

    private void RecordSaveSuccess(long savedVersion)
    {
        var current = Volatile.Read(ref this.persistedVersion);
        if (savedVersion > current)
        {
            Volatile.Write(ref this.persistedVersion, savedVersion);
        }

        this.consecutiveSaveFailures = 0;
        this.nextSaveRetryUtc = DateTime.MinValue;
        this.lastFailureWarningUtc = DateTime.MinValue;

        if (this.dirtyVersion <= Volatile.Read(ref this.persistedVersion))
        {
            this.firstUnsavedDirtyUtc = DateTime.MinValue;
            this.firstDirtyAfterInFlightUtc = DateTime.MinValue;
            this.immediateSaveRequested = false;
        }
        else
        {
            // 保存期间产生了更新的改动：从在途期间首次新改动时间重新起算最长等待上限。
            this.firstUnsavedDirtyUtc = this.firstDirtyAfterInFlightUtc != DateTime.MinValue
                ? this.firstDirtyAfterInFlightUtc
                : this.lastDirtyUtc;
            this.firstDirtyAfterInFlightUtc = DateTime.MinValue;
        }
    }

    private void RecordSaveFailure(DateTime nowUtc)
    {
        this.consecutiveSaveFailures++;
        var shift = Math.Min(4, this.consecutiveSaveFailures - 1);
        var delaySeconds = Math.Min(MaxSaveRetryBackoffSeconds, InitialSaveRetryBackoffSeconds * (1 << shift));
        this.nextSaveRetryUtc = nowUtc.AddSeconds(delaySeconds);

        var shouldWarn = this.consecutiveSaveFailures == 1
            || this.lastFailureWarningUtc == DateTime.MinValue
            || (nowUtc - this.lastFailureWarningUtc).TotalSeconds >= FailureWarningThrottleSeconds;
        if (shouldWarn)
        {
            this.lastFailureWarningUtc = nowUtc;
            this.logWarning?.Invoke(
                $"[StockMate] 库存缓存保存失败（连续第 {this.consecutiveSaveFailures} 次），保留待保存状态并在 {delaySeconds:F0} 秒后自动重试。");
        }
        else
        {
            this.logDebug?.Invoke(
                $"[StockMate] 库存缓存重试保存仍失败（连续第 {this.consecutiveSaveFailures} 次），{delaySeconds:F0} 秒后再次重试。");
        }
    }

    private static void CancelSafe(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void DisposeSafe(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
