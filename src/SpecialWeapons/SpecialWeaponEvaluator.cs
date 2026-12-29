using System;
using System.Collections.Generic;

namespace StockMate.SpecialWeapons;

/// <summary>
/// 特殊武器纯 C# 收录判定引擎（无任何游戏运行时依赖，便于独立单元测试）：
/// 1) 实际持有（原版武器 / 同源版本 / 骑士副手盾，跨背包、兵装库、已装备、雇员、收藏柜与投影台）；
/// 2) 复刻品持有（主手或骑士盾任一复刻品）；
/// 3) 已完成关联成就补全；
/// 4) 线性肝武前置阶段推演（支持按用户开关实时切换）。
/// </summary>
public static class SpecialWeaponEvaluator
{
    public static SpecialWeaponReport Evaluate(
        SpecialWeaponCatalogData catalog,
        Func<uint, IReadOnlyList<string>> getLocations,
        Func<uint, int> getQuantity,
        Func<uint, bool> isAchievementCompleted,
        bool achievementDataLoaded,
        bool cabinetDataLive,
        DateTime cabinetCachedAtUtc,
        bool glamourDresserDataLive,
        DateTime glamourDresserCachedAtUtc,
        int cachedRetainerCount,
        bool enableLinearProgress,
        bool achievementDataLive = false,
        DateTime achievementCachedAtUtc = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(getLocations);
        ArgumentNullException.ThrowIfNull(getQuantity);
        ArgumentNullException.ThrowIfNull(isAchievementCompleted);

        if (catalog.Series.Count == 0)
        {
            return SpecialWeaponReport.Empty;
        }

        var seriesProgressList = new List<SpecialWeaponSeriesProgress>(catalog.Series.Count);
        var grandCollected = 0;
        var grandDirect = 0;
        var grandAvailable = 0;

        foreach (var series in catalog.Series)
        {
            var progress = EvaluateSeries(
                series,
                catalog,
                getLocations,
                getQuantity,
                isAchievementCompleted,
                achievementDataLoaded,
                enableLinearProgress);
            seriesProgressList.Add(progress);
            grandCollected += progress.CollectedCount;
            grandDirect += progress.DirectOwnedCount;
            grandAvailable += progress.TotalAvailableCount;
        }

        return new SpecialWeaponReport(
            catalogReady: true,
            achievementDataLoaded: achievementDataLoaded,
            cabinetDataLive: cabinetDataLive,
            cabinetCachedAtUtc: cabinetCachedAtUtc,
            glamourDresserDataLive: glamourDresserDataLive,
            glamourDresserCachedAtUtc: glamourDresserCachedAtUtc,
            cachedRetainerCount: cachedRetainerCount,
            linearProgressEnabled: enableLinearProgress,
            seriesProgress: seriesProgressList,
            totalCollectedSlots: grandCollected,
            totalDirectOwnedSlots: grandDirect,
            totalAvailableSlots: grandAvailable,
            achievementDataLive: achievementDataLive,
            achievementCachedAtUtc: achievementCachedAtUtc);
    }

