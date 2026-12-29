using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Market;

public sealed class MarketPriceService : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(2);

    private readonly string configDir;
    private readonly TimeProvider clock;
    private readonly string? version;
    private readonly Func<string, HttpMessageHandler>? handlerFactory;
    private readonly object lifecycle = new();
    private readonly List<Task> retiringTasks = [];

    private volatile MarketConfiguration config;
    private volatile MarketPriceCache? cache;
    private volatile MarketRequestQueue? queue;
    private volatile UniversalisClient? client;
    private Task? pendingCacheFlush;
    private long dataEpoch = 1;
    private int revisionWatermark;
    private string? lastDiskError;
    private bool disposed;

    public MarketPriceService(
        string configDir,
        MarketConfiguration config,
        string? version = null,
        TimeProvider? clock = null)
        : this(configDir, config, version, clock, handlerFactory: null)
    {
    }

    internal MarketPriceService(
        string configDir,
        MarketConfiguration config,
        string? version,
        TimeProvider? clock,
        Func<string, HttpMessageHandler>? handlerFactory)
    {
        this.configDir = configDir;
        this.clock = clock ?? TimeProvider.System;
        this.version = version;
        this.handlerFactory = handlerFactory;
        this.config = config.Clone();
        this.config.Normalize();
        lock (this.lifecycle)
        {
            this.StartLocked();
        }
    }

    public int CacheRevision => this.cache?.CacheRevision ?? Volatile.Read(ref this.revisionWatermark);

    internal bool HasActiveCache => this.cache != null;

    internal bool HasActiveQueue => this.queue != null;

    internal Task WaitForInitialLoadAsync(CancellationToken ct = default)
        => this.cache?.WaitForInitialLoadAsync(ct) ?? Task.CompletedTask;

    public bool TryGetPrice(uint itemId, uint? homeWorldId, out MarketPriceSnapshot? snapshot)
    {
        var activeCache = this.cache;
        if (activeCache is null)
        {
            snapshot = null;
            return false;
        }

        return activeCache.TryGetPrice(itemId, homeWorldId, out snapshot);
    }

    public bool TryGetChangedItemIdsSince(int sinceRevision, out uint[] changedItemIds)
    {
        var activeCache = this.cache;
        if (activeCache is null)
        {
            changedItemIds = [];
            return false;
        }

        return activeCache.TryGetChangedItemIdsSince(sinceRevision, out changedItemIds);
    }

    public void RequestVisiblePrices(IEnumerable<uint> marketableItemIds, uint? homeWorldId)
    {
        if (!this.config.AutoFetchVisibleItems)
        {
            return;
        }

        var currentQueue = this.queue;
        if (currentQueue is null)
        {
            return;
        }

        var world = MarketWorldCatalog.Normalize(homeWorldId);
        var now = this.clock.GetUtcNow();
        var settings = this.config;
        var activeCache = this.cache;
        var missing = new List<uint>();
        foreach (var id in marketableItemIds)
        {
            if (id == 0)
            {
                continue;
            }

            if (activeCache is null
                || !activeCache.TryGetPrice(id, world, out var data)
                || data is null
                || data.QueriedWorldId != world
                || data.IsExpired(now, settings))
            {
                missing.Add(id);
            }
        }

        currentQueue.ReplaceVisible(missing, world);
    }

    public void RequestImmediatePrices(IEnumerable<uint> marketableItemIds, uint? homeWorldId, bool forceRefresh = false)
        => this.Request(marketableItemIds, homeWorldId, MarketRequestPriority.Immediate, forceRefresh);

    public void RequestFullRefresh(IEnumerable<uint> marketableItemIds, uint? homeWorldId, bool forceRefresh = false)
        => this.Request(marketableItemIds, homeWorldId, MarketRequestPriority.Background, forceRefresh);

    public Task<MarketItemWorldListingSummary?> FetchItemWorldOffersAsync(
        uint itemId, Func<uint, string>? worldNameResolver, CancellationToken ct)
    {
        lock (this.lifecycle)
        {
            var source = this.client;
            var currentQueue = this.queue;
            if (this.disposed || itemId == 0 || source is null || currentQueue is null)
            {
                return Task.FromResult<MarketItemWorldListingSummary?>(null);
            }

            return currentQueue.RequestOffersAsync(
                itemId,
                token => source.FetchItemWorldOffersAsync(itemId, worldNameResolver, token),
                ct);
        }
    }

    public void CancelVisibleQueue() => this.queue?.CancelVisibleRequests();

    public void CancelBackgroundQueue() => this.queue?.CancelBackgroundRequests();

    public void ClearCache()
    {
        MarketPriceCache? activeCache;
        MarketRequestQueue? activeQueue;
        Task? priorFlush;
        long nextEpoch;
        lock (this.lifecycle)
        {
            if (this.disposed)
            {
                return;
            }

            nextEpoch = Interlocked.Increment(ref this.dataEpoch);
            activeCache = this.cache;
            activeQueue = this.queue;
            priorFlush = this.pendingCacheFlush;
            if (activeCache is null)
            {
                Interlocked.Increment(ref this.revisionWatermark);
            }
        }

        activeQueue?.Reset(nextEpoch);
        if (activeCache != null)
        {
            activeCache.Clear(nextEpoch);
            this.SyncWatermark(activeCache.CacheRevision);
            return;
        }

        if (priorFlush is { IsCompleted: false })
        {
            var clearTask = priorFlush.ContinueWith(
                _ => this.lastDiskError = MarketPriceCache.ClearFilesOnDisk(this.configDir),
                TaskScheduler.Default);
            lock (this.lifecycle)
            {
                this.pendingCacheFlush = clearTask;
                this.TrackRetiringTaskLocked(clearTask);
            }
        }
        else
        {
            this.lastDiskError = MarketPriceCache.ClearFilesOnDisk(this.configDir);
        }
    }

    public void NotifyConfigurationChanged(MarketConfiguration config)
    {
        var next = config.Clone();
        next.Normalize();
        lock (this.lifecycle)
        {
            if (this.disposed)
            {
                return;
            }

            var wasEnabled = this.config.Enabled;
            var changedUrl = !string.Equals(
                this.config.ApiBaseUrl.TrimEnd('/'),
                next.ApiBaseUrl.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
            var autoFetchDisabled = this.config.AutoFetchVisibleItems && !next.AutoFetchVisibleItems;
            this.config = next;

            if (!wasEnabled && next.Enabled)
            {
                if (changedUrl)
                {
                    this.ClearDiskLocked();
                }

                Interlocked.Increment(ref this.dataEpoch);
                this.StartLocked();
                return;
            }

            if (wasEnabled && !next.Enabled)
            {
                Interlocked.Increment(ref this.dataEpoch);
                this.StopQueueLocked();
                this.StopCacheLocked(asyncFlush: true);
                if (changedUrl)
                {
                    this.ClearDiskLocked();
                }

                return;
            }

            if (next.Enabled && changedUrl)
            {
                var nextEpoch = Interlocked.Increment(ref this.dataEpoch);
                this.StopQueueLocked();
                this.cache?.Clear(nextEpoch);
                if (this.cache != null)
                {
                    this.SyncWatermark(this.cache.CacheRevision);
                }

                this.StartQueueLocked(nextEpoch);
                return;
            }

            if (!next.Enabled && changedUrl)
            {
                this.ClearDiskLocked();
                return;
            }

            if (autoFetchDisabled)
            {
                this.queue?.CancelVisibleRequests();
            }
        }
    }

    public MarketServiceStatus GetStatus()
    {
        var activeCache = this.cache;
        var activeQueue = this.queue;
        var count = activeCache?.Count ?? 0;
        var status = activeQueue?.GetStatus(count) ?? new(0, null, false, false, null, null, count, null, 0);
        return status with { LastError = status.LastError ?? activeCache?.LastError ?? this.lastDiskError };
    }

    /// <summary>
    /// 非阻塞停止队列并按需保存脏缓存，不等待在途 HTTP 请求完成。
    /// </summary>
    public void Dispose()
    {
        MarketPriceCache? cacheToDispose;
        Task? diskFlush;
        lock (this.lifecycle)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            Interlocked.Increment(ref this.dataEpoch);
            this.StopQueueLocked();
            cacheToDispose = this.DetachCacheLocked();
            diskFlush = this.pendingCacheFlush;
        }

        if (diskFlush is { IsCompleted: false })
        {
            try
            {
                diskFlush.Wait(ShutdownDrainTimeout);
            }
            catch (Exception)
            {
            }
        }

        cacheToDispose?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        MarketPriceCache? cacheToDispose;
        Task[] tasksToWait;
        lock (this.lifecycle)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            Interlocked.Increment(ref this.dataEpoch);
            this.StopQueueLocked();
            cacheToDispose = this.DetachCacheLocked();
            this.PruneRetiringTasksLocked();
            tasksToWait = this.retiringTasks.ToArray();
        }

        if (tasksToWait.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasksToWait).WaitAsync(ShutdownDrainTimeout).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        if (cacheToDispose != null)
        {
            if (cacheToDispose.HasUnsavedChanges)
            {
                await Task.Run(cacheToDispose.Dispose).ConfigureAwait(false);
            }
            else
            {
                cacheToDispose.Dispose();
            }
        }
    }

    private void Request(IEnumerable<uint> items, uint? worldId, MarketRequestPriority priority, bool force)
    {
        var currentQueue = this.queue;
        if (currentQueue is null)
        {
            return;
        }

        var world = MarketWorldCatalog.Normalize(worldId);
        var now = this.clock.GetUtcNow();
        var settings = this.config;
        var activeCache = this.cache;
        IEnumerable<uint> Missing()
        {
            foreach (var id in items)
            {
                if (id == 0)
                {
                    continue;
                }

                if (force
                    || activeCache is null
                    || !activeCache.TryGetPrice(id, world, out var data)
                    || data is null
                    || data.QueriedWorldId != world
                    || data.IsExpired(now, settings))
                {
                    yield return id;
                }
            }
        }

        currentQueue.Enqueue(Missing(), world, priority, forceRefresh: force);
    }

    private void StartLocked()
    {
        if (!this.config.Enabled)
        {
            return;
        }

        var epoch = Volatile.Read(ref this.dataEpoch);
        var startRevision = Interlocked.Increment(ref this.revisionWatermark);
        var newCache = new MarketPriceCache(
            this.configDir,
            this.clock,
            initialEpoch: epoch,
            initialRevision: startRevision,
            deferLoad: true);
        newCache.StartBackgroundLoad(this.pendingCacheFlush);
        this.cache = newCache;
        this.StartQueueLocked(epoch);
    }

    private void StartQueueLocked(long epoch)
    {
        var activeCache = this.cache;
        if (activeCache is null)
        {
            return;
        }

        var handler = this.handlerFactory?.Invoke(this.config.ApiBaseUrl);
        var newClient = new UniversalisClient(this.config.ApiBaseUrl, this.version, handler, this.clock);
        var newQueue = new MarketRequestQueue(
            newClient.FetchAggregatedAsync,
            (snapshots, batchEpoch) =>
            {
                if (batchEpoch != Volatile.Read(ref this.dataEpoch))
                {
                    return;
                }

                if (activeCache.PutBatch(snapshots, batchEpoch) > 0)
                {
                    this.SyncWatermark(activeCache.CacheRevision);
                }
            },
            initialEpoch: epoch,
            clock: this.clock,
            waitForReady: activeCache.WaitForInitialLoadAsync,
            shouldFetchItem: (itemId, world, force) =>
            {
                if (force)
                {
                    return true;
                }

                var now = this.clock.GetUtcNow();
                var settings = this.config;
                return !activeCache.TryGetPrice(itemId, world, out var data)
                    || data is null
                    || data.QueriedWorldId != world
                    || data.IsExpired(now, settings);
            },
            ownedResource: newClient);

        this.client = newClient;
        this.queue = newQueue;
    }

    private void StopQueueLocked()
    {
        var currentQueue = this.queue;
        this.queue = null;
        this.client = null;
        if (currentQueue != null)
        {
            currentQueue.Dispose();
            this.TrackRetiringTaskLocked(currentQueue.CompletionTask);
        }
    }

    private MarketPriceCache? DetachCacheLocked()
    {
        var activeCache = this.cache;
        this.cache = null;
        if (activeCache != null)
        {
            this.TrackRetiringTaskLocked(activeCache.InitialLoadTask);
            this.SyncWatermark(activeCache.CacheRevision);
            Interlocked.Increment(ref this.revisionWatermark);
        }

        return activeCache;
    }

    private void StopCacheLocked(bool asyncFlush)
    {
        var activeCache = this.DetachCacheLocked();
        if (activeCache is null)
        {
            return;
        }

        if (!asyncFlush || !activeCache.HasUnsavedChanges)
        {
            activeCache.Dispose();
            return;
        }

        var flushTask = Task.Run(activeCache.Dispose);
        this.pendingCacheFlush = flushTask;
        this.TrackRetiringTaskLocked(flushTask);
    }

    private void ClearDiskLocked()
    {
        Interlocked.Increment(ref this.revisionWatermark);
        var prior = this.pendingCacheFlush;
        if (prior is { IsCompleted: false })
        {
            var clearTask = prior.ContinueWith(
                _ => this.lastDiskError = MarketPriceCache.ClearFilesOnDisk(this.configDir),
                TaskScheduler.Default);
            this.pendingCacheFlush = clearTask;
            this.TrackRetiringTaskLocked(clearTask);
        }
        else
        {
            this.lastDiskError = MarketPriceCache.ClearFilesOnDisk(this.configDir);
        }
    }

    private void TrackRetiringTaskLocked(Task task)
    {
        this.PruneRetiringTasksLocked();
        if (!task.IsCompleted)
        {
            this.retiringTasks.Add(task);
        }
    }

    private void PruneRetiringTasksLocked()
    {
        for (var i = this.retiringTasks.Count - 1; i >= 0; i--)
        {
            if (this.retiringTasks[i].IsCompleted)
            {
                this.retiringTasks.RemoveAt(i);
            }
        }
    }

    private void SyncWatermark(int rev)
    {
        while (true)
        {
            var current = Volatile.Read(ref this.revisionWatermark);
            if (rev <= current)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref this.revisionWatermark, rev, current) == current)
            {
                return;
            }
        }
    }
}
