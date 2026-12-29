using System;
using System.Collections.Generic;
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

public sealed partial class MarketRequestQueue : IDisposable, IAsyncDisposable
{
    private const int MaxBatchSize = 100;
    private const int FailedCooldownPruneThreshold = 256;
    private static readonly TimeSpan VisibleDebounce = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan BackgroundDebounce = TimeSpan.FromMilliseconds(150);

    private readonly record struct Key(uint? World, uint Item, bool Detail);

    private sealed record Work(
        MarketRequestPriority Priority,
        DateTimeOffset Due,
        int Attempt = 0,
        bool ForceRefresh = false,
        bool PartOfFullRefresh = false,
        Func<CancellationToken, Task<MarketFetchResult<MarketItemWorldListingSummary>>>? FetchDetail = null,
        TaskCompletionSource<MarketItemWorldListingSummary?>? Completion = null);

    private sealed record SelectedBatch(
        Key LeadKey,
        Work LeadWork,
        List<(Key Key, Work Work)> Items,
        long Epoch,
        int VisibleGeneration,
        int BackgroundGeneration,
        int ClearGeneration,
        CancellationTokenSource BatchCancellation);

    private readonly object gate = new();
    private readonly Dictionary<Key, Work> pending = new();
    private readonly Dictionary<Key, Work> inFlight = new();
    private readonly Dictionary<Key, DateTimeOffset> failedUntil = new();
    private readonly SemaphoreSlim signal = new(0, 1);
    private readonly CancellationTokenSource stop = new();
    private readonly TimeProvider clock;
    private readonly Task worker;
    private readonly Func<uint?, IReadOnlyList<uint>, CancellationToken, Task<MarketFetchResult<MarketAggregatedResult>>> fetcher;
    private readonly Action<IReadOnlyList<MarketPriceSnapshot>, long> publishBatch;
    private readonly Func<CancellationToken, Task>? waitForReady;
    private readonly Func<uint, uint?, bool, bool>? shouldFetchItem;
    private readonly IDisposable? ownedResource;

    private CancellationTokenSource? activeBatchCts;
    private DateTimeOffset? lastRequest;
    private DateTimeOffset? limitedUntil;
    private DateTimeOffset? circuitUntil;
    private long currentEpoch;
    private int failures;
    private int visibleGeneration;
    private int backgroundGeneration;
    private int clearGeneration;
    private string? error;
    private bool disposed;

    public MarketRequestQueue(
        Func<uint?, IReadOnlyList<uint>, CancellationToken, Task<MarketFetchResult<MarketAggregatedResult>>> fetcher,
        Action<MarketPriceSnapshot> publish,
        TimeProvider? clock = null)
        : this(
            fetcher,
            (snapshots, _) =>
            {
                for (var i = 0; i < snapshots.Count; i++)
                {
                    publish(snapshots[i]);
                }
            },
            initialEpoch: 1,
            clock: clock,
            waitForReady: null,
            shouldFetchItem: null,
            ownedResource: null)
    {
    }

    internal MarketRequestQueue(
        Func<uint?, IReadOnlyList<uint>, CancellationToken, Task<MarketFetchResult<MarketAggregatedResult>>> fetcher,
        Action<IReadOnlyList<MarketPriceSnapshot>, long> publishBatch,
        long initialEpoch,
        TimeProvider? clock = null,
        Func<CancellationToken, Task>? waitForReady = null,
        Func<uint, uint?, bool, bool>? shouldFetchItem = null,
        IDisposable? ownedResource = null)
    {
        this.fetcher = fetcher;
        this.publishBatch = publishBatch;
        this.currentEpoch = initialEpoch;
        this.clock = clock ?? TimeProvider.System;
        this.waitForReady = waitForReady;
        this.shouldFetchItem = shouldFetchItem;
        this.ownedResource = ownedResource;
        this.worker = Task.Run(this.RunAsync);
    }

    internal Task CompletionTask => this.worker;