    private static SpecialWeaponSeriesProgress EvaluateSeries(
        SpecialWeaponSeriesDefinition series,
        SpecialWeaponCatalogData catalog,
        Func<uint, IReadOnlyList<string>> getLocations,
        Func<uint, int> getQuantity,
        Func<uint, bool> isAchievementCompleted,
        bool achievementDataLoaded,
        bool enableLinearProgress)
    {
        var jobCount = series.JobIds.Count;
        var stageCount = series.Stages.Count;
        var matrix = new SpecialWeaponSlotStatus[jobCount][];
        var collectedByJob = new int[jobCount];
        var availableByJob = new int[jobCount];
        var collectedByStage = new int[stageCount];
        var availableByStage = new int[stageCount];

        var seriesCollected = 0;
        var seriesDirect = 0;
        var seriesAvailable = 0;

        for (var j = 0; j < jobCount; j++)
        {
            var jobId = series.JobIds[j];
            var row = new SpecialWeaponSlotStatus[stageCount];
            matrix[j] = row;

            // 第一轮：逐格检查直接持有、复刻品持有与成就证明
            for (var s = 0; s < stageCount; s++)
            {
                var stage = series.Stages[s];
                var itemId = j < stage.ItemIds.Count ? stage.ItemIds[j] : 0u;
                var shieldId = jobId == SpecialWeaponCatalog.PaladinJobId ? stage.ShieldItemId : 0u;

                if (itemId == 0 && shieldId != 0)
                {
                    itemId = shieldId;
                    shieldId = 0u;
                }

                if (itemId == 0)
                {
                    row[s] = new SpecialWeaponSlotStatus
                    {
                        ItemId = 0,
                        ShieldItemId = 0,
                        JobId = jobId,
                        StageIndex = s,
                        Method = SpecialWeaponCollectMethod.NotCollected,
                    };
                    continue;
                }

                var mainLocations = CollectDirectLocations(itemId, catalog, getLocations);
                var shieldLocations = shieldId != 0
                    ? CollectDirectLocations(shieldId, catalog, getLocations)
                    : [];
                var replicaLocations = CollectReplicaLocations(itemId, shieldId, catalog, getLocations);
                var relatedAchievements = CollectRelatedAchievements(itemId, shieldId, catalog);

                uint matchedAchievementId = 0;
                if (achievementDataLoaded)
                {
                    for (var i = 0; i < relatedAchievements.Count; i++)
                    {
                        if (isAchievementCompleted(relatedAchievements[i]))
                        {
                            matchedAchievementId = relatedAchievements[i];
                            break;
                        }
                    }
                }

                var hasMain = mainLocations.Count > 0;
                var hasShield = shieldLocations.Count > 0;
                var method = (hasMain || hasShield)
                    ? SpecialWeaponCollectMethod.OwnedDirectly
                    : replicaLocations.Count > 0
                        ? SpecialWeaponCollectMethod.OwnedReplica
                        : matchedAchievementId != 0
                            ? SpecialWeaponCollectMethod.AchievementUnlocked
                            : SpecialWeaponCollectMethod.NotCollected;

                row[s] = new SpecialWeaponSlotStatus
                {
                    ItemId = itemId,
                    ShieldItemId = shieldId,
                    JobId = jobId,
                    StageIndex = s,
                    Method = method,
                    HasMainDirectly = hasMain,
                    HasShieldDirectly = hasShield,
                    HeldLocations = mainLocations,
                    ShieldLocations = shieldLocations,
                    ReplicaLocations = replicaLocations,
                    MatchedAchievementId = matchedAchievementId,
                    RelatedAchievementIds = relatedAchievements,
                };
            }

            // 第二轮：线性肝武从高阶向低阶补亮前置阶段
            if (enableLinearProgress && series.IsLinearProgression && stageCount > 1)
            {
                string? highestCollectedStageName = null;
                for (var s = stageCount - 1; s >= 0; s--)
                {
                    var slot = row[s];
                    if (!slot.IsAvailable)
                    {
                        continue;
                    }

                    if (slot.IsCollected)
                    {
                        highestCollectedStageName ??= series.Stages[s].Name;
                    }
                    else if (highestCollectedStageName is not null)
                    {
                        row[s] = new SpecialWeaponSlotStatus
                        {
                            ItemId = slot.ItemId,
                            ShieldItemId = slot.ShieldItemId,
                            JobId = slot.JobId,
                            StageIndex = slot.StageIndex,
                            Method = SpecialWeaponCollectMethod.InferredFromLaterStage,
                            HasMainDirectly = false,
                            HasShieldDirectly = false,
                            HeldLocations = slot.HeldLocations,
                            ShieldLocations = slot.ShieldLocations,
                            ReplicaLocations = slot.ReplicaLocations,
                            MatchedAchievementId = 0,
                            RelatedAchievementIds = slot.RelatedAchievementIds,
                            InferredByStageName = highestCollectedStageName,
                        };
                    }
                }
            }

            // 第三轮：汇总职业、阶段与系列统计
            for (var s = 0; s < stageCount; s++)
            {
                var slot = row[s];
                if (!slot.IsAvailable)
                {
                    continue;
                }

                availableByJob[j]++;
                availableByStage[s]++;
                seriesAvailable++;

                if (slot.IsCollected)
                {
                    collectedByJob[j]++;
                    collectedByStage[s]++;
                    seriesCollected++;
                }

                if (slot.Method == SpecialWeaponCollectMethod.OwnedDirectly)
                {
                    seriesDirect++;
                }
            }
        }

        var stageProgress = new List<SpecialWeaponStageProgress>(stageCount);
        for (var s = 0; s < stageCount; s++)
        {
            var stage = series.Stages[s];
            var totemQty = stage.TotemItemId != 0 ? getQuantity(stage.TotemItemId) : 0;
            var totemLocs = stage.TotemItemId != 0 ? getLocations(stage.TotemItemId) : [];
            stageProgress.Add(new SpecialWeaponStageProgress
            {
                Stage = stage,
                IsStageClearedByAchievement = achievementDataLoaded
                    && stage.ClearAchievementId != 0
                    && isAchievementCompleted(stage.ClearAchievementId),
                CollectedCount = collectedByStage[s],
                TotalAvailableCount = availableByStage[s],
                TotemQuantity = totemQty,
                TotemLocations = totemLocs,
            });
        }

        return new SpecialWeaponSeriesProgress
        {
            Series = series,
            StageProgress = stageProgress,
            SlotsByJobAndStage = matrix,
            CollectedCountByJob = collectedByJob,
            AvailableCountByJob = availableByJob,
            CollectedCount = seriesCollected,
            DirectOwnedCount = seriesDirect,
            TotalAvailableCount = seriesAvailable,
        };
    }

