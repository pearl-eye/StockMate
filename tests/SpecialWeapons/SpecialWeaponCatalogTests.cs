using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.SpecialWeapons;
using Xunit;

namespace StockMate.Tests;

public sealed class SpecialWeaponCatalogTests
{
    private readonly SpecialWeaponCatalog catalog = SpecialWeaponCatalog.LoadEmbedded(typeof(SpecialWeaponCatalog).Assembly);

    [Fact]
    public void CatalogLoadsAll25SeriesWithExactCountsAndStageLengthsMatchingJobIds()
    {
        Assert.True(this.catalog.IsReady);
        Assert.Equal(25, this.catalog.Data.Series.Count);
        Assert.Equal(2639, this.catalog.TotalKnownItemCount);
        Assert.Equal(688, this.catalog.Data.ReplicaGroups.Count);
        Assert.Equal(5, this.catalog.Data.AdditionalItemGroups.Count);
        Assert.Equal(1004, this.catalog.Data.ItemAchievements.Count);

        var totalSlots = 0;
        foreach (var series in this.catalog.Data.Series)
        {
            Assert.Equal(series.JobIds.Count, series.JobIds.Distinct().Count());
            foreach (var stage in series.Stages)
            {
                Assert.Equal(series.JobIds.Count, stage.ItemIds.Count);
                totalSlots += stage.ItemIds.Count(static id => id != 0);
            }
        }

        Assert.Equal(1788, totalSlots);
    }

    [Theory]
    [InlineData("Ultimate", 0, 19u, 20959u)]   // 绝巴哈 骑士 绝境龙神剑
    [InlineData("Ultimate", 0, 20u, 20960u)]   // 绝巴哈 武僧 绝境龙神爪
    [InlineData("Ultimate", 0, 21u, 20961u)]   // 绝巴哈 战士 绝境龙神斧
    [InlineData("Ultimate", 0, 32u, 20965u)]   // 绝巴哈 暗黑骑士 绝境龙神大剑
    [InlineData("Ultimate", 0, 37u, 0u)]       // 绝巴哈 绝枪战士 无武器
    [InlineData("Ultimate", 5, 21u, 44723u)]   // 绝伊甸 战士 绝境伊甸之晨战斧
    [InlineData("Ultimate", 5, 32u, 44731u)]   // 绝伊甸 暗黑骑士 绝境伊甸之晨双手剑
    [InlineData("Ultimate", 5, 37u, 44736u)]   // 绝伊甸 绝枪战士 绝境伊甸之晨枪刃
    [InlineData("Phantom", 0, 19u, 47869u)]    // 幻武半影 骑士 幻境利剑·半影
    [InlineData("Phantom", 0, 20u, 47870u)]    // 幻武半影 武僧 幻境指虎·半影
    [InlineData("Phantom", 0, 21u, 47871u)]    // 幻武半影 战士 幻境巨斧·半影
    [InlineData("Phantom", 0, 24u, 47874u)]    // 幻武半影 白魔法师 幻境手杖·半影
    [InlineData("Phantom", 0, 32u, 47879u)]    // 幻武半影 暗黑骑士 幻境断头剑·半影
    [InlineData("Phantom", 0, 37u, 47884u)]    // 幻武半影 绝枪战士 幻境刺刀·半影
    [InlineData("Phantom", 0, 41u, 47888u)]    // 幻武半影 蝰蛇剑士 幻境双牙·半影
    [InlineData("Phantom", 0, 42u, 47889u)]    // 幻武半影 绘灵法师 幻境平笔·半影
    [InlineData("Phantom", 4, 21u, 51002u)]    // 幻武秘影 战士 幻境战锤·秘影
    [InlineData("Phantom", 4, 32u, 51010u)]    // 幻武秘影 暗黑骑士 幻境断头剑·秘影
    [InlineData("Mandervillous", 0, 21u, 38402u)] // 曼武 战士 曼德维尔战斧
    [InlineData("Mandervillous", 0, 32u, 38406u)] // 曼武 暗黑骑士 曼德维尔双手剑
    [InlineData("Bozja", 0, 21u, 30230u)]      // 义武 战士 开天碎颅
    [InlineData("Bozja", 0, 32u, 30234u)]      // 义武 暗黑骑士 生于哀伤
    [InlineData("Eureka", 0, 21u, 21944u)]     // 优武 战士 伐煞斧
    [InlineData("Eureka", 0, 32u, 21948u)]     // 优武 暗黑骑士 裂斩剑卡拉德博尔格
    [InlineData("Anima", 0, 21u, 13613u)]      // 魂武 战士 罗摩斧·元灵
    [InlineData("Anima", 0, 32u, 13617u)]      // 魂武 暗黑骑士 死亡使者·元灵
    [InlineData("Zodiac", 0, 21u, 1805u)]      // 古武半成品 战士 勇悍斧半成品
    [InlineData("Zodiac", 0, 20u, 1735u)]      // 古武半成品 武僧 释法来半成品
    [InlineData("Zodiac", 0, 24u, 2046u)]      // 古武半成品 白魔法师 酒神杖半成品
    [InlineData("DeepDungeon", 0, 21u, 15183u)] // 深宫角尊 战士 角尊斧
    [InlineData("Primal", 0, 21u, 8357u)]      // 蛮神伊弗利特 战士 狱火神斧
    [InlineData("Primal", 1, 19u, 0u)]         // 蛮神泰坦 骑士 无主手剑
    [InlineData("Primal", 1, 21u, 8374u)]      // 蛮神泰坦 战士 厚土大斧
    [InlineData("Yokai", 0, 21u, 15210u)]      // 妖表 战士 百斩斧·赤猫
    [InlineData("Elegant", 0, 21u, 41681u)]    // 优雅 战士 碎石怒环·优雅
    [InlineData("Elegant", 0, 32u, 41685u)]    // 优雅 暗黑骑士 浴血被提·优雅
    [InlineData("Elegant", 0, 36u, 41700u)]    // 优雅 青魔法师 绅魔法师的伞·优雅
    [InlineData("Dream", 0, 21u, 45049u)]      // 幻梦 战士 刺球之幻梦
    [InlineData("Dream", 0, 32u, 45057u)]      // 幻梦 暗黑骑士 春意之幻梦
    [InlineData("Dream", 0, 36u, 45069u)]      // 幻梦 青魔法师 好戏之幻梦
    [InlineData("Lockblade", 0, 21u, 47074u)]  // 护锁刃 战士 护锁刃斧
    [InlineData("Garo", 0, 21u, 16069u)]       // 牙狼 战士 暗黑斩
    [InlineData("Hellhound", 0, 21u, 40458u)]  // 地狱犬 战士 改良型地狱犬战斧
    [InlineData("Triumph", 0, 21u, 36965u)]    // 凯旋 战士 凯旋战斧
    [InlineData("Lightning", 0, 21u, 6034u)]   // 雷光 战士 路希巨斧
    [InlineData("Lightning", 0, 20u, 6035u)]   // 雷光 武僧 织女星指虎
    [InlineData("Lightning", 0, 28u, 6040u)]   // 雷光 学者 魔导翼书（秘术师共用）
    [InlineData("Lightning", 0, 27u, 6040u)]   // 雷光 召唤师 魔导翼书（秘术师共用）
    [InlineData("AdvancedAnimal", 0, 21u, 9176u)] // 高级动物 战士 熊式斧
    [InlineData("Cosmos", 0, 8u, 45679u)]      // 宇宙 刻木匠
    [InlineData("Skysteel", 0, 16u, 29621u)]   // 天钢 采矿工
    public void StageItemIdsAlignWithSeriesJobIdsAcrossAllSeries(
        string seriesCode,
        int stageIndex,
        uint jobId,
        uint expectedItemId)
    {
        var series = this.catalog.Data.Series.First(s => s.Code == seriesCode);
        var jobIdx = series.JobIds.ToList().IndexOf(jobId);
        Assert.True(jobIdx >= 0, $"Series {seriesCode} does not contain JobId {jobId}");
        var actualItemId = series.Stages[stageIndex].ItemIds[jobIdx];
        Assert.Equal(expectedItemId, actualItemId);

        if (expectedItemId != 0 && !(seriesCode == "Lightning" && expectedItemId == 6040u))
        {
            Assert.True(this.catalog.TryClassify(expectedItemId, out var cls));
            Assert.Equal(jobId, cls.JobId);
        }
    }

