using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Ipc;
using StockMate.Market;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class MarketLifecycleTests
{
    [Fact]
    public async Task DisabledServiceDoesNotReadOrWriteCacheOrSendRequests()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            Enumerable.Range(1, 50).Select(i => MarketTestFactory.MakeSnapshot((uint)(1000 + i), 1167, 500 + i, 450 + i, now)));
        var originalStamp = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(dir.CachePath, originalStamp);

        var httpCalls = 0;
        // 独占锁定文件：如果关闭状态尝试读取或写入缓存，会立即失败。
        using var exclusiveLock = new FileStream(dir.CachePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = false },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler((_, _) =>
            {
                Interlocked.Increment(ref httpCalls);
                return Task.FromResult(MarketTestFactory.JsonResponse("{}"));
            }));

        Assert.False(service.HasActiveCache);
        Assert.False(service.HasActiveQueue);
        Assert.False(service.TryGetPrice(1001, 1167, out var snap));
        Assert.Null(snap);

        service.RequestVisiblePrices([1001u, 1002u], 1167);
        service.RequestImmediatePrices([1001u], 1167, forceRefresh: true);
        service.RequestFullRefresh([1001u], 1167, forceRefresh: true);
        var offers = await service.FetchItemWorldOffersAsync(1001, null, CancellationToken.None);
        Assert.Null(offers);

        var status = service.GetStatus();
        Assert.Equal(0, status.CachedItemCount);
        Assert.Equal(0, status.PendingCount);
        Assert.Equal(0, status.InFlightCount);

        // 验证 IPC 响应不会触发加载且返回关闭状态。
        var ipcResp = StockMateIpcPlanner.BuildQueryMarketPricesResponse(
            marketEnabled: false,
            refreshing: false,
            [1001u],
            id => service.TryGetPrice(id, 1167, out var s) ? s : null);
        Assert.False(ipcResp.MarketEnabled);
        Assert.Single(ipcResp.Items);
        Assert.Equal(0, ipcResp.Items[0].MinNq);

        await service.DisposeAsync();
        exclusiveLock.Dispose();

        Assert.Equal(0, httpCalls);
        Assert.Equal(originalStamp, File.GetLastWriteTimeUtc(dir.CachePath));
        Assert.False(File.Exists(dir.BackupPath));
    }

    [Fact]
    public async Task EnabledServiceDoesNotRewriteDiskWhenUnmodifiedOnDispose()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            [MarketTestFactory.MakeSnapshot(2001, 1167, 1500, 1200, now)]);
        var originalStamp = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(dir.CachePath, originalStamp);

        var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler((_, _) => Task.FromResult(MarketTestFactory.JsonResponse("{}"))));

        await service.WaitForInitialLoadAsync();
        Assert.True(service.TryGetPrice(2001, 1167, out var loaded));
        Assert.Equal(1500, loaded!.Nq.World!.MinPrice);

        await service.DisposeAsync();

        Assert.Equal(originalStamp, File.GetLastWriteTimeUtc(dir.CachePath));
        Assert.False(File.Exists(dir.BackupPath));
    }

    [Fact]
    public async Task RuntimeEnableDisableReenablePreservesHistoryAndFlushesOnlyDirtyData()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            [MarketTestFactory.MakeSnapshot(3001, 1167, 800, 750, now)]);

        var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = false },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler((_, _) => Task.FromResult(
                MarketTestFactory.JsonResponse(MarketTestFactory.BuildAggregatedJson(1167, now, (3002, 4200, 3900))))));

        Assert.False(service.HasActiveCache);

        // 动态开启：加载历史缓存并拉取新物品
        service.NotifyConfigurationChanged(new MarketConfiguration { Enabled = true });
        await service.WaitForInitialLoadAsync();
        Assert.True(service.TryGetPrice(3001, 1167, out var history));
        Assert.Equal(800, history!.Nq.World!.MinPrice);

        service.RequestImmediatePrices([3002u], 1167);
        await MarketTestFactory.WaitUntilAsync(() => service.TryGetPrice(3002, 1167, out _));

        // 动态关闭：释放内存与队列并将脏数据异步落盘
        service.NotifyConfigurationChanged(new MarketConfiguration { Enabled = false });
        Assert.False(service.HasActiveCache);
        Assert.False(service.HasActiveQueue);
        Assert.False(service.TryGetPrice(3002, 1167, out _));

        // 立即重新开启：等待落盘完成后读回全部历史与新增报价
        service.NotifyConfigurationChanged(new MarketConfiguration { Enabled = true });
        await service.WaitForInitialLoadAsync();
        Assert.True(service.TryGetPrice(3001, 1167, out var reloadedHistory));
        Assert.Equal(800, reloadedHistory!.Nq.World!.MinPrice);
        Assert.True(service.TryGetPrice(3002, 1167, out var reloadedNew));
        Assert.Equal(4200, reloadedNew!.Nq.World!.MinPrice);

        await service.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearAfterReenableCannotBeUndoneByPreviousFlush(bool changeEndpoint)
    {
        using var dir = new TempDir();
        var clock = new PausableClock();
        var enabled = new MarketConfiguration { Enabled = true };
        await using var service = new MarketPriceService(dir.Path, enabled, "test", clock,
            _ => new StubHttpHandler((_, _) => Task.FromResult(MarketTestFactory.JsonResponse(
                MarketTestFactory.BuildAggregatedJson(1167, DateTimeOffset.UtcNow, (3101, 800, 750))))));
        await service.WaitForInitialLoadAsync();
        service.RequestImmediatePrices([3101u], 1167);
        await MarketTestFactory.WaitUntilAsync(() =>
            service.TryGetPrice(3101, 1167, out _) && service.GetStatus().InFlightCount == 0);

        // 暂停旧实例保存前的时间检查，确保清空操作发生在写入完成之前。
        clock.PauseNextRead();
        try
        {
            service.NotifyConfigurationChanged(new MarketConfiguration { Enabled = false });
            await clock.Paused.Task.WaitAsync(TimeSpan.FromSeconds(3));
            service.NotifyConfigurationChanged(enabled);
            if (changeEndpoint)
            {
                service.NotifyConfigurationChanged(new MarketConfiguration
                {
                    Enabled = true,
                    ApiBaseUrl = "https://new.universalis.test",
                });
            }
            else
            {
                service.ClearCache();
            }
        }
        finally
        {
            clock.Resume.TrySetResult();
        }

        await service.WaitForInitialLoadAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await service.DisposeAsync();
        using var reloaded = new MarketPriceCache(dir.Path);
        Assert.False(reloaded.TryGetPrice(3101, 1167, out _));
    }

    private sealed class PausableClock : TimeProvider
    {
        private int pause;
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void PauseNextRead() => Interlocked.Exchange(ref this.pause, 1);

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Exchange(ref this.pause, 0) == 1)
            {
                this.Paused.TrySetResult();
                this.Resume.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }

            return DateTimeOffset.UtcNow;
        }
    }

    [Fact]
    public async Task ClearCachePreventsInFlightRequestFromRepopulatingCache()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler(async (_, _) =>
            {
                var n = Interlocked.Increment(ref callCount);
                if (n == 1)
                {
                    entered.TrySetResult();
                    // 刻意忽略 cancellationToken，模拟刚完成解包或底层尚未中断的在途响应
                    await releaseFirst.Task;
                    return MarketTestFactory.JsonResponse(
                        MarketTestFactory.BuildAggregatedJson(1167, now, (4001, 99999, 88888)));
                }

                return MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, now.AddSeconds(2), (4001, 1234, 1100)));
            }));

        await service.WaitForInitialLoadAsync();
        service.RequestImmediatePrices([4001u], 1167);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 在途期间清空缓存
        service.ClearCache();
        releaseFirst.TrySetResult();

        // 给后台线程足够时间走完旧响应路径
        await Task.Delay(120);
        Assert.False(service.TryGetPrice(4001, 1167, out _));

        // 清空后的新请求应正常写入
        service.RequestImmediatePrices([4001u], 1167);
        await MarketTestFactory.WaitUntilAsync(() => service.TryGetPrice(4001, 1167, out _));
        Assert.True(service.TryGetPrice(4001, 1167, out var fresh));
        Assert.Equal(1234, fresh!.Nq.World!.MinPrice);
    }

    [Fact]
    public async Task ApiBaseUrlSwitchDiscardsInFlightOldResponseAndRoutesToNewEndpoint()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        var oldEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestedHosts = new ConcurrentBag<string>();

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true, ApiBaseUrl = "https://old.universalis.test" },
            version: "test",
            clock: null,
            handlerFactory: url => new StubHttpHandler(async (req, _) =>
            {
                requestedHosts.Add(req.RequestUri!.Host);
                if (url.Contains("old.universalis.test", StringComparison.OrdinalIgnoreCase))
                {
                    oldEntered.TrySetResult();
                    await releaseOld.Task;
                    return MarketTestFactory.JsonResponse(
                        MarketTestFactory.BuildAggregatedJson(1167, now, (5001, 77777, 66666)));
                }

                return MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, now.AddSeconds(1), (5001, 2222, 2100)));
            }));

        await service.WaitForInitialLoadAsync();
        service.RequestImmediatePrices([5001u], 1167);
        await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        service.NotifyConfigurationChanged(new MarketConfiguration
        {
            Enabled = true,
            ApiBaseUrl = "https://new.universalis.test",
        });

        releaseOld.TrySetResult();
        await Task.Delay(120);
        Assert.False(service.TryGetPrice(5001, 1167, out _));

        service.RequestImmediatePrices([5001u], 1167);
        await MarketTestFactory.WaitUntilAsync(() => service.TryGetPrice(5001, 1167, out _));
        Assert.True(service.TryGetPrice(5001, 1167, out var updated));
        Assert.Equal(2222, updated!.Nq.World!.MinPrice);
        Assert.Contains("new.universalis.test", requestedHosts);
    }

    [Fact]
    public async Task StopAndSyncDisposeDoNotBlockCallerThreadDuringSlowHttp()
    {
        using var dir = new TempDir();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler(async (_, _) =>
            {
                entered.TrySetResult();
                // 刻意不响应 ct，模拟慢速/卡死连接
                await release.Task;
                return MarketTestFactory.JsonResponse("{}");
            }));

        await service.WaitForInitialLoadAsync();
        service.RequestImmediatePrices([6001u], 1167);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 关闭市价功能不得阻塞主线程
        var swDisable = Stopwatch.StartNew();
        service.NotifyConfigurationChanged(new MarketConfiguration { Enabled = false });
        swDisable.Stop();
        Assert.True(swDisable.ElapsedMilliseconds < 150, $"Disable blocked for {swDisable.ElapsedMilliseconds}ms");

        // 同步卸载同样不得阻塞主线程
        var swDispose = Stopwatch.StartNew();
        service.Dispose();
        swDispose.Stop();
        Assert.True(swDispose.ElapsedMilliseconds < 150, $"Dispose blocked for {swDispose.ElapsedMilliseconds}ms");

        release.TrySetResult();
        await Task.Delay(50);
    }

    [Fact]
    public void ClearCacheWhileDisabledDeletesDiskFiles()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        MarketTestFactory.WriteCacheFile(dir.CachePath, [MarketTestFactory.MakeSnapshot(7001, 1167, 1000, 900, now)]);
        File.Copy(dir.CachePath, dir.BackupPath);

        using var service = new MarketPriceService(dir.Path, new MarketConfiguration { Enabled = false });
        service.ClearCache();

        Assert.False(File.Exists(dir.CachePath));
        Assert.False(File.Exists(dir.BackupPath));
    }

    [Fact]
    public void CacheReadsLegacySingleLineArrayStringNumbersBackupAndPrunes90Days()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        var oldIso = now.AddDays(-120).ToString("O");
        var freshIso = now.AddMinutes(-15).ToString("O");

        // 主文件损坏且只有坏行，备份文件含单行数组、字符串数值和过期记录
        File.WriteAllText(dir.CachePath, "[\n{bad json\n]", Encoding.UTF8);
        var backupJson =
            "["
            + $"{{\"itemId\":\"8001\",\"queriedWorldId\":\"1167\",\"nq\":{{\"world\":{{\"minPrice\":\"3200\"}},\"region\":{{\"minPrice\":\"2900\",\"minPriceWorldId\":\"1042\"}}}},\"hq\":{{}},\"fetchedAtUtc\":\"{freshIso}\",\"hasAnyListing\":true}},"
            + $"{{\"itemId\":8002,\"queriedWorldId\":1167,\"nq\":{{\"region\":{{\"minPrice\":500}}}},\"hq\":{{}},\"fetchedAtUtc\":\"{oldIso}\",\"hasAnyListing\":true}}"
            + "]";
        File.WriteAllText(dir.BackupPath, backupJson, Encoding.UTF8);

        using var cache = new MarketPriceCache(dir.Path);
        Assert.True(cache.TryGetPrice(8001, 1167, out var kept));
        Assert.Equal(3200, kept!.Nq.World!.MinPrice);
        Assert.Equal(2900, kept.Nq.Region!.MinPrice);
        Assert.False(cache.TryGetPrice(8002, 1167, out _));
        Assert.False(cache.HasUnsavedChanges);
    }

    [Fact]
    public void CacheTracksExactChangedItemIdsAndFallsBackOnClear()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        using var cache = new MarketPriceCache(dir.Path);

        var rev0 = cache.CacheRevision;
        cache.TryPut(MarketTestFactory.MakeSnapshot(9001, 1167, 1000, 900, now), cache.Epoch);
        var rev1 = cache.CacheRevision;
        cache.PutBatch(
            [
                MarketTestFactory.MakeSnapshot(9002, 1167, 2000, 1800, now),
                MarketTestFactory.MakeSnapshot(9003, 1167, 3000, 2700, now),
            ],
            cache.Epoch);

        Assert.True(cache.TryGetChangedItemIdsSince(rev0, out var allChanged));
        Assert.Equal(new uint[] { 9001, 9002, 9003 }, allChanged.OrderBy(x => x).ToArray());

        Assert.True(cache.TryGetChangedItemIdsSince(rev1, out var batchOnly));
        Assert.Equal(new uint[] { 9002, 9003 }, batchOnly.OrderBy(x => x).ToArray());

        cache.Clear();
        Assert.False(cache.TryGetChangedItemIdsSince(rev1, out _));
    }

    [Fact]
    public void DebouncedSaveHonors5SecondDelayAnd30SecondMaxFlushCap()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MarketPriceCache(dir.Path, clock);

        // 每 3 秒持续写入，常规 5 秒防抖会被推迟，但在 30 秒上限到达前必须触发一次落盘
        for (uint i = 1; i <= 12; i++)
        {
            cache.Put(MarketTestFactory.MakeSnapshot(9500 + i, 1167, 1000 + i, 900 + i, clock.GetUtcNow()));
            clock.Advance(TimeSpan.FromSeconds(3));
        }

        Assert.True(File.Exists(dir.CachePath));
    }

    [Fact]
    public async Task WindowCloseCancelsBackgroundQueueButKeepsIpcImmediateRefreshWorking()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var requestedIds = new ConcurrentBag<uint>();

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: clock,
            handlerFactory: _ => new StubHttpHandler((req, _) =>
            {
                var ids = req.RequestUri!.AbsolutePath.Split('/').Last().Split(',').Select(uint.Parse).ToArray();
                foreach (var id in ids)
                {
                    requestedIds.Add(id);
                }

                return Task.FromResult(MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, clock.GetUtcNow(), ids.Select(id => (id, 4100L, 3800L)).ToArray())));
            }));

        await service.WaitForInitialLoadAsync();
        service.RequestFullRefresh([7101u, 7102u], 1167, forceRefresh: true);
        service.RequestVisiblePrices([7103u], 1167);
        // 模拟主窗口关闭：取消可见与后台排队，但保留 IPC Immediate 刷新能力
        service.CancelBackgroundQueue();
        service.RequestImmediatePrices([7201u], 1167);

        await MarketTestFactory.WaitUntilAsync(() => service.TryGetPrice(7201, 1167, out _));
        clock.Advance(TimeSpan.FromSeconds(2));
        await Task.Delay(50);

        Assert.Contains(7201u, requestedIds);
        Assert.DoesNotContain(7101u, requestedIds);
        Assert.DoesNotContain(7103u, requestedIds);

        var ipcResp = StockMateIpcPlanner.BuildQueryMarketPricesResponse(
            marketEnabled: true,
            refreshing: false,
            [7201u],
            id => service.TryGetPrice(id, 1167, out var s) ? s : null);
        Assert.True(ipcResp.MarketEnabled);
        Assert.Equal(3800, ipcResp.Items[0].MinNq);
        Assert.Equal(4100, ipcResp.Items[0].WorldMinNq);
    }

    [Fact]
    public async Task StartupRequestsWaitForBackgroundCacheLoadToAvoidRedundantHttp()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            Enumerable.Range(1, 300).Select(i => MarketTestFactory.MakeSnapshot((uint)(15000 + i), 1167, 1000 + i, 900 + i, now)));

        var httpCalls = 0;
        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler((_, _) =>
            {
                Interlocked.Increment(ref httpCalls);
                return Task.FromResult(MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, now, (15001, 9999, 9999))));
            }));

        // 构造后立刻发起非强制请求（此时后台加载可能尚未完成），发包前应等待加载并去重
        service.RequestImmediatePrices([15001u, 15002u, 15050u], 1167, forceRefresh: false);
        await service.WaitForInitialLoadAsync();
        await Task.Delay(80);

        Assert.Equal(0, Volatile.Read(ref httpCalls));
        Assert.True(service.TryGetPrice(15001, 1167, out var cached));
        Assert.Equal(1001, cached!.Nq.World!.MinPrice);
    }
}