    public void Enqueue(IEnumerable<uint> itemIds, uint? homeWorldId, MarketRequestPriority priority, bool forceRefresh = false)
    {
        var world = MarketWorldCatalog.Normalize(homeWorldId);
        var now = this.clock.GetUtcNow();
        var due = GetInitialDue(now, priority);
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            var woke = false;
            foreach (var id in itemIds)
            {
                if (id == 0)
                {
                    continue;
                }

                var key = new Key(world, id, false);
                if (this.inFlight.ContainsKey(key)
                    || (!forceRefresh && priority == MarketRequestPriority.Visible && this.failedUntil.GetValueOrDefault(key) > now))
                {
                    continue;
                }

                if (this.pending.TryGetValue(key, out var existing))
                {
                    var nextPriority = priority < existing.Priority ? priority : existing.Priority;
                    var nextDue = due < existing.Due ? due : existing.Due;
                    var nextForce = existing.ForceRefresh || forceRefresh;
                    var fullRefresh = existing.PartOfFullRefresh || priority == MarketRequestPriority.Background;
                    if (nextPriority != existing.Priority || nextDue != existing.Due || nextForce != existing.ForceRefresh
                        || fullRefresh != existing.PartOfFullRefresh)
                    {
                        this.pending[key] = existing with
                        {
                            Priority = nextPriority, Due = nextDue, ForceRefresh = nextForce, PartOfFullRefresh = fullRefresh,
                        };
                        woke = true;
                    }

                    continue;
                }

                this.pending[key] = new(priority, due, ForceRefresh: forceRefresh,
                    PartOfFullRefresh: priority == MarketRequestPriority.Background);
                woke = true;
            }

            if (woke)
            {
                this.WakeLocked();
            }
        }
    }

    internal void ReplaceVisible(IEnumerable<uint> itemIds, uint? homeWorldId)
    {
        var world = MarketWorldCatalog.Normalize(homeWorldId);
        var wanted = new HashSet<uint>();
        foreach (var id in itemIds)
        {
            if (id != 0)
            {
                wanted.Add(id);
            }
        }

        var now = this.clock.GetUtcNow();
        var due = now + VisibleDebounce;
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.RemovePendingLocked((key, work) => work.Priority == MarketRequestPriority.Visible
                && (key.World != world || !wanted.Contains(key.Item)), preserveFullRefresh: true);

            var added = false;
            foreach (var id in wanted)
            {
                var key = new Key(world, id, false);
                if (this.inFlight.ContainsKey(key) || this.failedUntil.GetValueOrDefault(key) > now)
                {
                    continue;
                }

                if (this.pending.TryGetValue(key, out var existing))
                {
                    if (MarketRequestPriority.Visible < existing.Priority)
                    {
                        this.pending[key] = existing with { Priority = MarketRequestPriority.Visible };
                        added = true;
                    }

                    continue;
                }

                this.pending[key] = new(MarketRequestPriority.Visible, due);
                added = true;
            }

            if (added)
            {
                this.WakeLocked();
            }
        }
    }

    internal Task<MarketItemWorldListingSummary?> RequestOffersAsync(
        uint itemId,
        Func<CancellationToken, Task<MarketFetchResult<MarketItemWorldListingSummary>>> fetch,
        CancellationToken ct)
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
                work = new(
                    MarketRequestPriority.Immediate,
                    this.clock.GetUtcNow(),
                    FetchDetail: fetch,
                    Completion: new(TaskCreationOptions.RunContinuationsAsynchronously));
                this.pending[key] = work;
                this.WakeLocked();
            }

            return work.Completion!.Task.WaitAsync(ct);
        }
    }

    public MarketServiceStatus GetStatus(int cachedItemCount = 0)
    {
        lock (this.gate)
        {
            var now = this.clock.GetUtcNow();
            return new(
                this.pending.Count,
                this.lastRequest,
                this.limitedUntil > now,
                this.circuitUntil > now,
                this.circuitUntil > now ? this.circuitUntil : null,
                this.error,
                cachedItemCount,
                this.limitedUntil > now ? this.limitedUntil : null,
                this.inFlight.Count);
        }
    }

    public void CancelVisibleRequests()
    {
        lock (this.gate)
        {
            this.visibleGeneration++;
            this.RemovePendingLocked(static (_, work) => work.Priority == MarketRequestPriority.Visible, preserveFullRefresh: true);
        }
    }

    public void CancelBackgroundRequests()
    {
        lock (this.gate)
        {
            this.visibleGeneration++;
            this.backgroundGeneration++;
            this.RemovePendingLocked(static (_, work) => work.Priority != MarketRequestPriority.Immediate, preserveFullRefresh: false);
        }
    }

    internal void Reset(long nextEpoch)
    {
        CancellationTokenSource? toCancel;
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.currentEpoch = nextEpoch;
            this.visibleGeneration++;
            this.backgroundGeneration++;
            this.clearGeneration++;
            this.error = null;
            this.failedUntil.Clear();
            foreach (var work in this.pending.Values)
            {
                work.Completion?.TrySetResult(null);
            }

            this.pending.Clear();
            toCancel = this.activeBatchCts;
        }

        CancelSafe(toCancel);
    }

    /// <summary>
    /// 非阻塞停止队列：立即取消等待与在途请求，由后台循环退出时释放底层资源，不阻塞调用线程。
    /// </summary>
    public void Dispose()
    {
        this.BeginStop();
    }

    public async ValueTask DisposeAsync()
    {
        this.BeginStop();
        try
        {
            await this.worker.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private void BeginStop()
    {
        CancellationTokenSource? batchToCancel;
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            this.visibleGeneration++;
            this.backgroundGeneration++;
            this.clearGeneration++;
            foreach (var work in this.pending.Values)
            {
                work.Completion?.TrySetResult(null);
            }

            this.pending.Clear();
            batchToCancel = this.activeBatchCts;
        }

        CancelSafe(batchToCancel);
        CancelSafe(this.stop);
    }

    private static DateTimeOffset GetInitialDue(DateTimeOffset now, MarketRequestPriority priority) => priority switch
    {
        MarketRequestPriority.Immediate => now,
        MarketRequestPriority.Visible => now + VisibleDebounce,
        _ => now + BackgroundDebounce,
    };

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

    private void RemovePendingLocked(Func<Key, Work, bool> predicate, bool preserveFullRefresh)
    {
        List<Key>? keys = null;
        foreach (var (key, work) in this.pending)
        {
            if (predicate(key, work))
            {
                (keys ??= []).Add(key);
            }
        }

        if (keys == null)
        {
            return;
        }

        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var work = this.pending[key];
            if (preserveFullRefresh && work.PartOfFullRefresh)
            {
                this.pending[key] = work with { Priority = MarketRequestPriority.Background };
            }
            else
            {
                this.pending.Remove(key);
                work.Completion?.TrySetResult(null);
            }
        }
    }

    private void WakeLocked()
    {
        if (!this.disposed && this.signal.CurrentCount == 0)
        {
            try
            {
                this.signal.Release();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }
}
