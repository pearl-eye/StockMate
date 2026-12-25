using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StockMate.Knowledge;

public enum CraftedGearRole
{
    None = 0,
    Combat = 1,
    CrafterGatherer = 2,
}

public enum WhitelistPresetCategory
{
    CurrentExpansionGear = 0,
    BurstTinctures = 1,
    LegacyCapGear = 2,
}

public enum CatalogSearchCategory
{
    All = 0,
    CraftingMaterials = 1,
    Meals = 2,
    Medicines = 3,
    CraftableGear = 4,
    CraftableOutputs = 5,
}

/// <summary>
/// 本地全物品检索目录条目（支持搜索玩家未持有的游戏内任意命名物品）。
/// </summary>
public sealed record CatalogItemEntry(
    uint ItemId,
    string Name,
    uint IconId,
    uint ItemLevel,
    byte EquipLevel,
    byte Rarity,
    uint UiCategoryId,
    string UiCategoryName,
    bool IsCraftable,
    bool IsMaterialInScope,
    bool IsMeal,
    bool IsMedicine,
    bool IsGear,
    bool IsCrystal,
    bool IsCombatBurstTincture,
    bool IsCrafterGathererDraught,
    CraftedGearRole GearRole);

/// <summary>
/// 预设包含的单件目标成品（例如某件版本绿装或某瓶爆发药）。
/// </summary>
public sealed record WhitelistPresetItem(
    uint ItemId,
    string Name,
    uint IconId,
    uint ItemLevel,
    byte EquipLevel,
    byte Rarity);

/// <summary>
/// 动态生成的白名单预设定义（如当前版本战职绿装、生产采集毕业装、4级爆发药、历代新手最高绿装）。
/// </summary>
public sealed class WhitelistPresetDefinition
{
    public required string PresetId { get; init; }

    public required WhitelistPresetCategory Category { get; init; }

    public required string Title { get; init; }

    public required string ShortTag { get; init; }

    public required string Subtitle { get; init; }

    public bool IsLatestHighlight { get; init; }

    public int EquipLevel { get; init; }

    public int MinItemLevel { get; init; }

    public int MaxItemLevel { get; init; }

    public required IReadOnlyList<WhitelistPresetItem> TargetItems { get; init; }
}

/// <summary>
/// 成品集合经配方递归展开后的单条所需材料（含直接原料与子配方半成品/底层原料）。
/// </summary>
public sealed class ExpandedRecipeMaterial
{
    public required uint ItemId { get; init; }

    public required string DisplayName { get; init; }

    public required uint IconId { get; init; }

    public required bool IsDirectIngredient { get; init; }

    public required bool IsIntermediateCraftable { get; init; }

    public required int MinDepth { get; init; }

    public required int UsedByTargetCount { get; init; }

    public required IReadOnlyList<string> SampleTargetNames { get; init; }

    public string FormatRoleBadge()
    {
        if (this.IsDirectIngredient && this.IsIntermediateCraftable)
        {
            return "成品所需半成品";
        }

        if (this.IsDirectIngredient)
        {
            return "成品所需原料";
        }

        return this.IsIntermediateCraftable ? $"半成品（第 {this.MinDepth} 层配方）" : $"基础原料（第 {this.MinDepth} 层配方）";
    }
}

/// <summary>
/// 纯 C# 白名单预设目录构建器：完全基于本地游戏物品表动态推导版本绿装、生产采集装、爆发药与历代新手最高绿装。
/// </summary>
public static class WhitelistPresetCatalogBuilder
{
    private const int MinCurrentGearTierCount = 8;
    private const int MinLegacyCombatTierCount = 15;
    private const int MinLegacyDoHlTierCount = 8;
    private const int MinBurstTinctureTierCount = 3;

