using System.Collections.Generic;
using StockMate.Presentation;
using Xunit;

namespace StockMate.Tests;

public sealed class InventoryUiTests
{
    private enum SampleVerdict
    {
        All = 0,
        Low = 1,
        High = 2,
        Priority = 3,
        Pending = 4,
    }

    [Theory]
    [InlineData(1211, 448, 448, 763)]
    [InlineData(1211, 1211, 1211, 0)]
    [InlineData(1211, 0, 0, 1211)]
    [InlineData(10, 15, 10, 0)]
    [InlineData(-2, -1, 0, 0)]
    public void VisibilityCountsComputeVisibleAndHiddenSafely(int total, int visible, int expectedVisible, int expectedHidden)
    {
        var counts = InventoryUiHelpers.ComputeVisibilityCounts(total, visible);
        Assert.Equal(expectedVisible, counts.Visible);
        Assert.Equal(expectedHidden, counts.Hidden);
    }

    [Fact]
    public void ToggleFilterSelectsThenResetsToAllOnSecondClick()
    {
        var selected = InventoryUiHelpers.ToggleFilter(SampleVerdict.All, SampleVerdict.Low, SampleVerdict.All);
        Assert.Equal(SampleVerdict.Low, selected);

        var switched = InventoryUiHelpers.ToggleFilter(selected, SampleVerdict.Priority, SampleVerdict.All);
        Assert.Equal(SampleVerdict.Priority, switched);

        var cleared = InventoryUiHelpers.ToggleFilter(switched, SampleVerdict.Priority, SampleVerdict.All);
        Assert.Equal(SampleVerdict.All, cleared);
    }

    [Theory]
    [InlineData("", "", null, null, false)]
    [InlineData("1", "5", 1d, 5d, false)]
    [InlineData("2.5", "", 2.5d, null, false)]
    [InlineData("", "3", null, 3d, false)]
    [InlineData("5", "2", 5d, 2d, true)]
    [InlineData("abc", "4", null, 4d, false)]
    public void ScoreRangeParsesBoundsAndFlagsInvertedRange(string minText, string maxText, double? expectedMin, double? expectedMax, bool expectedInvalid)
    {
        var range = InventoryUiHelpers.ParseScoreRange(minText, maxText);
        Assert.Equal(expectedMin, range.Min);
        Assert.Equal(expectedMax, range.Max);
        Assert.Equal(expectedInvalid, range.IsInvalid);
    }

    [Fact]
    public void CollectMarketableIdsUsesEntireSnapshotAcrossContainersAndDeduplicates()
    {
        var snapshotItems = new (uint ItemId, int Quantity)[]
        {
            (100, 10),
            (101, 5),
            (100, 3),
            (102, 0),
            (103, 1),
        };
        var fallback = new (uint ItemId, bool IsMarketable)[]
        {
            (999, true),
        };

        var ids = InventoryUiHelpers.CollectDistinctMarketableIds(
            snapshotItems,
            fallback,
            hasSnapshot: true,
            id => id is 100 or 103);

        Assert.Equal(new uint[] { 100, 103 }, ids);
    }

    [Fact]
    public void CollectMarketableIdsFallsBackToVisibleScopeRowsWhenSnapshotMissing()
    {
        var fallback = new (uint ItemId, bool IsMarketable)[]
        {
            (201, true),
            (202, false),
            (201, true),
            (203, true),
        };

        var ids = InventoryUiHelpers.CollectDistinctMarketableIds(
            [],
            fallback,
            hasSnapshot: false,
            _ => false);

        Assert.Equal(new uint[] { 201, 203 }, ids);
    }

    [Theory]
    [InlineData(100f, 180f, 900f, true, 10f, false)]
    [InlineData(750f, 200f, 900f, true, 10f, false)]
    [InlineData(100f, 180f, 900f, false, 10f, false)]
    [InlineData(710f, 180f, 900f, false, 10f, false)]
    [InlineData(711f, 180f, 900f, false, 10f, true)]
    [InlineData(850f, 120f, 900f, false, 10f, true)]
    public void FlowWrapKeepsFirstGroupOnLineAndWrapsOverflowingGroupsWhole(
        float cursorX, float itemWidth, float rowRightEdge, bool isFirstInRow, float spacing, bool expectedWrap)
    {
        Assert.Equal(expectedWrap, InventoryUiHelpers.ShouldWrapFlowItem(cursorX, itemWidth, rowRightEdge, isFirstInRow, spacing));
    }

