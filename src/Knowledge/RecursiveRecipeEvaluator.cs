using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Rules;

namespace StockMate.Knowledge;

/// <summary>
/// 递归子配方判定算法：
/// - 单个配方内部（AND 逻辑）：任一原料为待确认则配方待确认；否则若存在高难度原料，取所有高难度原料难度分的最大值（瓶颈原料）；全部原料低难度则配方低难度。
/// - 多个候选配方或直接来源 vs 制作配方（OR 逻辑）：取最容易路线（低难度优先 > 高难度取最小难度分 > 待人工确认）。
/// - 内置循环依赖检测与最大递归深度保护，防止任何循环配方导致栈溢出。
/// </summary>
public sealed class RecursiveRecipeEvaluator
{
    public const int DefaultMaxDepth = 8;

    private readonly Func<uint, IReadOnlyList<AcquisitionSourceType>> getDirectSources;
    private readonly Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes;
    private readonly Func<uint, string> getItemName;
    private readonly int maxDepth;

    private int cachedPolicyRevision = -1;
    private readonly Dictionary<uint, ItemEvaluationResult> memo = [];

    public RecursiveRecipeEvaluator(
        Func<uint, IReadOnlyList<AcquisitionSourceType>> getDirectSources,
        Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes,
        Func<uint, string> getItemName,
        int maxDepth = DefaultMaxDepth)
    {
        this.getDirectSources = getDirectSources;
        this.getRecipes = getRecipes;
        this.getItemName = getItemName;
        this.maxDepth = Math.Max(1, maxDepth);
    }

