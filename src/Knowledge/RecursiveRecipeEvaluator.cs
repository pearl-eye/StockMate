using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using StockMate.Rules;

namespace StockMate.Knowledge;

/// <summary>
/// 以最难获取的原料为配方评分，在直接获取和各个配方之间选择最低有效分数。
/// </summary>
public sealed class RecursiveRecipeEvaluator
{
    public const int DefaultMaxDepth = 8;

    private readonly Func<uint, (IReadOnlyList<AcquisitionSourceType> Sources, uint? Price, bool Special)> getDirectInfo;
    private readonly Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes;
    private readonly Func<uint, string> getItemName;
    private readonly bool checkNpcPrice;
    private readonly int maxDepth;
    private readonly Dictionary<uint, string> ingredientNames = [];
    private readonly HashSet<uint> visiting = [];
    private readonly Dictionary<(uint ItemId, int Depth), ItemEvaluationResult> memo = [];
    private volatile RootCache? roots;
    private ItemEvaluationResult? pending;

    private sealed class RootCache(RulePolicy.EvaluationSnapshot policy)
    {
        internal RulePolicy.EvaluationSnapshot Policy { get; } = policy;
        internal ConcurrentDictionary<uint, ItemEvaluationResult> Results { get; } = new();
    }

    public RecursiveRecipeEvaluator(
        Func<uint, IReadOnlyList<AcquisitionSourceType>> getDirectSources,
        Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes,
        Func<uint, string> getItemName,
        int maxDepth = DefaultMaxDepth,
        Func<uint, uint?>? getLowestNpcBuyPrice = null)
    {
        this.getDirectInfo = id => (getDirectSources(id), getLowestNpcBuyPrice?.Invoke(id), false);
        this.getRecipes = getRecipes;
        this.getItemName = getItemName;
        this.checkNpcPrice = getLowestNpcBuyPrice is not null;
        this.maxDepth = Math.Max(1, maxDepth);
    }

    public RecursiveRecipeEvaluator(
        Func<uint, ItemKnowledgeProfile> getProfile,
        Func<uint, IReadOnlyList<CraftingRecipeInfo>> getRecipes,
        Func<uint, string> getItemName,
        int maxDepth = DefaultMaxDepth)
    {
        this.getDirectInfo = id =>
        {
            var profile = getProfile(id);
            return (profile.DistinctSources, profile.LowestNpcBuyPrice, profile.IsSpecialWeapon);
        };
        this.getRecipes = getRecipes;
        this.getItemName = getItemName;
        this.checkNpcPrice = true;
        this.maxDepth = Math.Max(1, maxDepth);
    }