    public static IReadOnlyList<WhitelistPresetDefinition> Build(IReadOnlyList<CatalogItemEntry> catalog)
    {
        if (catalog.Count == 0)
        {
            return [];
        }

        var craftableGear = catalog
            .Where(static i => i.IsGear && i.IsCraftable && i.ItemLevel >= 50u && i.GearRole != CraftedGearRole.None)
            .ToList();

        var maxCapLevel = DetermineCurrentExpansionCapLevel(craftableGear);
        var presets = new List<WhitelistPresetDefinition>();

        if (maxCapLevel > 0)
        {
            BuildCurrentExpansionGearPresets(craftableGear, maxCapLevel, presets);
        }

        BuildBurstTincturePresets(catalog, maxCapLevel, presets);

        if (maxCapLevel > 50)
        {
            BuildLegacyCapGearPresets(craftableGear, maxCapLevel, presets);
        }

        return presets;
    }

    public static string GetCategoryDisplayName(WhitelistPresetCategory category) => category switch
    {
        WhitelistPresetCategory.CurrentExpansionGear => "当前版本装备",
        WhitelistPresetCategory.BurstTinctures => "战斗药水与生产采集药茶",
        WhitelistPresetCategory.LegacyCapGear => "历代满级制作装备",
        _ => "其他预设",
    };

    private static int DetermineCurrentExpansionCapLevel(IReadOnlyList<CatalogItemEntry> craftableGear)
    {
        var capCandidates = craftableGear
            .Where(static i => i.EquipLevel >= 50 && i.EquipLevel % 10 == 0 && i.Rarity is 1 or 2)
            .GroupBy(static i => (int)i.EquipLevel)
            .Where(static g => g.Count() >= 15)
            .Select(static g => g.Key)
            .OrderByDescending(static lv => lv)
            .ToList();

        return capCandidates.Count > 0 ? capCandidates[0] : 0;
    }

    private static void BuildCurrentExpansionGearPresets(
        IReadOnlyList<CatalogItemEntry> craftableGear,
        int capLevel,
        List<WhitelistPresetDefinition> output)
    {
        var expLabel = FormatExpansionTag(capLevel);

        var tiers = craftableGear
            .Where(i => i.EquipLevel == capLevel && i.Rarity is 1 or 2)
            .GroupBy(static i => (i.GearRole, i.ItemLevel, i.Rarity))
            .Where(static g => g.Count() >= MinCurrentGearTierCount)
            .OrderByDescending(static g => g.Key.ItemLevel)
            .ThenBy(static g => g.Key.GearRole == CraftedGearRole.Combat ? 0 : 1)
            .ThenByDescending(static g => g.Key.Rarity)
            .ToList();

        var highestCombatIlvl = tiers
            .Where(static t => t.Key.GearRole == CraftedGearRole.Combat && t.Key.Rarity == 2)
            .Select(static t => t.Key.ItemLevel)
            .DefaultIfEmpty(0u)
            .Max();
        if (highestCombatIlvl == 0u)
        {
            highestCombatIlvl = tiers
                .Where(static t => t.Key.GearRole == CraftedGearRole.Combat)
                .Select(static t => t.Key.ItemLevel)
                .DefaultIfEmpty(0u)
                .Max();
        }

        var highestDoHlIlvl = tiers
            .Where(static t => t.Key.GearRole == CraftedGearRole.CrafterGatherer)
            .Select(static t => t.Key.ItemLevel)
            .DefaultIfEmpty(0u)
            .Max();

        foreach (var tier in tiers)
        {
            var items = tier
                .OrderBy(static i => i.ItemId)
                .Select(ToPresetItem)
                .ToList();
            var role = tier.Key.GearRole;
            var iLvl = (int)tier.Key.ItemLevel;
            var rarity = tier.Key.Rarity;

            var roleText = role == CraftedGearRole.Combat ? "战斗职业" : "生产与采集职业";
            var rarityText = rarity == 2 ? "绿装" : "白装";
            var series = ExtractSeriesSummary(items.Select(static i => i.Name).ToList(), role);
            var isLatestCombat = role == CraftedGearRole.Combat && tier.Key.ItemLevel == highestCombatIlvl;
            var isLatestDoHl = role == CraftedGearRole.CrafterGatherer && tier.Key.ItemLevel == highestDoHlIlvl;
            var isLatest = isLatestCombat || isLatestDoHl;

            var prefix = isLatest ? "最新" : expLabel;
            var seriesBracket = string.IsNullOrEmpty(series) ? string.Empty : $"（{series}）";
            var title = $"{prefix} {roleText}{rarityText} · 物品等级 {iLvl}{seriesBracket}";
            var shortSeries = string.IsNullOrEmpty(series) ? $"{roleText}{rarityText}" : series;
            var shortTag = $"预设：物品等级 {iLvl} {shortSeries}";
            var subtitle = $"Lv.{capLevel} {roleText}{rarityText} · 物品等级 {iLvl} · 共 {items.Count} 件装备";

            output.Add(new WhitelistPresetDefinition
            {
                PresetId = $"cur_{capLevel}_{(int)role}_{iLvl}_r{rarity}",
                Category = WhitelistPresetCategory.CurrentExpansionGear,
                Title = title,
                ShortTag = shortTag,
                Subtitle = subtitle,
                IsLatestHighlight = isLatest,
                EquipLevel = capLevel,
                MinItemLevel = iLvl,
                MaxItemLevel = iLvl,
                TargetItems = items,
            });
        }
    }

