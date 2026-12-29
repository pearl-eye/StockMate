using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using Xunit;
using static StockMate.Rules.AcquisitionSourceType;

namespace StockMate.Tests.Knowledge;

public class EvaluationTests
{
    [Fact]
    public void SourceCombinationsRespectOrderThresholdsAndPriceBands()
    {
        var policy = new RulePolicy();
        var all = Enum.GetValues<AcquisitionSourceType>();
        var initial = policy.Evaluate(all, 1000);
        Assert.Equal([NpcGilPurchase, AnyTimeGathering, MonsterDrop], initial.LowShortcutHits);
        Assert.Equal(7, initial.HighWeightedHits.Count);
        Assert.Equal([NpcGilPurchase], initial.EasiestSources);
        Assert.Same(initial, policy.Evaluate(all.Reverse().Append(MonsterDrop), 300));
        Assert.Equal(RuleVerdict.PendingReview, policy.Evaluate([NpcGilPurchase], null).Verdict);
        Assert.Equal(RuleVerdict.PendingReview, policy.Evaluate([NpcGilPurchase], 0).Verdict);
        Assert.Equal(0.5, policy.Evaluate([NpcGilPurchase]).DifficultyScore);
        Assert.Equal(1, policy.Evaluate([NpcGilPurchase, AnyTimeGathering], 1001).DifficultyScore);

        Assert.True(policy.TrySetNpcPurchase(100, 2));
        var tied = policy.Evaluate([MonsterDrop, NpcGilPurchase], 101);
        Assert.True(tied.IsExpensiveNpcPurchase);
        Assert.Equal([NpcGilPurchase, MonsterDrop], tied.EasiestSources);
        Assert.True(policy.TrySetThresholds(1, 2));
        Assert.Equal(RuleVerdict.PriorityKeep, policy.Evaluate([MonsterDrop], null).Verdict);
        Assert.True(policy.MoveToTier(MonsterDrop, RuleTier.Unconfigured));
        Assert.Single(policy.UnconfiguredRules);
        Assert.Equal(RuleVerdict.PendingReview, policy.Evaluate([MonsterDrop]).Verdict);
        Assert.True(policy.AssignAllUnconfiguredToDefaults());
        Assert.Empty(policy.UnconfiguredRules);
        Assert.Equal(2, policy.Evaluate([MonsterDrop]).DifficultyScore);
    }

    [Fact]
    public void ReusesResultsUntilPolicyRevisionOrInstanceChanges()
    {
        var reads = 0;
        var nameReads = 0;
        var evaluator = new RecursiveRecipeEvaluator(
            id =>
            {
                reads++;
                return new ItemKnowledgeProfile
                {
                    ItemId = id,
                    DistinctSources = id == 1 ? [] : [NpcGilPurchase],
                    LowestNpcBuyPrice = id == 1 ? null : 1200,
                };
            },
            id => id == 1 ? [Recipe(1, 2)] : [],
            id =>
            {
                nameReads++;
                return Name(id);
            });
        var policy = new RulePolicy();
        var first = evaluator.Evaluate(1, policy);
        Assert.Equal(RuleVerdict.PriorityKeep, first.Verdict.Verdict);
        Assert.True(first.Verdict.IsExpensiveNpcPurchase);
        Assert.True(policy.TrySetThresholds(2, 7));
        Assert.False(policy.TrySetWeight(NpcGilPurchase, double.NaN));
        Assert.Same(first, evaluator.Evaluate(1, policy));
        Assert.Equal(2, reads);

        Assert.True(policy.TrySetNpcPurchase(1200, 9));
        var cheap = evaluator.Evaluate(1, policy);
        Assert.Equal(1200u, cheap.NpcGilPurchaseMaxUnitPrice);
        Assert.Equal(RuleVerdict.LowDifficulty, cheap.Verdict.Verdict);
        Assert.True(policy.TrySetWeight(NpcGilPurchase, 4));
        Assert.Equal(RuleVerdict.HighDifficulty, evaluator.Evaluate(1, policy).Verdict.Verdict);
        Assert.True(policy.TrySetThresholds(4, 9));
        Assert.Equal(RuleVerdict.LowDifficulty, evaluator.Evaluate(1, policy).Verdict.Verdict);
        Assert.True(policy.TrySetWeight(NpcGilPurchase, 0));
        Assert.Equal(RuleVerdict.PendingReview, evaluator.Evaluate(1, policy).Verdict.Verdict);
        policy.ResetToDefaults();
        Assert.Equal(8, evaluator.Evaluate(1, policy).Verdict.DifficultyScore);

        var one = new RulePolicy(expensiveNpcGilWeight: 5);
        var two = new RulePolicy(expensiveNpcGilWeight: 6);
        Assert.Equal(one.Revision, two.Revision);
        Assert.Equal(5, evaluator.Evaluate(1, one).Verdict.DifficultyScore);
        Assert.Equal(6, evaluator.Evaluate(1, two).Verdict.DifficultyScore);
        Assert.Equal(1, nameReads);
    }

