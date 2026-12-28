using System;
using System.Collections.Generic;

namespace StockMate.Presentation;

internal enum AchievementArmoireStatusFilter
{
    AllActionable = 0,
    Unclaimed = 1,
    PendingStore = 2,
    Unused = 3,
    Missing = 4,
    CabinetUnknown = 5,
    InArmoire = 6,
    CompletedResolved = 7,
    AllCompleted = 8,
}

internal enum AchievementStatusPillTone
{
    Gold = 0,
    Accent = 1,
    Warning = 2,
    Success = 3,
    Neutral = 4,
    Muted = 5,
}

internal enum AchievementArmoireEmptyKind
{
    NoCompletedAchievements = 0,
    AllActionableResolved = 1,
    NoFilterMatches = 2,
}

internal readonly record struct AchievementStatusPillItem(
    AchievementArmoireStatusFilter Filter,
    string Id,
    string ShortName,
    int Count,
    AchievementStatusPillTone BaseTone,
    bool IsCompletedGroup);

internal static class AchievementArmoireUiHelpers
{
    private const float FixedColumnsWidth = 96f + 196f + 162f + 112f + 132f + 60f;
    private const float MinAdviceColumnWidth = 240f;

    internal static IReadOnlyList<AchievementStatusPillItem> BuildStatusPills(
        int actionableCount,
        int unclaimedCount,
        int pendingStoreCount,
        int unusedCount,
        int missingCount,
        int cabinetUnknownCount,
        bool hasCabinetData,
        int inArmoireCount,
        int completedResolvedCount,
        int completedCount)
    {
        var items = new List<AchievementStatusPillItem>(9)
        {
            new(AchievementArmoireStatusFilter.AllActionable, "##armoirePillActionable", "待处理", Math.Max(0, actionableCount), AchievementStatusPillTone.Gold, false),
            new(AchievementArmoireStatusFilter.Unclaimed, "##armoirePillUnclaimed", "待领取", Math.Max(0, unclaimedCount), AchievementStatusPillTone.Gold, false),
            new(AchievementArmoireStatusFilter.PendingStore, "##armoirePillPendingStore", "待存入", Math.Max(0, pendingStoreCount), AchievementStatusPillTone.Accent, false),
            new(AchievementArmoireStatusFilter.Unused, "##armoirePillUnused", "待使用", Math.Max(0, unusedCount), AchievementStatusPillTone.Accent, false),
            new(AchievementArmoireStatusFilter.Missing, "##armoirePillMissing", "待查", Math.Max(0, missingCount), AchievementStatusPillTone.Warning, false),
        };

        if (cabinetUnknownCount > 0 || !hasCabinetData)
        {
            items.Add(new(
                AchievementArmoireStatusFilter.CabinetUnknown,
                "##armoirePillCabinetUnknown",
                "待核对",
                Math.Max(0, cabinetUnknownCount),
                AchievementStatusPillTone.Warning,
                false));
        }

        items.Add(new(AchievementArmoireStatusFilter.InArmoire, "##armoirePillInArmoire", "已入收藏柜", Math.Max(0, inArmoireCount), AchievementStatusPillTone.Success, true));
        items.Add(new(AchievementArmoireStatusFilter.CompletedResolved, "##armoirePillResolved", "已解锁", Math.Max(0, completedResolvedCount), AchievementStatusPillTone.Success, true));
        items.Add(new(AchievementArmoireStatusFilter.AllCompleted, "##armoirePillAll", "全部", Math.Max(0, completedCount), AchievementStatusPillTone.Neutral, true));
        return items;
    }

    internal static AchievementStatusPillTone ResolvePillColorTone(
        int count,
        AchievementArmoireStatusFilter filter,
        AchievementStatusPillTone baseTone,
        bool isActive)
    {
        if (count <= 0)
        {
            return AchievementStatusPillTone.Muted;
        }

        if (filter == AchievementArmoireStatusFilter.AllCompleted)
        {
            return isActive ? AchievementStatusPillTone.Gold : AchievementStatusPillTone.Neutral;
        }

        return baseTone;
    }

    internal static AchievementArmoireStatusFilter ToggleStatusFilter(
        AchievementArmoireStatusFilter current,
        AchievementArmoireStatusFilter clicked) =>
        InventoryUiHelpers.ToggleFilter(current, clicked, AchievementArmoireStatusFilter.AllActionable);

    internal static AchievementArmoireStatusFilter NormalizeStatusFilter(
        AchievementArmoireStatusFilter current,
        int cabinetUnknownCount,
        bool hasCabinetData) =>
        current == AchievementArmoireStatusFilter.CabinetUnknown && cabinetUnknownCount <= 0 && hasCabinetData
            ? AchievementArmoireStatusFilter.AllActionable
            : current;

    internal static string FormatRetainerSyncLabel(int cachedRetainers, int totalRetainers)
    {
        if (cachedRetainers <= 0)
        {
            return "雇员（未扫描）";
        }

        return totalRetainers > 0
            ? $"雇员（已扫描 {cachedRetainers}/{totalRetainers}）"
            : $"雇员（已扫描 {cachedRetainers} 名）";
    }

    internal static string FormatDataSourceLabel(string sourceName, bool isLive, string? shortTime)
    {
        if (isLive)
        {
            return $"{sourceName}（实时）";
        }

        return !string.IsNullOrEmpty(shortTime)
            ? $"{sourceName}（{shortTime}）"
            : $"{sourceName}（未同步）";
    }

    internal static AchievementArmoireEmptyKind ResolveEmptyState(
        int completedCount,
        int actionableCount,
        AchievementArmoireStatusFilter statusFilter,
        bool hasAdditionalFilters)
    {
        if (completedCount <= 0)
        {
            return AchievementArmoireEmptyKind.NoCompletedAchievements;
        }

        if (actionableCount <= 0
            && statusFilter == AchievementArmoireStatusFilter.AllActionable
            && !hasAdditionalFilters)
        {
            return AchievementArmoireEmptyKind.AllActionableResolved;
        }

        return AchievementArmoireEmptyKind.NoFilterMatches;
    }

    internal static float ComputeTableInnerWidth(float availableWidth, float scale)
    {
        var safeScale = scale > 0f ? scale : 1f;
        var minInnerWidth = (FixedColumnsWidth + MinAdviceColumnWidth) * safeScale;
        return availableWidth < minInnerWidth ? minInnerWidth : 0f;
    }
}