    private static void BuildBurstTincturePresets(
        IReadOnlyList<CatalogItemEntry> catalog,
        int maxCapLevel,
        List<WhitelistPresetDefinition> output)
    {
        var tinctures = catalog
            .Where(static i => i.IsCombatBurstTincture && i.IsCraftable && i.ItemLevel >= 100u)
            .GroupBy(static i => i.ItemLevel)
            .Where(static g => g.Count() >= MinBurstTinctureTierCount)
            .OrderByDescending(static g => g.Key)
            .ToList();

        if (tinctures.Count > 0)
        {
            // 当前版本最新 4 档爆发药全部展示（例如 4级/3级/2级/1级宝药），
            // 再补充上一大版本最高爆发药（如 8级幻药）供绝本/旧高难玩家选用。
            var selectedTiers = new List<IGrouping<uint, CatalogItemEntry>>();
            var topSeriesSuffix = ExtractTinctureFamilySuffix(tinctures[0].Select(static i => i.Name).ToList());
            var addedLegacyFamilies = new HashSet<string>(StringComparer.Ordinal);

            for (var idx = 0; idx < tinctures.Count; idx++)
            {
                var group = tinctures[idx];
                var suffix = ExtractTinctureFamilySuffix(group.Select(static i => i.Name).ToList());
                if (string.Equals(suffix, topSeriesSuffix, StringComparison.Ordinal) || idx < 4)
                {
                    selectedTiers.Add(group);
                }
                else if (addedLegacyFamilies.Count < 2 && addedLegacyFamilies.Add(suffix))
                {
                    selectedTiers.Add(group);
                }
            }

            var highestIlvl = tinctures[0].Key;
            foreach (var tier in selectedTiers)
            {
                var items = tier.OrderBy(static i => i.ItemId).Select(ToPresetItem).ToList();
                var iLvl = (int)tier.Key;
                var seriesName = ExtractTinctureDisplayName(items.Select(static i => i.Name).ToList());
                var isLatest = tier.Key == highestIlvl;
                var prefix = isLatest ? "最新战斗药水" : "战斗药水";
                var title = $"{prefix} · 物品等级 {iLvl}（{seriesName}）";
                var shortTag = $"预设：{seriesName}（物品等级 {iLvl}）";
                var subtitle = $"持续 30 秒 · 物品等级 {iLvl} · 共 {items.Count} 种（{string.Join("、", items.Select(static i => i.Name))}）";

                output.Add(new WhitelistPresetDefinition
                {
                    PresetId = $"tincture_{iLvl}",
                    Category = WhitelistPresetCategory.BurstTinctures,
                    Title = title,
                    ShortTag = shortTag,
                    Subtitle = subtitle,
                    IsLatestHighlight = isLatest,
                    EquipLevel = maxCapLevel,
                    MinItemLevel = iLvl,
                    MaxItemLevel = iLvl,
                    TargetItems = items,
                });
            }
        }

        // 附加最新一档生产/采集药茶（15 分钟类，例如魔匠药水/巧匠药茶）
        var topDraughtTier = catalog
            .Where(static i => i.IsCrafterGathererDraught && i.IsCraftable && i.ItemLevel >= 100u)
            .GroupBy(static i => i.ItemLevel)
            .OrderByDescending(static g => g.Key)
            .FirstOrDefault();
        if (topDraughtTier is not null)
        {
            var items = topDraughtTier.OrderBy(static i => i.ItemId).Select(ToPresetItem).ToList();
            var iLvl = (int)topDraughtTier.Key;
            var names = string.Join(" / ", items.Take(4).Select(static i => i.Name));
            output.Add(new WhitelistPresetDefinition
            {
                PresetId = $"dohl_draught_{iLvl}",
                Category = WhitelistPresetCategory.BurstTinctures,
                Title = $"最新生产与采集药茶 · 物品等级 {iLvl}（{items[0].Name}等）",
                ShortTag = $"预设：生产与采集药茶（物品等级 {iLvl}）",
                Subtitle = $"持续 15 分钟 · 物品等级 {iLvl} · 共 {items.Count} 种（{names}）",
                IsLatestHighlight = false,
                EquipLevel = maxCapLevel,
                MinItemLevel = iLvl,
                MaxItemLevel = iLvl,
                TargetItems = items,
            });
        }
    }

