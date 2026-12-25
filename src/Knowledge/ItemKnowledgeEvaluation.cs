using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed record RecipeIngredientEntry(uint ItemId, int Amount);

public sealed record CraftingRecipeInfo(
    uint RecipeId,
    uint ResultItemId,
    int AmountResult,
    bool RequiresMasterBook,
    IReadOnlyList<RecipeIngredientEntry> Ingredients);

public sealed record EvaluatedIngredientNode(
    uint ItemId,
    string ItemName,
    int Amount,
    ItemEvaluationResult Evaluation);

public sealed record EvaluatedRecipeBreakdown(
    CraftingRecipeInfo Recipe,
    VerdictResult RecipeVerdict,
    IReadOnlyList<EvaluatedIngredientNode> Ingredients,
    IReadOnlyList<string> BottleneckNames);

/// <summary>
/// 物品结合“直接来源”与“递归子配方”后的最终判定结果。
/// </summary>
public sealed record ItemEvaluationResult(
    VerdictResult Verdict,
    bool ResolvedViaSubRecipe,
    VerdictResult DirectVerdict,
    EvaluatedRecipeBreakdown? ChosenRecipe,
    bool HitCycleOrDepthLimit)
{
    public string FormatCompactVerdictLabel(ItemKnowledgeProfile profile)
    {
        if (profile.SpecialWeapon is { } specialWeapon)
        {
            return specialWeapon.FormatShortTag();
        }

        var baseText = this.Verdict.FormatBaseLabel();

        if (this.ResolvedViaSubRecipe)
        {
            var subTag = this.Verdict.Verdict switch
            {
                RuleVerdict.LowDifficulty => "原料容易获取",
                RuleVerdict.HighDifficulty when this.Verdict.EasiestHighSources.Count > 0 =>
                    $"原料来源：{RulePolicy.GetShortName(this.Verdict.EasiestHighSources[0])}",
                RuleVerdict.HighDifficulty => "原料较难获取",
                _ => "原料来源待确认",
            };
            return $"{baseText} · {subTag}";
        }

        var directTag = this.Verdict.Verdict switch
        {
            RuleVerdict.LowDifficulty when this.Verdict.LowShortcutHits.Count > 0 =>
                RulePolicy.GetShortName(this.Verdict.LowShortcutHits[0]),
            RuleVerdict.HighDifficulty when this.Verdict.EasiestHighSources.Count > 0 =>
                RulePolicy.GetShortName(this.Verdict.EasiestHighSources[0]),
            RuleVerdict.PendingReview when profile.IsUnobtainable =>
                "暂时无法获取",
            RuleVerdict.PendingReview when profile.Evidences.Count > 0 =>
                RulePolicy.GetShortName(profile.Evidences[0].SourceType),
            RuleVerdict.PendingReview when !string.IsNullOrEmpty(profile.PrimaryGreyHintTag) =>
                profile.PrimaryGreyHintTag,
            RuleVerdict.PendingReview when !profile.IsMaterialInScope && !string.IsNullOrEmpty(profile.ExclusionReason) =>
                profile.ExclusionReason,
            RuleVerdict.PendingReview when profile.IsCraftable && profile.Evidences.Count == 0 =>
                "半成品",
            _ => string.Empty,
        };

        return string.IsNullOrEmpty(directTag) ? baseText : $"{baseText} · {directTag}";
    }

    public string FormatDetailedTooltip(ItemKnowledgeProfile profile, string rootItemName)
    {
        var sb = new StringBuilder();

        if (profile.SpecialWeapon is { } specialWeapon)
        {
            sb.Append("特殊武器分类：").AppendLine(specialWeapon.FormatFullClassification());
            sb.AppendLine("特殊武器默认建议保留。");
        }

        if (!profile.IsMaterialInScope && !string.IsNullOrEmpty(profile.ExclusionReason))
        {
            sb.Append("物品类别：").AppendLine(profile.ExclusionReason);
        }
        else if (profile.IsCraftable)
        {
            sb.AppendLine("物品类别：可制作的半成品");
        }
        else
        {
            sb.AppendLine("物品类别：制作原料");
        }

        if (this.ResolvedViaSubRecipe && this.ChosenRecipe is not null)
        {
            switch (this.Verdict.Verdict)
            {
                case RuleVerdict.LowDifficulty:
                    sb.AppendLine("制作所需的原料都容易获取。");
                    break;

                case RuleVerdict.HighDifficulty:
                    var scoreText = this.Verdict.DifficultyScore?.ToString("0.##", CultureInfo.InvariantCulture) ?? "1";
                    var bottleneck = this.ChosenRecipe.BottleneckNames.Count > 0
                        ? string.Join("、", this.ChosenRecipe.BottleneckNames)
                        : string.Join("、", this.Verdict.EasiestHighSources.Select(RulePolicy.GetDisplayName));
                    sb.Append("原料获取难度：").Append(scoreText)
                        .Append("，主要难点：").Append(bottleneck).AppendLine("。");
                    break;

                default:
                    var pendingNames = this.ChosenRecipe.BottleneckNames.Count > 0
                        ? string.Join("、", this.ChosenRecipe.BottleneckNames)
                        : "未知原料";
                    sb.Append("以下原料的获取方式待确认：").Append(pendingNames).AppendLine("。");
                    break;
            }
        }
        else
        {
            switch (this.Verdict.Verdict)
            {
                case RuleVerdict.LowDifficulty:
                    sb.Append("容易获取的渠道：")
                        .AppendLine(string.Join("、", this.Verdict.LowShortcutHits.Select(RulePolicy.GetDisplayName)));
                    break;

                case RuleVerdict.HighDifficulty:
                    var scoreText = this.Verdict.DifficultyScore?.ToString("0.##", CultureInfo.InvariantCulture) ?? "1";
                    var easiest = string.Join("、", this.Verdict.EasiestHighSources.Select(RulePolicy.GetDisplayName));
                    sb.Append("获取难度：").Append(scoreText).Append("，最容易的获取方式：").Append(easiest).AppendLine("。");
                    break;

                default:
                    if (profile.IsUnobtainable)
                    {
                        sb.AppendLine("当前版本暂时无法获取。");
                    }
                    else if (profile.DistinctSources.Count > 0)
                    {
                        sb.AppendLine("这些获取渠道的难度规则尚未启用。");
                    }
                    else if (!string.IsNullOrEmpty(profile.PrimaryGreyHintTag))
                    {
                        sb.Append("已知来源：").Append(profile.PrimaryGreyHintTag).AppendLine("。");
                    }
                    else
                    {
                        sb.AppendLine("暂未记录获取渠道。");
                    }

                    break;
            }
        }

        if (profile.Evidences.Count > 0)
        {
            sb.AppendLine("获取渠道：");
            const int maxLines = 10;
            var shown = 0;
            foreach (var ev in profile.Evidences)
            {
                if (shown >= maxLines)
                {
                    sb.Append("• 另有 ").Append(profile.Evidences.Count - shown).AppendLine(" 条获取记录");
                    break;
                }

                sb.Append("• ").AppendLine(ev.FormatLine());
                shown++;
            }
        }

        if (profile.SupplementalNotes.Count > 0)
        {
            sb.AppendLine("补充说明：");
            foreach (var note in profile.SupplementalNotes.Take(5))
            {
                sb.Append("• ").AppendLine(note);
            }
        }

        if (this.ChosenRecipe is not null)
        {
            var bookNote = this.ChosenRecipe.Recipe.RequiresMasterBook ? "（秘籍配方）" : string.Empty;
            sb.Append("推荐配方").Append(bookNote).AppendLine("：");
            sb.Append("└─ ").Append(rootItemName);
            if (this.ChosenRecipe.Recipe.AmountResult > 1)
            {
                sb.Append(" ×").Append(this.ChosenRecipe.Recipe.AmountResult);
            }

            sb.AppendLine();
            var lineBudget = 16;
            AppendRecipeTree(sb, this.ChosenRecipe, "   ", ref lineBudget);
            if (lineBudget <= 0)
            {
                sb.AppendLine("   ……");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendRecipeTree(
        StringBuilder sb,
        EvaluatedRecipeBreakdown breakdown,
        string indent,
        ref int lineBudget)
    {
        for (var i = 0; i < breakdown.Ingredients.Count; i++)
        {
            if (lineBudget <= 0)
            {
                return;
            }

            lineBudget--;
            var ing = breakdown.Ingredients[i];
            var isLast = i == breakdown.Ingredients.Count - 1;
            var branch = isLast ? "└─ " : "├─ ";
            var childIndent = indent + (isLast ? "   " : "│  ");

            var verdictSummary = FormatIngredientBrief(ing.Evaluation);
            sb.Append(indent)
                .Append(branch)
                .Append(ing.ItemName)
                .Append(" ×")
                .Append(ing.Amount)
                .Append(" · ")
                .AppendLine(verdictSummary);

            if (ing.Evaluation.ResolvedViaSubRecipe && ing.Evaluation.ChosenRecipe is not null && lineBudget > 0)
            {
                AppendRecipeTree(sb, ing.Evaluation.ChosenRecipe, childIndent, ref lineBudget);
            }
        }
    }

    private static string FormatIngredientBrief(ItemEvaluationResult eval)
    {
        var label = eval.Verdict.FormatBaseLabel();

        if (eval.HitCycleOrDepthLimit)
        {
            return label;
        }

        if (eval.ResolvedViaSubRecipe)
        {
            return $"{label}（制作获得）";
        }

        if (eval.Verdict.Verdict == RuleVerdict.LowDifficulty && eval.Verdict.LowShortcutHits.Count > 0)
        {
            return $"{label} [{string.Join("/", eval.Verdict.LowShortcutHits.Select(RulePolicy.GetShortName))}]";
        }

        if (eval.Verdict.Verdict == RuleVerdict.HighDifficulty && eval.Verdict.EasiestHighSources.Count > 0)
        {
            return $"{label} [{string.Join("/", eval.Verdict.EasiestHighSources.Select(RulePolicy.GetShortName))}]";
        }

        return label;
    }
}
