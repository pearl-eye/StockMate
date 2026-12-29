using System.Text;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;

namespace StockMate.Tests.Knowledge;

public class ItemSourcesTests
{
    [Fact]
    public void AllOriginsArePreservedButEachSourceCountsOnce()
    {
        var raw = new RawItemEvidenceCollector();
        raw.AddGilShop("普通商店", false, 50);
        raw.AddAnyTimeGathering("采集");
        raw.AddTimedGathering("钓场", EvidenceOrigin.ImportedPack);
        raw.AddSpecialCurrency("军票", true);
        raw.AddMonsterDrop("怪物", EvidenceOrigin.DropIndex);
        raw.AddMonsterDrop("怪物", EvidenceOrigin.DropIndex);
        raw.AddMonsterDrop("怪物", EvidenceOrigin.ImportedPack);
        raw.AddSubmarineAirship("航线", EvidenceOrigin.BuiltInRulePack);
        raw.AddRetainerVenture("探索", EvidenceOrigin.BuiltInRulePack);
        raw.AddDungeonDrop("宝箱", EvidenceOrigin.BuiltInRulePack);
        raw.AddDesynthOrReduction("分解", EvidenceOrigin.BuiltInRulePack);
        raw.AddGardening("园艺", EvidenceOrigin.BuiltInRulePack);
        var result = new ItemSources(raw.BuildEvidences());
        Assert.Equal(Enum.GetValues<AcquisitionSourceType>(), result.DistinctSources);
        Assert.Equal(11, result.Evidences.Count);
        Assert.Equal([EvidenceOrigin.DropIndex, EvidenceOrigin.ImportedPack],
            result.Evidences.Where(e => e.SourceType == AcquisitionSourceType.MonsterDrop).Select(e => e.Origin));
    }

    [Fact]
    public void NpcGateDependsOnlyOnShopsWithLowestKnownPrice()
    {
        var raw = new RawItemEvidenceCollector();
        raw.AddGilShop("未知价格", false, 0);
        Assert.Null(new ItemSources(raw.BuildEvidences()).LowestNpcBuyPrice);
        raw.AddGilShop("普通商店", false, 1200);
        raw.AddGilShop("解锁商店", true, 50);
        var gated = new ItemSources(raw.BuildEvidences());
        Assert.Equal(50u, gated.LowestNpcBuyPrice);
        Assert.True(gated.LowestNpcBuyPriceHasGate);
        raw.AddGilShop("其他商店", false, 50);
        var open = new ItemSources(raw.BuildEvidences());
        Assert.False(open.LowestNpcBuyPriceHasGate);
        Assert.Equal(3, open.Evidences.Count);
        Assert.StartsWith("其他商店", open.Evidences[1].Detail);
    }

    [Fact]
    public void ShopPreviewPreservesOrderWithinEachGateAndCountsAllLocations()
    {
        var raw = new RawItemEvidenceCollector();
        raw.AddSpecialCurrency("甲", true);
        raw.AddSpecialCurrency("乙", true);
        Assert.NotNull(Assert.Single(raw.BuildEvidences()).GateNote);
        raw.AddSpecialCurrency("丙", false);
        raw.AddSpecialCurrency("丁", false);
        var entry = Assert.Single(raw.BuildEvidences());
        Assert.Equal("丙；丁；甲 等（共 4 处）", entry.Detail);
        Assert.Null(entry.GateNote);
        raw.AddSpecialCurrency("戊", false);
        raw.AddSpecialCurrency("己", false);
        Assert.Equal("丙；丁；戊 等（共 6 处）", Assert.Single(raw.BuildEvidences()).Detail);
    }

    [Fact]
    public void DropPairsKeepDistinctIdsAndAllowZeroOnlyForAirships()
    {
        var bytes = Encoding.UTF8.GetBytes("#自定义\nItemId,BNpcId\n 20, 1 \n20,1\n20,3\n20,0\n0,3\n20,x\n");
        var pairs = KnowledgeCsv.ReadPairs(new MemoryStream(bytes), default);
        Assert.Equal([1u, 3u], Assert.Single(pairs).Value);
        var routes = KnowledgeCsv.ReadPairs(new MemoryStream(bytes), default, allowZeroSecond: true);
        Assert.Equal([1u, 3u, 0u], routes[20]);
        Assert.Throws<OperationCanceledException>(() => KnowledgeCsv.ReadPairs(new MemoryStream(bytes), new(true)));
    }

    [Fact]
    public void BuiltInFieldsKeepEmptyValuesAndHintRemainders()
    {
        Assert.False(KnowledgeCsv.TryReadItemFields("ItemId,Kind,Ref", out _, out _, out _));
        Assert.False(KnowledgeCsv.TryReadItemFields("42,U", out _, out _, out _));
        Assert.False(KnowledgeCsv.TryReadItemFields("0,U,", out _, out _, out _));
        Assert.True(KnowledgeCsv.TryReadItemFields("42,U,", out var id, out var kind, out var value));
        Assert.Equal(42u, id);
        Assert.Equal("U", kind.ToString());
        Assert.True(value.IsEmpty);
        Assert.True(KnowledgeCsv.TryReadItemFields("42,D,7,8", out _, out _, out value));
        Assert.Equal("7", value.ToString());
        Assert.True(KnowledgeCsv.TryReadItemFields("42,O,甲,乙", out _, out _, out value, keepRemainder: true));
        Assert.Equal("甲,乙", value.ToString());
    }

    [Fact]
    public void TimedFishPreserveReasonsAndLastOverride()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Empty(KnowledgeCsv.ReadTimedFish(dir.FullName, default));
            var path = Path.Combine(dir.FullName, "timed-fish.csv");
            File.WriteAllText(path, "#注释\n20,时间\n21\n0,无效\n20,天气,时间\n");
            var fish = KnowledgeCsv.ReadTimedFish(dir.FullName, default);
            Assert.Equal(2, fish.Count);
            Assert.Equal("天气,时间", fish[20]);
            Assert.Equal("限定时间或天气", fish[21]);
            Assert.Throws<OperationCanceledException>(() => KnowledgeCsv.ReadTimedFish(dir.FullName, new(true)));
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Throws<IOException>(() => KnowledgeCsv.ReadTimedFish(dir.FullName, default));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
