using StockMate.Presentation;
using Xunit;

namespace StockMate.Tests;

public sealed class AchievementArmoireUiTests
{
    [Fact]
    public void BuildStatusPillsReturnsExpectedOrderLabelsAndGroupsWhenCabinetSynced()
    {
        var pills = AchievementArmoireUiHelpers.BuildStatusPills(
            actionableCount: 0,
            unclaimedCount: 0,
            pendingStoreCount: 0,
            unusedCount: 0,
            missingCount: 0,
            cabinetUnknownCount: 0,
            hasCabinetData: true,
            inArmoireCount: 65,
            completedResolvedCount: 61,
            completedCount: 126);

        Assert.Equal(8, pills.Count);
        Assert.Equal(
            ["待处理", "待领取", "待存入", "待使用", "待查", "已入收藏柜", "已解锁", "全部"],
            [.. pills.Select(p => p.ShortName)]);
        Assert.Equal(
            [0, 0, 0, 0, 0, 65, 61, 126],
            [.. pills.Select(p => p.Count)]);
        Assert.Equal(
            [false, false, false, false, false, true, true, true],
            [.. pills.Select(p => p.IsCompletedGroup)]);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]
    public void BuildStatusPillsIncludesCabinetUnknownWhenUnverifiedOrUnsynced(int cabinetUnknownCount, bool hasCabinetData)
    {
        var pills = AchievementArmoireUiHelpers.BuildStatusPills(
            actionableCount: cabinetUnknownCount,
            unclaimedCount: 0,
            pendingStoreCount: 0,
            unusedCount: 0,
            missingCount: 0,
            cabinetUnknownCount: cabinetUnknownCount,
            hasCabinetData: hasCabinetData,
            inArmoireCount: 10,
            completedResolvedCount: 5,
            completedCount: 15 + cabinetUnknownCount);

        Assert.Equal(9, pills.Count);
        Assert.Equal(AchievementArmoireStatusFilter.CabinetUnknown, pills[5].Filter);
        Assert.Equal("待核对", pills[5].ShortName);
        Assert.Equal(cabinetUnknownCount, pills[5].Count);
        Assert.False(pills[5].IsCompletedGroup);
    }

    [Fact]
    public void ResolvePillColorToneMutesZeroCountsAndHighlightsActiveAllCompleted()
    {
        var cases = new (int Count, AchievementArmoireStatusFilter Filter, AchievementStatusPillTone BaseTone, bool IsActive, AchievementStatusPillTone Expected)[]
        {
            (0, AchievementArmoireStatusFilter.AllActionable, AchievementStatusPillTone.Gold, false, AchievementStatusPillTone.Muted),
            (0, AchievementArmoireStatusFilter.AllActionable, AchievementStatusPillTone.Gold, true, AchievementStatusPillTone.Muted),
            (3, AchievementArmoireStatusFilter.AllActionable, AchievementStatusPillTone.Gold, false, AchievementStatusPillTone.Gold),
            (2, AchievementArmoireStatusFilter.PendingStore, AchievementStatusPillTone.Accent, false, AchievementStatusPillTone.Accent),
            (1, AchievementArmoireStatusFilter.Missing, AchievementStatusPillTone.Warning, false, AchievementStatusPillTone.Warning),
            (65, AchievementArmoireStatusFilter.InArmoire, AchievementStatusPillTone.Success, false, AchievementStatusPillTone.Success),
            (126, AchievementArmoireStatusFilter.AllCompleted, AchievementStatusPillTone.Neutral, false, AchievementStatusPillTone.Neutral),
            (126, AchievementArmoireStatusFilter.AllCompleted, AchievementStatusPillTone.Neutral, true, AchievementStatusPillTone.Gold),
        };

        foreach (var c in cases)
        {
            Assert.Equal(c.Expected, AchievementArmoireUiHelpers.ResolvePillColorTone(c.Count, c.Filter, c.BaseTone, c.IsActive));
        }
    }

    [Fact]
    public void NormalizeStatusFilterResetsHiddenCabinetUnknownAfterCabinetSync()
    {
        // 收藏柜同步完成且待核对数量归零时，隐藏的「待核对」筛选自动回到「待处理」
        Assert.Equal(
            AchievementArmoireStatusFilter.AllActionable,
            AchievementArmoireUiHelpers.NormalizeStatusFilter(
                AchievementArmoireStatusFilter.CabinetUnknown,
                cabinetUnknownCount: 0,
                hasCabinetData: true));

        // 仍有待核对或尚未同步收藏柜时保留「待核对」
        Assert.Equal(
            AchievementArmoireStatusFilter.CabinetUnknown,
            AchievementArmoireUiHelpers.NormalizeStatusFilter(
                AchievementArmoireStatusFilter.CabinetUnknown,
                cabinetUnknownCount: 2,
                hasCabinetData: true));
        Assert.Equal(
            AchievementArmoireStatusFilter.CabinetUnknown,
            AchievementArmoireUiHelpers.NormalizeStatusFilter(
                AchievementArmoireStatusFilter.CabinetUnknown,
                cabinetUnknownCount: 0,
                hasCabinetData: false));

        // 其他筛选状态保持原样
        Assert.Equal(
            AchievementArmoireStatusFilter.InArmoire,
            AchievementArmoireUiHelpers.NormalizeStatusFilter(
                AchievementArmoireStatusFilter.InArmoire,
                cabinetUnknownCount: 0,
                hasCabinetData: true));
    }