    [Theory]
    [InlineData(0L, "0")]
    [InlineData(1923L, "1,923")]
    [InlineData(155540L, "155,540")]
    public void FormatCountAppliesThousandsSeparators(long value, string expected)
    {
        Assert.Equal(expected, InventoryUiHelpers.FormatCount(value));
    }

    [Theory]
    [InlineData(0u, "无法售卖")]
    [InlineData(60u, "60")]
    [InlineData(13000u, "13,000")]
    public void FormatNpcUnitPriceReturnsFormattedNumberOrUnavailableLabel(uint price, string expected)
    {
        Assert.Equal(expected, InventoryUiHelpers.FormatNpcUnitPrice(price));
    }

    [Theory]
    [InlineData(0, true, 4)]
    [InlineData(1, true, 1)]
    [InlineData(2, true, 8)]
    [InlineData(3, true, 3)]
    [InlineData(4, true, 5)]
    [InlineData(5, true, 7)]
    [InlineData(8, true, 6)]
    [InlineData(8, false, -1)]
    [InlineData(5, false, 6)]
    [InlineData(2, false, 7)]
    [InlineData(9, true, -1)]
    public void SortColumnIndexMatchesTableLayoutWithOrWithoutPriceColumn(int fieldCode, bool showPrice, int expectedColumn)
    {
        Assert.Equal(expectedColumn, InventoryUiHelpers.ResolveTableSortColumnIndex(fieldCode, showPrice));
    }

    [Fact]
    public void TableSortSyncHandlesInitialSyncHeaderClicksAndExternalDropdownChanges()
    {
        var sync = new InventoryTableSortSync();

        // 首次打开：模型驱动同步到第 4 列（雇员顺序，升序），并吞掉 ImGui 随之产生的首帧脏标记
        Assert.True(sync.TryConsumeModelChange(fieldCode: 0, descending: false, showPriceColumn: true, out var col, out var clear));
        Assert.Equal(4, col);
        Assert.False(clear);
        Assert.False(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 1u, isDescending: false, out _, out _));

        // 无变更帧不重复触发同步
        Assert.False(sync.TryConsumeModelChange(fieldCode: 0, descending: false, showPriceColumn: true, out _, out _));

