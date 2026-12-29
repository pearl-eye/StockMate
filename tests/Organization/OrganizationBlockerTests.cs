using StockMate.Automation;
using StockMate.Inventory;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationRuleConflictTests
{
    private static OrganizationPlanResult UniquePlan(string[] keys, params ContainerSnapshot[] contents)
    {
        OrganizationStorageTarget[] targets =
        [
            Target(A) with { MaxSlots = 1 }, Target(B) with { MaxSlots = 1 }, Target(C),
            Target(SaddleBagKey) with { MaxSlots = 1 }, Target(PremiumSaddleBagKey, scanned: false),
        ];
        var rules = new OrganizationRuleSet([Rule("first", keys), Rule("later", C)], targets);
        return Plan(rules, targets, Fact() with { IsUnique = true, StackSize = 1 },
            OrganizationSourceScopes.PlayerBag, [Page(InventoryScope.PlayerBag, 1), .. contents]);
    }

    private static OrganizationMoveEntry AssertShortage(OrganizationPlanResult plan, string target, int count)
    {
        var move = Assert.Single(plan.Moves);
        Assert.False(move.CanExecute);
        Assert.Null(move.TargetRetainerKey);
        Assert.Equal("first", move.MatchedRuleId);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, move.Effect);
        Assert.Equal(1, plan.TotalOverflowMoves);
        Assert.Equal(count, plan.OverflowByRuleId["first"]);
        Assert.Single(plan.OverflowByRuleId);
        var projection = Assert.Single(plan.RetainerProjections, p => p.OverflowSlotCount > 0);
        Assert.Equal(target, projection.RetainerKey);
        Assert.Equal(count, projection.OverflowSlotCount);
        Assert.Contains(projection.RetainerName, move.BlockedReason);
        Assert.Contains($"腾出 {count} 格", move.BlockedReason);
        return move;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyFullEligibleTargetNeedsSpaceRegardlessOfOrder(bool reverse)
    {
        var plan = UniquePlan(reverse ? [B, A] : [A, B],
            Page(InventoryScope.Retainer, 1, A), Page(InventoryScope.Retainer, 1, B, Bait + 1));
        var move = AssertShortage(plan, B, 1);
        Assert.Contains(Target(A).Name, move.BlockedReason);
        Assert.Contains("珍稀", move.BlockedReason);
        Assert.DoesNotContain(C, move.RuleCandidateRetainerKeys);
    }

    [Fact]
    public void UniqueConflictsNeverRequireExtraSpace()
    {
        var plan = UniquePlan([A, B], Page(InventoryScope.Retainer, 1, A), Page(InventoryScope.Retainer, 1, B));
        var move = Assert.Single(plan.Moves);
        Assert.Equal(OrganizationMoveEffect.Blocked, move.Effect);
        Assert.Contains("珍稀", move.BlockedReason);
        Assert.Empty(plan.OverflowByRuleId);
        Assert.All(plan.RetainerProjections, p => Assert.Equal(0, p.OverflowSlotCount));
    }

    [Fact]
    public void FullPoolCountsOneSlotOnlyForFirstEligibleTarget()
    {
        var plan = UniquePlan([B, A], Page(InventoryScope.Retainer, 1, A, Bait + 1),
            Page(InventoryScope.Retainer, 1, B, Bait + 1));
        Assert.DoesNotContain("珍稀", AssertShortage(plan, B, 1).BlockedReason);
    }

    [Fact]
    public void UnscannedSaddleAndUniqueRetainerLeaveOnlyNormalSaddleEligible()
    {
        var plan = UniquePlan([PremiumSaddleBagKey, A, SaddleBagKey], Page(InventoryScope.Retainer, 1, A),
            Page(InventoryScope.SaddleBag, 1, id: Bait + 1));
        var move = AssertShortage(plan, SaddleBagKey, 1);
        Assert.Equal([A, SaddleBagKey], move.RuleCandidateRetainerKeys);
        Assert.Contains("高级陆行鸟鞍囊", move.BlockedReason);
        Assert.Contains("刷新", move.BlockedReason);
        Assert.Contains("珍稀", move.BlockedReason);
    }

    [Fact]
    public void AvailableTargetInSameRuleClearsEarlierBlockers()
    {
        var plan = UniquePlan([A, SaddleBagKey, B], Page(InventoryScope.Retainer, 1, A),
            Page(InventoryScope.SaddleBag, 1, id: Bait + 1));
        var move = Assert.Single(plan.Moves);
        Assert.Equal(B, move.TargetRetainerKey);
        Assert.True(move.CanExecute);
        Assert.Empty(move.BlockedReason);
        Assert.Empty(plan.OverflowByRuleId);
    }

    [Fact]
    public void BagConflictDoesNotHideDirectSaddleShortageOrChargeTheRetainer()
    {
        OrganizationStorageTarget[] targets =
        [
            Target(SaddleBagKey), Target(A), Target(PremiumSaddleBagKey) with { MaxSlots = 1 },
        ];
        var rules = new OrganizationRuleSet([Rule("first", A, PremiumSaddleBagKey)], targets);
        var plan = Plan(rules, targets, Fact() with { IsUnique = true, StackSize = 1 },
            OrganizationSourceScopes.SaddleBag, Page(InventoryScope.PlayerBag, 1),
            Page(InventoryScope.SaddleBag, 1), Page(InventoryScope.PremiumSaddleBag, 1, id: Bait + 1));
        var move = AssertShortage(plan, PremiumSaddleBagKey, 1);
        Assert.Contains("背包", move.BlockedReason);
        Assert.Contains(Target(A).Name, move.BlockedReason);
    }

    [Fact]
    public void SameSourceUsesPartialStackSpaceBeforeCountingMissingSlots()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 1 }];
        var bag = Page(InventoryScope.PlayerBag, 60);
        bag.Items.Add(new() { ItemId = Bait, Slot = 1, Quantity = 59 });
        var plan = Plan(new([Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag,
            bag, Page(InventoryScope.Retainer, 79, A));
        AssertShortage(plan, A, 1);
    }

    [Fact]
    public void PartialStacksAndMultipleSourcesShareTheSameMissingSlot()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 1 }, Target(SaddleBagKey)];
        var plan = Plan(new([Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.All,
            Page(InventoryScope.Retainer, 79, A), Page(InventoryScope.PlayerBag, 60), Page(InventoryScope.SaddleBag, 59));
        Assert.Equal(2, plan.TotalOverflowMoves);
        Assert.Equal(1, plan.OverflowByRuleId["first"]);
        Assert.Equal(1, plan.RetainerProjections.Sum(p => p.OverflowSlotCount));
        Assert.All(plan.Moves, m => Assert.Contains("腾出 1 格", m.BlockedReason));
    }

    [Fact]
    public void InvalidSourceStackCannotBeFixedByFreeingSpace()
    {
        OrganizationStorageTarget[] targets = [Target(A)];
        var plan = Plan(new([Rule("first", A)], targets), targets, Fact(),
            OrganizationSourceScopes.PlayerBag, Page(InventoryScope.PlayerBag, 100));
        Assert.Equal(OrganizationMoveEffect.Blocked, Assert.Single(plan.Moves).Effect);
        Assert.Empty(plan.OverflowByRuleId);
    }
}

