using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.SpecialWeapons;
using Xunit;

namespace StockMate.Tests;

public sealed class SpecialWeaponBoundaryTests
{
    private readonly SpecialWeaponCatalog catalog = SpecialWeaponCatalog.LoadEmbedded(typeof(SpecialWeaponCatalog).Assembly);

    [Fact]
    public void PaladinShieldOnlyStage_PrimalTitanIsPreservedAndDetectedAsOwned()
    {
        // 蛮神武器 泰坦（Stage 1）骑士仅有副手盾 8381（主手 ItemId == 0），修复后不得被丢弃。
        const uint titanShieldId = 8381u;
        var reportWithoutShield = SpecialWeaponEvaluator.Evaluate(
            this.catalog.Data,
            getLocations: _ => [],
            getQuantity: _ => 0,
            isAchievementCompleted: _ => false,
            achievementDataLoaded: true,
            cabinetDataLive: true,
            cabinetCachedAtUtc: DateTime.UtcNow,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: DateTime.UtcNow,
            cachedRetainerCount: 0,
            enableLinearProgress: true);

        var primalBefore = reportWithoutShield.SeriesProgress.First(s => s.Series.Code == "Primal");
        var pldIdx = primalBefore.Series.JobIds.ToList().IndexOf(SpecialWeaponCatalog.PaladinJobId);
        Assert.True(pldIdx >= 0);
        var titanCellUnowned = primalBefore.SlotsByJobAndStage[pldIdx][1];
        Assert.Equal(titanShieldId, titanCellUnowned.ItemId);
        Assert.Equal(0u, titanCellUnowned.ShieldItemId);
        Assert.Equal(SpecialWeaponCollectMethod.NotCollected, titanCellUnowned.Method);

        var reportWithShield = SpecialWeaponEvaluator.Evaluate(
            this.catalog.Data,
            getLocations: id => id == titanShieldId ? ["雇员甲"] : [],
            getQuantity: id => id == titanShieldId ? 1 : 0,
            isAchievementCompleted: _ => false,
            achievementDataLoaded: true,
            cabinetDataLive: true,
            cabinetCachedAtUtc: DateTime.UtcNow,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: DateTime.UtcNow,
            cachedRetainerCount: 1,
            enableLinearProgress: true);

        var primalAfter = reportWithShield.SeriesProgress.First(s => s.Series.Code == "Primal");
        var titanCellOwned = primalAfter.SlotsByJobAndStage[pldIdx][1];
        Assert.Equal(titanShieldId, titanCellOwned.ItemId);
        Assert.Equal(SpecialWeaponCollectMethod.OwnedDirectly, titanCellOwned.Method);
        Assert.Contains("雇员甲", titanCellOwned.HeldLocations);
        Assert.Equal(primalBefore.CollectedCount + 1, primalAfter.CollectedCount);
        Assert.Equal(primalBefore.DirectOwnedCount + 1, primalAfter.DirectOwnedCount);
    }

    [Fact]
    public void LinearProgressFlag_ControlsPrecedingStageInferenceForLinearSeries()
    {
        // 曼武（Mandervillous）属于线性肝武：仅持有最终阶段武器时，开启线性推演会补全前置阶段，关闭时仅记最终阶段。
        var manderville = this.catalog.Data.Series.First(s => s.Code == "Mandervillous");
        var warIdx = manderville.JobIds.ToList().IndexOf(21u);
        Assert.True(warIdx >= 0);
        var finalWeaponId = manderville.Stages[^1].ItemIds[warIdx];
        Assert.NotEqual(0u, finalWeaponId);

        var linearOn = SpecialWeaponEvaluator.Evaluate(
            this.catalog.Data,
            id => id == finalWeaponId ? ["兵装库"] : [],
            id => id == finalWeaponId ? 1 : 0,
            _ => false,
            achievementDataLoaded: true,
            cabinetDataLive: true,
            cabinetCachedAtUtc: DateTime.UtcNow,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: DateTime.UtcNow,
            cachedRetainerCount: 0,
            enableLinearProgress: true);

        var linearOff = SpecialWeaponEvaluator.Evaluate(
            this.catalog.Data,
            id => id == finalWeaponId ? ["兵装库"] : [],
            id => id == finalWeaponId ? 1 : 0,
            _ => false,
            achievementDataLoaded: true,
            cabinetDataLive: true,
            cabinetCachedAtUtc: DateTime.UtcNow,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: DateTime.UtcNow,
            cachedRetainerCount: 0,
            enableLinearProgress: false);

        var seriesOn = linearOn.SeriesProgress.First(s => s.Series.Code == "Mandervillous");
        var seriesOff = linearOff.SeriesProgress.First(s => s.Series.Code == "Mandervillous");
        Assert.Equal(manderville.Stages.Count, seriesOn.CollectedCountByJob[warIdx]);
        Assert.Equal(1, seriesOff.CollectedCountByJob[warIdx]);
        Assert.Equal(SpecialWeaponCollectMethod.InferredFromLaterStage, seriesOn.SlotsByJobAndStage[warIdx][0].Method);
        Assert.Equal(SpecialWeaponCollectMethod.NotCollected, seriesOff.SlotsByJobAndStage[warIdx][0].Method);
    }

    [Fact]
    public void EmptyCatalog_ReturnsEmptyReportWithoutThrowing()
    {
        var emptyCatalog = new SpecialWeaponCatalogData
        {
            Series = [],
            ByItemId = new Dictionary<uint, SpecialWeaponClassification>(),
            ReplicaGroups = new Dictionary<uint, IReadOnlyList<uint>>(),
            AdditionalItemGroups = new Dictionary<uint, IReadOnlyList<uint>>(),
            ItemAchievements = new Dictionary<uint, IReadOnlyList<uint>>(),
            AllKnownItemIds = new HashSet<uint>(),
        };
        var report = SpecialWeaponEvaluator.Evaluate(
            emptyCatalog,
            _ => [],
            _ => 0,
            _ => false,
            achievementDataLoaded: false,
            cabinetDataLive: false,
            cabinetCachedAtUtc: default,
            glamourDresserDataLive: false,
            glamourDresserCachedAtUtc: default,
            cachedRetainerCount: 0,
            enableLinearProgress: true);

        Assert.False(report.CatalogReady);
        Assert.Empty(report.SeriesProgress);
        Assert.Equal(0, report.TotalAvailableSlots);
    }
}
