using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed partial class ItemKnowledgeService
{
    private void IndexGatheringPoints(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var gatherItemSheet = this.dataManager.GetExcelSheet<GatheringItem>();
        var gatherPointSheet = this.dataManager.GetExcelSheet<GatheringPoint>();
        var gatherTransientSheet = this.dataManager.GetExcelSheet<GatheringPointTransient>();
        if (gatherItemSheet is null || gatherPointSheet is null)
        {
            return;
        }

        var gatherItemMap = new Dictionary<uint, (uint ItemId, bool IsHidden)>();
        foreach (var gi in gatherItemSheet)
        {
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

            var gatherTypeName = pointBase.Value.GatheringType.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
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

            var placeName = gp.PlaceName.ValueNullable?.Name.ExtractText().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = territory.Value.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? "未知区域";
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

    private void IndexSpearfishing(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var notebookSheet = this.dataManager.GetExcelSheet<SpearfishingNotebook>();
        var spearItemSheet = this.dataManager.GetExcelSheet<SpearfishingItem>();
        var gatherItemSheet = this.dataManager.GetExcelSheet<GatheringItem>();
        if (notebookSheet is null || spearItemSheet is null)
        {
            return;
        }

        foreach (var note in notebookSheet)
        {
            if (note.RowId == 0 || note.TerritoryType.RowId == 0)
            {
                continue;
            }

            var pointBase = note.GatheringPointBase.ValueNullable;
            if (!pointBase.HasValue || pointBase.Value.RowId == 0)
            {
                continue;
            }

            var placeName = note.PlaceName.ValueNullable?.Name.ExtractText().Trim();
            if (string.IsNullOrEmpty(placeName))
            {
                placeName = note.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? "未知水域";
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

    private void IndexRodFishing(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var fishParamSheet = this.dataManager.GetExcelSheet<FishParameter>();
        var fishingSpotSheet = this.dataManager.GetExcelSheet<FishingSpot>();
        if (fishParamSheet is null)
        {
            return;
        }

        var timedFishOverrides = this.LoadUserTimedFishOverrides();
        var spotsByItem = new Dictionary<uint, List<(string PlaceName, bool IsRareOrOcean)>>();

        if (fishingSpotSheet is not null)
        {
            foreach (var spot in fishingSpotSheet)
            {
                if (spot.RowId == 0 || spot.TerritoryType.RowId == 0)
                {
                    continue;
                }

                var placeName = spot.PlaceName.ValueNullable?.Name.ExtractText().Trim();
                if (string.IsNullOrEmpty(placeName))
                {
                    placeName = spot.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? "未知钓场";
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
        }

        foreach (var fp in fishParamSheet)
        {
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

            var spotPlace = fp.FishingSpot.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText().Trim();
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

    private Dictionary<uint, string> LoadUserTimedFishOverrides()
    {
        var result = new Dictionary<uint, string>();
        var path = Path.Combine(this.configDirectory, "timed-fish.csv");
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                var parts = trimmed.Split(',', 2);
                if (uint.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId) && itemId > 0)
                {
                    var reason = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])
                        ? parts[1].Trim()
                        : "限定时间或天气";
                    result[itemId] = reason;
                }
            }
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, $"[StockMate] 读取自定义限时鱼规则失败：{path}");
        }

        return result;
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

    private static void FinalizeEvidences(
        KnowledgeIndexState target,
        Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        foreach (var (itemId, collector) in collectors)
        {
            var built = collector.BuildEvidences();
            if (built.Count > 0)
            {
                target.EvidencesByItem[itemId] = built;
            }
        }
    }

    private sealed class RawItemEvidenceCollector
    {
        private readonly List<(string Label, bool HasGate, uint Price)> gilShops = [];
        private readonly List<(string Label, bool HasGate)> specialCurrencies = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> anytimeGatherings = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> timedGatherings = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> monsterDrops = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> submarineAirships = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> retainerVentures = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> dungeonDrops = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> desynthReductions = [];
        private readonly List<(string Label, EvidenceOrigin Origin)> gardenings = [];

        public bool HasMonsterDrop => this.monsterDrops.Count > 0;

        public void AddGilShop(string label, bool hasGate, uint price) =>
            AddUnique(this.gilShops, (label, hasGate, price));

        public void AddSpecialCurrency(string label, bool hasGate) => AddUnique(this.specialCurrencies, (label, hasGate));

        public void AddAnyTimeGathering(string label, EvidenceOrigin origin = EvidenceOrigin.GameTable) =>
            AddUnique(this.anytimeGatherings, (label, origin));

        public void AddTimedGathering(string label, EvidenceOrigin origin = EvidenceOrigin.GameTable) =>
            AddUnique(this.timedGatherings, (label, origin));

        public void AddMonsterDrop(string label, EvidenceOrigin origin) => AddUnique(this.monsterDrops, (label, origin));

        public void AddSubmarineAirship(string label, EvidenceOrigin origin) => AddUnique(this.submarineAirships, (label, origin));

        public void AddRetainerVenture(string label, EvidenceOrigin origin) => AddUnique(this.retainerVentures, (label, origin));

        public void AddDungeonDrop(string label, EvidenceOrigin origin) => AddUnique(this.dungeonDrops, (label, origin));

        public void AddDesynthOrReduction(string label, EvidenceOrigin origin) => AddUnique(this.desynthReductions, (label, origin));

        public void AddGardening(string label, EvidenceOrigin origin) => AddUnique(this.gardenings, (label, origin));

        public List<AcquisitionEvidence> BuildEvidences()
        {
            var list = new List<AcquisitionEvidence>();

            foreach (var group in this.gilShops.GroupBy(static shop => shop.Price).OrderBy(static group => group.Key))
            {
                AppendGroupedWithGate(list, AcquisitionSourceType.NpcGilPurchase,
                    group.Select(static shop => (shop.Label, shop.HasGate)).ToList(),
                    group.Key > 0 ? group.Key : null);
            }
            AppendGroupedByOrigin(list, AcquisitionSourceType.AnyTimeGathering, this.anytimeGatherings);
            AppendGroupedByOrigin(list, AcquisitionSourceType.TimedGathering, this.timedGatherings);
            AppendGroupedWithGate(list, AcquisitionSourceType.SpecialCurrencyExchange, this.specialCurrencies);
            AppendGroupedByOrigin(list, AcquisitionSourceType.MonsterDrop, this.monsterDrops);
            AppendGroupedByOrigin(list, AcquisitionSourceType.SubmarineAirship, this.submarineAirships);
            AppendGroupedByOrigin(list, AcquisitionSourceType.RetainerVenture, this.retainerVentures);
            AppendGroupedByOrigin(list, AcquisitionSourceType.DungeonDrop, this.dungeonDrops);
            AppendGroupedByOrigin(list, AcquisitionSourceType.DesynthOrReduction, this.desynthReductions);
            AppendGroupedByOrigin(list, AcquisitionSourceType.Gardening, this.gardenings);

            return list;
        }

        private static void AppendGroupedWithGate(
            List<AcquisitionEvidence> output,
            AcquisitionSourceType type,
            List<(string Label, bool HasGate)> entries,
            uint? unitPrice = null)
        {
            if (entries.Count == 0)
            {
                return;
            }

            // 优先展示无前置门槛的商店，避免被带任务门槛的同价商店挤出前几条。
            var ordered = entries.OrderBy(static e => e.HasGate).ToList();
            var allGated = ordered.All(static e => e.HasGate);
            var preview = ordered.Take(3).Select(static e => e.Label).ToList();
            var detail = ordered.Count > 3
                ? $"{string.Join("；", preview)} 等（共 {ordered.Count} 处）"
                : string.Join("；", preview);
            var gateNote = allGated ? "需要完成任务、达成成就或达到指定军衔" : null;
            output.Add(new AcquisitionEvidence(type, EvidenceOrigin.GameTable, detail, gateNote, unitPrice));
        }

        private static void AppendGroupedByOrigin(
            List<AcquisitionEvidence> output,
            AcquisitionSourceType type,
            List<(string Label, EvidenceOrigin Origin)> entries)
        {
            if (entries.Count == 0)
            {
                return;
            }

            foreach (var group in entries.GroupBy(static e => e.Origin))
            {
                var labels = group.Select(static e => e.Label).Distinct(StringComparer.Ordinal).ToList();
                var detail = labels.Count > 3
                    ? $"{string.Join("；", labels.Take(3))} 等（共 {labels.Count} 处）"
                    : string.Join("；", labels);
                output.Add(new AcquisitionEvidence(type, group.Key, detail));
            }
        }

        private static void AddUnique<T>(List<T> list, T value)
        {
            if (!list.Contains(value))
            {
                list.Add(value);
            }
        }
    }
}
