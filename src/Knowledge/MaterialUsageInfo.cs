using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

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

    private string? compactLabel;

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

    public string FormatCompactLabel() => this.compactLabel ??= this.BuildCompactLabel();

    private string BuildCompactLabel()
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

    public static Dictionary<uint, MaterialUsageSummary> Build(
        IEnumerable<RawRecipeUsageRecord> records,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var groupedByIngredient = new Dictionary<uint, Dictionary<uint, MutableResultUsage>>();

        foreach (var rec in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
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

        var directEntries = new Dictionary<uint, RecipeUsageEntry[]>(groupedByIngredient.Count);
        foreach (var (ingredientId, byResult) in groupedByIngredient)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entries = new RecipeUsageEntry[byResult.Count];
            var index = 0;
            foreach (var usage in byResult.Values)
            {
                entries[index++] = usage.ToEntry();
            }

            Array.Sort(entries, CompareUsages);
            directEntries.Add(ingredientId, entries);
        }

        var transitive = ComputeTransitiveLevels(directEntries, cancellationToken);
        var result = new Dictionary<uint, MaterialUsageSummary>(directEntries.Count);
        foreach (var (ingredientId, entries) in directEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasNonQuest = !entries[0].IsQuestExclusive;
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

            result[ingredientId] = new MaterialUsageSummary
            {
                DirectRecipeCount = entries.Length,
                DirectMinLevel = minLv == int.MaxValue ? 0 : minLv,
                DirectMaxLevel = maxLv,
                DirectMaxStars = maxStarsAtMaxLv,
                TransitiveMaxLevel = transitive[ingredientId],
                MasterBookUsageCount = masterCount,
                ExpertUsageCount = expertCount,
                IsQuestOnlyUsage = !hasNonQuest,
                Usages = entries,
            };
        }

        return result;
    }

    private static int CompareUsages(RecipeUsageEntry left, RecipeUsageEntry right)
    {
        var order = left.IsQuestExclusive.CompareTo(right.IsQuestExclusive);
        if (order == 0) order = right.RecipeLevel.CompareTo(left.RecipeLevel);
        if (order == 0) order = right.Stars.CompareTo(left.Stars);
        if (order == 0) order = right.IsExpert.CompareTo(left.IsExpert);
        if (order == 0) order = right.RequiresMasterBook.CompareTo(left.RequiresMasterBook);
        if (order == 0) order = StringComparer.CurrentCulture.Compare(left.ResultItemName, right.ResultItemName);
        return order != 0 ? order : left.ResultItemId.CompareTo(right.ResultItemId);
    }

    private static Dictionary<uint, int> ComputeTransitiveLevels(
        Dictionary<uint, RecipeUsageEntry[]> direct,
        CancellationToken cancellationToken)
    {
        var levels = new Dictionary<uint, int>(direct.Count);
        var links = new List<(uint Ingredient, uint Result)>();
        foreach (var (id, entries) in direct)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 非任务用途优先，同组按等级降序排序，首条就是直接用途的最高等级。
            levels.Add(id, entries[0].RecipeLevel);
            foreach (var entry in entries)
            {
                if (!entry.IsQuestExclusive
                    && direct.TryGetValue(entry.ResultItemId, out var productEntries)
                    && !productEntries[0].IsQuestExclusive)
                {
                    links.Add((id, entry.ResultItemId));
                }
            }
        }

        // 每轮只读取上一层的结果。环路不会增加最高等级，共享半成品也严格遵守同一深度上限。
        var next = new Dictionary<uint, int>(direct.Count);
        for (var depth = 0; depth < MaxTransitiveDepth; depth++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            next.Clear();
            foreach (var (ingredient, product) in links)
            {
                var level = levels[product];
                if (level > levels[ingredient] && (!next.TryGetValue(ingredient, out var best) || level > best))
                {
                    next[ingredient] = level;
                }
            }

            if (next.Count == 0)
            {
                break;
            }

            foreach (var (id, level) in next)
            {
                levels[id] = level;
            }
        }

        return levels;
    }

    private sealed class MutableResultUsage
    {
        private readonly uint resultItemId;
        private string? firstJob;
        private List<string>? moreJobs;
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

            if (string.IsNullOrWhiteSpace(rec.CraftJobName) || this.firstJob == rec.CraftJobName)
            {
                return;
            }

            if (this.firstJob is null)
            {
                this.firstJob = rec.CraftJobName;
            }
            else if (this.moreJobs is null || !this.moreJobs.Contains(rec.CraftJobName))
            {
                (this.moreJobs ??= []).Add(rec.CraftJobName);
            }
        }

        public RecipeUsageEntry ToEntry()
        {
            var displayName = string.IsNullOrEmpty(this.resultItemName)
                ? $"未知物品（编号 {this.resultItemId}）"
                : this.resultItemName;
            var jobSummary = this.moreJobs switch
            {
                null => this.firstJob ?? string.Empty,
                { Count: 1 } => $"{this.firstJob}、{this.moreJobs[0]}",
                _ => $"{this.firstJob}、{this.moreJobs[0]}等 {this.moreJobs.Count + 1} 个职业",
            };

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
