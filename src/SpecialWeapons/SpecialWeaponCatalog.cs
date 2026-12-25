using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace StockMate.SpecialWeapons;

/// <summary>
/// 纯 C# 特殊武器内置目录加载与 O(1) 分类查询器：
/// 从嵌入资源 StockMate.Data.special-weapons.json 构建全部 25 个系列、
/// 原版武器、骑士副手盾、复刻品、同源版本、绝本低保图腾与武器↔成就映射，零外部依赖。
/// </summary>
public sealed class SpecialWeaponCatalog
{
    public const string EmbeddedResourceName = "StockMate.Data.special-weapons.json";
    public const uint PaladinJobId = 19u;

    private static readonly HashSet<string> LinearSeriesCodes = new(StringComparer.Ordinal)
    {
        "Zodiac",
        "Anima",
        "Eureka",
        "Bozja",
        "Mandervillous",
        "Phantom",
        "Skysteel",
        "Splendorous",
        "Cosmos",
    };

    private static readonly Dictionary<string, string> UltimateFullStageNames = new(StringComparer.Ordinal)
    {
        ["绝巴哈"] = "巴哈姆特绝境战",
        ["绝神兵"] = "究极神兵绝境战",
        ["绝亚"] = "亚历山大绝境战",
        ["绝龙诗"] = "幻想龙诗绝境战",
        ["绝欧米茄"] = "欧米茄绝境验证战",
        ["绝伊甸"] = "光暗未来绝境战",
        ["绝妖星"] = "妖星乱舞绝境战",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private SpecialWeaponCatalog(SpecialWeaponCatalogData data)
    {
        this.Data = data;
    }

    public SpecialWeaponCatalogData Data { get; }

    public bool IsReady => this.Data.Series.Count > 0;

    public int TotalKnownItemCount => this.Data.AllKnownItemIds.Count;

    public static SpecialWeaponCatalog Empty { get; } = new(new SpecialWeaponCatalogData
    {
        Series = [],
        ByItemId = new Dictionary<uint, SpecialWeaponClassification>(),
        ReplicaGroups = new Dictionary<uint, IReadOnlyList<uint>>(),
        AdditionalItemGroups = new Dictionary<uint, IReadOnlyList<uint>>(),
        ItemAchievements = new Dictionary<uint, IReadOnlyList<uint>>(),
        AllKnownItemIds = new HashSet<uint>(),
    });

    public static SpecialWeaponCatalog LoadEmbedded(Assembly? assembly = null)
    {
        var target = assembly ?? typeof(SpecialWeaponCatalog).Assembly;
        using var stream = target.GetManifestResourceStream(EmbeddedResourceName);
        return stream is null ? Empty : LoadFromStream(stream);
    }

    public static SpecialWeaponCatalog LoadFromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var raw = JsonSerializer.Deserialize<RawCatalogDocument>(stream, JsonOptions);
        if (raw is null || raw.Series is null || raw.Series.Count == 0)
        {
            return Empty;
        }

        var seriesList = new List<SpecialWeaponSeriesDefinition>(raw.Series.Count);
        var byItemId = new Dictionary<uint, SpecialWeaponClassification>();
        var allIds = new HashSet<uint>();

        foreach (var rawSeries in raw.Series)
        {
            var code = (rawSeries.Code ?? string.Empty).Trim();
            var name = string.IsNullOrWhiteSpace(rawSeries.Name) ? code : rawSeries.Name.Trim();
            var group = MapSeriesGroup(code);
            var isLinear = LinearSeriesCodes.Contains(code);
            var jobIds = rawSeries.JobIds?.ToArray() ?? [];
            var rawStages = rawSeries.Stages ?? [];
            var stages = new List<SpecialWeaponStageDefinition>(rawStages.Count);

            for (var stageIdx = 0; stageIdx < rawStages.Count; stageIdx++)
            {
                var rawStage = rawStages[stageIdx];
                var stageName = (rawStage.Name ?? string.Empty).Trim();
                var stageFullName = ResolveFullStageName(code, stageName);
                var itemIds = rawStage.ItemIds?.ToArray() ?? [];

                var stageDef = new SpecialWeaponStageDefinition
                {
                    StageIndex = stageIdx,
                    Name = stageName,
                    FullName = stageFullName,
                    TotemItemId = rawStage.TotemItemId,
                    ShieldItemId = rawStage.ShieldItemId,
                    ItemIds = itemIds,
                };
                stages.Add(stageDef);

                // 1) 主武器条目
                uint paladinMainWeaponId = 0;
                for (var jobIdx = 0; jobIdx < itemIds.Length && jobIdx < jobIds.Length; jobIdx++)
                {
                    var itemId = itemIds[jobIdx];
                    if (itemId == 0)
                    {
                        continue;
                    }

                    var jobId = jobIds[jobIdx];
                    if (jobId == PaladinJobId)
                    {
                        paladinMainWeaponId = itemId;
                    }

                    allIds.Add(itemId);
                    byItemId.TryAdd(itemId, new SpecialWeaponClassification(
                        ItemId: itemId,
                        SeriesKind: rawSeries.Kind,
                        SeriesCode: code,
                        SeriesName: name,
                        Group: group,
                        StageIndex: stageIdx,
                        StageName: stageName,
                        StageFullName: stageFullName,
                        JobId: jobId,
                        Role: SpecialWeaponItemRole.MainWeapon,
                        PrimaryWeaponItemId: itemId));
                }

                // 2) 骑士副手盾
                if (rawStage.ShieldItemId != 0)
                {
                    allIds.Add(rawStage.ShieldItemId);
                    byItemId.TryAdd(rawStage.ShieldItemId, new SpecialWeaponClassification(
                        ItemId: rawStage.ShieldItemId,
                        SeriesKind: rawSeries.Kind,
                        SeriesCode: code,
                        SeriesName: name,
                        Group: group,
                        StageIndex: stageIdx,
                        StageName: stageName,
                        StageFullName: stageFullName,
                        JobId: PaladinJobId,
                        Role: SpecialWeaponItemRole.PaladinShield,
                        PrimaryWeaponItemId: paladinMainWeaponId != 0 ? paladinMainWeaponId : rawStage.ShieldItemId));
                }

                // 3) 绝本低保图腾
                if (rawStage.TotemItemId != 0)
                {
                    allIds.Add(rawStage.TotemItemId);
                    byItemId.TryAdd(rawStage.TotemItemId, new SpecialWeaponClassification(
                        ItemId: rawStage.TotemItemId,
                        SeriesKind: rawSeries.Kind,
                        SeriesCode: code,
                        SeriesName: name,
                        Group: group,
                        StageIndex: stageIdx,
                        StageName: stageName,
                        StageFullName: stageFullName,
                        JobId: 0u,
                        Role: SpecialWeaponItemRole.UltimateTotem,
                        PrimaryWeaponItemId: rawStage.TotemItemId));
                }
            }

            seriesList.Add(new SpecialWeaponSeriesDefinition
            {
                Kind = rawSeries.Kind,
                Code = code,
                Name = name,
                Group = group,
                IsLinearProgression = isLinear,
                JobOrder = rawSeries.JobOrder ?? string.Empty,
                JobIds = jobIds,
                Stages = stages,
            });
        }

        // 4) 同源版本物品归属回填
        var additionalGroups = ConvertUintArrayMap(raw.AdditionalItemGroups);
        foreach (var (origId, variants) in additionalGroups)
        {
            if (!byItemId.TryGetValue(origId, out var origCls))
            {
                continue;
            }

            foreach (var variantId in variants)
            {
                if (variantId == 0)
                {
                    continue;
                }

                allIds.Add(variantId);
                byItemId.TryAdd(variantId, origCls with
                {
                    ItemId = variantId,
                    Role = SpecialWeaponItemRole.AlternateVariant,
                    PrimaryWeaponItemId = origId,
                });
            }
        }

        // 5) 复刻品归属回填
        var replicaGroups = ConvertUintArrayMap(raw.ReplicaGroups);
        foreach (var (origId, replicas) in replicaGroups)
        {
            if (!byItemId.TryGetValue(origId, out var origCls))
            {
                continue;
            }

            foreach (var replicaId in replicas)
            {
                if (replicaId == 0)
                {
                    continue;
                }

                allIds.Add(replicaId);
                byItemId.TryAdd(replicaId, origCls with
                {
                    ItemId = replicaId,
                    Role = SpecialWeaponItemRole.Replica,
                    PrimaryWeaponItemId = origId,
                });
            }
        }

        var itemAchievements = ConvertUintArrayMap(raw.ItemAchievements);
        var itemsByAchievement = byItemId.Values
            .SelectMany(item => itemAchievements.GetValueOrDefault(item.ItemId, Array.Empty<uint>()),
                (item, id) => (Item: item, AchievementId: id))
            .ToLookup(entry => entry.AchievementId, entry => entry.Item);
        var shared = itemsByAchievement
            .Where(group => group.Select(item => (item.SeriesCode, item.JobId)).Distinct().Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();

        var proofs = new Dictionary<uint, IReadOnlyList<uint>>();
        foreach (var (itemId, ids) in itemAchievements)
        {
            if (!byItemId.TryGetValue(itemId, out var item))
            {
                continue;
            }

            var valid = ids.Where(id => !shared.Contains(id)
                && !IsRepeatedBozjaAchievement(item, itemsByAchievement[id])).ToArray();
            if (valid.Length > 0)
            {
                proofs[itemId] = valid;
            }
        }

        foreach (var series in seriesList.Where(series => series.Group == SpecialWeaponSeriesGroup.Ultimate))
        {
            foreach (var stage in series.Stages)
            {
                var weapons = stage.ItemIds.Where(id => id != 0).ToArray();
                if (weapons.Length == 0)
                {
                    continue;
                }

                var common = shared.Where(id => weapons.All(weapon =>
                    itemAchievements.TryGetValue(weapon, out var ids) && ids.Contains(id))).ToArray();
                if (common.Length == 1)
                {
                    stage.ClearAchievementId = common[0];
                }
            }
        }

        return new SpecialWeaponCatalog(new SpecialWeaponCatalogData
        {
            Series = seriesList,
            ByItemId = byItemId,
            ReplicaGroups = replicaGroups,
            AdditionalItemGroups = additionalGroups,
            ItemAchievements = itemAchievements,
            AmbiguousAchievementIds = shared,
            ItemProofAchievements = proofs,
            AllKnownItemIds = allIds,
        });
    }

    private static bool IsRepeatedBozjaAchievement(
        SpecialWeaponClassification item,
        IEnumerable<SpecialWeaponClassification> relatedItems)
    {
        // 阶段索引从 0 开始。改良型裁决沿用的裁决成就只能证明同职业的裁决阶段。
        return item.SeriesCode == "Bozja" && item.StageIndex == 4
            && relatedItems.Any(other => other.SeriesCode == item.SeriesCode
                && other.JobId == item.JobId && other.StageIndex == 3);
    }

    public bool IsSpecialWeapon(uint itemId)
        => itemId != 0 && this.Data.ByItemId.ContainsKey(itemId);

    public bool TryClassify(uint itemId, out SpecialWeaponClassification classification)
    {
        if (itemId != 0 && this.Data.ByItemId.TryGetValue(itemId, out var found))
        {
            classification = found;
            return true;
        }

        classification = null!;
        return false;
    }

    public static SpecialWeaponSeriesGroup MapSeriesGroup(string code) => code switch
    {
        "Ultimate" => SpecialWeaponSeriesGroup.Ultimate,
        "Zodiac" or "Anima" or "Eureka" or "Bozja" or "Mandervillous" or "Phantom" => SpecialWeaponSeriesGroup.CombatRelic,
        "Skysteel" or "Splendorous" or "Cosmos" => SpecialWeaponSeriesGroup.CrafterGathererRelic,
        "DeepDungeon" or "Primal" => SpecialWeaponSeriesGroup.DeepDungeonAndPrimal,
        _ => SpecialWeaponSeriesGroup.OtherRare,
    };

    private static string ResolveFullStageName(string seriesCode, string stageName)
    {
        if (string.Equals(seriesCode, "Ultimate", StringComparison.Ordinal)
            && UltimateFullStageNames.TryGetValue(stageName, out var full))
        {
            return full;
        }

        return stageName;
    }

    private static Dictionary<uint, IReadOnlyList<uint>> ConvertUintArrayMap(Dictionary<string, uint[]>? raw)
    {
        var result = new Dictionary<uint, IReadOnlyList<uint>>();
        if (raw is null)
        {
            return result;
        }

        foreach (var (key, values) in raw)
        {
            if (uint.TryParse(key, out var parsedKey) && parsedKey != 0 && values is { Length: > 0 })
            {
                var cleaned = values.Where(static id => id != 0).Distinct().ToArray();
                if (cleaned.Length > 0)
                {
                    result[parsedKey] = cleaned;
                }
            }
        }

        return result;
    }

    private sealed class RawCatalogDocument
    {
        public int SchemaVersion { get; set; }
        public List<RawSeries>? Series { get; set; }
        public Dictionary<string, uint[]>? ReplicaGroups { get; set; }
        public Dictionary<string, uint[]>? ItemAchievements { get; set; }
        public Dictionary<string, uint[]>? AdditionalItemGroups { get; set; }
    }

    private sealed class RawSeries
    {
        public int Kind { get; set; }
        public string? Code { get; set; }
        public string? Name { get; set; }
        public string? JobOrder { get; set; }
        public uint[]? JobIds { get; set; }
        public List<RawStage>? Stages { get; set; }
    }

    private sealed class RawStage
    {
        public string? Name { get; set; }
        public uint TotemItemId { get; set; }
        public uint ShieldItemId { get; set; }
        public uint[]? ItemIds { get; set; }
    }
}
