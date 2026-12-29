using StockMate.Automation;
using StockMate.Rules;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationExecutionTests
{
    [Fact]
    public void ExplicitQuickTransferDestinationIsIndependentOfOverlappingPermanentRules()
    {
        var game = new Game { AutoSort = false };
        game.Put(Bag, 0, Fish, 12);
        var row = game.Select(Bag, 0);
        var first = RetainerOrganizationRule.CreateNew();
        first.TargetItemIds = [Fish];
        first.AssignedRetainerKeys = [A];
        var second = RetainerOrganizationRule.CreateNew();
        second.TargetItemIds = [Fish];
        second.AssignedRetainerKeys = [Normal];

        var set = new OrganizationRuleSet([first, second], Game.Targets());
        var plan = RetainerOrganizationPlanner.BuildPlan(OrganizationSourceScopes.PlayerBag, set,
            game.Snapshot(), Game.Targets(), _ => row.Item);
        Assert.Equal(A, Assert.Single(plan.Moves).TargetRetainerKey);
        var report = OrganizationConflictReport.ForPlan(set, plan);
        Assert.Equal(first.RuleId, Assert.Single(report.ByLowerRule[second.RuleId]).Higher.Rule.RuleId);

        var transfer = game.Preview(Normal, row);
        var move = Assert.Single(transfer.Moves);
        Assert.Empty(move.MatchedRuleId);
        Assert.Equal([Normal], move.RuleCandidateRetainerKeys);
        Assert.Equal(OrganizationExecStatus.Completed, game.RunTransfer(transfer).Status);
        Assert.Equal(12, game.Query(Normal));
        Assert.Equal(0, game.Query(A));
        Assert.Same(first, set.Resolve(row.Item).Winner!.Rule);
        Assert.Equal([A], first.AssignedRetainerKeys);
        Assert.Equal([Normal], second.AssignedRetainerKeys);
    }
}