    [Fact]
    public void RecipeUsesHardestRequiredIngredientAndEasiestCompleteRoute()
    {
        var evaluator = new RecursiveRecipeEvaluator(
            id => id switch
            {
                1 => [DungeonDrop],
                2 => [MonsterDrop],
                3 => [TimedGathering],
                4 => [SpecialCurrencyExchange],
                _ => [],
            },
            id => id == 1 ? [Recipe(1, 2, 5), Recipe(1, 2, 3, 4)] : [], Name);
        var policy = new RulePolicy();
        policy.TrySetWeight(SpecialCurrencyExchange, 4);
        var first = evaluator.Evaluate(1, policy);
        Assert.True(first.ResolvedViaSubRecipe);
        Assert.Equal(4, first.Verdict.DifficultyScore);
        Assert.Equal([TimedGathering, SpecialCurrencyExchange], first.Verdict.EasiestSources);
        Assert.Equal([Name(3), Name(4)], first.ChosenRecipe!.BottleneckNames);

        policy.TrySetWeight(DungeonDrop, 4);
        Assert.False(evaluator.Evaluate(1, policy).ResolvedViaSubRecipe);
        policy.TrySetWeight(TimedGathering, 0);
        var pending = evaluator.Evaluate(1, policy);
        Assert.Equal([Name(5)], pending.ChosenRecipe!.BottleneckNames);
        Assert.Equal(RuleVerdict.PendingReview, pending.ChosenRecipe.RecipeVerdict.Verdict);
        Assert.False(pending.ResolvedViaSubRecipe);
    }

    [Fact]
    public void CyclesAndDepthLimitsDoNotPoisonOtherRoots()
    {
        var policy = new RulePolicy();
        var evaluator = new RecursiveRecipeEvaluator(
            id => id == 4 ? [MonsterDrop] : [],
            id => id switch
            {
                1 => [Recipe(1, 2)],
                2 => [Recipe(2, 1), Recipe(2, 3)],
                3 => [Recipe(3, 4)],
                _ => [],
            }, Name, maxDepth: 2);
        var limited = evaluator.Evaluate(1, policy);
        Assert.True(limited.HitCycleOrDepthLimit);
        Assert.Equal(RuleVerdict.PendingReview, limited.Verdict.Verdict);
        var complete = evaluator.Evaluate(2, policy);
        Assert.True(complete.HitCycleOrDepthLimit);
        Assert.Equal(2, complete.Verdict.DifficultyScore);
        Assert.Same(limited, evaluator.Evaluate(1, policy));
        Assert.False(evaluator.Evaluate(3, policy).HitCycleOrDepthLimit);
    }

    [Fact]
    public void ParallelReadersUseOneCompletePolicyPerTree()
    {
        var policy = new RulePolicy();
        var reads = 0;
        var evaluator = new RecursiveRecipeEvaluator(
            id =>
            {
                Interlocked.Increment(ref reads);
                if (id == 3)
                {
                    policy.TrySetWeight(MonsterDrop, 9);
                }

                return id == 1 ? [] : [MonsterDrop];
            },
            id => id == 1 ? [Recipe(1, 2, 3)] : [], Name);
        var before = evaluator.Evaluate(1, policy);
        Assert.Equal(2, before.Verdict.DifficultyScore);
        Parallel.For(0, 100, _ => Assert.Equal(9, evaluator.Evaluate(1, policy).Verdict.DifficultyScore));
        Assert.Equal(6, reads);
    }