    private static void BuildLegacyCapGearPresets(
        IReadOnlyList<CatalogItemEntry> craftableGear,
        int maxCapLevel,
        List<WhitelistPresetDefinition> output)
    {
        for (var capLevel = maxCapLevel - 10; capLevel >= 50; capLevel -= 10)
        {
            var expLabel = FormatExpansionTag(capLevel);

            // 1) 该等级段最高装等战职制作绿装（严格 Rarity == 2，跳过下版本练级白装如 i645 奥阔铬铁）
            var topCombatTier = craftableGear
                .Where(i => i.EquipLevel == capLevel && i.GearRole == CraftedGearRole.Combat && i.Rarity == 2)
                .GroupBy(static i => i.ItemLevel)
                .Where(static g => g.Count() >= MinLegacyCombatTierCount)
                .OrderByDescending(static g => g.Key)
                .FirstOrDefault();

            if (topCombatTier is not null)
            {
                var items = topCombatTier.OrderBy(static i => i.ItemId).Select(ToPresetItem).ToList();
                var iLvl = (int)topCombatTier.Key;
                var series = ExtractSeriesSummary(items.Select(static i => i.Name).ToList(), CraftedGearRole.Combat);
                var seriesBracket = string.IsNullOrEmpty(series) ? string.Empty : $"（{series}）";
                output.Add(new WhitelistPresetDefinition
                {
                    PresetId = $"legacy_{capLevel}_combat_{iLvl}",
                    Category = WhitelistPresetCategory.LegacyCapGear,
                    Title = $"{capLevel}级 战斗职业绿装 · 物品等级 {iLvl}{seriesBracket}",
                    ShortTag = $"预设：{capLevel}级{(string.IsNullOrEmpty(series) ? "战斗职业绿装" : series)}（物品等级 {iLvl}）",
                    Subtitle = $"{expLabel} · Lv.{capLevel} 战斗职业绿装 · 物品等级 {iLvl} · 共 {items.Count} 件装备",
                    IsLatestHighlight = false,
                    EquipLevel = capLevel,
                    MinItemLevel = iLvl,
                    MaxItemLevel = iLvl,
                    TargetItems = items,
                });
            }

            // 2) 该等级段最高装等生产采集制作装（优先 Rarity==2，若如 60 级 3.3 最高制作套为 Rarity==3 则兼容）
            var doHlCandidates = craftableGear
                .Where(i => i.EquipLevel == capLevel && i.GearRole == CraftedGearRole.CrafterGatherer && i.Rarity is 2 or 3)
                .ToList();

            if (doHlCandidates.Count >= MinLegacyDoHlTierCount)
            {
                var topR2Ilvl = doHlCandidates
                    .Where(static i => i.Rarity == 2)
                    .GroupBy(static i => i.ItemLevel)
                    .Where(static g => g.Count() >= MinLegacyDoHlTierCount)
                    .Select(static g => g.Key)
                    .DefaultIfEmpty(0u)
                    .Max();

                var topR3Ilvl = doHlCandidates
                    .Where(static i => i.Rarity == 3)
                    .GroupBy(static i => i.ItemLevel)
                    .Where(static g => g.Count() >= 15)
                    .Select(static g => g.Key)
                    .DefaultIfEmpty(0u)
                    .Max();

                var chosenRarity = topR3Ilvl > topR2Ilvl ? (byte)3 : (byte)2;
                var topIlvl = chosenRarity == 3 ? topR3Ilvl : topR2Ilvl;
                if (topIlvl > 0u)
                {
                    // 同版本生产采集主副手有时比防具高 5~15 装等（如 70 级夜钢 i345 + 鬼师 i340、60 级光银 i195 + 加隆德 i190、50 级工匠 i70/60/55）
                    var span = capLevel <= 50 ? 15u : 5u;
                    var minBand = topIlvl > span ? topIlvl - span : 0u;
                    var items = doHlCandidates
                        .Where(i => i.Rarity == chosenRarity && i.ItemLevel >= minBand && i.ItemLevel <= topIlvl)
                        .OrderByDescending(static i => i.ItemLevel)
                        .ThenBy(static i => i.ItemId)
                        .Select(ToPresetItem)
                        .ToList();

                    if (items.Count >= MinLegacyDoHlTierCount)
                    {
                        var minIlvl = (int)items.Min(static i => i.ItemLevel);
                        var maxIlvl = (int)items.Max(static i => i.ItemLevel);
                        var ilvlText = minIlvl == maxIlvl ? $"{maxIlvl}" : $"{minIlvl}～{maxIlvl}";
                        var rarityText = chosenRarity == 3 ? "蓝装" : "绿装";
                        var series = ExtractSeriesSummary(items.Select(static i => i.Name).ToList(), CraftedGearRole.CrafterGatherer);
                        var seriesBracket = string.IsNullOrEmpty(series) ? string.Empty : $"（{series}）";

                        output.Add(new WhitelistPresetDefinition
                        {
                            PresetId = $"legacy_{capLevel}_dohl_{maxIlvl}",
                            Category = WhitelistPresetCategory.LegacyCapGear,
                            Title = $"{capLevel}级 生产与采集职业{rarityText} · 物品等级 {ilvlText}{seriesBracket}",
                            ShortTag = $"预设：{capLevel}级{(string.IsNullOrEmpty(series) ? "生产与采集装备" : series)}（物品等级 {ilvlText}）",
                            Subtitle = $"{expLabel} · Lv.{capLevel} 生产与采集职业满级套装 · 物品等级 {ilvlText} · 共 {items.Count} 件装备",
                            IsLatestHighlight = false,
                            EquipLevel = capLevel,
                            MinItemLevel = minIlvl,
                            MaxItemLevel = maxIlvl,
                            TargetItems = items,
                        });
                    }
                }
            }
        }
    }