public sealed partial class OrganizationExecutionTests
{
    [Fact]
    public void LiveFallbackSuccessHasNoSkippedDetail()
    {
        var game = new Game();
        game.Put(A, 0, Fish, 1);
        game.LeaveEmpty(B, 0);
        var result = game.Run(game.Plan(Bag, A, [1], unique: true, candidates: [A, B, Premium]));
        Assert.Equal(1, game.Query(Premium));
        Assert.Empty(result.Log.SkippedDetails);
        Assert.Equal(0, result.Skipped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveFallbackReportsUniqueFullAndInaccessibleTargetsTogether(bool reverse)
    {
        var game = new Game();
        game.Put(A, 0, Fish, 1);
        game.LeaveEmpty(B, 0);
        game.Unavailable.Add(Premium);
        string[] targets = reverse ? [B, A, Premium] : [A, B, Premium];
        var result = game.Run(game.Plan(Bag, targets[0], [1], unique: true, candidates: targets));
        Assert.Empty(game.Moves);
        var detail = Assert.Single(result.Log.SkippedDetails);
        Assert.Contains(A, detail);
        Assert.Contains("珍稀", detail);
        Assert.Contains(B, detail);
        Assert.Contains("空间不足", detail);
        Assert.Contains("权限不足", detail);
    }
}