    [Fact]
    public void SpecialWeaponProtectionAppliesOnlyToTheRequestedItem()
    {
        var evaluator = new RecursiveRecipeEvaluator(
            id => new ItemKnowledgeProfile
            {
                ItemId = id,
                DistinctSources = id == 2 ? [MonsterDrop] : [],
                SpecialWeapon = id == 1 ? null : new SpecialWeaponClassification(id, 1, "series", "武器",
                    SpecialWeaponSeriesGroup.Ultimate, 1, "阶段", "阶段", 1, SpecialWeaponItemRole.MainWeapon, id),
            },
            id => id == 1 ? [Recipe(1, 2)] : [], Name);
        var policy = new RulePolicy();
        var weapon = evaluator.Evaluate(2, policy);
        Assert.Equal(RuleVerdict.HighDifficulty, weapon.Verdict.Verdict);
        Assert.Same(weapon, evaluator.Evaluate(2, policy));
        Assert.Equal(RuleVerdict.LowDifficulty, weapon.DirectVerdict.Verdict);
        Assert.Equal(RuleVerdict.HighDifficulty, evaluator.Evaluate(3, policy).Verdict.Verdict);
        Assert.Equal(RuleVerdict.LowDifficulty, evaluator.Evaluate(1, policy).Verdict.Verdict);
    }

    [Fact]
    public void UsageMergesDuplicateJobsAndSeparatesQuestRecipes()
    {
        var records = new[]
        {
            Usage(1, 2, 50),
            Usage(1, 2, 60) with { CraftJobName = "乙", AmountRequired = 3, RequiresMasterBook = true },
            Usage(1, 2, 60) with { CraftJobName = "乙", Stars = 3, IsExpert = true },
            Usage(1, 2, 55) with { CraftJobName = "丙" },
            Usage(1, 3, 99) with { IsQuestExclusive = true },
            Usage(2, 4, 80),
            Usage(3, 5, 100),
            Usage(4, 2, 1),
        };
        var result = MaterialUsageIndexBuilder.Build(records)[1];
        Assert.Equal(2, result.DirectRecipeCount);
        Assert.Equal(60, result.DirectMaxLevel);
        Assert.Equal(3, result.DirectMaxStars);
        Assert.Equal(80, result.TransitiveMaxLevel);
        Assert.Equal(1, result.MasterBookUsageCount);
        Assert.Equal(1, result.ExpertUsageCount);
        Assert.Equal(3, result.Usages[0].AmountRequired);
        Assert.Equal("甲、乙等 3 个职业", result.Usages[0].CraftJobSummary);
        Assert.True(result.Usages[1].IsQuestExclusive);
        Assert.Same(result.FormatCompactLabel(), result.FormatCompactLabel());
    }

    [Fact]
    public void TransitiveDepthIsIndependentOfRecordOrderAndBuildCanBeCanceled()
    {
        var chain = Enumerable.Range(1, 12).Select(i => Usage((uint)i, (uint)i + 1, i)).ToArray();
        Assert.Equal(9, MaterialUsageIndexBuilder.Build(chain)[1].TransitiveMaxLevel);
        Assert.Equal(9, MaterialUsageIndexBuilder.Build(chain.Reverse())[1].TransitiveMaxLevel);
        using var source = new CancellationTokenSource();
        IEnumerable<RawRecipeUsageRecord> Interrupted()
        {
            yield return chain[0];
            source.Cancel();
            yield return chain[1];
        }

        Assert.Throws<OperationCanceledException>(() => MaterialUsageIndexBuilder.Build(Interrupted(), source.Token));
    }

    private static string Name(uint id) => $"物品{id}";

    private static CraftingRecipeInfo Recipe(uint id, params uint[] ingredients) =>
        new(id, id, 1, false, ingredients.Select(input => new RecipeIngredientEntry(input, 1)).ToArray());

    private static RawRecipeUsageRecord Usage(uint ingredient, uint result, int level) =>
        new(ingredient, result, Name(result), result, level, 1, 1, "甲", false, false, false);
}
