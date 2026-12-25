using System;
using System.Collections.Generic;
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
    public uint NpcGilPurchaseMaxUnitPrice { get; init; } = RulePolicy.DefaultNpcGilPurchaseMaxUnitPrice;

    private static string FormatSources(VerdictResult result) =>
        string.Join("、", result.EasiestSources.Select(type =>
            type == AcquisitionSourceType.NpcGilPurchase && result.IsExpensiveNpcPurchase
                ? "高价金币购买" : RulePolicy.GetShortName(type)));

    public string FormatCompactVerdictLabel(ItemKnowledgeProfile profile)
    {
        if (profile.SpecialWeapon is { } specialWeapon)
        {
            return specialWeapon.FormatShortTag();
        }

        var baseText = this.Verdict.FormatBaseLabel(compact: true);
        if (this.ResolvedViaSubRecipe)
        {
            baseText += " · 制作";
        }

        var directTag = this.Verdict.Verdict switch
        {
            _ when this.Verdict.EasiestSources.Count > 0 => FormatSources(this.Verdict),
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

        if (profile.LowestNpcBuyPrice is uint price)
        {
            var comparison = price > this.NpcGilPurchaseMaxUnitPrice ? "超过" : "未超过";
            sb.Append($"NPC 购买单价 {price} 金币，{comparison}平价上限 {this.NpcGilPurchaseMaxUnitPrice} 金币");
            sb.AppendLine(profile.LowestNpcBuyPriceHasGate ? "，最低价商店均需解锁。" : "。");
        }
        else if (profile.DistinctSources.Contains(AcquisitionSourceType.NpcGilPurchase))
        {
            sb.AppendLine("NPC 购买单价未知，未计入获取难度。");
        }

        sb.Append("直接获取：").Append(this.DirectVerdict.FormatBaseLabel());
        if (this.DirectVerdict.EasiestSources.Count > 0)
        {
            sb.Append(" · ").Append(FormatSources(this.DirectVerdict));
        }

        sb.AppendLine();
        if (this.ChosenRecipe is { } recipe)
        {
            sb.Append("制作获取：").AppendLine(recipe.RecipeVerdict.FormatBaseLabel());
            sb.Append(recipe.RecipeVerdict.DifficultyScore.HasValue ? "最难获取的原料：" : "待确认的原料：")
                .AppendLine(string.Join("、", recipe.BottleneckNames));
        }
        else if (profile.IsUnobtainable)
        {
            sb.AppendLine("当前版本暂时无法获取。");
        }
        else if (!string.IsNullOrEmpty(profile.PrimaryGreyHintTag))
        {
            sb.Append("已知来源：").AppendLine(profile.PrimaryGreyHintTag);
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
            sb.Append(this.ResolvedViaSubRecipe ? "推荐配方" : "备选配方").Append(bookNote).AppendLine("：");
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

        var sources = FormatSources(eval.Verdict);
        return sources.Length == 0 ? label : $"{label} [{sources}]";
    }
}