    private static WhitelistPresetItem ToPresetItem(CatalogItemEntry item)
    {
        return new WhitelistPresetItem(item.ItemId, item.Name, item.IconId, item.ItemLevel, item.EquipLevel, item.Rarity);
    }

    private static string FormatExpansionTag(int equipLevel) =>
        equipLevel > 100
            ? $"{(equipLevel / 10) - 3}.x"
            : MaterialUsageSummary.GetExpansionShortLabel(MaterialUsageSummary.GetExpansionBand(Math.Max(1, equipLevel)));

    /// <summary>
    /// 从一组中文装备名中自动提炼最具代表性的系列名（例如“宫廷爱人”“雀翎巧匠 / 雀翎大地 / 金拇指”“继业者”）。
    /// </summary>
    public static string ExtractSeriesSummary(IReadOnlyList<string> names, CraftedGearRole role)
    {
        if (names.Count == 0)
        {
            return string.Empty;
        }

        // 先尝试按最长高频前缀聚合（适合同一套多件装备共享“宫廷爱人”“继业者”“雀翎巧匠”“金拇指”等前缀）。
        var remaining = names.Where(static n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();
        var pickedPrefixes = new List<(string Prefix, int Count)>();
        var maxPrefixes = role == CraftedGearRole.CrafterGatherer ? 3 : 2;

        while (pickedPrefixes.Count < maxPrefixes && remaining.Count >= 3)
        {
            var bestPrefix = FindDominantPrefix(remaining, out var bestCount);
            if (string.IsNullOrEmpty(bestPrefix) || bestCount < Math.Max(3, remaining.Count / 5))
            {
                break;
            }

            pickedPrefixes.Add((bestPrefix, bestCount));
            remaining = remaining.Where(n => !n.StartsWith(bestPrefix, StringComparison.Ordinal)).ToList();
            if (role == CraftedGearRole.Combat && bestCount * 2 >= names.Count)
            {
                break;
            }
        }

        if (pickedPrefixes.Count == 0)
        {
            return names[0].Length > 8 ? names[0][..8] : names[0];
        }

        // 对生产采集装，优先把“巧匠 / 大地”等防具系列排在前面、工具系列在后，更贴近玩家习惯叫法（如 雀翎巧匠 / 雀翎大地 / 金拇指）。
        if (role == CraftedGearRole.CrafterGatherer && pickedPrefixes.Count > 1)
        {
            pickedPrefixes = pickedPrefixes
                .OrderByDescending(static p => p.Prefix.Contains("巧匠", StringComparison.Ordinal)
                    || p.Prefix.Contains("大地", StringComparison.Ordinal))
                .ThenByDescending(static p => p.Count)
                .ToList();
        }

        return string.Join(" / ", pickedPrefixes.Select(static p => p.Prefix));
    }

    private static string FindDominantPrefix(IReadOnlyList<string> names, out int bestCount)
    {
        var countsByLength = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var maxLen = Math.Min(5, name.Length - 1);
            for (var len = 2; len <= maxLen; len++)
            {
                var prefix = name[..len];
                countsByLength.TryGetValue(prefix, out var c);
                countsByLength[prefix] = c + 1;
            }
        }

        if (countsByLength.Count == 0)
        {
            bestCount = 0;
            return string.Empty;
        }

        // 先找出现次数最多的 2 字词根，再尽可能向右延伸（只要覆盖率保持 >= 75%，就能把“宫廷”自动延展到“宫廷爱人”、“雀翎”延展到“雀翎巧匠”）
        var seed = countsByLength
            .Where(static kv => kv.Key.Length == 2)
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .FirstOrDefault();

        if (string.IsNullOrEmpty(seed.Key) || seed.Value < 3)
        {
            bestCount = 0;
            return string.Empty;
        }

        var current = seed.Key;
        var currentCount = seed.Value;
        while (current.Length < 5)
        {
            var next = countsByLength
                .Where(kv => kv.Key.Length == current.Length + 1
                    && kv.Key.StartsWith(current, StringComparison.Ordinal)
                    && kv.Value >= Math.Max(3, (int)Math.Ceiling(currentCount * 0.40)))
                .OrderByDescending(static kv => kv.Value)
                .FirstOrDefault();

            if (string.IsNullOrEmpty(next.Key))
            {
                break;
            }

            // 如果去掉“之”字尾则停止（避免把“宫廷爱人之”当作系列名）
            if (next.Key.EndsWith('之'))
            {
                break;
            }

            // 只有当延伸后的最长候选依然代表主分支（>= 65% 或明显拆分出“雀翎巧匠”/“雀翎大地”等对称双分支）时才继续
            if (next.Value * 100 >= currentCount * 65
                || next.Key.EndsWith("巧匠", StringComparison.Ordinal)
                || next.Key.EndsWith("大地", StringComparison.Ordinal)
                || next.Key.EndsWith("巧", StringComparison.Ordinal)
                || next.Key.EndsWith("大", StringComparison.Ordinal))
            {
                current = next.Key;
                currentCount = next.Value;
            }
            else
            {
                break;
            }
        }

        // 防止停在半截“雀翎巧”上：若未能收束到完整词，回退一位
        if (current.EndsWith('之'))
        {
            current = current[..^1];
            currentCount = names.Count(n => n.StartsWith(current, StringComparison.Ordinal));
        }

        bestCount = currentCount;
        return current;
    }