    public ItemEvaluationResult Evaluate(uint itemId, RulePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (this.cachedPolicyRevision != policy.Revision)
        {
            this.memo.Clear();
            this.cachedPolicyRevision = policy.Revision;
        }

        if (this.memo.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var visiting = new HashSet<uint>();
        var result = this.EvaluateInternal(itemId, policy, visiting, depth: 0);
        if (!result.HitCycleOrDepthLimit)
        {
            this.memo[itemId] = result;
        }

        return result;
    }

    private ItemEvaluationResult EvaluateInternal(
        uint itemId,
        RulePolicy policy,
        HashSet<uint> visiting,
        int depth)
    {
        if (this.memo.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var directSources = this.getDirectSources(itemId);
        var directVerdict = policy.Evaluate(directSources);

        // 直接来源已经命中低难度捷径（如金币直购/随时采集），一票否决直接返回，无需展开子配方。
        if (directVerdict.Verdict == RuleVerdict.LowDifficulty)
        {
            return new ItemEvaluationResult(directVerdict, false, directVerdict, null, false);
        }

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
        var bestRecipeHitCycle = false;

        try
        {
            foreach (var recipe in recipes)
            {
                if (recipe.Ingredients.Count == 0)
                {
                    continue;
                }

                var evaluated = this.EvaluateSingleRecipe(recipe, policy, visiting, depth + 1, out var branchCycle);
                if (bestRecipe is null || IsEasierVerdict(evaluated.RecipeVerdict, bestRecipe.RecipeVerdict))
                {
                    bestRecipe = evaluated;
                    bestRecipeHitCycle = branchCycle;
                }

                // 若已经找到一条全低难度的配方路径，直接采纳（OR 最优短路）。
                if (bestRecipe.RecipeVerdict.Verdict == RuleVerdict.LowDifficulty)
                {
                    break;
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

        // 比较“直接获取路线”与“最易制作子配方路线”（OR 逻辑：玩家选择更省力的那一条）。
        var finalResult = ChooseEasierBetweenDirectAndRecipe(directVerdict, bestRecipe, bestRecipeHitCycle);
        if (!bestRecipeHitCycle)
        {
            this.memo[itemId] = finalResult;
        }

        return finalResult;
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

        var hasPending = false;
        var hasHigh = false;
        var maxHighScore = 0d;
        var allLowSources = new HashSet<AcquisitionSourceType>();
        var allHighSources = new HashSet<AcquisitionSourceType>();
        var bottleneckHighSources = new HashSet<AcquisitionSourceType>();
        var bottleneckHighNames = new List<string>();
        var pendingNames = new List<string>();

        foreach (var ing in recipe.Ingredients)
        {
            var ingName = this.getItemName(ing.ItemId);
            var ingEval = this.EvaluateInternal(ing.ItemId, policy, visiting, childDepth);
            hitCycle |= ingEval.HitCycleOrDepthLimit;
            ingredientNodes.Add(new EvaluatedIngredientNode(ing.ItemId, ingName, ing.Amount, ingEval));

            switch (ingEval.Verdict.Verdict)
            {
                case RuleVerdict.PendingReview:
                    hasPending = true;
                    if (!pendingNames.Contains(ingName, StringComparer.Ordinal))
                    {
                        pendingNames.Add(ingName);
                    }

                    break;

                case RuleVerdict.HighDifficulty:
                    var score = ingEval.Verdict.DifficultyScore ?? RulePolicy.DefaultWeight;
                    foreach (var s in ingEval.Verdict.HighWeightedHits)
                    {
                        allHighSources.Add(s);
                    }

                    if (!hasHigh || score > maxHighScore)
                    {
                        hasHigh = true;
                        maxHighScore = score;
                        bottleneckHighSources.Clear();
                        bottleneckHighNames.Clear();
                        foreach (var s in ingEval.Verdict.EasiestHighSources)
                        {
                            bottleneckHighSources.Add(s);
                        }

                        bottleneckHighNames.Add(ingName);
                    }
                    else if (score == maxHighScore)
                    {
                        foreach (var s in ingEval.Verdict.EasiestHighSources)
                        {
                            bottleneckHighSources.Add(s);
                        }

                        if (!bottleneckHighNames.Contains(ingName, StringComparer.Ordinal))
                        {
                            bottleneckHighNames.Add(ingName);
                        }
                    }

                    break;

                case RuleVerdict.LowDifficulty:
                    foreach (var s in ingEval.Verdict.LowShortcutHits)
                    {
                        allLowSources.Add(s);
                    }

                    break;
            }
        }

        // AND 逻辑：任一必要原料未明（待确认）-> 整条配方保守归入待人工确认，避免误判为可精简。
        if (hasPending)
        {
            var pendingVerdict = new VerdictResult(RuleVerdict.PendingReview, null, [], [], []);
            return new EvaluatedRecipeBreakdown(recipe, pendingVerdict, ingredientNodes, pendingNames);
        }

        if (hasHigh)
        {
            var highVerdict = new VerdictResult(
                RuleVerdict.HighDifficulty,
                maxHighScore,
                [],
                allHighSources.ToArray(),
                bottleneckHighSources.ToArray());
            return new EvaluatedRecipeBreakdown(recipe, highVerdict, ingredientNodes, bottleneckHighNames);
        }

        var lowVerdict = new VerdictResult(
            RuleVerdict.LowDifficulty,
            null,
            allLowSources.ToArray(),
            [],
            []);
        return new EvaluatedRecipeBreakdown(recipe, lowVerdict, ingredientNodes, []);
    }

    private static ItemEvaluationResult ChooseEasierBetweenDirectAndRecipe(
        VerdictResult directVerdict,
        EvaluatedRecipeBreakdown bestRecipe,
        bool hitCycle)
    {
        var recipeVerdict = bestRecipe.RecipeVerdict;

        if (directVerdict.Verdict == RuleVerdict.PendingReview)
        {
            return new ItemEvaluationResult(recipeVerdict, true, directVerdict, bestRecipe, hitCycle);
        }

        // 此时 directVerdict 一定是 HighDifficulty（LowDifficulty 早已在入口短路）。
        if (recipeVerdict.Verdict == RuleVerdict.LowDifficulty)
        {
            return new ItemEvaluationResult(recipeVerdict, true, directVerdict, bestRecipe, hitCycle);
        }

        if (recipeVerdict.Verdict == RuleVerdict.HighDifficulty)
        {
            var directScore = directVerdict.DifficultyScore ?? double.PositiveInfinity;
            var recipeScore = recipeVerdict.DifficultyScore ?? double.PositiveInfinity;
            if (recipeScore < directScore)
            {
                return new ItemEvaluationResult(recipeVerdict, true, directVerdict, bestRecipe, hitCycle);
            }

            // 直接获取路径更轻松（或同分），保留直接结论，同时附带子配方供悬停参考。
            return new ItemEvaluationResult(directVerdict, false, directVerdict, bestRecipe, hitCycle);
        }

        // 直接路径是明确的 HighDifficulty，而子配方含未知原料（PendingReview）：沿用明确的直接高难度结论。
        return new ItemEvaluationResult(directVerdict, false, directVerdict, bestRecipe, hitCycle);
    }

    /// <summary>
    /// OR 路线比较：left 是否严格比 right 更容易获取。
    /// 排序优先级：LowDifficulty &lt; HighDifficulty(按分数升序) &lt; PendingReview。
    /// </summary>
    private static bool IsEasierVerdict(VerdictResult left, VerdictResult right)
    {
        var leftRank = GetEaseRank(left.Verdict);
        var rightRank = GetEaseRank(right.Verdict);
        if (leftRank != rightRank)
        {
            return leftRank < rightRank;
        }

        if (left.Verdict == RuleVerdict.HighDifficulty)
        {
            var leftScore = left.DifficultyScore ?? double.PositiveInfinity;
            var rightScore = right.DifficultyScore ?? double.PositiveInfinity;
            return leftScore < rightScore;
        }

        return false;
    }

    private static int GetEaseRank(RuleVerdict verdict) => verdict switch
    {
        RuleVerdict.LowDifficulty => 0,
        RuleVerdict.HighDifficulty => 1,
        _ => 2,
    };
}
