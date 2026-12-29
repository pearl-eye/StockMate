using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Market;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.Windows;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class InventoryMarketRefresherTests
{
    [Fact]
    public async Task DeltaUpdateTouchesOnlyChangedItemAndSkipsResortWhenSortIsUnrelated()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow();

        var initialSnapshots = Enumerable.Range(1, 200)
            .Select(i => MarketTestFactory.MakeSnapshot((uint)(10000 + i), 1167, 100, 90, now))
            .ToList();
        MarketTestFactory.WriteCacheFile(dir.CachePath, initialSnapshots);

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: clock,
            handlerFactory: _ => new StubHttpHandler((req, _) =>
            {
                var segment = req.RequestUri!.AbsolutePath.Split('/').Last();
                var id = uint.Parse(segment);
                var price = id == 10005 ? 9500L : 5000L;
                return Task.FromResult(MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, clock.GetUtcNow(), (id, price, price - 100))));
            }));

        await service.WaitForInitialLoadAsync();

        var config = new MarketConfiguration { Enabled = true };
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var rows = BuildRows(200, now);
        var sig0 = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        InventoryMarketRefresher.ApplyInitialMarket(rows, model, service, config, 1167, sig0, now);
        model.ApplyPreparedSnapshot("char", 1, 1, 1, 1, [], rows, 200, 3000, 1, liveContextHash: 41);

        var visibleBefore = model.GetVisibleRows();
        var revBefore = model.ViewRevision;
        Assert.Equal(200, model.Stats.MaterialLowCount);
        Assert.Equal(0, model.PromotedByMarketCount);

        // 更新本页第 5 项为高价（9500 Gil），触发高价升档
        clock.Advance(TimeSpan.FromSeconds(2));
        service.RequestImmediatePrices([10005u], 1167, forceRefresh: true);
        await MarketTestFactory.WaitUntilAsync(() => service.CacheRevision > sig0.Revision);

        var sig1 = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        var changed = InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1167, sig1, clock.GetUtcNow());

        Assert.True(changed);
        // 保持原始行实例与默认排序下的可见列表引用不变（零重建、零重排）
        Assert.Same(rows[4], model.AllRows[4]);
        Assert.True(model.IsSourceCacheFresh("char", 1, 1, 1, 1, liveContextHash: 41));
        Assert.False(model.IsSourceCacheFresh("char", 1, 1, 1, 1, liveContextHash: 42));
        Assert.Same(visibleBefore, model.GetVisibleRows());
        Assert.Equal(revBefore, model.ViewRevision);

        // 统计计数与高价升档结论准确更新
        Assert.Equal(RuleVerdict.HighDifficulty, rows[4].Verdict.Verdict);
        Assert.True(rows[4].IsPromotedByHighMarketPrice);
        Assert.Equal("建议保留 · 市场高价", rows[4].CompactVerdictLabel);
        Assert.Equal(199, model.Stats.MaterialLowCount);
        Assert.Equal(1, model.Stats.MaterialHighCount);
        Assert.Equal(1, model.PromotedByMarketCount);

        // 更新不在本页中的物品（99999）：本页应零变动
        clock.Advance(TimeSpan.FromSeconds(2));
        service.RequestImmediatePrices([99999u], 1167, forceRefresh: true);
        await MarketTestFactory.WaitUntilAsync(() => service.CacheRevision > sig1.Revision);

        var sig2 = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        var unrelatedChanged = InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1167, sig2, clock.GetUtcNow());
        Assert.False(unrelatedChanged);
        Assert.Same(visibleBefore, model.GetVisibleRows());
    }

    [Fact]
    public async Task RefreshInvalidatesVisibleSortWhenSortingByMarketPriceAndRestoresOnClearOrExpiry()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow();

        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            [
                MarketTestFactory.MakeSnapshot(10001, 1167, 100, 100, now),
                MarketTestFactory.MakeSnapshot(10002, 1167, 200, 200, now),
            ]);

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: clock,
            handlerFactory: _ => new StubHttpHandler((_, _) => Task.FromResult(
                MarketTestFactory.JsonResponse(
                    MarketTestFactory.BuildAggregatedJson(1167, clock.GetUtcNow(), (10001, 5000, 4800))))));

        await service.WaitForInitialLoadAsync();

        var config = new MarketConfiguration { Enabled = true };
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var rows = BuildRows(2, now);
        // 让第 2 行基础判定为高难度，测试低价标签与过期
        rows[1] = new InventoryRowViewModel
        {
            SelectionKey = rows[1].SelectionKey,
            Scope = InventoryScope.Retainer,
            RetainerKey = "ret-0",
            RetainerName = "雇员1",
            RetainerOrder = 0,
            ItemId = 10002,
            ItemName = "高难材料",
            IsHq = false,
            TotalQuantity = 10,
            IsMarketable = true,
            NpcSellPrice = 10,
            FirstPage = 1,
            IsMaterialInScope = true,
            BaseVerdict = new VerdictResult(RuleVerdict.HighDifficulty, 4.0, [], [], []),
            BaseCompactVerdictLabel = "建议保留 4 · 限时采集",
            Verdict = new VerdictResult(RuleVerdict.HighDifficulty, 4.0, [], [], []),
            CompactVerdictLabel = "建议保留 4 · 限时采集",
        };

        var sig0 = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        InventoryMarketRefresher.ApplyInitialMarket(rows, model, service, config, 1167, sig0, now);
        model.ApplyPreparedSnapshot("char", 1, 1, 1, 1, [], rows, 2, 25, 1);
        model.SelectSortField(InventorySortField.MarketUnitPrice);
        Assert.Equal(10002u, model.GetVisibleRows()[0].ItemId);
        Assert.True(rows[1].IsCheapMarketAlternative);
        Assert.Equal(1, model.CheapMarketCount);

        // 刷新 10001 为高价 5000，按市价降序时 10001 应跃升至首位并触发高价处置警告
        clock.Advance(TimeSpan.FromSeconds(1));
        service.RequestImmediatePrices([10001u], 1167, forceRefresh: true);
        await MarketTestFactory.WaitUntilAsync(() => service.CacheRevision > sig0.Revision);

        var sig1 = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1167, sig1, clock.GetUtcNow());

        Assert.Equal(10001u, model.GetVisibleRows()[0].ItemId);
        Assert.True(rows[0].IsPromotedByHighMarketPrice);
        Assert.True(rows[0].IsDisposalHighValueWarning);

        // 推进超过 6 小时 TTL：报价过期后低价标签消失且 IsPriceStale 为真
        clock.Advance(TimeSpan.FromHours(7));
        InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1167, sig1, clock.GetUtcNow());
        Assert.True(rows[1].Market!.IsPriceStale);
        Assert.False(rows[1].IsCheapMarketAlternative);
        Assert.Equal(0, model.CheapMarketCount);

        // 清空缓存：高价升档准确回退到原始 BaseVerdict 与原始标签
        service.ClearCache();
        var sig2 = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1167, sig2, clock.GetUtcNow());
        Assert.False(rows[0].IsPromotedByHighMarketPrice);
        Assert.Equal(RuleVerdict.LowDifficulty, rows[0].Verdict.Verdict);
        Assert.Equal("可精简 1 · 随时采集", rows[0].CompactVerdictLabel);
        Assert.Equal(0, model.PromotedByMarketCount);

        // 关闭市价功能：自动清除市价排序与市价筛选
        var disabledConfig = new MarketConfiguration { Enabled = false };
        var sig3 = InventoryMarketRefresher.BuildSignature(disabledConfig, service.CacheRevision, 1167);
        InventoryMarketRefresher.RefreshExistingRows(model, service, disabledConfig, 1167, sig3, clock.GetUtcNow());
        Assert.Equal(InventorySortField.RetainerOrPageOrder, model.SortField);
        Assert.Equal(MarketRowFilter.All, model.MarketFilter);
    }

    [Fact]
    public async Task WorldSwitchConfigChangeAndDisposalUnselectRemainAccurateWithIncrementalRefresh()
    {
        using var dir = new TempDir();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow();

        // 同一物品在 1167 本服高价 5000，在 1042 本服低价 200（全服最低 200）
        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            [
                MarketTestFactory.MakeSnapshot(10001, 1167, 5000, 200, now),
                MarketTestFactory.MakeSnapshot(10001, 1042, 200, 200, now),
            ]);

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true, PrimaryScope = MarketPrimaryScope.HomeWorld },
            version: "test",
            clock: clock,
            handlerFactory: _ => new StubHttpHandler((_, _) => Task.FromResult(MarketTestFactory.JsonResponse("{}"))));

        await service.WaitForInitialLoadAsync();

        var config = new MarketConfiguration { Enabled = true, PrimaryScope = MarketPrimaryScope.HomeWorld };
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var rows = BuildRows(1, now);
        var sigWorldA = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        InventoryMarketRefresher.ApplyInitialMarket(rows, model, service, config, 1167, sigWorldA, now);
        model.ApplyPreparedSnapshot("char", 1, 1, 1, 1, [], rows, 1, 15, 1);

        Assert.Equal(5000, rows[0].MarketUnitPrice);
        Assert.True(rows[0].IsPromotedByHighMarketPrice);
        Assert.True(rows[0].IsDisposalHighValueWarning);

        // 勾选后一键取消勾选高市价物品
        model.SetSelected(rows[0].SelectionKey, true);
        Assert.Equal(1, model.SelectedCount);
        var unselected = model.UnselectDisposalHighValueWarningItems();
        Assert.Equal(1, unselected);
        Assert.Equal(0, model.SelectedCount);

        // 切换配置关闭高价升档：立即还原 BaseVerdict
        var noPromote = config.Clone();
        noPromote.EnableHighMarketPromote = false;
        var sigNoPromote = InventoryMarketRefresher.BuildSignature(noPromote, service.CacheRevision, 1167);
        InventoryMarketRefresher.RefreshExistingRows(model, service, noPromote, 1167, sigNoPromote, now);
        Assert.False(rows[0].IsPromotedByHighMarketPrice);
        Assert.Equal(RuleVerdict.LowDifficulty, rows[0].Verdict.Verdict);
        Assert.True(rows[0].IsDisposalHighValueWarning);

        // 切换服务器 1167 -> 1042：使用 1042 本服 200 Gil，不再触发高价警告
        var sigWorldB = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1042);
        InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1042, sigWorldB, now);
        Assert.Equal(200, rows[0].MarketUnitPrice);
        Assert.False(rows[0].IsPromotedByHighMarketPrice);
        Assert.False(rows[0].IsDisposalHighValueWarning);
    }

    [Fact]
    public async Task BackgroundLoadCompletionPopulatesExistingRowsWithoutRebuild()
    {
        using var dir = new TempDir();
        var now = DateTimeOffset.UtcNow;
        MarketTestFactory.WriteCacheFile(
            dir.CachePath,
            [MarketTestFactory.MakeSnapshot(10001, 1167, 6200, 6000, now)]);

        await using var service = new MarketPriceService(
            dir.Path,
            new MarketConfiguration { Enabled = true },
            version: "test",
            clock: null,
            handlerFactory: _ => new StubHttpHandler((_, _) => Task.FromResult(MarketTestFactory.JsonResponse("{}"))));

        var config = new MarketConfiguration { Enabled = true };
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var rows = BuildRows(10, now);
        // 模拟启动首帧先于后台加载完成时绑定
        var sigInitial = InventoryMarketRefresher.BuildSignature(config, 0, 1167);
        InventoryMarketRefresher.ApplyInitialMarket(rows, model, service, config, 1167, sigInitial, now);
        model.ApplyPreparedSnapshot("char", 1, 1, 1, 1, [], rows, 10, 150, 1);

        await service.WaitForInitialLoadAsync();
        var sigLoaded = InventoryMarketRefresher.BuildSignature(config, service.CacheRevision, 1167);
        var updated = InventoryMarketRefresher.RefreshExistingRows(model, service, config, 1167, sigLoaded, now);

        Assert.True(updated || rows[0].MarketUnitPrice == 6000);
        Assert.Same(rows[0], model.AllRows[0]);
        Assert.Equal(6000, rows[0].MarketUnitPrice);
        Assert.True(rows[0].IsPromotedByHighMarketPrice);
    }

    private static List<InventoryRowViewModel> BuildRows(int count, DateTimeOffset now)
    {
        var list = new List<InventoryRowViewModel>(count);
        for (var i = 0; i < count; i++)
        {
            var id = (uint)(10001 + i);
            var verdict = new VerdictResult(RuleVerdict.LowDifficulty, 1.0, [], [], []);
            list.Add(new InventoryRowViewModel
            {
                SelectionKey = InventoryRowViewModel.BuildSelectionKey(InventoryScope.Retainer, "ret-0", id, false),
                Scope = InventoryScope.Retainer,
                RetainerKey = "ret-0",
                RetainerName = "雇员1",
                RetainerOrder = 0,
                ItemId = id,
                ItemName = $"材料 {id}",
                IsHq = false,
                TotalQuantity = 15,
                IsMarketable = true,
                NpcSellPrice = 10,
                FirstPage = 1,
                LastScannedAtUtc = now.UtcDateTime,
                IsFreshThisSession = true,
                IsMaterialInScope = true,
                BaseVerdict = verdict,
                BaseCompactVerdictLabel = "可精简 1 · 随时采集",
                Verdict = verdict,
                CompactVerdictLabel = "可精简 1 · 随时采集",
                SourceSummary = "随时采集",
            });
        }

        return list;
    }
}
