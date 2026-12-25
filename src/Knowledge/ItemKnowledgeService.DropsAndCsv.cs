using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed partial class ItemKnowledgeService
{
    private void IndexMonsterDrops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var bnpcSheet = this.dataManager.GetExcelSheet<BNpcName>();
        var embeddedDrops = LoadMobDropCsvFromEmbeddedResource();
        this.AttachMobDropEntries(embeddedDrops, bnpcSheet, EvidenceOrigin.DropIndex, collectors);

        var userOverridePath = Path.Combine(this.configDirectory, "monster-drops.csv");
        if (File.Exists(userOverridePath))
        {
            try
            {
                using var stream = File.OpenRead(userOverridePath);
                var userDrops = ParseMobDropCsv(stream);
                this.AttachMobDropEntries(userDrops, bnpcSheet, EvidenceOrigin.ImportedPack, collectors);
            }
            catch (Exception ex)
            {
                this.log.Warning(ex, $"[StockMate] 读取自定义怪物掉落索引失败：{userOverridePath}");
            }
        }
    }

    private void AttachMobDropEntries(
        Dictionary<uint, List<uint>> dropsByItem,
        ExcelSheet<BNpcName>? bnpcSheet,
        EvidenceOrigin origin,
        Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        foreach (var (itemId, bnpcIds) in dropsByItem)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || bnpcIds.Count == 0)
            {
                continue;
            }

            var mobNames = new List<string>();
            if (bnpcSheet is not null)
            {
                foreach (var bnpcId in bnpcIds)
                {
                    if (!bnpcSheet.TryGetRow(bnpcId, out var bnpc))
                    {
                        continue;
                    }

                    var name = bnpc.Singular.ExtractText().Trim();
                    if (name.Length > 0 && !mobNames.Contains(name, StringComparer.Ordinal))
                    {
                        mobNames.Add(name);
                    }
                }
            }

            var summary = mobNames.Count switch
            {
                0 => $"怪物掉落索引命中（{bnpcIds.Count} 种怪物）",
                <= 3 => string.Join("、", mobNames),
                _ => $"{string.Join("、", mobNames.Take(3))} 等 {mobNames.Count} 种怪物",
            };

            GetCollector(collectors, itemId).AddMonsterDrop(summary, origin);
        }
    }

    private void IndexSubmarineAndAirshipDrops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var subSheet = this.dataManager.GetExcelSheet<SubmarineExploration>();
        var subPairs = LoadTwoUintCsvFromEmbeddedResource(EmbeddedSubmarineResourceName);
        foreach (var (itemId, routeIds) in subPairs)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || routeIds.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (subSheet is not null)
            {
                foreach (var routeId in routeIds)
                {
                    if (!subSheet.TryGetRow(routeId, out var row))
                    {
                        continue;
                    }

                    var loc = row.Location.ExtractText().Trim();
                    var dest = row.Destination.ExtractText().Trim();
                    var label = !string.IsNullOrEmpty(loc) && !string.IsNullOrEmpty(dest)
                        ? $"{loc}·{dest}"
                        : !string.IsNullOrEmpty(dest)
                            ? dest
                            : loc;
                    if (label.Length > 0 && !names.Contains(label, StringComparer.Ordinal))
                    {
                        names.Add(label);
                    }
                }
            }

            var detail = names.Count switch
            {
                0 => $"潜水艇探索航线（{routeIds.Count} 处）",
                <= 3 => $"潜水艇探索：{string.Join("、", names)}",
                _ => $"潜水艇探索：{string.Join("、", names.Take(3))} 等 {names.Count} 条航线",
            };
            GetCollector(collectors, itemId).AddSubmarineAirship(detail, EvidenceOrigin.BuiltInRulePack);
        }

        var airSheet = this.dataManager.GetExcelSheet<AirshipExplorationPoint>();
        var airPairs = LoadTwoUintCsvFromEmbeddedResource(EmbeddedAirshipResourceName, allowZeroSecond: true);
        foreach (var (itemId, pointIds) in airPairs)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || pointIds.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (airSheet is not null)
            {
                foreach (var pointId in pointIds)
                {
                    if (!airSheet.TryGetRow(pointId, out var row))
                    {
                        continue;
                    }

                    var name = row.Name.ExtractText().Trim();
                    if (name.Length == 0)
                    {
                        name = row.NameShort.ExtractText().Trim();
                    }

                    if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal))
                    {
                        names.Add(name);
                    }
                }
            }

            var detail = names.Count switch
            {
                0 => $"飞空艇云海探索（{pointIds.Count} 处）",
                <= 3 => $"飞空艇探索：{string.Join("、", names)}",
                _ => $"飞空艇探索：{string.Join("、", names.Take(3))} 等 {names.Count} 条航线",
            };
            GetCollector(collectors, itemId).AddSubmarineAirship(detail, EvidenceOrigin.BuiltInRulePack);
        }
    }

    private void IndexRetainerVentures(KnowledgeIndexState state, Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        // 1. 雇员 18 小时探索委托（已剔除 30053 快速探索随机抽奖池，仅保留定向区域探索委托）。
        var randomTaskSheet = this.dataManager.GetExcelSheet<RetainerTaskRandom>();
        var venturePairs = LoadTwoUintCsvFromEmbeddedResource(EmbeddedRetainerVentureResourceName);
        foreach (var (itemId, taskIds) in venturePairs)
        {
            if (itemId == 0 || itemId > MaxValidGameItemId || taskIds.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (randomTaskSheet is not null)
            {
                foreach (var taskId in taskIds)
                {
                    if (!randomTaskSheet.TryGetRow(taskId, out var row))
                    {
                        continue;
                    }

                    var name = row.Name.ExtractText().Trim();
                    if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal))
                    {
                        names.Add(name);
                    }
                }
            }

            var detail = names.Count switch
            {
                0 => $"雇员 18 小时探索委托（{taskIds.Count} 项）",
                <= 3 => $"雇员 18 小时探索：{string.Join("、", names)}",
                _ => $"雇员 18 小时探索：{string.Join("、", names.Take(3))} 等 {names.Count} 项委托",
            };
            GetCollector(collectors, itemId).AddRetainerVenture(detail, EvidenceOrigin.BuiltInRulePack);
        }

        // 2. 纯游戏表雇员 1 小时筹集委托（RetainerTask + RetainerTaskNormal）：
        //    - 记录为“支持雇员 1 小时筹集代收”备注，不与 18 小时探索委托混淆；
        //    - 若属于战斗职业狩猎筹集且 mob-drops.csv 尚未覆盖（如新版本掉落），自动补全为游戏表怪物掉落证据。
        var taskSheet = this.dataManager.GetExcelSheet<RetainerTask>();
        var normalTaskSheet = this.dataManager.GetExcelSheet<RetainerTaskNormal>();
        if (taskSheet is null || normalTaskSheet is null)
        {
            return;
        }

        foreach (var task in taskSheet)
        {
            if (task.IsRandom || task.Task.RowId == 0)
            {
                continue;
            }

            if (!normalTaskSheet.TryGetRow(task.Task.RowId, out var normal))
            {
                continue;
            }

            var itemId = normal.Item.RowId;
            if (itemId == 0 || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var jobName = task.ClassJobCategory.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
            var isHunting = normal.GatheringLog.RowId == 0 && normal.FishingLog.RowId == 0;
            var jobTag = isHunting
                ? "狩猎"
                : normal.FishingLog.RowId != 0
                    ? "捕鱼"
                    : string.IsNullOrEmpty(jobName) ? "采集" : jobName;
            AddSupplementalNote(state, itemId, $"[游戏表] 支持雇员 1 小时筹集代收（{jobTag} Lv.{task.RetainerLevel}）");

            if (isHunting)
            {
                var collector = GetCollector(collectors, itemId);
                if (!collector.HasMonsterDrop)
                {
                    collector.AddMonsterDrop($"怪物掉落（雇员狩猎筹集 Lv.{task.RetainerLevel} 确认）", EvidenceOrigin.GameTable);
                }
            }
        }
    }

    private void IndexDungeonDrops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var cfcSheet = this.dataManager.GetExcelSheet<ContentFinderCondition>();
        var rowsByItem = new Dictionary<uint, List<(uint CfcId, char Kind)>>();

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedDungeonDropResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = trimmed.Split(',');
            if (parts.Length < 3
                || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cfcId)
                || itemId == 0
                || itemId > MaxValidGameItemId
                || cfcId == 0)
            {
                continue;
            }

            var kind = parts[2].Length > 0 ? parts[2][0] : 'D';
            if (!rowsByItem.TryGetValue(itemId, out var list))
            {
                list = [];
                rowsByItem[itemId] = list;
            }

            list.Add((cfcId, kind));
        }

        foreach (var (itemId, entries) in rowsByItem)
        {
            var dutyNames = new List<string>();
            var hasBoss = false;
            var hasChest = false;
            var hasMobDrop = false;

            foreach (var (cfcId, kind) in entries)
            {
                hasBoss |= kind == 'B';
                hasChest |= kind == 'C';
                hasMobDrop |= kind == 'D';

                if (cfcSheet is not null && cfcSheet.TryGetRow(cfcId, out var cfc))
                {
                    var name = cfc.Name.ExtractText().Trim();
                    if (name.Length > 0 && !dutyNames.Contains(name, StringComparer.Ordinal))
                    {
                        dutyNames.Add(name);
                    }
                }
            }

            var modeTag = (hasBoss, hasMobDrop, hasChest) switch
            {
                (true, _, _) => "副本首领/掉落",
                (false, true, false) => "副本掉落",
                (false, false, true) => "副本宝箱",
                _ => "副本掉落/宝箱",
            };

            var detail = dutyNames.Count switch
            {
                0 => $"{modeTag}（{entries.Count} 个副本）",
                <= 3 => $"{modeTag}：{string.Join("、", dutyNames)}",
                _ => $"{modeTag}：{string.Join("、", dutyNames.Take(3))} 等 {dutyNames.Count} 个副本",
            };
            GetCollector(collectors, itemId).AddDungeonDrop(detail, EvidenceOrigin.BuiltInRulePack);
        }
    }

    private void IndexDesynthAndReduction(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var reductionSamples = new Dictionary<uint, List<uint>>();
        var desynthSamples = new Dictionary<uint, List<uint>>();

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedDesynthReductionResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = trimmed.Split(',');
            if (parts.Length < 3
                || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sampleSrcId)
                || itemId == 0
                || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var targetDict = parts[1] == "R" ? reductionSamples : desynthSamples;
            if (!targetDict.TryGetValue(itemId, out var list))
            {
                list = [];
                targetDict[itemId] = list;
            }

            if (sampleSrcId > 0 && !list.Contains(sampleSrcId))
            {
                list.Add(sampleSrcId);
            }
        }

        foreach (var (itemId, samples) in reductionSamples)
        {
            var names = samples.Take(3).Select(this.GetItemDisplayName).Distinct(StringComparer.Ordinal).ToList();
            var detail = names.Count > 0 ? $"精选获得（如：{string.Join("、", names)}）" : "精选获得";
            GetCollector(collectors, itemId).AddDesynthOrReduction(detail, EvidenceOrigin.BuiltInRulePack);
        }

        foreach (var (itemId, samples) in desynthSamples)
        {
            var names = samples.Take(3).Select(this.GetItemDisplayName).Distinct(StringComparer.Ordinal).ToList();
            var detail = names.Count > 0 ? $"分解获得（如：{string.Join("、", names)}）" : "分解获得";
            GetCollector(collectors, itemId).AddDesynthOrReduction(detail, EvidenceOrigin.BuiltInRulePack);
        }
    }

    private void IndexGardening(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedGardeningResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                && itemId > 0
                && itemId <= MaxValidGameItemId)
            {
                GetCollector(collectors, itemId).AddGardening("房屋田地园艺栽培 / 杂交收获", EvidenceOrigin.BuiltInRulePack);
            }
        }
    }

    private void IndexGreyHints(KnowledgeIndexState target)
    {
        var fateSheet = this.dataManager.GetExcelSheet<Fate>();
        var fateNamesByItem = new Dictionary<uint, List<string>>();
        var fieldOpTagsByItem = new Dictionary<uint, List<string>>();

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedGreyHintsResourceName);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("ItemId", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = trimmed.Split(',', 3);
            if (parts.Length < 3
                || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || itemId == 0
                || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var kind = parts[1];
            var refVal = parts[2].Trim();

            switch (kind)
            {
                case "U":
                    target.UnobtainableItemIds.Add(itemId);
                    AddSupplementalNote(target, itemId, "[内置规则包] 绝版 / 当前版本暂不可获取（请谨慎保留）");
                    break;

                case "F":
                    if (uint.TryParse(refVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fateId))
                    {
                        var fateName = fateSheet is not null && fateSheet.TryGetRow(fateId, out var fate)
                            ? fate.Name.ExtractText().Trim()
                            : string.Empty;
                        if (!fateNamesByItem.TryGetValue(itemId, out var list))
                        {
                            list = [];
                            fateNamesByItem[itemId] = list;
                        }

                        if (fateName.Length > 0 && !list.Contains(fateName, StringComparer.Ordinal))
                        {
                            list.Add(fateName);
                        }
                    }

                    break;

                case "O":
                    AddFieldOpTag(fieldOpTagsByItem, itemId, MapFieldOpLabel(refVal));
                    break;

                case "S":
                    if (int.TryParse(refVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var srcCode))
                    {
                        var label = MapSupplementHintLabel(srcCode);
                        if (!string.IsNullOrEmpty(label))
                        {
                            AddFieldOpTag(fieldOpTagsByItem, itemId, label);
                        }
                    }

                    break;
            }
        }

        foreach (var (itemId, fates) in fateNamesByItem)
        {
            var detail = fates.Count switch
            {
                0 => "[内置规则包] FATE 奖励",
                <= 2 => $"[内置规则包] FATE 奖励：{string.Join("、", fates)}",
                _ => $"[内置规则包] FATE 奖励：{string.Join("、", fates.Take(2))} 等 {fates.Count} 个",
            };
            AddSupplementalNote(target, itemId, detail);
            target.PrimaryGreyTagByItem.TryAdd(itemId, "FATE奖励");
        }

        foreach (var (itemId, tags) in fieldOpTagsByItem)
        {
            var detail = tags.Count <= 3
                ? $"[内置规则包] 特殊玩法/宝箱：{string.Join("、", tags)}"
                : $"[内置规则包] 特殊玩法/宝箱：{string.Join("、", tags.Take(3))} 等";
            AddSupplementalNote(target, itemId, detail);
            target.PrimaryGreyTagByItem.TryAdd(itemId, tags[0]);
        }
    }

    private static void AddSupplementalNote(KnowledgeIndexState target, uint itemId, string note)
    {
        if (!target.SupplementalNotesByItem.TryGetValue(itemId, out var list))
        {
            list = [];
            target.SupplementalNotesByItem[itemId] = list;
        }

        if (!list.Contains(note, StringComparer.Ordinal))
        {
            list.Add(note);
        }
    }

    private static void AddFieldOpTag(Dictionary<uint, List<string>> map, uint itemId, string tag)
    {
        if (string.IsNullOrEmpty(tag))
        {
            return;
        }

        if (!map.TryGetValue(itemId, out var list))
        {
            list = [];
            map[itemId] = list;
        }

        if (!list.Contains(tag, StringComparer.Ordinal))
        {
            list.Add(tag);
        }
    }

    private static string MapFieldOpLabel(string raw) => raw switch
    {
        "Anemos" => "优雷卡常风宝箱",
        "Pagos" => "优雷卡恒冰宝箱",
        "Pyros" => "优雷卡涌火宝箱",
        "Hydatos" => "优雷卡丰水宝箱",
        "Bozja" => "博兹雅战线宝箱",
        "OccultTreasure" or "OccultPot" or "Occult" => "新月岛宝箱",
        _ => "探索宝箱",
    };

    private static string MapSupplementHintLabel(int code) => code switch
    {
        3 or 7 => "战利品/宝箱开启",
        5 => "天穹街重建交纳",
        8 => "死者宫殿埋藏宝藏",
        9 => "天之御柱埋藏宝藏",
        10 => "正统优雷卡埋藏宝藏",
        11 => "优雷卡常风宝箱",
        12 => "优雷卡恒冰宝箱",
        13 => "优雷卡涌火宝箱",
        14 => "优雷卡丰水宝箱",
        15 or 16 => "博兹雅/碎晶鉴定",
        17 or 18 or 19 => "探索玩法宝箱",
        _ => string.Empty,
    };

    private static Dictionary<uint, List<uint>> LoadTwoUintCsvFromEmbeddedResource(
        string resourceName,
        bool allowZeroSecond = false)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName);
        return stream is null ? [] : ParseMobDropCsv(stream, allowZeroSecond);
    }

    private static Dictionary<uint, List<uint>> LoadMobDropCsvFromEmbeddedResource()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedMobDropResourceName);
        return stream is null ? [] : ParseMobDropCsv(stream);
    }

    private static Dictionary<uint, List<uint>> ParseMobDropCsv(Stream stream, bool allowZeroSecond = false)
    {
        var result = new Dictionary<uint, List<uint>>();
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var comma = trimmed.IndexOf(',');
            if (comma <= 0)
            {
                continue;
            }

            if (!uint.TryParse(trimmed.AsSpan(0, comma).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(trimmed.AsSpan(comma + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bnpcId)
                || itemId == 0
                || (!allowZeroSecond && bnpcId == 0))
            {
                continue;
            }

            if (!result.TryGetValue(itemId, out var list))
            {
                list = [];
                result[itemId] = list;
            }

            if (!list.Contains(bnpcId))
            {
                list.Add(bnpcId);
            }
        }

        return result;
    }
}