    [Fact]
    public void ToggleStatusFilterSwitchesAndReturnsToAllActionableOnSecondClick()
    {
        var switched = AchievementArmoireUiHelpers.ToggleStatusFilter(
            AchievementArmoireStatusFilter.AllActionable,
            AchievementArmoireStatusFilter.InArmoire);
        Assert.Equal(AchievementArmoireStatusFilter.InArmoire, switched);

        var switchedAgain = AchievementArmoireUiHelpers.ToggleStatusFilter(
            switched,
            AchievementArmoireStatusFilter.AllCompleted);
        Assert.Equal(AchievementArmoireStatusFilter.AllCompleted, switchedAgain);

        var returned = AchievementArmoireUiHelpers.ToggleStatusFilter(
            switchedAgain,
            AchievementArmoireStatusFilter.AllCompleted);
        Assert.Equal(AchievementArmoireStatusFilter.AllActionable, returned);
    }

    [Theory]
    [InlineData(0, 0, "雇员（未扫描）")]
    [InlineData(0, 10, "雇员（未扫描）")]
    [InlineData(4, 10, "雇员（已扫描 4/10）")]
    [InlineData(10, 10, "雇员（已扫描 10/10）")]
    [InlineData(3, 0, "雇员（已扫描 3 名）")]
    public void FormatRetainerSyncLabelProducesCompactStatus(int cachedRetainers, int totalRetainers, string expected)
    {
        Assert.Equal(expected, AchievementArmoireUiHelpers.FormatRetainerSyncLabel(cachedRetainers, totalRetainers));
    }

    [Theory]
    [InlineData("成就", true, null, "成就（实时）")]
    [InlineData("收藏柜", false, "12-27 23:21", "收藏柜（12-27 23:21）")]
    [InlineData("投影台", false, null, "投影台（未同步）")]
    [InlineData("投影台", false, "", "投影台（未同步）")]
    public void FormatDataSourceLabelOmitsVerbosePrefixes(string sourceName, bool isLive, string? shortTime, string expected)
    {
        Assert.Equal(expected, AchievementArmoireUiHelpers.FormatDataSourceLabel(sourceName, isLive, shortTime));
    }

    [Fact]
    public void ResolveEmptyStateDistinguishesCompletedCardFromFilterEmpty()
    {
        var cases = new (int CompletedCount, int ActionableCount, AchievementArmoireStatusFilter StatusFilter, bool HasAdditionalFilters, AchievementArmoireEmptyKind Expected)[]
        {
            (0, 0, AchievementArmoireStatusFilter.AllActionable, false, AchievementArmoireEmptyKind.NoCompletedAchievements),
            (126, 0, AchievementArmoireStatusFilter.AllActionable, false, AchievementArmoireEmptyKind.AllActionableResolved),
            (126, 0, AchievementArmoireStatusFilter.AllActionable, true, AchievementArmoireEmptyKind.NoFilterMatches),
            (126, 0, AchievementArmoireStatusFilter.Unclaimed, false, AchievementArmoireEmptyKind.NoFilterMatches),
            (126, 4, AchievementArmoireStatusFilter.Missing, false, AchievementArmoireEmptyKind.NoFilterMatches),
        };

        foreach (var c in cases)
        {
            Assert.Equal(
                c.Expected,
                AchievementArmoireUiHelpers.ResolveEmptyState(c.CompletedCount, c.ActionableCount, c.StatusFilter, c.HasAdditionalFilters));
        }
    }

    [Theory]
    [InlineData(1200f, 1.0f, 0f)]
    [InlineData(998f, 1.0f, 0f)]
    [InlineData(800f, 1.0f, 998f)]
    [InlineData(1100f, 1.25f, 1247.5f)]
    [InlineData(700f, 0f, 998f)]
    public void ComputeTableInnerWidthProtectsMinimumStretchColumnWidth(float availableWidth, float scale, float expectedInnerWidth)
    {
        Assert.Equal(expectedInnerWidth, AchievementArmoireUiHelpers.ComputeTableInnerWidth(availableWidth, scale), 3);
    }
}
