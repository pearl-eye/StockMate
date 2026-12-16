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
        var baseText = this.Verdict.Verdict switch
        {
            RuleVerdict.LowDifficulty => "可精简",
            RuleVerdict.HighDifficulty => this.Verdict.DifficultyScore.HasValue
                ? $"建议保留（{this.Verdict.DifficultyScore.Value.ToString("0.##", CultureInfo.InvariantCulture)}）"
                : "建议保留",
            _ => "待人工确认",
        };

        if (this.ResolvedViaSubRecipe)
        {
            var subTag = this.Verdict.Verdict switch
            {
                RuleVerdict.LowDifficulty => "子配方易得",
                RuleVerdict.HighDifficulty when this.Verdict.EasiestHighSources.Count > 0 =>
                    $"子配方·{RulePolicy.GetShortName(this.Verdict.EasiestHighSources[0])}",
                RuleVerdict.HighDifficulty => "子配方高难",
                _ => "子配方待确认",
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
                "绝版物品",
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

        if (!profile.IsMaterialInScope && !string.IsNullOrEmpty(profile.ExclusionReason))
        {
            sb.Append("材料范围：非制作材料（").Append(profile.ExclusionReason).AppendLine("）");
        }
        else if (profile.IsCraftable)
        {
            sb.AppendLine("材料范围：制作配方原料（可制作半成品）");
        }
        else
        {
            sb.AppendLine("材料范围：制作配方原料");
        }

        if (this.ResolvedViaSubRecipe && this.ChosenRecipe is not null)
        {
            switch (this.Verdict.Verdict)
            {
                case RuleVerdict.LowDifficulty:
                    sb.AppendLine("判定依据：递归查询子配方后，全部底层原料均可低难度获取。");
                    break;

                case RuleVerdict.HighDifficulty:
                    var scoreText = this.Verdict.DifficultyScore?.ToString("0.##", CultureInfo.InvariantCulture) ?? "1";
                    var bottleneck = this.ChosenRecipe.BottleneckNames.Count > 0
                        ? string.Join("、", this.ChosenRecipe.BottleneckNames)
                        : string.Join("、", this.Verdict.EasiestHighSources.Select(RulePolicy.GetDisplayName));
                    sb.Append("判定依据：递归子配方判定为高难度（难度分 ").Append(scoreText)
                        .Append("，瓶颈原料：").Append(bottleneck).AppendLine("）");
                    break;

                default:
                    var pendingNames = this.ChosenRecipe.BottleneckNames.Count > 0
                        ? string.Join("、", this.ChosenRecipe.BottleneckNames)
                        : "未知原料";
                    sb.Append("判定依据：子配方含待人工确认原料（").Append(pendingNames).AppendLine("），保守归入待人工确认。");
                    break;
            }
        }
        else
        {
            switch (this.Verdict.Verdict)
            {
                case RuleVerdict.LowDifficulty:
                    sb.Append("判定依据：命中低难度捷径 -> ")
                        .AppendLine(string.Join("、", this.Verdict.LowShortcutHits.Select(RulePolicy.GetDisplayName)));
                    break;

                case RuleVerdict.HighDifficulty:
                    var scoreText = this.Verdict.DifficultyScore?.ToString("0.##", CultureInfo.InvariantCulture) ?? "1";
                    var easiest = string.Join("、", this.Verdict.EasiestHighSources.Select(RulePolicy.GetDisplayName));
                    sb.Append("判定依据：高难度加权（难度分 ").Append(scoreText).Append("，最易路线：").Append(easiest).AppendLine("）");
                    break;

                default:
                    if (profile.IsUnobtainable)
                    {
                        sb.AppendLine("判定依据：索引标记为【绝版 / 暂不可获取】物品，归入待人工确认，请谨慎保留。");
                    }
                    else if (profile.DistinctSources.Count > 0)
                    {
                        sb.AppendLine("判定依据：已识别获取来源但当前未启用（待配置或权重为 0），归入待人工确认。");
                    }
                    else if (!string.IsNullOrEmpty(profile.PrimaryGreyHintTag))
                    {
                        sb.Append("判定依据：来源属于灰色补充范围（").Append(profile.PrimaryGreyHintTag).AppendLine("），归入待人工确认。");
                    }
                    else
                    {
                        sb.AppendLine("判定依据：未命中已接入来源索引（可能来自任务、成就、活动限定或版本新增渠道，待人工确认）。");
                    }

                    break;
            }
        }

        if (profile.Evidences.Count > 0)
        {
            sb.AppendLine("直接来源证据：");
            const int maxLines = 10;
            var shown = 0;
            foreach (var ev in profile.Evidences)
            {
                if (shown >= maxLines)
                {
                    sb.Append("• ……另有 ").Append(profile.Evidences.Count - shown).AppendLine(" 条直接来源证据");
                    break;
                }

                sb.Append("• ").AppendLine(ev.FormatLine());
                shown++;
            }
        }

        if (profile.SupplementalNotes.Count > 0)
        {
            sb.AppendLine("补充来源与备注：");
            foreach (var note in profile.SupplementalNotes.Take(5))
            {
                sb.Append("• ").AppendLine(note);
            }
        }

        if (this.ChosenRecipe is not null)
        {
            var bookNote = this.ChosenRecipe.Recipe.RequiresMasterBook ? "（秘籍配方）" : string.Empty;
            sb.Append("子配方展开").Append(bookNote).AppendLine("（已排除水晶，采纳最易配方）：");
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
                sb.AppendLine("   ……（子配方较深，已省略其余分支）");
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
                .Append(" -> ")
                .AppendLine(verdictSummary);

            if (ing.Evaluation.ResolvedViaSubRecipe && ing.Evaluation.ChosenRecipe is not null && lineBudget > 0)
            {
                AppendRecipeTree(sb, ing.Evaluation.ChosenRecipe, childIndent, ref lineBudget);
            }
        }
    }

    private static string FormatIngredientBrief(ItemEvaluationResult eval)
    {
        var label = eval.Verdict.Verdict switch
        {
            RuleVerdict.LowDifficulty => "可精简",
            RuleVerdict.HighDifficulty => eval.Verdict.DifficultyScore.HasValue
                ? $"建议保留（{eval.Verdict.DifficultyScore.Value.ToString("0.##", CultureInfo.InvariantCulture)}）"
                : "建议保留",
            _ => "待人工确认",
        };

        if (eval.HitCycleOrDepthLimit)
        {
            return $"{label}（循环配方保护）";
        }

        if (eval.ResolvedViaSubRecipe)
        {
            return $"{label}（子配方）";
        }

        if (eval.Verdict.Verdict == RuleVerdict.LowDifficulty && eval.Verdict.LowShortcutHits.Count > 0)
        {
            return $"{label} [{string.Join("/", eval.Verdict.LowShortcutHits.Select(RulePolicy.GetShortName))}]";
        }

        if (eval.Verdict.Verdict == RuleVerdict.HighDifficulty && eval.Verdict.EasiestHighSources.Count > 0)
        {
            return $"{label} [{string.Join("/", eval.Verdict.EasiestHighSources.Select(RulePolicy.GetShortName))}]";
        }

        return $"{label}（未命中已启用来源）";
    }
}
