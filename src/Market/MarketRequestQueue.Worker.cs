using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Market;

public sealed partial class MarketRequestQueue
{
    private async Task RunAsync()
    {
        var token = this.stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                SelectedBatch? batch;
                TimeSpan delay;
                lock (this.gate)
                {
                    if (this.disposed)
                    {
                        break;
                    }

                    this.TrySelectBatchLocked(out batch, out delay);
                }

                if (batch != null)
                {
                    await this.ExecuteBatchAsync(batch, token).ConfigureAwait(false);
                }
                else if (delay == Timeout.InfiniteTimeSpan)
                {
                    await this.signal.WaitAsync(token).ConfigureAwait(false);
                }
                else
                {
                    using var wake = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var timer = Task.Delay(delay, this.clock, wake.Token);
                    var waiter = this.signal.WaitAsync(wake.Token);
                    await Task.WhenAny(timer, waiter).ConfigureAwait(false);
                    wake.Cancel();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            lock (this.gate)
            {
                this.disposed = true;
                foreach (var work in this.pending.Values)
                {
                    work.Completion?.TrySetResult(null);
                }

                this.pending.Clear();
                foreach (var work in this.inFlight.Values)
                {
                    work.Completion?.TrySetResult(null);
                }

                this.inFlight.Clear();
                this.activeBatchCts = null;
            }

            try { this.ownedResource?.Dispose(); } catch (Exception) { }
            try { this.stop.Dispose(); } catch (ObjectDisposedException) { }
            try { this.signal.Dispose(); } catch (ObjectDisposedException) { }
        }
    }

    private bool TrySelectBatchLocked(out SelectedBatch? selectedBatch, out TimeSpan delay)
    {
        selectedBatch = null;
        if (this.pending.Count == 0)
        {
            delay = Timeout.InfiniteTimeSpan;
            return false;
        }

        var now = this.clock.GetUtcNow();
        var earliest = this.lastRequest?.AddSeconds(1) ?? now;
        if (this.limitedUntil > earliest)
        {
            earliest = this.limitedUntil.Value;
        }

        if (this.circuitUntil > earliest)
        {
            earliest = this.circuitUntil.Value;
        }

        if (earliest > now)
        {
            var wait = earliest - now;
            delay = wait > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : wait;
            return false;
        }

        Key? leadKey = null;
        Work? leadWork = null;
        var nextDue = DateTimeOffset.MaxValue;
        foreach (var (key, work) in this.pending)
        {
            if (work.Due > now)
            {
                if (work.Due < nextDue)
                {
                    nextDue = work.Due;
                }

                continue;
            }

            if (leadWork is null || work.Priority < leadWork.Priority)
            {
                leadKey = key;
                leadWork = work;
                if (work.Priority == MarketRequestPriority.Immediate && key.Detail)
                {
                    break;
                }
            }
        }

        if (leadKey is not { } firstKey || leadWork is null)
        {
            var wait = nextDue - now;
            if (wait < TimeSpan.FromMilliseconds(1))
            {
                wait = TimeSpan.FromMilliseconds(1);
            }
            else if (wait > TimeSpan.FromDays(1))
            {
                wait = TimeSpan.FromDays(1);
            }

            delay = wait;
            return false;
        }

        var chosen = new List<(Key Key, Work Work)>(firstKey.Detail ? 1 : Math.Min(this.pending.Count, MaxBatchSize));
        if (firstKey.Detail)
        {
            chosen.Add((firstKey, leadWork));
        }
        else
        {
            // 同服非详情请求按优先级合并至最多 100 项，减少请求次数。
            var candidates = new List<(Key Key, Work Work)>();
            foreach (var (key, work) in this.pending)
            {
                if (key.Detail || key.World != firstKey.World)
                {
                    continue;
                }

                var ready = work.Due <= now;
                var coalesceSamePriority = work.Priority == leadWork.Priority && work.Attempt == 0 && leadWork.Attempt == 0;
                if (ready || coalesceSamePriority)
                {
                    candidates.Add((key, work));
                }
            }

            candidates.Sort(static (a, b) =>
            {
                var cmp = a.Work.Priority.CompareTo(b.Work.Priority);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = a.Work.Due.CompareTo(b.Work.Due);
                return cmp != 0 ? cmp : a.Key.Item.CompareTo(b.Key.Item);
            });

            var take = Math.Min(candidates.Count, MaxBatchSize);
            for (var i = 0; i < take; i++)
            {
                chosen.Add(candidates[i]);
            }
        }

        for (var i = 0; i < chosen.Count; i++)
        {
            var (key, work) = chosen[i];
            this.pending.Remove(key);
            this.inFlight[key] = work;
        }

        var batchCts = CancellationTokenSource.CreateLinkedTokenSource(this.stop.Token);
        this.activeBatchCts = batchCts;
        selectedBatch = new SelectedBatch(
            firstKey,
            leadWork,
            chosen,
            this.currentEpoch,
            this.visibleGeneration,
            this.backgroundGeneration,
            this.clearGeneration,
            batchCts);
        delay = TimeSpan.Zero;
        return true;
    }

