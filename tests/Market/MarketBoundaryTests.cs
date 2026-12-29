using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Market;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.Windows;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class MarketBoundaryTests
{
    private static MarketPriceSnapshot MakeSnapshot(uint itemId, long price, DateTimeOffset fetchedAt, uint? world = 1172) =>
        new(
            itemId,
            world,
            new MarketQualityScopeData(
                new MarketQualityMetrics(price, world, price, 1.5m, price, fetchedAt, fetchedAt),
                new MarketQualityMetrics(price, world, price, 1.5m, price, fetchedAt, fetchedAt)),
            new MarketQualityScopeData(null, null),
            fetchedAt,
            true);

    [Fact]
    public async Task MarketPriceCache_ConcurrentStartBackgroundLoadAndDoubleDispose_IsSafeAndFlushesDirtyData()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var cache = new MarketPriceCache(dir.Path, clock, deferLoad: true);

        // 先写入一条脏数据，并发执行 StartBackgroundLoad 与多次 Dispose，不得抛 ObjectDisposedException 且必须落盘。
        cache.PutBatch([MakeSnapshot(1001, 5000, clock.GetUtcNow())], cache.Epoch);
        var loadTask = Task.Run(() => cache.StartBackgroundLoad());
        var d1 = Task.Run(() => cache.Dispose());
        var d2 = Task.Run(() => cache.Dispose());
        await Task.WhenAll(loadTask, d1, d2).WaitAsync(TimeSpan.FromSeconds(5));

        using var reloaded = new MarketPriceCache(dir.Path, clock, deferLoad: false);
        Assert.True(reloaded.TryGetPrice(1001, 1172, out var snap));
        Assert.Equal(5000, snap!.Nq.World!.MinPrice);
    }

    [Fact]
    public void MarketPriceCache_ChangeLogRingBuffer_ReturnsExactIdsBelowCapacityAndFalseWhenOverflowed()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        using var cache = new MarketPriceCache(dir.Path, clock);

        var startRev = cache.CacheRevision;
        cache.PutBatch([MakeSnapshot(101, 100, clock.GetUtcNow()), MakeSnapshot(102, 200, clock.GetUtcNow())], cache.Epoch);
        Assert.True(cache.TryGetChangedItemIdsSince(startRev, out var smallChanges));
        Assert.Equal(new uint[] { 101, 102 }, smallChanges.OrderBy(static x => x));

        // 超过 2048 条独立变更时触发环形缓冲溢出，返回 false 以提示全量刷新。
        var overflowItems = Enumerable.Range(1, 2100)
            .Select(i => MakeSnapshot((uint)(10000 + i), 100, clock.GetUtcNow()))
            .ToArray();
        cache.PutBatch(overflowItems, cache.Epoch);
        Assert.False(cache.TryGetChangedItemIdsSince(startRev, out _));
    }

    [Fact]
    public void MarketValueEvaluator_OverflowSaturationStalenessAndRebuyGating()
    {
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var config = new MarketConfiguration
        {
            Enabled = true,
            PrimaryScope = MarketPrimaryScope.HomeWorld,
            CacheTtlHours = 1,
            HighMarketPromoteMinUnitPrice = 5000,
        };
        config.Normalize();

        // 极端单价 × 大数量：饱和至 long.MaxValue，不得整数溢出变负。
        var extremeSnap = MakeSnapshot(2001, long.MaxValue / 2, now);
        var eval = MarketValueEvaluator.Evaluate(new MarketValueInput(
            BaseVerdict: RuleVerdict.LowDifficulty,
            BaseDifficultyScore: 1.0,
            IsProtected: false,
            IsManualOverride: false,
            IsSpecialWeapon: false,
            IsMarketable: true,
            IsHq: false,
            Quantity: 100,
            NpcSellUnitPrice: 10,
            NpcBuyUnitPrice: null,
            NpcBuyHasGate: false,
            Snapshot: extremeSnap,
            Config: config,
            NowUtc: now));
        Assert.Equal(long.MaxValue, eval.EstimatedMarketTotal);
        Assert.True(eval.MarketOverNpcDiff > 0);
        Assert.False(eval.IsPriceStale);

        // 过期判断边界（超过 CacheTtlHours = 1h）且有前置门槛的 NPC 商店不作为平价回购参考。
        var staleEval = MarketValueEvaluator.Evaluate(new MarketValueInput(
            BaseVerdict: RuleVerdict.LowDifficulty,
            BaseDifficultyScore: 1.0,
            IsProtected: false,
            IsManualOverride: false,
            IsSpecialWeapon: false,
            IsMarketable: true,
            IsHq: false,
            Quantity: 1,
            NpcSellUnitPrice: 1,
            NpcBuyUnitPrice: 200,
            NpcBuyHasGate: true,
            Snapshot: MakeSnapshot(2002, 500, now.AddMinutes(-61)),
            Config: config,
            NowUtc: now));
        Assert.True(staleEval.IsPriceStale);
        Assert.Equal(500, staleEval.RebuyUnitPrice);

        // HomeWorld 无在售时应回退到 Region 报价。
        var regionOnly = new MarketPriceSnapshot(
            2003,
            1172,
            new MarketQualityScopeData(
                null,
                new MarketQualityMetrics(3000, 1173, 3200, 0.5m, 3000, now, now)),
            new MarketQualityScopeData(null, null),
            now,
            true);
        var fallbackEval = MarketValueEvaluator.Evaluate(new MarketValueInput(
            RuleVerdict.LowDifficulty, 1.0, false, false, false, true, false, 2, 10, null, false, regionOnly, config, now));
        Assert.Equal(3000, fallbackEval.PrimaryMinUnitPrice);
        Assert.True(fallbackEval.UsedFallback);
    }

    [Fact]
    public async Task UniversalisClient_MidBodyIOExceptionIsTransientAndOfferQuantitiesFilterAndSaturate()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));

        // 1) 响应体读取中途抛 IOException：必须归类为 TransientError。
        using var ioClient = new UniversalisClient(
            handler: new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ThrowingReadContent(new IOException("connection reset")),
            })),
            clock: clock);
        var ioRes = await ioClient.FetchAggregatedAsync(1172u, [1001u], CancellationToken.None);
        Assert.Equal(MarketFetchStatus.TransientError, ioRes.Status);

        // 2) Offer 过滤 Quantity <= 0 并对超大总数量做 int.MaxValue 饱和处理。
        var listingJson = """
        {
          "itemID": 2001,
          "listings": [
            { "worldID": 1172, "pricePerUnit": 50, "quantity": 0, "hq": false },
            { "worldID": 1172, "pricePerUnit": 100, "quantity": -5, "hq": false },
            { "worldID": 1172, "pricePerUnit": 300, "quantity": 2147483640, "hq": false },
            { "worldID": 1172, "pricePerUnit": 400, "quantity": 100, "hq": false }
          ]
        }
        """;
        using var offerClient = new UniversalisClient(
            handler: new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(listingJson, Encoding.UTF8, "application/json"),
            })),
            clock: clock);
        var offerRes = await offerClient.FetchItemWorldOffersAsync(2001, null, CancellationToken.None);
        Assert.Equal(MarketFetchStatus.Success, offerRes.Status);
        Assert.Single(offerRes.Data!.Offers);
        Assert.Equal(300, offerRes.Data.Offers[0].MinNqPrice);
        Assert.Equal(int.MaxValue, offerRes.Data.Offers[0].NqListingCount);
    }

    [Fact]
    public void InventoryPageModel_ResetsStaleRetainerFilterInvalidatesDifficultyAndMarketFiltersAndHandlesNullSearch()
    {
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var t0 = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
        var rowsA = new List<InventoryRowViewModel>
        {
            MakeRow("retA", "雇员甲", 1001, "铜矿", isHq: false, qty: 10, score: 2.0, marketUnit: 500),
            MakeRow("retB", "雇员乙", 1002, "铁矿", isHq: true, qty: 20, score: 8.0, marketUnit: null),
        };
        model.ApplyPreparedSnapshot("charA", 1, 1, 1, 1, [], rowsA, 2, 30, 1, sessionStartedAt: t0);
        model.SelectedRetainerKey = "retA";
        Assert.Single(model.GetVisibleRows());

        // MinDifficultyScoreText / MaxDifficultyScoreText / MarketFilter 变更必须递增 ViewRevision。
        var rev1 = model.ViewRevision;
        model.MinDifficultyScoreText = "1.5";
        Assert.True(model.ViewRevision > rev1);
        var rev2 = model.ViewRevision;
        model.MaxDifficultyScoreText = "NaN"; // 非有限数安全忽略，不崩溃且正常递增版本
        Assert.True(model.ViewRevision > rev2);
        var rev3 = model.ViewRevision;
        model.MarketFilter = MarketRowFilter.NoListingOrUnqueried;
        Assert.True(model.ViewRevision > rev3);
        model.MinDifficultyScoreText = string.Empty;
        model.MaxDifficultyScoreText = string.Empty;
        model.MarketFilter = MarketRowFilter.All;

        // 当选中的雇员从当前角色快照消失时，自动重置 SelectedRetainerKey 防止空表假象。
        var rowsWithoutA = new List<InventoryRowViewModel> { rowsA[1] };
        model.ApplyPreparedSnapshot("charA", 2, 1, 1, 1, [], rowsWithoutA, 1, 20, 1, sessionStartedAt: t0);
        Assert.Equal(string.Empty, model.SelectedRetainerKey);
        Assert.Single(model.GetVisibleRows());

        // 切换角色与 ClearSnapshot 均需清空 SelectedRetainerKey。
        model.SelectedRetainerKey = "retB";
        model.ApplyPreparedSnapshot("charB", 1, 1, 1, 1, [], rowsA, 2, 30, 1, sessionStartedAt: t0.AddMinutes(1));
        Assert.Equal(string.Empty, model.SelectedRetainerKey);

        model.SelectedRetainerKey = "retA";
        model.ClearSnapshot();
        Assert.Equal(string.Empty, model.SelectedRetainerKey);

        // SearchCategories 对 null 参数安全处理。
        Assert.Empty(InventoryPageModel.SearchCategories(null!, "abc"));
        var cats = new (uint Id, string Name)[] { (48u, "石材"), (49u, "金属") };
        Assert.Equal(2, InventoryPageModel.SearchCategories(cats, null!).Count);

        // 覆盖全部 12 种 SortField 的升序/降序排序稳定性（无 ArgumentException / 非传递比较）。
        model.ApplyPreparedSnapshot("charA", 3, 1, 1, 1, [], rowsA, 2, 30, 1, sessionStartedAt: t0);
        foreach (var field in Enum.GetValues<InventorySortField>())
        {
            model.SortField = field;
            model.SortDescending = false;
            Assert.Equal(2, model.GetVisibleRows().Count);
            model.SortDescending = true;
            Assert.Equal(2, model.GetVisibleRows().Count);
        }
    }

    private static InventoryRowViewModel MakeRow(
        string retainerKey,
        string retainerName,
        uint itemId,
        string name,
        bool isHq,
        int qty,
        double score,
        long? marketUnit) => new()
        {
            SelectionKey = $"{retainerKey}:{itemId}:{(isHq ? 1 : 0)}",
            Scope = InventoryScope.Retainer,
            RetainerKey = retainerKey,
            RetainerName = retainerName,
            RetainerOrder = 0,
            ItemId = itemId,
            ItemName = name,
            IsHq = isHq,
            TotalQuantity = qty,
            IsMarketable = true,
            IsKnowledgeReady = true,
            IsMaterialInScope = true,
            NpcSellPrice = 10,
            Verdict = new VerdictResult(RuleVerdict.LowDifficulty, score, [], [], [], false),
            Market = marketUnit.HasValue
                ? new MarketValueAssessment(
                    marketUnit, marketUnit, 1172, marketUnit, marketUnit, 1.0m, null, null,
                    false, true, false, marketUnit * qty, marketUnit, marketUnit * qty, (marketUnit - 10) * qty,
                    marketUnit, marketUnit * qty, false, RuleVerdict.LowDifficulty, false, false, false)
                : new MarketValueAssessment(
                    null, null, null, null, null, null, null, null,
                    false, true, true, null, null, null, null,
                    null, null, false, RuleVerdict.LowDifficulty, false, false, false),
        };

    private sealed class ThrowingReadContent(Exception ex) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.FromException(ex);

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromException<Stream>(ex);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
