using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Market;

public enum MarketRequestPriority
{
    Immediate, Visible, Background,
}

public sealed record MarketServiceStatus(
    int PendingCount, DateTimeOffset? LastRequestUtc, bool IsRateLimited, bool IsCircuitOpen,
    DateTimeOffset? CircuitResumeUtc, string? LastError, int CachedItemCount,
    DateTimeOffset? RateLimitResumeUtc, int InFlightCount);

public sealed class MarketRequestQueue : IDisposable
{
    private readonly record struct Key(uint? World, uint Item, bool Detail);
    private sealed record Work(MarketRequestPriority Priority, DateTimeOffset Due, int Attempt = 0,
        Func<CancellationToken, Task<MarketFetchResult<MarketItemWorldListingSummary>>>? FetchDetail = null,
        TaskCompletionSource<MarketItemWorldListingSummary?>? Completion = null, CancellationToken Token = default);

    private readonly object gate = new();
    private readonly Dictionary<Key, Work> pending = new();
    private readonly Dictionary<Key, Work> inFlight = new();
    private readonly Dictionary<Key, DateTimeOffset> failedUntil = new();
    private readonly SemaphoreSlim signal = new(0, 1);
    private readonly CancellationTokenSource stop = new();
    private readonly TimeProvider clock;
    private readonly Task worker;
    private readonly Func<uint?, IReadOnlyList<uint>, CancellationToken, Task<MarketFetchResult<MarketAggregatedResult>>> fetcher;
    private readonly Action<MarketPriceSnapshot> publish;
    private DateTimeOffset? lastRequest;
    private DateTimeOffset? limitedUntil;
    private DateTimeOffset? circuitUntil;
    private int failures;
    private int backgroundGeneration;
    private string? error;
    private bool disposed;

    public MarketRequestQueue(
        Func<uint?, IReadOnlyList<uint>, CancellationToken, Task<MarketFetchResult<MarketAggregatedResult>>> fetcher,
        Action<MarketPriceSnapshot> publish, TimeProvider? clock = null)
    {
        this.fetcher = fetcher;
        this.publish = publish;
        this.clock = clock ?? TimeProvider.System;
        this.worker = Task.Run(this.RunAsync);
    }

    public void Enqueue(IEnumerable<uint> itemIds, uint? homeWorldId, MarketRequestPriority priority)
    {
        var world = MarketWorldCatalog.Normalize(homeWorldId);
        var now = this.clock.GetUtcNow();
        foreach (var id in itemIds)
        {
            var key = new Key(world, id, false);
            lock (this.gate)
            {
                if (this.disposed || id == 0 || this.inFlight.ContainsKey(key)
                    || (priority == MarketRequestPriority.Visible && this.failedUntil.GetValueOrDefault(key) > now))
                {
                    continue;
                }

                if (this.pending.TryGetValue(key, out var existing))
                {
                    if (priority < existing.Priority)
                    {
                        this.pending[key] = existing with { Priority = priority };
                        this.Wake();
                    }

                    continue;
                }

                this.pending[key] = new(priority, now.AddMilliseconds(350));
                this.Wake();
            }
        }
    }

    internal Task<MarketItemWorldListingSummary?> RequestOffersAsync(uint itemId,
        Func<CancellationToken, Task<MarketFetchResult<MarketItemWorldListingSummary>>> fetch, CancellationToken ct)
    {
        lock (this.gate)
        {
            if (this.disposed || ct.IsCancellationRequested)
            {
                return Task.FromResult<MarketItemWorldListingSummary?>(null);
            }

            var key = new Key(null, itemId, true);
            if ((!this.pending.TryGetValue(key, out var work) && !this.inFlight.TryGetValue(key, out work))
                || work.Completion is null
                || work.Completion.Task.IsCompleted)
            {
                work = new(MarketRequestPriority.Immediate, this.clock.GetUtcNow(), FetchDetail: fetch,
                    Completion: new(TaskCreationOptions.RunContinuationsAsynchronously), Token: CancellationToken.None);
                this.pending[key] = work;
                this.Wake();
            }

            return work.Completion!.Task.WaitAsync(ct);
        }
    }

    public MarketServiceStatus GetStatus(int cachedItemCount = 0)
    {
        lock (this.gate)
        {
            var now = this.clock.GetUtcNow();
            return new(this.pending.Count, this.lastRequest, this.limitedUntil > now, this.circuitUntil > now,
                this.circuitUntil > now ? this.circuitUntil : null, this.error, cachedItemCount,
                this.limitedUntil > now ? this.limitedUntil : null, this.inFlight.Count);
        }
    }

    public void CancelBackgroundRequests()
    {
        lock (this.gate)
        {
            this.backgroundGeneration++;
            foreach (var key in this.pending.Where(x => x.Value.Priority != MarketRequestPriority.Immediate)
                         .Select(x => x.Key).ToArray())
            {
                this.pending.Remove(key);
            }
        }
    }

    public void Dispose()
    {
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            foreach (var work in this.pending.Values)
            {
                work.Completion?.TrySetResult(null);
            }

            this.pending.Clear();
        }

