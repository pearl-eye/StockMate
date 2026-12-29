using StockMate.Automation;
using StockMate.Rules;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationExecutionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FallbackToRetainerReportsBothFullSaddleAndTransitRestriction(bool armoryConflict)
    {
        var game = new Game { UniqueConflict = armoryConflict ? "兵装库" : "" };
        game.LeaveEmpty(Premium, 0);
        if (!armoryConflict)
        {
            game.LeaveEmpty(Bag, 1);
        }

        var result = game.Run(game.Plan(Normal, Premium, [armoryConflict ? 1 : 5],
            unique: armoryConflict, candidates: [Premium, A, B]));

        Assert.Empty(game.Moves);
        Assert.DoesNotContain(B, game.Visits);
        Assert.Equal(1, result.Skipped);
        var detail = Assert.Single(result.Log.SkippedDetails);
        Assert.Contains($"【{Premium}】空间不足", detail);
        Assert.Contains($"【{A}】", detail);
        Assert.Contains(armoryConflict ? "兵装库已有珍稀物品" : "背包中转空间不足", detail);
        Assert.DoesNotContain(B, detail);
    }

    [Fact]
    public void UniqueConflictOnDirectRouteAndFullRetainerPreventWithdrawal()
    {
        var game = new Game();
        game.Put(Premium, 0, Fish, 1, hq: true);
        game.LeaveEmpty(A, 0);

        var result = game.Run(game.Plan(Normal, Premium, [1], unique: true, candidates: [Premium, A]));

        Assert.Empty(game.Moves);
        var detail = Assert.Single(result.Log.SkippedDetails);
        Assert.Contains($"【{Premium}】目标仓库已有同款珍稀物品", detail);
        Assert.Contains($"【{A}】空间不足", detail);
    }

    [Fact]
    public void UnavailableCandidateAndFinalBagRestrictionRemainOnTheSameLine()
    {
        var game = new Game();
        game.LeaveEmpty(Premium, 0);
        game.Unavailable.Add(A);
        game.LeaveEmpty(Bag, 1);

        var result = game.Run(game.Plan(Normal, Premium, [5], candidates: [Premium, A, B]));

        Assert.Empty(game.Moves);
        Assert.DoesNotContain(A, game.Visits);
        var detail = Assert.Single(result.Log.SkippedDetails);
        Assert.Contains($"【{Premium}】空间不足", detail);
        Assert.Contains($"【{A}】权限不足", detail);
        Assert.Contains($"【{B}】背包中转空间不足", detail);
        Assert.Contains("2 格空位", detail);
    }

    [Fact]
    public void TransitSuccessAfterTwoFullTargetsLeavesNoSkippedEntry()
    {
        var game = new Game();
        game.LeaveEmpty(Premium, 0);
        game.LeaveEmpty(A, 0);

        var result = game.Run(game.Plan(Normal, Premium, [8], candidates: [Premium, A, B]));

        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Equal([(Normal, Bag, 8), (Bag, B, 8)], game.Moves);
        Assert.Equal(8, game.Query(B));
        Assert.Equal(0, result.Skipped);
        Assert.Empty(result.Log.SkippedDetails);
        Assert.Empty(result.Remaining);
        Assert.DoesNotContain("空间不足", result.Step);
    }

    [Fact]
    public void DifferentItemsInSuccessiveRoundsKeepTheirOwnBlockers()
    {
        var game = new Game();
        game.LeaveEmpty(Premium, 0);
        game.LeaveEmpty(Bag, 1);

        var result = game.Run(game.Plan(Normal, Premium, [5], candidates: [Premium, A]),
            game.Plan(Normal, B, [9], Food, offset: 1, round: 1));

        Assert.Empty(game.Moves);
        Assert.Equal(2, result.Skipped);
        Assert.Collection(result.Log.SkippedDetails, first =>
        {
            Assert.Contains($"物品{Fish}", first);
            Assert.Contains(Premium, first);
            Assert.Contains(A, first);
            Assert.DoesNotContain(B, first);
        }, second =>
        {
            Assert.Contains($"物品{Food}", second);
            Assert.Contains($"【{B}】背包中转空间不足", second);
            Assert.DoesNotContain(Premium, second);
            Assert.DoesNotContain(A, second);
        });
    }

    [Fact]
    public void GameRejectionKeepsPriorCapacityReasonAndStopsTryingTargets()
    {
        var game = new Game { Reject = true };
        game.LeaveEmpty(A, 0);

        var result = game.Run(game.Plan(Bag, A, [7], candidates: [A, B, Normal]));

        Assert.Equal((Bag, B, 7), Assert.Single(game.Moves));
        Assert.Equal(0, result.Completed);
        Assert.Equal(7, game.Query(Bag));
        var detail = Assert.Single(result.Log.SkippedDetails);
        Assert.Contains($"【{A}】空间不足", detail);
        Assert.Contains($"【{B}】游戏未接受", detail);
        Assert.DoesNotContain(Normal, detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsafeFallbackInterruptsWithoutSkippingOrTryingAnotherWarehouse(bool outOfRange)
    {
        var game = new Game { InRange = !outOfRange, FailCapture = outOfRange ? null : A };
        game.LeaveEmpty(Premium, 0);

        var result = game.Run(game.Plan(Normal, Premium, [3], candidates: [Premium, A, B]));

        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Equal(!outOfRange, game.Restored);
        Assert.Empty(game.Moves);
        Assert.DoesNotContain(B, game.Visits);
        Assert.Equal(0, result.Skipped);
        Assert.Empty(result.Log.SkippedDetails);
        Assert.Contains(outOfRange ? "远离传唤铃" : "目标库存未能完整读取", result.Step);
        Assert.Contains($"【{Premium}】空间不足", result.Step);
        Assert.Contains(A, result.Step);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedFallbackDepositKeepsTheVerifiedTransitSlot(bool interrupted)
    {
        var game = new Game();
        game.LeaveEmpty(Premium, 0);
        game.AfterCapture = key =>
        {
            if (key == Bag)
            {
                if (interrupted)
                {
                    game.Error = "进入战斗";
                }
                else
                {
                    game.LeaveEmpty(A, 0);
                }
            }
        };

        var result = game.Run(game.Plan(Normal, Premium, [13], candidates: [Premium, A]));

        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Equal((Normal, Bag, 13), Assert.Single(game.Moves));
        Assert.Equal(13, game.Query(Bag));
        Assert.Contains("×13（背包第 1 页第 1 格）", Assert.Single(result.Remaining));
        Assert.Contains("空间不足", result.Step);
        Assert.Contains(Premium, result.Step);
        Assert.Contains(A, result.Step);
        if (interrupted)
        {
            Assert.Empty(result.Log.SkippedDetails);
            Assert.Contains("进入战斗", result.Step);
        }
        else
        {
            Assert.Contains($"【{Premium}、{A}】空间不足", Assert.Single(result.Log.SkippedDetails));
        }
    }

    [Fact]
    public void RejectedQuickSaddleTransferOnlyRetriesThroughBagForItsExplicitTarget()
    {
        var game = new Game { RejectDirectSaddleMove = true, AutoSort = false };
        game.Put(Normal, 0, Fish, 12);
        var row = game.Select(Normal, 0);
        var rule = RetainerOrganizationRule.CreateNew();
        rule.TargetItemIds = [Fish];
        rule.AssignedRetainerKeys = [A];
        var rules = new OrganizationRuleSet([rule], Game.Targets());
        Assert.Same(rule, rules.Resolve(row.Item).Winner!.Rule);
        var transfer = game.Preview(Premium, row);
        Assert.Equal([Premium], Assert.Single(transfer.Moves).RuleCandidateRetainerKeys);
        game.LeaveEmpty(Bag, 1);

        var result = game.RunTransfer(transfer);

        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Equal((Normal, Premium, 12), Assert.Single(game.Moves));
        Assert.Equal(12, game.Query(Normal));
        Assert.DoesNotContain(A, game.Visits);
        var detail = Assert.Single(result.Log.SkippedDetails);
        Assert.Contains(Premium, detail);
        Assert.Contains("直接搬运", detail);
        Assert.Contains("背包中转空间不足", detail);
        Assert.DoesNotContain(A, detail);
    }

    [Fact]
    public void RepeatedWarehouseReasonAppearsOnceAndGroupsWithOtherWarehouses()
    {
        var blockers = new OrganizationBlockers();
        blockers.Add(A, "权限不足");
        blockers.Add(A, "权限不足。");
        blockers.Add(B, "权限不足");
        Assert.Equal($"【{A}、{B}】权限不足", blockers.ToString());
    }
}