        // 用户点击“市场最低价”表头（fieldCode = 8 -> userId = 9）
        Assert.True(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 9u, isDescending: true, out var nextField, out var nextDesc));
        Assert.Equal(8, nextField);
        Assert.True(nextDesc);

        // 下一帧模型已更新为 (8, true)，不应再次触发写回
        Assert.False(sync.TryConsumeModelChange(fieldCode: 8, descending: true, showPriceColumn: true, out _, out _));

        // 用户从上方下拉框切换到“按市场总值”（fieldCode = 9，无表头列），通知清除表头箭头并忽略清除导致的脏标记
        Assert.True(sync.TryConsumeModelChange(fieldCode: 9, descending: true, showPriceColumn: true, out var nonCol, out var shouldClear));
        Assert.Equal(-1, nonCol);
        Assert.True(shouldClear);
        Assert.False(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 0, columnUserId: 0u, isDescending: false, out _, out _));

        // 用户点击“重要程度”表头（fieldCode = 2 -> userId = 3）恢复表头排序
        Assert.True(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 3u, isDescending: true, out var impField, out var impDesc));
        Assert.Equal(2, impField);
        Assert.True(impDesc);

        // 无效 userId 或非脏状态不修改排序
        Assert.False(sync.TryConsumeTableDirty(specsDirty: false, specsCount: 1, columnUserId: 2u, isDescending: false, out _, out _));
        Assert.False(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 999u, isDescending: false, out _, out _));
        Assert.False(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 0u, isDescending: false, out _, out _));
        Assert.Equal(9u, InventoryUiHelpers.EncodeSortColumnUserId(8));
    }

    [Fact]
    public void TableSortSyncResetsToDefaultOrderWhenTristateHeaderClickClearsSort()
    {
        var sync = new InventoryTableSortSync();

        // 首次同步并吸收初始脏标记
        Assert.True(sync.TryConsumeModelChange(fieldCode: 3, descending: true, showPriceColumn: true, out var col, out _));
        Assert.Equal(3, col);
        Assert.False(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 4u, isDescending: true, out _, out _));

        // 用户三击表头清空排序（specsDirty=true, specsCount=0）-> 回到默认排序 (0, false)
        Assert.True(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 0, columnUserId: 0u, isDescending: false, out var nextField, out var nextDesc));
        Assert.Equal(0, nextField);
        Assert.False(nextDesc);

        // 下一帧由模型自动将默认列箭头同步回表头
        Assert.True(sync.TryConsumeModelChange(fieldCode: 0, descending: false, showPriceColumn: true, out var defaultCol, out var clear));
        Assert.Equal(4, defaultCol);
        Assert.False(clear);
    }

    [Fact]
    public void TableSortSyncDoesNotSwallowNextClickWhenModelSyncDidNotMarkTableDirty()
    {
        var sync = new InventoryTableSortSync();

        // 切换到非表头列且当帧未产生脏标记，抑制位应在同一帧清除
        Assert.True(sync.TryConsumeModelChange(fieldCode: 9, descending: true, showPriceColumn: true, out var col, out var clear));
        Assert.Equal(-1, col);
        Assert.True(clear);
        Assert.False(sync.TryConsumeTableDirty(specsDirty: false, specsCount: 0, columnUserId: 0u, isDescending: false, out _, out _));

        // 后续用户第一次点击表头即应生效，不被陈旧抑制位吞掉
        Assert.True(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 4u, isDescending: true, out var nextField, out var nextDesc));
        Assert.Equal(3, nextField);
        Assert.True(nextDesc);

        // 重置筛选将模型恢复默认排序 (0, false) 时，表头同步回到默认第 4 列并吸收同步脏标记
        Assert.True(sync.TryConsumeModelChange(fieldCode: 0, descending: false, showPriceColumn: true, out var defaultCol, out var clearDefault));
        Assert.Equal(4, defaultCol);
        Assert.False(clearDefault);
        Assert.False(sync.TryConsumeTableDirty(specsDirty: true, specsCount: 1, columnUserId: 1u, isDescending: false, out _, out _));
    }

    [Theory]
    [InlineData(5, 1f, 1100f, 50f, 142f, 104f, 0f)]
    [InlineData(9, 1f, 1100f, 48f, 142f, 92f, 0f)]
    [InlineData(9, 1f, 800f, 48f, 142f, 92f, 970f)]
    [InlineData(14, 1f, 1100f, 42f, 142f, 84f, 1318f)]
    [InlineData(9, 1.25f, 1000f, 60f, 177.5f, 115f, 1212.5f)]
    public void SpecialWeaponMatrixMetricsEnlargeTilesAndProtectMinColumnWidth(
        int stageCount, float scale, float availWidth, float expectedTile, float expectedJobCol, float expectedStageCol, float expectedInner)
    {
        var metrics = SpecialWeaponUiLayout.ComputeMatrixMetrics(stageCount, scale, availWidth);
        Assert.Equal(expectedTile, metrics.TileSize);
        Assert.Equal(expectedJobCol, metrics.JobColumnWidth);
        Assert.Equal(expectedStageCol, metrics.MinStageColumnWidth);
        Assert.Equal(expectedInner, metrics.InnerWidth);
    }

    [Theory]
    [InlineData(0f, 1f, 1)]
    [InlineData(400f, 1f, 1)]
    [InlineData(600f, 1f, 2)]
    [InlineData(900f, 1f, 3)]
    [InlineData(1400f, 1f, 4)]
    [InlineData(1000f, 1.25f, 2)]
    public void SpecialWeaponGridColumnsClampBetweenOneAndFour(float availWidth, float scale, int expectedColumns)
    {
        Assert.Equal(expectedColumns, SpecialWeaponUiLayout.ComputeGridColumns(availWidth, scale));
    }

    [Theory]
    [InlineData(true, false, false, "持有", "持有", false)]
    [InlineData(true, true, false, "推演", "推演", true)]
    [InlineData(false, true, false, null, null, true)]
    [InlineData(false, false, false, null, null, false)]
    [InlineData(true, true, true, "持有", null, false)]
    public void SpecialWeaponSubLabelsHideOverlayBadgesWhenDimmedAndSeparateShield(
        bool isCollected, bool hasShield, bool dimByFilter, string? statusShort, string? expectedStatus, bool expectedShield)
    {
        var layout = SpecialWeaponUiLayout.ComputeSubLabel(isCollected, hasShield, dimByFilter, statusShort);
        Assert.Equal(expectedStatus, layout.StatusText);
        Assert.Equal(expectedShield, layout.ShowShieldTag);
    }

    [Fact]
    public void SpecialWeaponTabRestorePreservesSavedGroupAcrossFirstFrameAndAllowsLaterSwitch()
    {
        // 配置保存了第 1 组（CombatRelic=1），首帧 TabBar 默认激活第 0 组（Ultimate=0）时不能覆写已保存组
        int? pending = 1;
        Assert.False(SpecialWeaponUiLayout.TryAcceptGroupTabSelection(activeGroup: 1, itemGroup: 0, ref pending));
        Assert.Equal(1, pending);

        // 第 2 帧 SetSelected 生效激活第 1 组：清除 pending，不触发“切换分组重置子系列”
        Assert.False(SpecialWeaponUiLayout.TryAcceptGroupTabSelection(activeGroup: 1, itemGroup: 1, ref pending));
        Assert.Null(pending);

        // 之后用户点击第 2 组：正常接受切换
        Assert.True(SpecialWeaponUiLayout.TryAcceptGroupTabSelection(activeGroup: 1, itemGroup: 2, ref pending));
        Assert.Null(pending);

        // 点击当前已选中组不重复触发
        Assert.False(SpecialWeaponUiLayout.TryAcceptGroupTabSelection(activeGroup: 2, itemGroup: 2, ref pending));
    }

    [Theory]
    [InlineData(0, 9, 1, 0, "v0.9.1")]
    [InlineData(1, 2, 0, 0, "v1.2.0")]
    [InlineData(0, 9, 1, 2, "v0.9.1.2")]
    public void SidebarBrandVersionFormatsCleanly(int major, int minor, int build, int rev, string expected)
    {
        Assert.Equal(expected, SidebarUiHelpers.FormatBrandVersion(new System.Version(major, minor, build, rev)));
    }

    [Fact]
    public void SidebarBrandVersionReturnsEmptyWhenNull()
    {
        Assert.Equal(string.Empty, SidebarUiHelpers.FormatBrandVersion(null));
    }

    [Fact]
    public void SidebarBellStatusResolvesActiveRetainerOpenAndClosedStates()
    {
        var active = SidebarUiHelpers.ResolveBellStatus("壹月夜色", isRetainerListOpen: true);
        Assert.Equal("雇员：壹月夜色", active.Text);
        Assert.Equal(SidebarBellIndicator.RetainerActive, active.Indicator);

        var open = SidebarUiHelpers.ResolveBellStatus(null, isRetainerListOpen: true);
        Assert.Equal("传唤铃：已打开", open.Text);
        Assert.Equal(SidebarBellIndicator.BellOpen, open.Indicator);

        var closed = SidebarUiHelpers.ResolveBellStatus(string.Empty, isRetainerListOpen: false);
        Assert.Equal("传唤铃：未打开", closed.Text);
        Assert.Equal(SidebarBellIndicator.Closed, closed.Indicator);
    }

    [Theory]
    [InlineData(420f, 700f, 96f, 604f)]
    [InlineData(650f, 700f, 96f, 658f)]
    public void SidebarFooterTopSticksToBottomWithoutOverlappingNavigation(float navBottomY, float safeBottomY, float footerHeight, float expectedTopY)
    {
        Assert.Equal(expectedTopY, SidebarUiHelpers.ComputeFooterTopY(navBottomY, safeBottomY, footerHeight, minGap: 8f));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-20, 100)]
    [InlineData(50, 80)]
    [InlineData(80, 80)]
    [InlineData(115, 115)]
    [InlineData(200, 150)]
    public void UiFontSettingsClampsScalePercentAndDefaultsInvalidZero(int rawPercent, int expectedPercent)
    {
        var normalized = new UiFontSettings { ScalePercent = rawPercent }.Normalize();
        Assert.Equal(expectedPercent, normalized.ScalePercent);
        Assert.Equal(expectedPercent / 100f, normalized.ScaleFactor, 4);
    }

    [Fact]
    public void UiFontSettingsTrimsQuotesPreservesPathAndRoundTripsJson()
    {
        var raw = new UiFontSettings { FontPath = "  \"C:\\Windows\\Fonts\\msyh.ttc\"  ", ScalePercent = 120 };
        var normalized = raw.Normalize();
        Assert.Equal("C:\\Windows\\Fonts\\msyh.ttc", normalized.FontPath);
        Assert.False(normalized.IsDefault);

        var json = System.Text.Json.JsonSerializer.Serialize(normalized);
        var restored = System.Text.Json.JsonSerializer.Deserialize<UiFontSettings>(json)!.Normalize();
        Assert.Equal(normalized, restored);

        var reset = restored.Reset();
        Assert.True(reset.IsDefault);
        Assert.Equal(string.Empty, reset.FontPath);
        Assert.Equal(100, reset.ScalePercent);
    }

    [Fact]
    public void UiFontCatalogValidatesExtensionsAndExistence()
    {
        var defaultCheck = UiFontCatalog.ValidateFontPath("   ", _ => false);
        Assert.Equal(UiFontPathStatus.Default, defaultCheck.Status);
        Assert.Equal(string.Empty, defaultCheck.NormalizedPath);

        var missing = UiFontCatalog.ValidateFontPath(@"C:\Fonts\missing.ttf", _ => false);
        Assert.Equal(UiFontPathStatus.NotFound, missing.Status);

        var badExt = UiFontCatalog.ValidateFontPath(@"C:\Fonts\readme.txt", _ => true);
        Assert.Equal(UiFontPathStatus.UnsupportedExtension, badExt.Status);

        var valid = UiFontCatalog.ValidateFontPath(" \"C:\\Windows\\Fonts\\msyh.ttc\" ", p => p == @"C:\Windows\Fonts\msyh.ttc");
        Assert.Equal(UiFontPathStatus.Valid, valid.Status);
        Assert.Equal(@"C:\Windows\Fonts\msyh.ttc", valid.NormalizedPath);
    }

    [Fact]
    public void UiFontCatalogDiscoversKnownChineseAndUserInstalledFontsWithoutDuplicates()
    {
        var systemFiles = new[]
        {
            @"C:\Windows\Fonts\arial.ttf",
            @"C:\Windows\Fonts\msyh.ttc",
            @"C:\Windows\Fonts\simhei.ttf",
            @"C:\Windows\Fonts\seguisym.ttf",
            @"C:\Windows\Fonts\desktop.ini",
        };
        var userFiles = new[]
        {
            @"C:\Users\demo\AppData\Local\Microsoft\Windows\Fonts\LXGWWenKai-Regular.ttf",
            @"C:\Users\demo\AppData\Local\Microsoft\Windows\Fonts\MyCustomFont.otf",
            @"C:\Users\demo\AppData\Local\Microsoft\Windows\Fonts\msyh.ttc",
        };

        var presets = UiFontCatalog.BuildPresets(systemFiles, userFiles);
        Assert.Contains(presets, p => p.DisplayName == "微软雅黑" && p.FilePath == @"C:\Windows\Fonts\msyh.ttc");
        Assert.Contains(presets, p => p.DisplayName == "黑体" && p.FilePath == @"C:\Windows\Fonts\simhei.ttf");
        Assert.Contains(presets, p => p.DisplayName == "霞鹜文楷" && p.FilePath.EndsWith("LXGWWenKai-Regular.ttf"));
        Assert.Contains(presets, p => p.DisplayName == "MyCustomFont" && p.FilePath.EndsWith("MyCustomFont.otf"));
        Assert.DoesNotContain(presets, p => p.FilePath.EndsWith("arial.ttf"));
        Assert.DoesNotContain(presets, p => p.FilePath.EndsWith("desktop.ini"));
        Assert.Equal(1, System.Linq.Enumerable.Count(presets, p => p.DisplayName == "微软雅黑"));
    }
}
