using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace StockMate.Knowledge;

/// <summary>
/// 配方等级对应的 FF14 资料片阶段。
/// </summary>
public enum UsageExpansionBand
{
    None = 0,
    Arr2x = 2,
    Hw3x = 3,
    Sb4x = 4,
    Shb5x = 5,
    Ew6x = 6,
    Dt7x = 7,
}

/// <summary>
/// 单条去重后的“该材料可用于制作某成品”记录。
/// </summary>
public sealed record RecipeUsageEntry(
    uint ResultItemId,
    string ResultItemName,
    uint ResultIconId,
    int RecipeLevel,
    int Stars,
    int AmountRequired,
    string CraftJobSummary,
    bool RequiresMasterBook,
    bool IsExpert,
    bool IsQuestExclusive)
{
    public string FormatLevelTag()
    {
        var starsText = this.Stars > 0 ? $"★{this.Stars}" : string.Empty;
        return this.RecipeLevel > 0
            ? $"Lv.{this.RecipeLevel.ToString(CultureInfo.InvariantCulture)}{starsText}"
            : "等级未知";
    }

    public string FormatLine()
    {
        var tags = new List<string> { this.FormatLevelTag() };
        if (!string.IsNullOrEmpty(this.CraftJobSummary))
        {
            tags.Add(this.CraftJobSummary);
        }

        if (this.RequiresMasterBook)
        {
            tags.Add("秘籍");
        }

        if (this.IsExpert)
        {
            tags.Add("高难度");
        }

        if (this.IsQuestExclusive)
        {
            tags.Add("任务");
        }

        return $"[{string.Join(" · ", tags)}] {this.ResultItemName}（每次消耗 {this.AmountRequired} 个）";
    }
}

/// <summary>
/// 单个材料的反向制作用途摘要（直接成品 + 经由半成品的间接最高等级延伸）。
/// </summary>
public sealed class MaterialUsageSummary
{
    public static readonly MaterialUsageSummary Empty = new();

    public int DirectRecipeCount { get; init; }

    public int DirectMinLevel { get; init; }

    public int DirectMaxLevel { get; init; }

    public int DirectMaxStars { get; init; }

    public int TransitiveMaxLevel { get; init; }

    public int MasterBookUsageCount { get; init; }

    public int ExpertUsageCount { get; init; }

    public bool IsQuestOnlyUsage { get; init; }

    public IReadOnlyList<RecipeUsageEntry> Usages { get; init; } = [];

    public bool HasUsage => this.DirectRecipeCount > 0;

    public bool HasMasterOrExpertUsage => this.MasterBookUsageCount > 0 || this.ExpertUsageCount > 0;

    public UsageExpansionBand MaxExpansionBand => GetExpansionBand(this.DirectMaxLevel);

    public static UsageExpansionBand GetExpansionBand(int level) => level switch
    {
        <= 0 => UsageExpansionBand.None,
        <= 50 => UsageExpansionBand.Arr2x,
        <= 60 => UsageExpansionBand.Hw3x,
        <= 70 => UsageExpansionBand.Sb4x,
        <= 80 => UsageExpansionBand.Shb5x,
        <= 90 => UsageExpansionBand.Ew6x,
        _ => UsageExpansionBand.Dt7x,
    };

    public static string GetExpansionShortLabel(UsageExpansionBand band) => band switch
    {
        UsageExpansionBand.Arr2x => "2.x",
        UsageExpansionBand.Hw3x => "3.x",
        UsageExpansionBand.Sb4x => "4.x",
        UsageExpansionBand.Shb5x => "5.x",
        UsageExpansionBand.Ew6x => "6.x",
        UsageExpansionBand.Dt7x => "7.x",
        _ => "-",
    };

    public static string GetExpansionFullLabel(UsageExpansionBand band) => band switch
    {
        UsageExpansionBand.Arr2x => "2.x 重生之境",
        UsageExpansionBand.Hw3x => "3.x 苍穹之禁城",
        UsageExpansionBand.Sb4x => "4.x 红莲之狂潮",
        UsageExpansionBand.Shb5x => "5.x 暗影之逆焰",
        UsageExpansionBand.Ew6x => "6.x 晓月之终途",
        UsageExpansionBand.Dt7x => "7.x 金曦之遗辉",
        _ => "未知版本",
    };

