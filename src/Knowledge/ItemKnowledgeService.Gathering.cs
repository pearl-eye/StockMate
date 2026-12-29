using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed partial class ItemKnowledgeService
{
    private void IndexGatheringPoints(Dictionary<uint, RawItemEvidenceCollector> collectors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var gatherItemSheet = this.excel.GetSheet<GatheringItem>();
        var gatherPointSheet = this.excel.GetSheet<GatheringPoint>();
        var gatherTransientSheet = this.excel.GetSheet<GatheringPointTransient>();

        var gatherItemMap = new Dictionary<uint, (uint ItemId, bool IsHidden)>();
        foreach (var gi in gatherItemSheet)
        {
            token.ThrowIfCancellationRequested();
            var itemId = gi.Item.RowId;
            if (gi.RowId != 0 && itemId > 0 && itemId <= MaxValidGameItemId)
            {
                gatherItemMap[gi.RowId] = (itemId, gi.IsHidden);
            }
        }

        // 第一遍扫描：识别所有带限时/精选/未知/传承录标记的 GatheringPointBase。
        // 同一个 GatheringPointBase 即使关联了多个 GatheringPoint 副本行，只要任一节点限时，整体就视为限时采集点。
        var timedBaseTags = new Dictionary<uint, string>();
        foreach (var gp in gatherPointSheet)
        {
            token.ThrowIfCancellationRequested();
            if (gp.RowId == 0 || gp.GatheringPointBase.RowId == 0)
            {
                continue;
            }

            if (TryDetectTimedGatheringPoint(gp, gatherTransientSheet, out var tag))
            {
                timedBaseTags.TryAdd(gp.GatheringPointBase.RowId, tag);
            }
        }

        // 第二遍扫描：仅纳入有效野外地图（TerritoryIntendedUse == 1）及现行苍天街云冠群岛（939），
        // 严格过滤无效 Territory（<= 1 或无 Map）、已移除的 3.x 旧空岛（IntendedUse == 26）、旧期重建空岛（901/929）及理符/任务副本，
        // 防止云杉原木、暗铁矿等未知点材料因旧空岛或共享 GatheringPointBase 的冗余节点行被误判为“随时采集”。
        foreach (var gp in gatherPointSheet)
        {
            token.ThrowIfCancellationRequested();
            if (gp.RowId == 0 || gp.TerritoryType.RowId <= 1)
            {
                continue;
            }

            var territory = gp.TerritoryType.ValueNullable;
            if (!territory.HasValue || territory.Value.Map.RowId == 0)
            {
                continue;
            }

            var intendedUse = territory.Value.TerritoryIntendedUse.RowId;
            var isOverworldField = intendedUse == 1;
            var isCurrentFirmamentDiadem = intendedUse == 47 && territory.Value.RowId >= 939;
            if (!isOverworldField && !isCurrentFirmamentDiadem)
            {
                continue;
            }

            var pointBase = gp.GatheringPointBase.ValueNullable;
            if (!pointBase.HasValue || pointBase.Value.RowId == 0)
            {
                continue;
            }

            var gatherTypeName = pointBase.Value.GatheringType.ValueNullable?.Name.ToString().Trim() ?? string.Empty;
            if (gatherTypeName.Length == 0)
            {
                gatherTypeName = "采集";
            }

            var isTimed = TryDetectTimedGatheringPoint(gp, gatherTransientSheet, out var timedTag);
            if (!isTimed && timedBaseTags.TryGetValue(pointBase.Value.RowId, out var inheritedTag))
            {
                isTimed = true;
                timedTag = inheritedTag;
            }

            var placeName = gp.PlaceName.ValueNullable?.Name.ToString().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = territory.Value.PlaceName.ValueNullable?.Name.ToString().Trim() ?? "未知区域";
            }

            foreach (var itemRef in pointBase.Value.Item)
            {
                if (itemRef.RowId == 0 || !gatherItemMap.TryGetValue(itemRef.RowId, out var info))
                {
                    continue;
                }

                var hiddenSuffix = info.IsHidden ? "、隐藏物品" : string.Empty;
                var collector = GetCollector(collectors, info.ItemId);
                if (isTimed)
                {
                    collector.AddTimedGathering($"{gatherTypeName}（{timedTag}{hiddenSuffix}）：{placeName}");
                }
                else
                {
                    collector.AddAnyTimeGathering($"{gatherTypeName}{hiddenSuffix}：{placeName}");
                }
            }
        }
    }

    private static bool TryDetectTimedGatheringPoint(
        GatheringPoint gp,
        ExcelSheet<GatheringPointTransient>? gatherTransientSheet,
        out string timedTag)
    {
        if (gatherTransientSheet is not null && gatherTransientSheet.TryGetRow(gp.RowId, out var transient))
        {
            var isEphemeral = gp.Type != 4
                && transient.EphemeralStartTime != 65535
                && transient.EphemeralEndTime != 65535
                && transient.EphemeralStartTime != transient.EphemeralEndTime;
            if (isEphemeral)
            {
                timedTag = "限时采集点（精选）";
                return true;
            }

            var rareTable = transient.GatheringRarePopTimeTable.ValueNullable;
            if (rareTable.HasValue && rareTable.Value.RowId != 0)
            {
                timedTag = gp.GatheringSubCategory.RowId != 0 ? "传说采集点" : "未知采集点";
                return true;
            }
        }

        if (gp.Type == 4)
        {
            timedTag = gp.GatheringSubCategory.RowId != 0 ? "传说采集点" : "未知采集点";
            return true;
        }

        if (gp.GatheringSubCategory.RowId != 0)
        {
            timedTag = "传说采集点";
            return true;
        }

        timedTag = string.Empty;
        return false;
    }

    private void IndexSpearfishing(Dictionary<uint, RawItemEvidenceCollector> collectors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var notebookSheet = this.excel.GetSheet<SpearfishingNotebook>();
        var spearItemSheet = this.excel.GetSheet<SpearfishingItem>();
        var gatherItemSheet = this.excel.GetSheet<GatheringItem>();

        foreach (var note in notebookSheet)
        {
            token.ThrowIfCancellationRequested();
            if (note.RowId == 0 || note.TerritoryType.RowId == 0)
            {
                continue;
            }

            var pointBase = note.GatheringPointBase.ValueNullable;
            if (!pointBase.HasValue || pointBase.Value.RowId == 0)
            {
                continue;
            }

            var placeName = note.PlaceName.ValueNullable?.Name.ToString().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = note.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ToString().Trim() ?? "未知水域";
            }

            foreach (var itemRef in pointBase.Value.Item)
            {
                if (itemRef.RowId == 0)
                {
                    continue;
                }

                uint itemId = 0;
                if (spearItemSheet.TryGetRow(itemRef.RowId, out var spearItem))
                {
                    itemId = spearItem.Item.RowId;
                }
                else if (gatherItemSheet is not null && gatherItemSheet.TryGetRow(itemRef.RowId, out var gi))
                {
                    itemId = gi.Item.RowId;
                }

                if (itemId == 0 || itemId > MaxValidGameItemId)
                {
                    continue;
                }

                var collector = GetCollector(collectors, itemId);
                if (note.IsShadowNode)
                {
                    collector.AddTimedGathering($"刺鱼（限时鱼影）：{placeName}");
                }
                else
                {
                    collector.AddAnyTimeGathering($"刺鱼：{placeName}");
                }
            }
        }
    }

    private void IndexRodFishing(Dictionary<uint, RawItemEvidenceCollector> collectors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var fishParamSheet = this.excel.GetSheet<FishParameter>();
        var fishingSpotSheet = this.excel.GetSheet<FishingSpot>();

        var timedFishOverrides = KnowledgeCsv.ReadTimedFish(this.configDirectory, token);
        var spotsByItem = new Dictionary<uint, List<(string PlaceName, bool IsRareOrOcean)>>();

        foreach (var spot in fishingSpotSheet)
        {
            token.ThrowIfCancellationRequested();
            if (spot.RowId == 0 || spot.TerritoryType.RowId == 0)
            {
                continue;
            }

            var placeName = spot.PlaceName.ValueNullable?.Name.ToString().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = spot.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ToString().Trim() ?? "未知钓场";
            }

            var isRareOrOcean = spot.Rare || spot.FishingSpotCategory == 2;
            foreach (var itemRef in spot.Item)
            {
                if (itemRef.RowId == 0 || itemRef.RowId > MaxValidGameItemId)
                {
                    continue;
                }

                if (!spotsByItem.TryGetValue(itemRef.RowId, out var list))
                {
                    list = [];
                    spotsByItem[itemRef.RowId] = list;
                }

                list.Add((placeName, isRareOrOcean));
            }
        }

        foreach (var fp in fishParamSheet)
        {
            token.ThrowIfCancellationRequested();
            var itemId = fp.Item.RowId;
            if (itemId == 0 || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var hasDirectSpot = fp.FishingSpot.RowId != 0;
            var hasMappedSpots = spotsByItem.TryGetValue(itemId, out var mappedSpots) && mappedSpots.Count > 0;
            if (!hasDirectSpot && !hasMappedSpots && !fp.IsInLog)
            {
                continue;
            }

            var collector = GetCollector(collectors, itemId);

            if (timedFishOverrides.TryGetValue(itemId, out var overrideReason))
            {
                collector.AddTimedGathering($"捕鱼（{overrideReason}）", EvidenceOrigin.ImportedPack);
                continue;
            }

            if (fp.OceanStars > 0)
            {
                collector.AddTimedGathering("出海垂钓（定时开船）");
                continue;
            }

            var spotPlace = fp.FishingSpot.ValueNullable?.PlaceName.ValueNullable?.Name.ToString().Trim();
            if (string.IsNullOrEmpty(spotPlace) && hasMappedSpots)
            {
                spotPlace = mappedSpots![0].PlaceName;
            }

            spotPlace = string.IsNullOrEmpty(spotPlace) ? "钓场" : spotPlace;

            var directSpotRare = fp.FishingSpot.ValueNullable is { } directSpot
                && (directSpot.Rare || directSpot.FishingSpotCategory == 2);
            var allSpotsRare = hasMappedSpots && mappedSpots!.All(static s => s.IsRareOrOcean);

            if (fp.IsHidden || fp.GatheringSubCategory.RowId != 0 || directSpotRare || allSpotsRare)
            {
                collector.AddTimedGathering($"捕鱼（特殊条件或需要传承录）：{spotPlace}");
            }
            else if (hasMappedSpots || hasDirectSpot)
            {
                collector.AddAnyTimeGathering($"捕鱼（普通钓场）：{spotPlace}");
            }
        }
    }

    private static RawItemEvidenceCollector GetCollector(Dictionary<uint, RawItemEvidenceCollector> map, uint itemId)
    {
        if (!map.TryGetValue(itemId, out var collector))
        {
            collector = new RawItemEvidenceCollector();
            map[itemId] = collector;
        }

        return collector;
    }

    private static int[] FinalizeEvidences(
        KnowledgeIndexState target,
        Dictionary<uint, RawItemEvidenceCollector> collectors,
        CancellationToken token)
    {
        var counts = new int[Enum.GetValues<AcquisitionSourceType>().Length];
        target.Sources.EnsureCapacity(collectors.Count);
        foreach (var (itemId, collector) in collectors)
        {
            token.ThrowIfCancellationRequested();
            var evidence = collector.BuildEvidences();
            if (evidence.Count == 0)
            {
                continue;
            }

            var sources = new ItemSources(evidence);
            target.Sources.Add(itemId, sources);
            for (var i = 0; i < sources.DistinctSources.Count; i++)
            {
                counts[(int)sources.DistinctSources[i]]++;
            }
        }

        return counts;
    }
}