    private static List<string> CollectDirectLocations(
        uint itemId,
        SpecialWeaponCatalogData catalog,
        Func<uint, IReadOnlyList<string>> getLocations)
    {
        var result = new List<string>();
        AppendUnique(result, getLocations(itemId));

        if (catalog.AdditionalItemGroups.TryGetValue(itemId, out var variants))
        {
            for (var i = 0; i < variants.Count; i++)
            {
                AppendUnique(result, getLocations(variants[i]));
            }
        }

        return result;
    }

    private static List<string> CollectReplicaLocations(
        uint itemId,
        uint shieldId,
        SpecialWeaponCatalogData catalog,
        Func<uint, IReadOnlyList<string>> getLocations)
    {
        var result = new List<string>();
        if (catalog.ReplicaGroups.TryGetValue(itemId, out var replicas))
        {
            for (var i = 0; i < replicas.Count; i++)
            {
                AppendUnique(result, getLocations(replicas[i]));
            }
        }

        if (shieldId != 0 && catalog.ReplicaGroups.TryGetValue(shieldId, out var shieldReplicas))
        {
            for (var i = 0; i < shieldReplicas.Count; i++)
            {
                AppendUnique(result, getLocations(shieldReplicas[i]));
            }
        }

        return result;
    }

    private static List<uint> CollectRelatedAchievements(
        uint itemId,
        uint shieldId,
        SpecialWeaponCatalogData catalog)
    {
        var result = new List<uint>();
        if (catalog.ItemProofAchievements.TryGetValue(itemId, out var list))
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (!result.Contains(list[i]))
                {
                    result.Add(list[i]);
                }
            }
        }

        if (shieldId != 0 && catalog.ItemProofAchievements.TryGetValue(shieldId, out var shieldList))
        {
            for (var i = 0; i < shieldList.Count; i++)
            {
                if (!result.Contains(shieldList[i]))
                {
                    result.Add(shieldList[i]);
                }
            }
        }

        return result;
    }

    private static void AppendUnique(List<string> target, IReadOnlyList<string> source)
    {
        for (var i = 0; i < source.Count; i++)
        {
            if (!target.Contains(source[i]))
            {
                target.Add(source[i]);
            }
        }
    }
}