    public ItemEvaluationResult Evaluate(uint itemId, RulePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        // 已计算的根物品可直接读取。新查询共享一套递归路径与子配方缓存。
        var cache = this.roots;
        if (cache is not null && cache.Policy == policy.Snapshot && cache.Results.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        lock (this.memo)
        {
            var snapshot = policy.Snapshot;
            cache = this.roots;
            if (cache is null || cache.Policy != snapshot)
            {
                this.memo.Clear();
                this.pending = null;
                this.roots = cache = new RootCache(snapshot);
            }
            else if (cache.Results.TryGetValue(itemId, out cached))
            {
                return cached;
            }

            var result = this.EvaluateInternal(itemId, snapshot, depth: 0);
            if (!ReferenceEquals(result, this.pending))
            {
                cache.Results.TryAdd(itemId, result);
            }

            return result;
        }
    }

    private ItemEvaluationResult EvaluateInternal(uint itemId, RulePolicy.EvaluationSnapshot policy, int depth)
    {
        var key = (itemId, depth);
        if (depth != 0 && this.memo.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var (sources, price, special) = this.getDirectInfo(itemId);
        var direct = policy.Evaluate(sources, price, this.checkNpcPrice);
        var recipes = this.getRecipes(itemId);
        // 手动输入的任意编号可能没有来源或配方，所有空查询共用当前策略下的一份待确认结果。
        if (sources.Count == 0 && recipes.Count == 0 && !special)
        {
            this.pending ??= new ItemEvaluationResult(direct, false, direct, null, false)
            {
                NpcGilPurchaseMaxUnitPrice = policy.NpcGilPurchaseMaxUnitPrice,
            };
            if (depth != 0)
            {
                this.memo[key] = this.pending;
            }

            return this.pending;
        }

        var hitLimit = false;
        EvaluatedRecipeBreakdown? bestRecipe = null;
        if (recipes.Count != 0)
        {
            if (depth >= this.maxDepth || !this.visiting.Add(itemId))
            {
                hitLimit = true;
            }
            else
            {
                try
                {
                    bestRecipe = this.EvaluateRecipes(recipes, policy, depth + 1, out hitLimit);
                }
                finally
                {
                    this.visiting.Remove(itemId);
                }
            }
        }

        var useRecipe = bestRecipe is not null
            && (direct.DifficultyScore is null || IsEasierVerdict(bestRecipe.RecipeVerdict, direct));
        var verdict = useRecipe ? bestRecipe!.RecipeVerdict : direct;
        if (depth == 0 && special && verdict.Verdict is RuleVerdict.LowDifficulty or RuleVerdict.PendingReview)
        {
            verdict = verdict with { Verdict = RuleVerdict.HighDifficulty };
        }

        var result = new ItemEvaluationResult(verdict, useRecipe, direct, bestRecipe, hitLimit)
        {
            NpcGilPurchaseMaxUnitPrice = policy.NpcGilPurchaseMaxUnitPrice,
        };

        // 子配方遇到循环时依赖当前路径。根节点的路径固定，可以复用完整结果。
        if (depth != 0 && !hitLimit)
        {
            this.memo[key] = result;
        }

        return result;
    }

    private EvaluatedRecipeBreakdown? EvaluateRecipes(
        IReadOnlyList<CraftingRecipeInfo> recipes,
        RulePolicy.EvaluationSnapshot policy,
        int childDepth,
        out bool hitLimit)
    {
        hitLimit = false;
        EvaluatedRecipeBreakdown? best = null;
        for (var i = 0; i < recipes.Count; i++)
        {
            var recipe = recipes[i];
            if (recipe.Ingredients.Count == 0)
            {
                continue;
            }

            var evaluated = this.EvaluateSingleRecipe(recipe, policy, childDepth, out var branchCycle);
            hitLimit |= branchCycle;
            if (best is null || IsEasierVerdict(evaluated.RecipeVerdict, best.RecipeVerdict))
            {
                best = evaluated;
            }
        }

        return best;
    }

    private EvaluatedRecipeBreakdown EvaluateSingleRecipe(
        CraftingRecipeInfo recipe,
        RulePolicy.EvaluationSnapshot policy,
        int childDepth,
        out bool hitCycle)
    {
        hitCycle = false;
        var nodes = new EvaluatedIngredientNode[recipe.Ingredients.Count];
        List<string>? pending = null;
        double? maximum = null;
        for (var i = 0; i < nodes.Length; i++)
        {
            var ingredient = recipe.Ingredients[i];
            var evaluation = this.EvaluateInternal(ingredient.ItemId, policy, childDepth);
            hitCycle |= evaluation.HitCycleOrDepthLimit;
            if (!this.ingredientNames.TryGetValue(ingredient.ItemId, out var name))
            {
                name = this.getItemName(ingredient.ItemId);
                this.ingredientNames.Add(ingredient.ItemId, name);
            }

            nodes[i] = new EvaluatedIngredientNode(ingredient.ItemId, name, ingredient.Amount, evaluation);
            if (evaluation.Verdict.Verdict == RuleVerdict.PendingReview)
            {
                AddDistinct(pending ??= [], name);
            }
            else if (maximum is null || evaluation.Verdict.DifficultyScore > maximum)
            {
                maximum = evaluation.Verdict.DifficultyScore;
            }
        }

        if (pending is not null)
        {
            return new EvaluatedRecipeBreakdown(recipe,
                new VerdictResult(RuleVerdict.PendingReview, null, [], [], []), nodes, pending);
        }

        var low = new List<AcquisitionSourceType>();
        var high = new List<AcquisitionSourceType>();
        var easiest = new List<AcquisitionSourceType>();
        var hardest = new List<string>();
        var expensive = false;
        foreach (var node in nodes)
        {
            var result = node.Evaluation.Verdict;
            AppendSources(low, result.LowShortcutHits);
            AppendSources(high, result.HighWeightedHits);
            if (result.DifficultyScore == maximum)
            {
                AppendSources(easiest, result.EasiestSources);
                AddDistinct(hardest, node.ItemName);
                expensive |= result.IsExpensiveNpcPurchase;
            }
        }

        var verdict = new VerdictResult(policy.ClassifyScore(maximum), maximum, low, high, easiest, expensive);
        return new EvaluatedRecipeBreakdown(recipe, verdict, nodes, hardest);
    }

    private static void AppendSources(List<AcquisitionSourceType> list, IReadOnlyList<AcquisitionSourceType> sources)
    {
        for (var i = 0; i < sources.Count; i++)
        {
            AddDistinct(list, sources[i]);
        }
    }

    private static void AddDistinct<T>(List<T> list, T value)
    {
        if (!list.Contains(value))
        {
            list.Add(value);
        }
    }

    private static bool IsEasierVerdict(VerdictResult left, VerdictResult right) =>
        (left.DifficultyScore ?? double.PositiveInfinity) < (right.DifficultyScore ?? double.PositiveInfinity);
}
