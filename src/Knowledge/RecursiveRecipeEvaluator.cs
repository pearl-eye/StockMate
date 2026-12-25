using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Rules;

namespace StockMate.Knowledge;

/// <summary>
/// 以最难获取的原料为配方评分，在直接获取和各个配方之间选择最低有效分数。
/// </summary>
public sealed class RecursiveRecipeEvaluator
{
    public const int DefaultMaxDepth = 8;

    private readonly Func<uint, IReadOnlyList<AcquisitionSourceType>> getDirectSources;
    private readonly Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes;
    private readonly Func<uint, string> getItemName;
    private readonly int maxDepth;
    private readonly Func<uint, uint?>? getLowestNpcBuyPrice;
    private RulePolicy? cachedPolicy;

    private int cachedPolicyRevision = -1;
    private readonly Dictionary<(uint ItemId, int Depth), ItemEvaluationResult> memo = [];

    public RecursiveRecipeEvaluator(
        Func<uint, IReadOnlyList<AcquisitionSourceType>> getDirectSources,
        Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes,
        Func<uint, string> getItemName,
        int maxDepth = DefaultMaxDepth,
        Func<uint, uint?>? getLowestNpcBuyPrice = null)
    {
        this.getDirectSources = getDirectSources;
        this.getRecipes = getRecipes;
        this.getItemName = getItemName;
        this.getLowestNpcBuyPrice = getLowestNpcBuyPrice;
        this.maxDepth = Math.Max(1, maxDepth);
    }

    public ItemEvaluationResult Evaluate(uint itemId, RulePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (this.cachedPolicy != policy || this.cachedPolicyRevision != policy.Revision)
        {
            this.memo.Clear();
            this.cachedPolicy = policy;
            this.cachedPolicyRevision = policy.Revision;
        }

        return this.EvaluateInternal(itemId, policy, [], depth: 0);
    }

    private ItemEvaluationResult EvaluateInternal(
        uint itemId,
        RulePolicy policy,
        HashSet<uint> visiting,
        int depth)
    {
        var key = (itemId, depth);
        if (this.memo.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var result = this.EvaluateRoutes(itemId, policy, visiting, depth);
        result = result with { NpcGilPurchaseMaxUnitPrice = policy.NpcGilPurchaseMaxUnitPrice };
        if (!result.HitCycleOrDepthLimit)
        {
            this.memo[key] = result;
        }

        return result;
    }

    private ItemEvaluationResult EvaluateRoutes(
        uint itemId,
        RulePolicy policy,
        HashSet<uint> visiting,
        int depth)
    {
        var directSources = this.getDirectSources(itemId);
        var directVerdict = this.getLowestNpcBuyPrice is null
            ? policy.Evaluate(directSources)
            : policy.Evaluate(directSources, this.getLowestNpcBuyPrice(itemId));

        var recipes = this.getRecipes(itemId);
        if (recipes.Count == 0)
        {
            return new ItemEvaluationResult(directVerdict, false, directVerdict, null, false);
        }

        if (depth >= this.maxDepth || !visiting.Add(itemId))
        {
            return new ItemEvaluationResult(directVerdict, false, directVerdict, null, HitCycleOrDepthLimit: true);
        }

        EvaluatedRecipeBreakdown? bestRecipe = null;
        var hitLimit = false;

        try
        {
            foreach (var recipe in recipes)
            {
                if (recipe.Ingredients.Count == 0)
                {
                    continue;
                }

                var evaluated = this.EvaluateSingleRecipe(recipe, policy, visiting, depth + 1, out var branchCycle);
                hitLimit |= branchCycle;
                if (bestRecipe is null || IsEasierVerdict(evaluated.RecipeVerdict, bestRecipe.RecipeVerdict))
                {
                    bestRecipe = evaluated;
                }
            }
        }
        finally
        {
            visiting.Remove(itemId);
        }

        if (bestRecipe is null)
        {
            return new ItemEvaluationResult(directVerdict, false, directVerdict, null, false);
        }

        var useRecipe = directVerdict.DifficultyScore is null || IsEasierVerdict(bestRecipe.RecipeVerdict, directVerdict);
        return new ItemEvaluationResult(useRecipe ? bestRecipe.RecipeVerdict : directVerdict,
            useRecipe, directVerdict, bestRecipe, hitLimit);
    }

    private EvaluatedRecipeBreakdown EvaluateSingleRecipe(
        CraftingRecipeInfo recipe,
        RulePolicy policy,
        HashSet<uint> visiting,
        int childDepth,
        out bool hitCycle)
    {
        hitCycle = false;
        var ingredientNodes = new List<EvaluatedIngredientNode>(recipe.Ingredients.Count);
        foreach (var ing in recipe.Ingredients)
        {
            var ingName = this.getItemName(ing.ItemId);
            var ingEval = this.EvaluateInternal(ing.ItemId, policy, visiting, childDepth);
            hitCycle |= ingEval.HitCycleOrDepthLimit;
            ingredientNodes.Add(new EvaluatedIngredientNode(ing.ItemId, ingName, ing.Amount, ingEval));
        }

        var pending = ingredientNodes.Where(static node => node.Evaluation.Verdict.Verdict == RuleVerdict.PendingReview)
            .Select(static node => node.ItemName).Distinct().ToArray();
        if (pending.Length > 0)
        {
            return new EvaluatedRecipeBreakdown(recipe,
                new VerdictResult(RuleVerdict.PendingReview, null, [], [], []), ingredientNodes, pending);
        }

        var results = ingredientNodes.Select(static node => node.Evaluation.Verdict).ToArray();
        var maximum = results.Max(static result => result.DifficultyScore);
        var hardest = ingredientNodes.Where(node => node.Evaluation.Verdict.DifficultyScore == maximum).ToArray();
        var verdict = new VerdictResult(
            policy.ClassifyScore(maximum),
            maximum,
            results.SelectMany(static result => result.LowShortcutHits).Distinct().ToArray(),
            results.SelectMany(static result => result.HighWeightedHits).Distinct().ToArray(),
            hardest.SelectMany(static node => node.Evaluation.Verdict.EasiestSources).Distinct().ToArray(),
            hardest.Any(static node => node.Evaluation.Verdict.IsExpensiveNpcPurchase));
        return new EvaluatedRecipeBreakdown(recipe, verdict, ingredientNodes,
            hardest.Select(static node => node.ItemName).Distinct().ToArray());
    }

    private static bool IsEasierVerdict(VerdictResult left, VerdictResult right) =>
        (left.DifficultyScore ?? double.PositiveInfinity) < (right.DifficultyScore ?? double.PositiveInfinity);
}
