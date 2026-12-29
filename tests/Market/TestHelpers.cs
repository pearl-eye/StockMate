using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Market;

namespace StockMate.Market.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        this.Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"stockmate-mkt-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this.Path);
    }

    public string Path { get; }

    public string CachePath => System.IO.Path.Combine(this.Path, "market-prices-v1.json");

    public string BackupPath => this.CachePath + ".bak";

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(this.Path))
            {
                Directory.Delete(this.Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}

internal sealed class StubHttpHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => responder(request, cancellationToken);
}

internal sealed class ManualTimeProvider(DateTimeOffset startUtc) : TimeProvider
{
    private readonly object gate = new();
    private readonly List<ManualTimer> timers = [];
    private DateTimeOffset now = startUtc;

    public override DateTimeOffset GetUtcNow()
    {
        lock (this.gate)
        {
            return this.now;
        }
    }

    public void Advance(TimeSpan delta)
    {
        List<(TimerCallback Callback, object? State)> due = [];
        lock (this.gate)
        {
            this.now += delta;
            for (var i = 0; i < this.timers.Count; i++)
            {
                this.timers[i].CollectIfDue(this.now, due);
            }
        }

        for (var i = 0; i < due.Count; i++)
        {
            due[i].Callback(due[i].State);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (this.gate)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.ChangeLocked(this.now, dueTime, period);
            this.timers.Add(timer);
            return timer;
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private DateTimeOffset? nextFire;
        private TimeSpan period = Timeout.InfiniteTimeSpan;
        private bool disposed;

        public bool Change(TimeSpan dueTime, TimeSpan nextPeriod)
        {
            lock (owner.gate)
            {
                if (this.disposed)
                {
                    return false;
                }

                this.ChangeLocked(owner.now, dueTime, nextPeriod);
                return true;
            }
        }

        public void ChangeLocked(DateTimeOffset current, TimeSpan dueTime, TimeSpan nextPeriod)
        {
            this.period = nextPeriod;
            this.nextFire = dueTime == Timeout.InfiniteTimeSpan ? null : current + dueTime;
        }

        public void CollectIfDue(DateTimeOffset current, List<(TimerCallback, object?)> due)
        {
            if (this.disposed || this.nextFire is null || this.nextFire.Value > current)
            {
                return;
            }

            due.Add((callback, state));
            this.nextFire = this.period == Timeout.InfiniteTimeSpan || this.period <= TimeSpan.Zero
                ? null
                : current + this.period;
        }

        public void Dispose()
        {
            lock (owner.gate)
            {
                this.disposed = true;
                this.nextFire = null;
                owner.timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            this.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal static class MarketTestFactory
{
    public static MarketPriceSnapshot MakeSnapshot(
        uint itemId,
        uint? worldId,
        long? worldPrice,
        long? regionPrice,
        DateTimeOffset fetchedAtUtc,
        uint? regionWorldId = 1042)
    {
        var wm = worldPrice.HasValue
            ? new MarketQualityMetrics(worldPrice, worldId, worldPrice, 3.0m, worldPrice, fetchedAtUtc.AddMinutes(-10), fetchedAtUtc.AddMinutes(-5))
            : null;
        var rm = regionPrice.HasValue
            ? new MarketQualityMetrics(regionPrice, regionWorldId, regionPrice, 12.0m, regionPrice, fetchedAtUtc.AddMinutes(-10), fetchedAtUtc.AddMinutes(-5))
            : null;
        var hasListing = worldPrice > 0 || regionPrice > 0;
        return new MarketPriceSnapshot(
            itemId,
            worldId,
            new MarketQualityScopeData(wm, rm),
            new MarketQualityScopeData(null, null),
            fetchedAtUtc,
            hasListing);
    }

    public static void WriteCacheFile(string path, IEnumerable<MarketPriceSnapshot> snapshots)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("[");
        var first = true;
        foreach (var s in snapshots)
        {
            if (!first)
            {
                writer.WriteLine(",");
            }

            writer.Write(JsonSerializer.Serialize(s));
            first = false;
        }

        writer.WriteLine();
        writer.WriteLine("]");
    }

    public static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    public static string BuildAggregatedJson(uint worldId, DateTimeOffset now, params (uint ItemId, long WorldPrice, long RegionPrice)[] items)
    {
        var ts = now.ToUnixTimeMilliseconds();
        var sb = new StringBuilder();
        sb.Append("{\"results\":[");
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            var (id, wp, rp) = items[i];
            sb.Append($"{{\"itemId\":{id},\"nq\":{{\"minListing\":{{\"world\":{{\"price\":{wp}}},\"region\":{{\"price\":{rp},\"worldId\":1042}}}},\"averageSalePrice\":{{\"region\":{{\"price\":{rp}}}}},\"dailySaleVelocity\":{{\"region\":{{\"quantity\":5.0}}}}}},\"hq\":{{}},\"worldUploadTimes\":[{{\"worldId\":{worldId},\"timestamp\":{ts}}},{{\"worldId\":1042,\"timestamp\":{ts}}}]}}");
        }

        sb.Append("],\"failedItems\":[]}");
        return sb.ToString();
    }

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not satisfied before timeout.");
            }

            await Task.Delay(10);
        }
    }
}
