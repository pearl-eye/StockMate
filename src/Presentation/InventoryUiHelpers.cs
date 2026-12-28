using System;
using System.Collections.Generic;
using System.Globalization;

namespace StockMate.Presentation;

internal static class InventoryUiHelpers
{
    internal static (int Visible, int Hidden) ComputeVisibilityCounts(int totalRows, int visibleRows)
    {
        var total = Math.Max(0, totalRows);
        var visible = Math.Clamp(visibleRows, 0, total);
        return (visible, total - visible);
    }

    internal static T ToggleFilter<T>(T current, T clicked, T allValue) where T : struct, Enum =>
        EqualityComparer<T>.Default.Equals(current, clicked) ? allValue : clicked;

    internal static (double? Min, double? Max, bool IsInvalid) ParseScoreRange(string minText, string maxText)
    {
        var min = ParseOptionalScore(minText);
        var max = ParseOptionalScore(maxText);
        return (min, max, min.HasValue && max.HasValue && min.Value > max.Value);
    }

    internal static List<uint> CollectDistinctMarketableIds(
        IEnumerable<(uint ItemId, int Quantity)> snapshotItems,
        IEnumerable<(uint ItemId, bool IsMarketable)> fallbackItems,
        bool hasSnapshot,
        Func<uint, bool> isMarketable)
    {
        var seen = new HashSet<uint>();
        var result = new List<uint>();

        if (hasSnapshot)
        {
            foreach (var (itemId, quantity) in snapshotItems)
            {
                if (itemId != 0 && quantity > 0 && seen.Add(itemId) && isMarketable(itemId))
                {
                    result.Add(itemId);
                }
            }

            return result;
        }

        foreach (var (itemId, marketable) in fallbackItems)
        {
            if (itemId != 0 && marketable && seen.Add(itemId))
            {
                result.Add(itemId);
            }
        }

        return result;
    }

    internal static bool ShouldWrapFlowItem(float cursorX, float itemWidth, float rowRightEdge, bool isFirstInRow, float spacing) =>
        !isFirstInRow && cursorX + spacing + itemWidth > rowRightEdge;

    internal static string FormatCount(long value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);

    internal static string FormatNpcUnitPrice(uint price) =>
        price > 0 ? price.ToString("N0", CultureInfo.InvariantCulture) : "无法售卖";

    internal static uint EncodeSortColumnUserId(int sortFieldCode) => (uint)(sortFieldCode + 1);

    internal static int ResolveTableSortColumnIndex(int sortFieldCode, bool showPriceColumn) => sortFieldCode switch
    {
        1 => 1, // ItemName
        3 => 3, // Quantity
        0 => 4, // RetainerOrPageOrder
        4 => 5, // NpcSellPrice
        8 => showPriceColumn ? 6 : -1, // MarketUnitPrice
        5 => showPriceColumn ? 7 : 6, // MaxUsageLevel
        2 => showPriceColumn ? 8 : 7, // Importance
        _ => -1,
    };

    internal static bool TryResolveTableSortFieldCode(uint columnUserId, out int sortFieldCode)
    {
        if (columnUserId == 0)
        {
            sortFieldCode = 0;
            return false;
        }

        var code = (int)(columnUserId - 1u);
        if (code is 0 or 1 or 2 or 3 or 4 or 5 or 8)
        {
            sortFieldCode = code;
            return true;
        }

        sortFieldCode = 0;
        return false;
    }

    private static double? ParseOptionalScore(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value : null;
}

internal sealed class InventoryTableSortSync
{
    private (int FieldCode, bool Descending, bool ShowPrice)? lastSynced;
    private bool suppressNextDirty;

    internal bool TryConsumeModelChange(
        int fieldCode, bool descending, bool showPriceColumn, out int targetColumnIndex, out bool clearSort)
    {
        var current = (fieldCode, descending, showPriceColumn);
        if (this.lastSynced == current)
        {
            targetColumnIndex = -1;
            clearSort = false;
            return false;
        }

        this.lastSynced = current;
        this.suppressNextDirty = true;
        targetColumnIndex = InventoryUiHelpers.ResolveTableSortColumnIndex(fieldCode, showPriceColumn);
        clearSort = targetColumnIndex < 0;
        return true;
    }

