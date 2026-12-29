using StockMate.Automation;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class TransferRegressionTests
{
    [Fact]
    public void MergeStillPrefersSmallestIntoLargestIgnoringFullStacks()
    {
        var small = new LiveSlotSpec(1, 1, 3, 12);
        var large = new LiveSlotSpec(2, 2, 2, 74);
        var merge = StackMergePlanner.PlanNextIntraScopeMerge(
            [large, new(1, 1, 0, 99), small, new(1, 1, 1, 25)], 99);
        Assert.Equal((small, large), merge);
    }

    [Fact]
    public void MergePreservesExcludedBagStacksAndLastEmptySlot()
    {
        LiveSlotSpec[] bag = [new(1, 1, 9, 21), new(2, 2, 2, 70)];
        var decision = StackMergePlanner.PlanNextTransferStep(
            [new(10, 1, 1, 65)], bag, new(1, 1, 10, 0), 99, true, 99, 1, 1,
            excludedDstSlots: new HashSet<(int, int)> { (1, 9), (2, 2) });
        Assert.Equal(StackTransferDecisionKind.NeedMoreSpace, decision.Kind);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void SwapStillProtectsUniqueConflictsAndReservesOneSlot(int free, bool canStart)
    {
        var plan = RetainerSwapPlanner.BuildPreview(
            "a", "甲", "", [new(1, 1, 0, 123, "珍稀", false, 1, true)],
            "b", "乙", "", [new(1, 1, 2, 456, "鱼饵", false, 99, false)],
            new Dictionary<uint, string> { [123] = "兵装库" }, free, false);
        Assert.Equal(canStart, plan.CanExecute);
        Assert.Equal(1, plan.SkippedSlotsA);
        Assert.Equal(SwapConflictKind.PlayerAlsoHoldsUnique, Assert.Single(plan.Conflicts).Kind);
        Assert.Equal(2, plan.TotalPlannedMoves);
    }

    [Fact]
    public void SwapDepositsOwnedTransitBeforePullingTheNextItem()
    {
        var transit = new SwapSlotRef(1, 1, 2);
        var storage = new SwapSlotRef(10000, 1, 13);
        var decision = RetainerSwapPlanner.DecideNextActionAtRetainer(
            [transit], [], [new(10000, 1, 5)], storage, new(1, 1, 9), 2, 1, 5, true);
        Assert.Equal(SwapStepActionKind.DepositFromBag, decision.Kind);
        Assert.Equal(transit, decision.Source);
        Assert.Equal(storage, decision.Destination);
    }
}
