using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Market;

public sealed class MarketPriceService : IDisposable
{
    private readonly MarketPriceCache cache;
    private readonly TimeProvider clock;
    private readonly string? version;
    private readonly object lifecycle = new();
    private volatile MarketConfiguration config;
    private volatile MarketRequestQueue? queue;
    private UniversalisClient? client;
    private bool disposed;

    public MarketPriceService(string configDir, MarketConfiguration config, string? version = null, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.version = version;
        this.cache = new(configDir, this.clock);
        this.config = config.Clone();
        this.config.Normalize();
        this.Start();
    }

    public int CacheRevision => this.cache.CacheRevision;

    public bool TryGetPrice(uint itemId, uint? homeWorldId, out MarketPriceSnapshot? snapshot) =>
        this.cache.TryGetPrice(itemId, homeWorldId, out snapshot);

    public void RequestVisiblePrices(IEnumerable<uint> marketableItemIds, uint? homeWorldId)
    {
        if (this.config.AutoFetchVisibleItems)
        {
            this.Request(marketableItemIds, homeWorldId, MarketRequestPriority.Visible, false);
        }
    }

    public void RequestImmediatePrices(IEnumerable<uint> marketableItemIds, uint? homeWorldId, bool forceRefresh = false) =>
        this.Request(marketableItemIds, homeWorldId, MarketRequestPriority.Immediate, forceRefresh);

    public void RequestFullRefresh(IEnumerable<uint> marketableItemIds, uint? homeWorldId, bool forceRefresh = false) =>
        this.Request(marketableItemIds, homeWorldId, MarketRequestPriority.Background, forceRefresh);

    public Task<MarketItemWorldListingSummary?> FetchItemWorldOffersAsync(
        uint itemId, Func<uint, string>? worldNameResolver, CancellationToken ct)
    {
        lock (this.lifecycle)
        {
            var source = this.client;
            if (itemId == 0 || source == null || this.queue == null)
            {
                return Task.FromResult<MarketItemWorldListingSummary?>(null);
            }

            return this.queue.RequestOffersAsync(itemId,
                token => source.FetchItemWorldOffersAsync(itemId, worldNameResolver, token), ct);
        }
    }

    public void CancelBackgroundQueue() => this.queue?.CancelBackgroundRequests();

    public void ClearCache() => this.cache.Clear();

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

            var changedUrl = !string.Equals(
                this.config.ApiBaseUrl.TrimEnd('/'),
                next.ApiBaseUrl.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
            var restart = changedUrl || this.config.Enabled != next.Enabled;
            this.config = next;
            if (restart)
            {
                this.Stop();
                if (changedUrl)
                {
                    this.cache.Clear();
                }

                this.Start();
            }
        }
    }

    public MarketServiceStatus GetStatus()
    {
        var count = this.cache.Count;
        var status = this.queue?.GetStatus(count) ?? new(0, null, false, false, null, null, count, null, 0);
        return status with { LastError = status.LastError ?? this.cache.LastError };
    }

    public void Dispose()
    {
        lock (this.lifecycle)
        {
            if (!this.disposed)
            {
                this.disposed = true;
                this.Stop();
                this.cache.Dispose();
            }
        }
    }

    private void Request(IEnumerable<uint> items, uint? worldId, MarketRequestPriority priority, bool force)
    {
        var current = this.queue;
        if (current == null)
        {
            return;
        }

        var world = MarketWorldCatalog.Normalize(worldId);
        var now = this.clock.GetUtcNow();
        var settings = this.config;
        IEnumerable<uint> Missing()
        {
            foreach (var id in items)
            {
                if (force || !this.cache.TryGetPrice(id, world, out var data) || data == null
                    || data.QueriedWorldId != world || data.IsExpired(now, settings))
                {
                    yield return id;
                }
            }
        }

        current.Enqueue(Missing(), world, priority);
    }

    private void Start()
    {
        if (this.config.Enabled)
        {
            this.client = new(this.config.ApiBaseUrl, this.version, clock: this.clock);
            this.queue = new(this.client.FetchAggregatedAsync, this.cache.Put, this.clock);
        }
    }

    private void Stop()
    {
        var current = this.queue;
        this.queue = null;
        current?.Dispose();
        this.client?.Dispose();
        this.client = null;
    }
}