        this.stop.Cancel();
        this.worker.GetAwaiter().GetResult();
        this.stop.Dispose();
        this.signal.Dispose();
    }

    private void Wake()
    {
        if (this.signal.CurrentCount == 0)
        {
            this.signal.Release();
        }
    }

    private async Task RunAsync()
    {
        var token = this.stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                TimeSpan delay;
                lock (this.gate)
                {
                    delay = this.SelectBatch();
                }

                if (delay == Timeout.InfiniteTimeSpan)
                {
                    await this.signal.WaitAsync(token).ConfigureAwait(false);
                }
                else if (delay > TimeSpan.Zero)
                {
                    using var wake = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var timer = Task.Delay(delay, this.clock, wake.Token);
                    await Task.WhenAny(timer, this.signal.WaitAsync(wake.Token)).ConfigureAwait(false);
                    wake.Cancel();
                }
                else
                {
                    await this.ExecuteBatchAsync(token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    // 只有实际发送请求时才移出等待队列，等待期间允许更高优先级的查询加入。
    private TimeSpan SelectBatch()
    {
        if (this.pending.Count == 0)
        {
            return Timeout.InfiniteTimeSpan;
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
            return earliest - now > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : earliest - now;
        }

        Key? selected = null;
        var next = DateTimeOffset.MaxValue;
        foreach (var (key, work) in this.pending)
        {
            if (work.Due > now)
            {
                if (work.Due < next)
                {
                    next = work.Due;
                }

                continue;
            }

            if (selected == null || work.Priority < this.pending[selected.Value].Priority)
            {
                selected = key;
                if (work.Priority == MarketRequestPriority.Immediate)
                {
                    break;
                }
            }
        }

        if (selected is not { } first)
        {
            return next - now;
        }

        var batch = this.pending[first];
        var keys = this.pending.Where(x => x.Key.World == first.World && x.Key.Detail == first.Detail
                && x.Value.Priority == batch.Priority && x.Value.Attempt == batch.Attempt
                && (x.Value.Attempt == 0 || x.Value.Due <= now))
            .Take(first.Detail ? 1 : 100).Select(x => x.Key).ToArray();
        foreach (var key in keys)
        {
            this.pending.Remove(key, out var work);
            this.inFlight.Add(key, work!);
        }

        this.lastRequest = now;
        return TimeSpan.Zero;
    }

    private async Task ExecuteBatchAsync(CancellationToken token)
    {
        var generation = Volatile.Read(ref this.backgroundGeneration);
        var first = this.inFlight.First();
        var work = first.Value;
        var status = MarketFetchStatus.TransientError;
        string? message = null;
        TimeSpan? retryAfter = null;
        MarketItemWorldListingSummary? detail = null;
        var completed = new HashSet<uint>();
        try
        {
            if (work.FetchDetail != null)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, work.Token);
                linked.Token.ThrowIfCancellationRequested();
                var result = await work.FetchDetail(linked.Token).ConfigureAwait(false);
                (status, detail, _, retryAfter, message) = result;
            }
            else
            {
                var ids = this.inFlight.Keys.Select(x => x.Item).ToArray();
                var result = await this.fetcher(first.Key.World, ids, token).ConfigureAwait(false);
                (status, _, _, retryAfter, message) = result;
                if (status == MarketFetchStatus.Success && result.Data != null)
                {
                    foreach (var snapshot in result.Data.Snapshots)
                    {
                        token.ThrowIfCancellationRequested();
                        this.publish(snapshot);
                        completed.Add(snapshot.ItemId);
                    }

                    if (completed.Count < ids.Length)
                    {
                        message = "部分物品暂时查不到市价。";
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || work.Token.IsCancellationRequested)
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
                var now = this.clock.GetUtcNow();
                this.RecordResult(status, message, retryAfter, now);
                foreach (var (key, request) in this.inFlight)
                {
                    this.failedUntil.Remove(key);
                    if (!this.disposed && !request.Token.IsCancellationRequested && request.Attempt < 2
                        && (request.Priority == MarketRequestPriority.Immediate || generation == this.backgroundGeneration)
                        && status is MarketFetchStatus.TransientError or MarketFetchStatus.RateLimited)
                    {
                        var seconds = status == MarketFetchStatus.RateLimited ? 0 : request.Attempt == 0 ? 5 : 15;
                        this.pending[key] = request with { Attempt = request.Attempt + 1, Due = now.AddSeconds(seconds) };
                    }
                    else
                    {
                        if (!key.Detail && !completed.Contains(key.Item))
                        {
                            this.failedUntil[key] = now.AddMinutes(1);
                        }

                        request.Completion?.TrySetResult(detail);
                    }
                }

                this.inFlight.Clear();
            }
        }
    }

    private void RecordResult(MarketFetchStatus status, string? message, TimeSpan? retryAfter, DateTimeOffset now)
    {
        if (status == MarketFetchStatus.Cancelled)
        {
            return;
        }

        this.error = message;
        if (status == MarketFetchStatus.Success)
        {
            this.failures = 0;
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