    public string FormatCompactLabel()
    {
        if (!this.HasUsage)
        {
            return "暂无制作用途";
        }

        if (this.IsQuestOnlyUsage)
        {
            return $"任务配方（{this.DirectRecipeCount} 种）";
        }

        var levelPart = this.DirectMaxLevel > 0
            ? $"Lv.{this.DirectMaxLevel.ToString(CultureInfo.InvariantCulture)}"
            : "等级未知";
        var specialMark = this.ExpertUsageCount > 0
            ? " · 高难度"
            : this.MasterBookUsageCount > 0
                ? " · 秘籍"
                : string.Empty;
        var expPart = GetExpansionShortLabel(this.MaxExpansionBand);
        return $"{levelPart}{specialMark} · {expPart}（{this.DirectRecipeCount} 种）";
    }

    public string FormatUsageTooltip(int maxListed = 10, bool includeClickHint = true)
    {
        if (!this.HasUsage)
        {
            return "暂无制作配方使用该物品。";
        }

        var sb = new StringBuilder();
        var levelRange = this.DirectMinLevel > 0 && this.DirectMinLevel != this.DirectMaxLevel
            ? $"Lv.{this.DirectMinLevel}～Lv.{this.DirectMaxLevel}"
            : this.DirectMaxLevel > 0
                ? $"Lv.{this.DirectMaxLevel}"
                : "未知等级";
        var starsText = this.DirectMaxStars > 0 ? $"（最高★{this.DirectMaxStars}）" : string.Empty;
        var expText = this.DirectMaxLevel > 0 ? $"，最高等级配方所属版本：{GetExpansionFullLabel(this.MaxExpansionBand)}" : string.Empty;

        sb.Append("可制作 ")
            .Append(this.DirectRecipeCount)
            .Append(" 种成品（")
            .Append(levelRange)
            .Append(starsText)
            .Append(expText)
            .AppendLine("）");

        var extraTags = new List<string>();
        if (this.IsQuestOnlyUsage)
        {
            extraTags.Add("仅用于任务配方");
        }

        if (this.MasterBookUsageCount > 0)
        {
            extraTags.Add($"秘籍配方 {this.MasterBookUsageCount} 种");
        }

        if (this.ExpertUsageCount > 0)
        {
            extraTags.Add($"高难度配方 {this.ExpertUsageCount} 种");
        }

        if (this.TransitiveMaxLevel > this.DirectMaxLevel)
        {
            var transBand = GetExpansionShortLabel(GetExpansionBand(this.TransitiveMaxLevel));
            extraTags.Add($"制成半成品后，可用于最高 Lv.{this.TransitiveMaxLevel} 的配方（{transBand}）");
        }

        if (extraTags.Count > 0)
        {
            sb.Append("配方说明：").AppendLine(string.Join("；", extraTags));
        }

        sb.AppendLine("成品示例（按配方等级从高到低排列）：");
        var limit = Math.Min(maxListed, this.Usages.Count);
        for (var i = 0; i < limit; i++)
        {
            sb.Append("• ").AppendLine(this.Usages[i].FormatLine());
        }

        if (this.Usages.Count > limit)
        {
            sb.Append("• 另有 ").Append(this.Usages.Count - limit).AppendLine(" 种成品");
        }

        if (includeClickHint)
        {
            sb.Append("点击“用途 / 版本”列查看全部配方。");
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// 传入 MaterialUsageIndexBuilder 构建反向用途索引的单条原始配方原料记录。
/// </summary>
public readonly record struct RawRecipeUsageRecord(
    uint IngredientItemId,
    uint ResultItemId,
    string ResultItemName,
    uint ResultIconId,
    int RecipeLevel,
    int Stars,
    int AmountRequired,
    string CraftJobName,
    bool RequiresMasterBook,
    bool IsExpert,
    bool IsQuestExclusive);

/// <summary>
/// 纯 C# 反向用途索引构建器：按成品去重、汇总最高用途等级，并做防环路半成品延伸最高等级计算。
/// </summary>
public static class MaterialUsageIndexBuilder
{
    private const int MaxTransitiveDepth = 8;

    public static Dictionary<uint, MaterialUsageSummary> Build(IEnumerable<RawRecipeUsageRecord> records)
    {
        var groupedByIngredient = new Dictionary<uint, Dictionary<uint, MutableResultUsage>>();

        foreach (var rec in records)
        {
            if (rec.IngredientItemId == 0 || rec.ResultItemId == 0 || rec.AmountRequired <= 0)
            {
                continue;
            }

            if (!groupedByIngredient.TryGetValue(rec.IngredientItemId, out var byResult))
            {
                byResult = [];
                groupedByIngredient[rec.IngredientItemId] = byResult;
            }

            if (!byResult.TryGetValue(rec.ResultItemId, out var acc))
            {
                acc = new MutableResultUsage(rec.ResultItemId, rec.ResultItemName, rec.ResultIconId);
                byResult[rec.ResultItemId] = acc;
            }

            acc.Merge(rec);
        }

        // 先为每个原料整理去重且排序后的直接用途列表与直达最高等级。
        var directEntriesByIngredient = new Dictionary<uint, List<RecipeUsageEntry>>(groupedByIngredient.Count);
        var directMaxLevelByIngredient = new Dictionary<uint, int>(groupedByIngredient.Count);

        foreach (var (ingredientId, byResult) in groupedByIngredient)
        {
            var entries = byResult.Values
                .Select(static acc => acc.ToEntry())
                .OrderByDescending(static e => !e.IsQuestExclusive)
                .ThenByDescending(static e => e.RecipeLevel)
                .ThenByDescending(static e => e.Stars)
                .ThenByDescending(static e => e.IsExpert)
                .ThenByDescending(static e => e.RequiresMasterBook)
                .ThenBy(static e => e.ResultItemName, StringComparer.CurrentCulture)
                .ThenBy(static e => e.ResultItemId)
                .ToList();

            directEntriesByIngredient[ingredientId] = entries;

            var hasNonQuest = entries.Any(static e => !e.IsQuestExclusive);
            var maxLv = 0;
            foreach (var entry in entries)
            {
                if (hasNonQuest && entry.IsQuestExclusive)
                {
                    continue;
                }

                if (entry.RecipeLevel > maxLv)
                {
                    maxLv = entry.RecipeLevel;
                }
            }

            directMaxLevelByIngredient[ingredientId] = maxLv;
        }

        // 计算经由非任务半成品可延伸达到的最高等级（带环路和深度保护）。
        var transitiveCache = new Dictionary<uint, int>(directEntriesByIngredient.Count);
        int ComputeTransitiveMax(uint itemId, HashSet<uint> visiting, int depth)
        {
            if (transitiveCache.TryGetValue(itemId, out var cached))
            {
                return cached;
            }

            if (!directEntriesByIngredient.TryGetValue(itemId, out var entries) || entries.Count == 0)
            {
                return 0;
            }

            var best = directMaxLevelByIngredient.TryGetValue(itemId, out var directLv) ? directLv : 0;
            if (depth >= MaxTransitiveDepth || !visiting.Add(itemId))
            {
                return best;
            }

            try
            {
                foreach (var entry in entries)
                {
                    if (entry.IsQuestExclusive)
                    {
                        continue;
                    }

                    var downstream = ComputeTransitiveMax(entry.ResultItemId, visiting, depth + 1);
                    if (downstream > best)
                    {
                        best = downstream;
                    }
                }
            }
            finally
            {
                visiting.Remove(itemId);
            }

            if (visiting.Count == 0)
            {
                transitiveCache[itemId] = best;
            }

            return best;
        }

        var result = new Dictionary<uint, MaterialUsageSummary>(directEntriesByIngredient.Count);
        var visitingSet = new HashSet<uint>();
        foreach (var (ingredientId, entries) in directEntriesByIngredient)
        {
            var hasNonQuest = entries.Any(static e => !e.IsQuestExclusive);
            var minLv = int.MaxValue;
            var maxLv = 0;
            var maxStarsAtMaxLv = 0;
            var masterCount = 0;
            var expertCount = 0;

            foreach (var entry in entries)
            {
                if (entry.RequiresMasterBook)
                {
                    masterCount++;
                }

                if (entry.IsExpert)
                {
                    expertCount++;
                }

                if (hasNonQuest && entry.IsQuestExclusive)
                {
                    continue;
                }

                if (entry.RecipeLevel > 0 && entry.RecipeLevel < minLv)
                {
                    minLv = entry.RecipeLevel;
                }

                if (entry.RecipeLevel > maxLv)
                {
                    maxLv = entry.RecipeLevel;
                    maxStarsAtMaxLv = entry.Stars;
                }
                else if (entry.RecipeLevel == maxLv && entry.Stars > maxStarsAtMaxLv)
                {
                    maxStarsAtMaxLv = entry.Stars;
                }
            }

            var transitiveMax = ComputeTransitiveMax(ingredientId, visitingSet, 0);

            result[ingredientId] = new MaterialUsageSummary
            {
                DirectRecipeCount = entries.Count,
                DirectMinLevel = minLv == int.MaxValue ? 0 : minLv,
                DirectMaxLevel = maxLv,
                DirectMaxStars = maxStarsAtMaxLv,
                TransitiveMaxLevel = Math.Max(maxLv, transitiveMax),
                MasterBookUsageCount = masterCount,
                ExpertUsageCount = expertCount,
                IsQuestOnlyUsage = !hasNonQuest && entries.Count > 0,
                Usages = entries,
            };
        }

        return result;
    }

    private sealed class MutableResultUsage
    {
        private readonly uint resultItemId;
        private readonly List<string> craftJobs = [];
        private readonly HashSet<string> seenJobs = new(StringComparer.Ordinal);
        private string resultItemName;
        private uint resultIconId;
        private int recipeLevel;
        private int stars;
        private int amountRequired;
        private bool requiresMasterBook;
        private bool isExpert;
        private bool allQuestExclusive = true;

        public MutableResultUsage(uint resultItemId, string resultItemName, uint resultIconId)
        {
            this.resultItemId = resultItemId;
            this.resultItemName = resultItemName;
            this.resultIconId = resultIconId;
        }

        public void Merge(RawRecipeUsageRecord rec)
        {
            if (string.IsNullOrEmpty(this.resultItemName) && !string.IsNullOrEmpty(rec.ResultItemName))
            {
                this.resultItemName = rec.ResultItemName;
            }

            if (this.resultIconId == 0 && rec.ResultIconId != 0)
            {
                this.resultIconId = rec.ResultIconId;
            }

            if (rec.RecipeLevel > this.recipeLevel)
            {
                this.recipeLevel = rec.RecipeLevel;
                this.stars = rec.Stars;
            }
            else if (rec.RecipeLevel == this.recipeLevel && rec.Stars > this.stars)
            {
                this.stars = rec.Stars;
            }

            if (rec.AmountRequired > this.amountRequired)
            {
                this.amountRequired = rec.AmountRequired;
            }

            this.requiresMasterBook |= rec.RequiresMasterBook;
            this.isExpert |= rec.IsExpert;
            this.allQuestExclusive &= rec.IsQuestExclusive;

            if (!string.IsNullOrWhiteSpace(rec.CraftJobName) && this.seenJobs.Add(rec.CraftJobName))
            {
                this.craftJobs.Add(rec.CraftJobName);
            }
        }

        public RecipeUsageEntry ToEntry()
        {
            var displayName = string.IsNullOrEmpty(this.resultItemName)
                ? $"未知物品（编号 {this.resultItemId}）"
                : this.resultItemName;
            var jobSummary = this.craftJobs.Count <= 2
                ? string.Join("、", this.craftJobs)
                : $"{this.craftJobs[0]}、{this.craftJobs[1]}等 {this.craftJobs.Count} 个职业";

            return new RecipeUsageEntry(
                this.resultItemId,
                displayName,
                this.resultIconId,
                this.recipeLevel,
                this.stars,
                this.amountRequired,
                jobSummary,
                this.requiresMasterBook,
                this.isExpert,
                this.allQuestExclusive);
        }
    }
}
