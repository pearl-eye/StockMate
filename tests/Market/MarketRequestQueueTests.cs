using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Market;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class MarketRequestQueueTests
{
    [Fact]
    public async Task ConcurrentRequestsDeduplicateAndMergeIntoBatchesOfAtMost100()
    {
        var batches = new ConcurrentQueue<uint[]>();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var published = new ConcurrentDictionary<uint, MarketPriceSnapshot>();

        await using var queue = new MarketRequestQueue(
            (world, ids, _) =>
            {
                batches.Enqueue(ids.ToArray());
                var snaps = ids.Select(id => MarketTestFactory.MakeSnapshot(id, world, 1000, 900, clock.GetUtcNow())).ToArray();
                return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                    MarketFetchStatus.Success,
                    new MarketAggregatedResult(snaps, [])));
            },
            (snaps, _) =>
            {
                foreach (var s in snaps)
                {
                    published[s.ItemId] = s;
                }
            },
            initialEpoch: 1,
            clock: clock);

        // 4 个线程并发重复提交 1..130，应去重为 130 项并合并为 100 + 30 两批
        var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            queue.Enqueue(Enumerable.Range(1, 130).Select(x => (uint)x), 1167, MarketRequestPriority.Immediate);
        })).ToArray();
        await Task.WhenAll(tasks);

        await MarketTestFactory.WaitUntilAsync(() => batches.Count >= 1);
        clock.Advance(TimeSpan.FromSeconds(1));
        await MarketTestFactory.WaitUntilAsync(() => published.Count == 130);

        Assert.Equal(2, batches.Count);
        var sizes = batches.Select(b => b.Length).OrderByDescending(x => x).ToArray();
        Assert.Equal(new[] { 100, 30 }, sizes);
    }

    [Fact]
    public async Task RapidScrollReplacesVisibleQueueWithoutFetchingScrolledPastItems()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fetchedIds = new ConcurrentBag<uint>();

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true, AutoFetchVisibleItems = true },
            version: "test",
            clock: clock,
            handlerFactory: _ => new StubHttpHandler((req, _) =>
            {
                var segment = req.RequestUri!.AbsolutePath.Split('/').Last();
                var ids = segment.Split(',').Select(uint.Parse).ToArray();
                foreach (var id in ids)
                {
                    fetchedIds.Add(id);
                }

                var items = ids.Select(id => (id, 1000L, 900L)).ToArray();
                return Task.FromResult(MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, clock.GetUtcNow(), items)));
            }));

        await service.WaitForInitialLoadAsync();

        // 连续快速滚动经过 3 页可见区（每次间隔 100ms，未满 350ms 防抖）
        service.RequestVisiblePrices([101u, 102u, 103u], 1167);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.RequestVisiblePrices([201u, 202u, 203u], 1167);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.RequestVisiblePrices([301u, 302u, 303u], 1167);

        // 停止滚动后推进防抖时间
        clock.Advance(TimeSpan.FromMilliseconds(400));
        await MarketTestFactory.WaitUntilAsync(() => service.TryGetPrice(303, 1167, out _));

        // 仅拉取最终停留可见区的 3 项，滚动划过的 101..203 完全未发包
        Assert.Equal(new uint[] { 301, 302, 303 }, fetchedIds.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task ImmediatePriorityPreemptsQueuedBackgroundAndPageSwitchPreservesFullRefresh()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var order = new ConcurrentQueue<uint[]>();

        await using var queue = new MarketRequestQueue(
            (world, ids, _) =>
            {
                order.Enqueue(ids.ToArray());
                var snaps = ids.Select(id => MarketTestFactory.MakeSnapshot(id, world, 1000, 900, clock.GetUtcNow())).ToArray();
                return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                    MarketFetchStatus.Success,
                    new MarketAggregatedResult(snaps, [])));
            },
            (_, _) => { },
            initialEpoch: 1,
            clock: clock);

        queue.Enqueue([501u, 502u], 1167, MarketRequestPriority.Visible);
        queue.Enqueue([601u, 602u], 1167, MarketRequestPriority.Background);
        // 仅取消可见页排队（模拟切换页签）：应保留后台全量刷新
        queue.CancelVisibleRequests();

        // 立即请求（0ms 延迟）应先于未到期的后台请求发出
        queue.Enqueue([701u], 1167, MarketRequestPriority.Immediate);
        await MarketTestFactory.WaitUntilAsync(() => order.Count >= 1);
        Assert.True(order.TryDequeue(out var firstBatch));
        Assert.Equal(new uint[] { 701 }, firstBatch);

        // 推进 1 秒后后台全量刷新继续执行，已取消的 501/502 不会执行
        clock.Advance(TimeSpan.FromSeconds(1));
        await MarketTestFactory.WaitUntilAsync(() => order.Count >= 1);
        Assert.True(order.TryDequeue(out var secondBatch));
        Assert.Equal(new uint[] { 601, 602 }, secondBatch);
    }

    [Fact]
    public async Task AFullRefreshSurvivesScrollingAndSwitchingPagesWithOverlappingVisibleItems()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var fetched = new TaskCompletionSource<uint[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var queue = new MarketRequestQueue(
            (_, ids, _) =>
            {
                fetched.TrySetResult(ids.ToArray());
                return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(MarketFetchStatus.Success));
            },
            _ => { },
            clock);

        queue.ReplaceVisible([101u, 102u], 1167);
        queue.Enqueue([101u, 103u], 1167, MarketRequestPriority.Background, forceRefresh: true);
        queue.ReplaceVisible([103u, 104u], 1167);
        Assert.Equal(3, queue.GetStatus().PendingCount);
        queue.CancelVisibleRequests();
        Assert.Equal(2, queue.GetStatus().PendingCount);

        clock.Advance(TimeSpan.FromSeconds(1));
        var ids = await fetched.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new uint[] { 101, 103 }, ids.Order().ToArray());
    }

    [Fact]
    public async Task DisablingAutoFetchCancelsVisibleButKeepsManualAndOffersWorking()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true, AutoFetchVisibleItems = true },
            version: "test",
            clock: clock,
            handlerFactory: _ => new StubHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath.Contains("/aggregated/", StringComparison.Ordinal))
                {
                    return Task.FromResult(MarketTestFactory.JsonResponse(
                        MarketTestFactory.BuildAggregatedJson(1167, clock.GetUtcNow(), (801, 3500, 3000))));
                }

                var offerJson = "{\"itemId\":801,\"listings\":[{\"worldId\":1167,\"hq\":false,\"pricePerUnit\":3500,\"quantity\":10}],\"listingsCount\":1}";
                return Task.FromResult(MarketTestFactory.JsonResponse(offerJson));
            }));

        await service.WaitForInitialLoadAsync();
        service.RequestVisiblePrices([999u], 1167);
        Assert.Equal(1, service.GetStatus().PendingCount);

        // 关闭自动查询可见物品：已排队的可见请求取消，且不再接收新的可见请求
        service.NotifyConfigurationChanged(new MarketConfiguration { Enabled = true, AutoFetchVisibleItems = false });
        Assert.Equal(0, service.GetStatus().PendingCount);

        service.RequestVisiblePrices([998u], 1167);
        Assert.Equal(0, service.GetStatus().PendingCount);

        // 手动立即刷新与各服比价仍正常工作
        service.RequestImmediatePrices([801u], 1167);
        await MarketTestFactory.WaitUntilAsync(() => service.TryGetPrice(801, 1167, out _));

        clock.Advance(TimeSpan.FromSeconds(1));
        var offers = await service.FetchItemWorldOffersAsync(801, _ => "红玉海", CancellationToken.None);
        Assert.NotNull(offers);
        Assert.Single(offers!.Offers);
        Assert.Equal(3500, offers.Offers[0].MinNqPrice);
    }

    [Fact]
    public async Task RateLimitTransientRetryAndCircuitBreakerRecoverCleanly()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var attempts = 0;
        var gotPrice = false;

        await using var queue = new MarketRequestQueue(
            (world, ids, _) =>
            {
                var n = Interlocked.Increment(ref attempts);
                if (n == 1)
                {
                    return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                        MarketFetchStatus.RateLimited,
                        StatusCode: HttpStatusCode.TooManyRequests,
                        RetryAfter: TimeSpan.FromSeconds(30),
                        Error: "rate limited"));
                }

                if (n == 2)
                {
                    return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                        MarketFetchStatus.TransientError,
                        StatusCode: HttpStatusCode.BadGateway,
                        Error: "502"));
                }

                var snap = MarketTestFactory.MakeSnapshot(ids[0], world, 2500, 2200, clock.GetUtcNow());
                return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                    MarketFetchStatus.Success,
                    new MarketAggregatedResult([snap], [])));
            },
            (snaps, _) =>
            {
                if (snaps.Count > 0)
                {
                    gotPrice = true;
                }
            },
            initialEpoch: 1,
            clock: clock);

        queue.Enqueue([1201u], 1167, MarketRequestPriority.Immediate);

        // 第 1 次 429，限流 30 秒
        await MarketTestFactory.WaitUntilAsync(() => Volatile.Read(ref attempts) == 1 && queue.GetStatus().IsRateLimited);
        clock.Advance(TimeSpan.FromSeconds(31));

        // 第 2 次 502，进入 15 秒重试退避（第 2 次重试）
        await MarketTestFactory.WaitUntilAsync(() => Volatile.Read(ref attempts) == 2);
        clock.Advance(TimeSpan.FromSeconds(16));

        // 第 3 次成功并自动清零限流/错误状态
        await MarketTestFactory.WaitUntilAsync(() => gotPrice);
        var status = queue.GetStatus();
        Assert.False(status.IsRateLimited);
        Assert.False(status.IsCircuitOpen);
        Assert.Null(status.LastError);
    }

    [Fact]
    public async Task FiveConsecutiveFailuresOpenCircuitBreakerForTenMinutesAndThenRecover()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var attempts = 0;

        await using var queue = new MarketRequestQueue(
            (world, ids, _) =>
            {
                var n = Interlocked.Increment(ref attempts);
                if (n <= 5)
                {
                    return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                        MarketFetchStatus.ClientError,
                        StatusCode: HttpStatusCode.BadRequest,
                        Error: "bad request"));
                }

                var snap = MarketTestFactory.MakeSnapshot(ids[0], world, 999, 888, clock.GetUtcNow());
                return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                    MarketFetchStatus.Success,
                    new MarketAggregatedResult([snap], [])));
            },
            (_, _) => { },
            initialEpoch: 1,
            clock: clock);

        for (uint i = 1; i <= 5; i++)
        {
            queue.Enqueue([2000 + i], 1167, MarketRequestPriority.Immediate);
            var expected = (int)i;
            await MarketTestFactory.WaitUntilAsync(() => Volatile.Read(ref attempts) == expected);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(queue.GetStatus().IsCircuitOpen);

        // 熔断期间请求排队不发包
        queue.Enqueue([2099u], 1167, MarketRequestPriority.Immediate);
        clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(30);
        Assert.Equal(5, Volatile.Read(ref attempts));

        // 满 10 分钟后恢复并发送成功
        clock.Advance(TimeSpan.FromMinutes(6));
        await MarketTestFactory.WaitUntilAsync(() => Volatile.Read(ref attempts) == 6);
        await MarketTestFactory.WaitUntilAsync(() => !queue.GetStatus().IsCircuitOpen);
        Assert.Null(queue.GetStatus().LastError);
    }

    [Fact]
    public async Task UniversalisClientParses429RetryAfterAndHandlesMalformedJsonSafely()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var rateHandler = new StubHttpHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(45));
            return Task.FromResult(resp);
        });
        using var rateClient = new UniversalisClient("https://universalis.app", "test", rateHandler, clock);
        var rateResult = await rateClient.FetchAggregatedAsync(1167, [100u], CancellationToken.None);
        Assert.Equal(MarketFetchStatus.RateLimited, rateResult.Status);
        Assert.Equal(TimeSpan.FromSeconds(45), rateResult.RetryAfter);

        using var badHandler = new StubHttpHandler((_, _) => Task.FromResult(MarketTestFactory.JsonResponse("{invalid")));
        using var badClient = new UniversalisClient("https://universalis.app", "test", badHandler, clock);
        var badResult = await badClient.FetchAggregatedAsync(1167, [100u], CancellationToken.None);
        Assert.Equal(MarketFetchStatus.TransientError, badResult.Status);

        using var timeoutHandler = new StubHttpHandler((_, _) => throw new TaskCanceledException("simulated http timeout"));
        using var timeoutClient = new UniversalisClient("https://universalis.app", "test", timeoutHandler, clock);
        var timeoutResult = await timeoutClient.FetchAggregatedAsync(1167, [100u], CancellationToken.None);
        Assert.Equal(MarketFetchStatus.TransientError, timeoutResult.Status);
        Assert.Contains("超时", timeoutResult.Error);
    }

    [Fact]
    public async Task UniversalisTimeoutIncludesResponseBodyAfterHeadersArrive()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var body = new StalledResponseStream();
        using var handler = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body),
        }));
        using var client = new UniversalisClient(handler: handler, clock: clock);
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var fetch = client.FetchAggregatedAsync(1167, [101u], caller.Token);
        await body.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(15));
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(MarketFetchStatus.TransientError, result.Status);
        Assert.Contains("超时", result.Error);
    }

    private sealed class StalledResponseStream : MemoryStream
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            this.Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task ConcurrentWorldOffersShareOneRequestAndIsolateSingleCallerCancel()
    {
        using var dir = new TempDir();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler(async (_, ct) =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
                var json = "{\"itemId\":3301,\"listings\":[{\"worldId\":1167,\"hq\":false,\"pricePerUnit\":1800,\"quantity\":5}],\"listingsCount\":1}";
                return MarketTestFactory.JsonResponse(json);
            }));

        await service.WaitForInitialLoadAsync();
        using var cts1 = new CancellationTokenSource();
        var task1 = service.FetchItemWorldOffersAsync(3301, _ => "红玉海", cts1.Token);
        var task2 = service.FetchItemWorldOffersAsync(3301, _ => "红玉海", CancellationToken.None);

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cts1.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task1);

        release.TrySetResult();
        var summary = await task2.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.NotNull(summary);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(1800, summary!.Offers[0].MinNqPrice);
    }
}