    internal bool TryConsumeTableDirty(
        bool specsDirty, int specsCount, uint columnUserId, bool isDescending, out int nextFieldCode, out bool nextDescending)
    {
        nextFieldCode = 0;
        nextDescending = false;
        if (!specsDirty)
        {
            this.suppressNextDirty = false;
            return false;
        }

        if (this.suppressNextDirty)
        {
            this.suppressNextDirty = false;
            return false;
        }

        if (specsCount <= 0)
        {
            // 用户三击表头清空排序时恢复默认顺序，并让下一帧模型同步回写默认列箭头。
            this.lastSynced = null;
            nextFieldCode = 0;
            nextDescending = false;
            return true;
        }

        if (!InventoryUiHelpers.TryResolveTableSortFieldCode(columnUserId, out nextFieldCode))
        {
            return false;
        }

        nextDescending = isDescending;
        var showPrice = this.lastSynced?.ShowPrice ?? true;
        this.lastSynced = (nextFieldCode, nextDescending, showPrice);
        return true;
    }
}

internal readonly record struct SpecialWeaponMatrixMetrics(
    float TileSize,
    float JobColumnWidth,
    float MinStageColumnWidth,
    float InnerWidth);

internal static class SpecialWeaponUiLayout
{
    internal static SpecialWeaponMatrixMetrics ComputeMatrixMetrics(int stageCount, float scale, float availableWidth)
    {
        var safeScale = scale > 0f ? scale : 1f;
        var count = Math.Max(0, stageCount);
        var (baseTile, baseStageCol) = count >= 12
            ? (42f, 84f)
            : count >= 8
                ? (48f, 92f)
                : (50f, 104f);

        var tileSize = baseTile * safeScale;
        var jobCol = 142f * safeScale;
        var stageCol = baseStageCol * safeScale;
        var minInner = jobCol + (count * stageCol);
        var innerWidth = availableWidth < minInner ? minInner : 0f;
        return new SpecialWeaponMatrixMetrics(tileSize, jobCol, stageCol, innerWidth);
    }

    internal static int ComputeGridColumns(float availableWidth, float scale)
    {
        var safeScale = scale > 0f ? scale : 1f;
        var minCardWidth = 280f * safeScale;
        if (availableWidth <= 0f || minCardWidth <= 0f)
        {
            return 1;
        }

        return Math.Clamp((int)(availableWidth / minCardWidth), 1, 4);
    }

    internal static (string? StatusText, bool ShowShieldTag) ComputeSubLabel(
        bool isCollected, bool hasShield, bool dimByFilter, string? statusShortLabel)
    {
        if (dimByFilter)
        {
            return (null, false);
        }

        var status = isCollected && !string.IsNullOrEmpty(statusShortLabel) ? statusShortLabel : null;
        return (status, hasShield);
    }

    internal static bool TryAcceptGroupTabSelection(int activeGroup, int itemGroup, ref int? pendingSelection)
    {
        if (pendingSelection is { } pending)
        {
            if (pending == itemGroup)
            {
                pendingSelection = null;
            }

            return false;
        }

        return activeGroup != itemGroup;
    }
}

internal enum SidebarBellIndicator
{
    Closed = 0,
    BellOpen = 1,
    RetainerActive = 2,
}

internal static class SidebarUiHelpers
{
    internal static string FormatBrandVersion(Version? version)
    {
        if (version is null)
        {
            return string.Empty;
        }

        var build = Math.Max(0, version.Build);
        return version.Revision > 0
            ? $"v{version.Major}.{version.Minor}.{build}.{version.Revision}"
            : $"v{version.Major}.{version.Minor}.{build}";
    }

    internal static (string Text, SidebarBellIndicator Indicator) ResolveBellStatus(string? activeRetainerName, bool isRetainerListOpen)
    {
        if (!string.IsNullOrEmpty(activeRetainerName))
        {
            return ($"雇员：{activeRetainerName}", SidebarBellIndicator.RetainerActive);
        }

        return isRetainerListOpen
            ? ("传唤铃：已打开", SidebarBellIndicator.BellOpen)
            : ("传唤铃：未打开", SidebarBellIndicator.Closed);
    }

    internal static float ComputeFooterTopY(float navBottomY, float safeBottomY, float estimatedFooterHeight, float minGap)
    {
        var desiredTop = MathF.Floor(safeBottomY - estimatedFooterHeight);
        var minTop = MathF.Ceiling(navBottomY + minGap);
        return MathF.Max(desiredTop, minTop);
    }
}