    public static string ExtractTinctureDisplayName(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return "战斗药水";
        }

        var sample = names[0];
        var grade = string.Empty;
        var gradeIdx = sample.IndexOf('级');
        if (gradeIdx > 0 && gradeIdx <= 3)
        {
            grade = sample[..(gradeIdx + 1)];
        }

        var family = ExtractTinctureFamilySuffix(names);
        return string.IsNullOrEmpty(grade) ? $"1级{family}" : $"{grade}{family}";
    }

    private static string ExtractTinctureFamilySuffix(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return "战斗药水";
        }

        var sample = names[0];
        var zhiIdx = sample.LastIndexOf('之');
        if (zhiIdx >= 0 && zhiIdx + 1 < sample.Length)
        {
            return sample[(zhiIdx + 1)..];
        }

        return sample.Length >= 2 ? sample[^2..] : sample;
    }
}

/// <summary>
/// 纯 C# 配方材料递归展开器：给定成品列表（版本装备套、爆发药套或任意单道食物/装备），
/// 递归收集所有直接原料与子配方中间半成品/底层原料，带环路与深度保护，并自动排除水晶。
/// </summary>
public static class WhitelistPresetExpander
{
    private const int MaxRecursionDepth = 10;

    public static List<ExpandedRecipeMaterial> Expand(
        IReadOnlyList<WhitelistPresetItem> targetItems,
        Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes,
        Func<uint, (string Name, uint IconId, bool IsCrystal)> resolveItemInfo,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        var accByItem = new Dictionary<uint, MutableMaterialAcc>();

        foreach (var target in targetItems)
        {
            if (target.ItemId == 0)
            {
                continue;
            }

            var perTargetVisited = new HashSet<uint> { target.ItemId };
            var perTargetRecorded = new HashSet<uint>();
            Traverse(
                target.ItemId,
                target.Name,
                depth: 1,
                perTargetVisited,
                perTargetRecorded,
                accByItem,
                getRecipes,
                resolveItemInfo,
                includeSubRecipeMaterials);
        }

        var list = new List<ExpandedRecipeMaterial>(accByItem.Count);
        foreach (var acc in accByItem.Values)
        {
            if (leafMaterialsOnly && acc.IsIntermediateCraftable)
            {
                continue;
            }

            list.Add(new ExpandedRecipeMaterial
            {
                ItemId = acc.ItemId,
                DisplayName = string.IsNullOrEmpty(acc.Name) ? $"未知物品（编号 {acc.ItemId}）" : acc.Name,
                IconId = acc.IconId,
                IsDirectIngredient = acc.IsDirectIngredient,
                IsIntermediateCraftable = acc.IsIntermediateCraftable,
                MinDepth = acc.MinDepth,
                UsedByTargetCount = acc.UsedByTargetCount,
                SampleTargetNames = acc.SampleTargetNames,
            });
        }

        list.Sort(static (a, b) =>
        {
            var cmp = b.UsedByTargetCount.CompareTo(a.UsedByTargetCount);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.MinDepth.CompareTo(b.MinDepth);
            if (cmp != 0)
            {
                return cmp;
            }

            return StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        return list;
    }

    private static void Traverse(
        uint currentResultId,
        string rootTargetName,
        int depth,
        HashSet<uint> pathVisited,
        HashSet<uint> targetRecordedMaterials,
        Dictionary<uint, MutableMaterialAcc> accByItem,
        Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes,
        Func<uint, (string Name, uint IconId, bool IsCrystal)> resolveItemInfo,
        bool includeSubRecipeMaterials)
    {
        if (depth > MaxRecursionDepth)
        {
            return;
        }

        var recipes = getRecipes(currentResultId);
        if (recipes.Count == 0)
        {
            return;
        }

        foreach (var recipe in recipes)
        {
            foreach (var ing in recipe.Ingredients)
            {
                if (ing.ItemId == 0 || ing.Amount <= 0)
                {
                    continue;
                }

                var info = resolveItemInfo(ing.ItemId);
                if (info.IsCrystal)
                {
                    continue;
                }

                var subRecipes = getRecipes(ing.ItemId);
                var isIntermediate = subRecipes.Count > 0;

                if (!accByItem.TryGetValue(ing.ItemId, out var acc))
                {
                    acc = new MutableMaterialAcc(ing.ItemId, info.Name, info.IconId, isIntermediate);
                    accByItem[ing.ItemId] = acc;
                }

                if (depth == 1)
                {
                    acc.IsDirectIngredient = true;
                }

                if (depth < acc.MinDepth)
                {
                    acc.MinDepth = depth;
                }

                if (targetRecordedMaterials.Add(ing.ItemId))
                {
                    acc.UsedByTargetCount++;
                    if (acc.SampleTargetNames.Count < 4 && !string.IsNullOrWhiteSpace(rootTargetName))
                    {
                        acc.SampleTargetNames.Add(rootTargetName);
                    }
                }

                if (includeSubRecipeMaterials && isIntermediate && pathVisited.Add(ing.ItemId))
                {
                    try
                    {
                        Traverse(
                            ing.ItemId,
                            rootTargetName,
                            depth + 1,
                            pathVisited,
                            targetRecordedMaterials,
                            accByItem,
                            getRecipes,
                            resolveItemInfo,
                            includeSubRecipeMaterials);
                    }
                    finally
                    {
                        pathVisited.Remove(ing.ItemId);
                    }
                }
            }
        }
    }

    private sealed class MutableMaterialAcc
    {
        public MutableMaterialAcc(uint itemId, string name, uint iconId, bool isIntermediateCraftable)
        {
            this.ItemId = itemId;
            this.Name = name;
            this.IconId = iconId;
            this.IsIntermediateCraftable = isIntermediateCraftable;
            this.MinDepth = int.MaxValue;
        }

        public uint ItemId { get; }

        public string Name { get; }

        public uint IconId { get; }

        public bool IsIntermediateCraftable { get; }

        public bool IsDirectIngredient { get; set; }

        public int MinDepth { get; set; }

        public int UsedByTargetCount { get; set; }

        public List<string> SampleTargetNames { get; } = [];
    }
}
