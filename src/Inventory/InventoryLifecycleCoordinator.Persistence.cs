using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Inventory;

public sealed partial class InventoryLifecycleCoordinator
{
    public void PollPendingSaveCompletion(DateTime nowUtc)
    {
        var task = this.pendingSaveTask;
        if (task is null || !task.IsCompleted)
        {
            return;
        }

        this.pendingSaveTask = null;
        var succeeded = task.Status == TaskStatus.RanToCompletion && task.Result;
        if (succeeded)
        {
            this.RecordSaveSuccess(this.inFlightSaveVersion);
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
        else if ((nowUtc - this.lastDirtyUtc).TotalSeconds < SaveDebounceSeconds)
        {
            return false;
        }

        var detached = this.cache.CreateDetachedSnapshot();
        this.inFlightSaveVersion = this.dirtyVersion;
        this.pendingSaveTask = this.store.SaveDetachedSnapshotAsync(detached);
        return true;
    }

    public bool FlushSaveNow(DateTime nowUtc, TimeSpan? waitTimeout = null)
    {
        var task = this.pendingSaveTask;
        if (task is { IsCompleted: false })
        {
            try
            {
                task.Wait(waitTimeout ?? TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                this.logWarning?.Invoke($"[StockMate] 等待库存缓存落盘完成时发生异常：{ex.Message}");
            }
        }

        this.PollPendingSaveCompletion(nowUtc);

        if (!this.HasUnsavedChanges)
        {
            return true;
        }

        var detached = this.cache.CreateDetachedSnapshot();
        var versionToSave = this.dirtyVersion;
        var succeeded = this.store.SaveDetachedNow(detached);
        if (succeeded)
        {
            this.RecordSaveSuccess(versionToSave);
            return true;
        }

        this.RecordSaveFailure(nowUtc);
        return false;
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
    }

    private void RecordSaveFailure(DateTime nowUtc)
    {
        this.consecutiveSaveFailures++;
        var shift = Math.Min(4, this.consecutiveSaveFailures - 1);
        var delaySeconds = Math.Min(MaxSaveRetryBackoffSeconds, InitialSaveRetryBackoffSeconds * (1 << shift));
        this.nextSaveRetryUtc = nowUtc.AddSeconds(delaySeconds);
        this.logWarning?.Invoke(
            $"[StockMate] 库存缓存保存失败（连续第 {this.consecutiveSaveFailures} 次），保留待保存状态并在 {delaySeconds:F0} 秒后自动重试。");
    }
}