    [Fact]
    public void LinearProgressInfersEarlierStagesForTrueMatchingJob()
    {
        // 仅持有幻武最终阶段战士战锤 (51002)，只应推演战士 (21) 的前 4 阶段，不应误标暗黑骑士 (32)
        var report = SpecialWeaponEvaluator.Evaluate(
            this.catalog.Data,
            id => id == 51002u ? ["投影台"] : [],
            _ => 0,
            _ => false,
            achievementDataLoaded: true,
            cabinetDataLive: true,
            cabinetCachedAtUtc: DateTime.UtcNow,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: DateTime.UtcNow,
            cachedRetainerCount: 1,
            enableLinearProgress: true);

        var phantom = report.SeriesProgress.First(s => s.Series.Code == "Phantom");
        var warIdx = phantom.Series.JobIds.ToList().IndexOf(21u);
        var drkIdx = phantom.Series.JobIds.ToList().IndexOf(32u);

        Assert.Equal(SpecialWeaponCollectMethod.OwnedDirectly, phantom.SlotsByJobAndStage[warIdx][4].Method);
        Assert.Equal(51002u, phantom.SlotsByJobAndStage[warIdx][4].ItemId);
        Assert.Equal(SpecialWeaponCollectMethod.InferredFromLaterStage, phantom.SlotsByJobAndStage[warIdx][0].Method);
        Assert.Equal(47871u, phantom.SlotsByJobAndStage[warIdx][0].ItemId);
        Assert.Equal(5, phantom.CollectedCountByJob[warIdx]);

        Assert.Equal(0, phantom.CollectedCountByJob[drkIdx]);
        Assert.Equal(47879u, phantom.SlotsByJobAndStage[drkIdx][0].ItemId);
    }

    [Fact]
    public void BozjaStage4AchievementDoesNotLeakIntoStage5ForNonPaladinJobs()
    {
        // 2769 为战士裁决成就（对应 32653 战士裁决，不能误解锁 32671 改良型裁决）
        var report = SpecialWeaponEvaluator.Evaluate(
            this.catalog.Data,
            _ => [],
            _ => 0,
            achId => achId == 2769u,
            achievementDataLoaded: true,
            cabinetDataLive: true,
            cabinetCachedAtUtc: DateTime.UtcNow,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: DateTime.UtcNow,
            cachedRetainerCount: 0,
            enableLinearProgress: false);

        var bozja = report.SeriesProgress.First(s => s.Series.Code == "Bozja");
        var warIdx = bozja.Series.JobIds.ToList().IndexOf(21u);
        Assert.Equal(SpecialWeaponCollectMethod.AchievementUnlocked, bozja.SlotsByJobAndStage[warIdx][3].Method);
        Assert.False(bozja.SlotsByJobAndStage[warIdx][4].IsCollected);
    }
}