    private async Task ExecuteBatchAsync(SelectedBatch batch, CancellationToken stopToken)
    {
        var batchToken = batch.BatchCancellation.Token;
        var status = MarketFetchStatus.TransientError;
        string? message = null;
        TimeSpan? retryAfter = null;
        MarketItemWorldListingSummary? detail = null;
        var completed = new HashSet<uint>();
        var skippedNetwork = false;

        try
        {
            if (batch.LeadWork.FetchDetail != null)
            {
                batchToken.ThrowIfCancellationRequested();
                lock (this.gate)
                {
                    this.lastRequest = this.clock.GetUtcNow();
                }

                var result = await batch.LeadWork.FetchDetail(batchToken).ConfigureAwait(false);
                (status, detail, _, retryAfter, message) = result;
            }
            else
            {
                if (this.waitForReady != null)
                {
                    await this.waitForReady(batchToken).ConfigureAwait(false);
                }

                batchToken.ThrowIfCancellationRequested();
                var ids = new List<uint>(batch.Items.Count);
                for (var i = 0; i < batch.Items.Count; i++)
                {
                    var (key, work) = batch.Items[i];
                    if (this.shouldFetchItem == null || this.shouldFetchItem(key.Item, key.World, work.ForceRefresh))
                    {
                        ids.Add(key.Item);
                    }
                    else
                    {
                        completed.Add(key.Item);
                    }
                }

                if (ids.Count == 0)
                {
                    skippedNetwork = true;
                    status = MarketFetchStatus.Success;
                }
                else
                {
                    lock (this.gate)
                    {
                        this.lastRequest = this.clock.GetUtcNow();
                    }

                    var result = await this.fetcher(batch.LeadKey.World, ids, batchToken).ConfigureAwait(false);
                    (status, _, _, retryAfter, message) = result;
                    if (status == MarketFetchStatus.Success && result.Data != null)
                    {
                        batchToken.ThrowIfCancellationRequested();
                        if (batch.ClearGeneration == Volatile.Read(ref this.clearGeneration))
                        {
                            this.publishBatch(result.Data.Snapshots, batch.Epoch);
                            for (var i = 0; i < result.Data.Snapshots.Count; i++)
                            {
                                completed.Add(result.Data.Snapshots[i].ItemId);
                            }

                            if (completed.Count < batch.Items.Count)
                            {
                                message = "部分物品暂时查不到市价。";
                            }
                        }
                        else
                        {
                            status = MarketFetchStatus.Cancelled;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested || batchToken.IsCancellationRequested)
        {
            status = MarketFetchStatus.Cancelled;
        }
        catch (Exception)
        {
            status = MarketFetchStatus.TransientError;
            message = "市价查询失败，请稍后重试。";
        }
        finally
        {
            lock (this.gate)
            {
                if (ReferenceEquals(this.activeBatchCts, batch.BatchCancellation))
                {
                    this.activeBatchCts = null;
                }

                var now = this.clock.GetUtcNow();
                var clearedDuringFlight = batch.ClearGeneration != this.clearGeneration;
                if (!skippedNetwork && !clearedDuringFlight)
                {
                    this.RecordResultLocked(status, message, retryAfter, now);
                }

                for (var i = 0; i < batch.Items.Count; i++)
                {
                    var (key, request) = batch.Items[i];
                    this.inFlight.Remove(key);
                    this.failedUntil.Remove(key);

                    if (clearedDuringFlight || this.disposed)
                    {
                        request.Completion?.TrySetResult(null);
                        continue;
                    }

                    // 本页可见项可能同时属于手动全量刷新，切页后保留其后台重试。
                    if (request.Priority == MarketRequestPriority.Visible && request.PartOfFullRefresh
                        && batch.VisibleGeneration != this.visibleGeneration)
                    {
                        request = request with { Priority = MarketRequestPriority.Background };
                    }

                    var stillRelevant = request.Priority switch
                    {
                        MarketRequestPriority.Immediate => true,
                        MarketRequestPriority.Visible => batch.VisibleGeneration == this.visibleGeneration,
                        _ => batch.BackgroundGeneration == this.backgroundGeneration,
                    };

                    if (stillRelevant
                        && request.Attempt < 2
                        && status is MarketFetchStatus.TransientError or MarketFetchStatus.RateLimited)
                    {
                        var seconds = status == MarketFetchStatus.RateLimited ? 0 : request.Attempt == 0 ? 5 : 15;
                        this.pending[key] = request with { Attempt = request.Attempt + 1, Due = now.AddSeconds(seconds) };
                    }
                    else
                    {
                        if (!key.Detail && status != MarketFetchStatus.Cancelled && !completed.Contains(key.Item))
                        {
                            this.failedUntil[key] = now.AddMinutes(1);
                        }

                        request.Completion?.TrySetResult(detail);
                    }
                }

                if (this.failedUntil.Count > FailedCooldownPruneThreshold)
                {
                    this.PruneFailedUntilLocked(now);
                }
            }

            try
            {
                batch.BatchCancellation.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void PruneFailedUntilLocked(DateTimeOffset now)
    {
        List<Key>? expired = null;
        foreach (var (key, until) in this.failedUntil)
        {
            if (until <= now)
            {
                (expired ??= []).Add(key);
            }
        }

        if (expired != null)
        {
            for (var i = 0; i < expired.Count; i++)
            {
                this.failedUntil.Remove(expired[i]);
            }
        }
    }

    private void RecordResultLocked(MarketFetchStatus status, string? message, TimeSpan? retryAfter, DateTimeOffset now)
    {
        if (status == MarketFetchStatus.Cancelled)
        {
            return;
        }

        this.error = message;
        if (status == MarketFetchStatus.Success)
        {
            this.failures = 0;
            this.limitedUntil = null;
            this.circuitUntil = null;
            return;
        }

        this.error ??= "市场查询失败。";
        if (status == MarketFetchStatus.RateLimited)
        {
            var wait = retryAfter ?? TimeSpan.FromSeconds(60);
            this.limitedUntil = wait >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + wait;
        }

        if (++this.failures >= 5)
        {
            this.circuitUntil = now.AddMinutes(10);
            this.failures = 0;
        }
    }
}
