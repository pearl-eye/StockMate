using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationRuleConflictTests
{
    private const uint Bait = 20001;
    private const string A = "warehouse-a";
    private const string B = "warehouse-b";
    private const string C = "warehouse-c";

    private static OrganizationStorageTarget Target(string key, bool available = true, bool scanned = true) =>
        new(key, ResolveScope(key), GetDisplayName(key, "雇员" + key[^1]), 0, available, GetMaxSlots(key),
            0, IsScannedThisSession: scanned);

    private static RetainerOrganizationRule Rule(string id, params string[] targets) => new()
    {
        RuleVersion = RetainerOrganizationRule.CurrentRuleVersion,
        RuleId = id,
        Name = id,
        MaterialCategories = [MaterialCategoryGroup.FishingTackle],
        AssignedRetainerKeys = [.. targets],
    };

    private static OrganizationItemFact Fact(uint id = Bait, ManualOverrideStore? store = null) =>
        new(id, "万能拟饵", 0, 99, 33, false, MaterialUsageSummary.Empty, [],
            RuleVerdict.PendingReview, store?.IsProtected(id) == true, store?.Get(id)?.Note ?? "",
            ItemLevel: 80, WhitelistGroupIds: store?.GetItemGroupIds(id));

    private static ContainerSnapshot Page(InventoryScope scope, int quantity = 4, string? key = null, uint id = Bait) =>
        new() { Scope = scope, RetainerKey = key, Page = 1, Items = [new() { ItemId = id, Quantity = quantity }] };

    private static OrganizationPlanResult Plan(OrganizationRuleSet set, OrganizationStorageTarget[] targets,
        OrganizationItemFact item, OrganizationSourceScopes scopes = OrganizationSourceScopes.PlayerBag,
        params ContainerSnapshot[] pages) =>
        RetainerOrganizationPlanner.BuildPlan(scopes, set,
            new() { CharacterKey = "player", Containers = pages.Length == 0 ? [Page(InventoryScope.PlayerBag, id: item.ItemId)] : [.. pages] },
            targets, id => id == item.ItemId ? item : Fact(id));

    [Theory]
    [InlineData("disabled", "Disabled", false)]
    [InlineData("none", "NoConditions", false)]
    [InlineData("empty", "Unassigned", false)]
    [InlineData("missing", "Unavailable", false)]
    [InlineData("saddle", "Unavailable", false)]
    [InlineData("premium", "Unavailable", false)]
    [InlineData("pending", "AwaitingScan", false)]
    [InlineData("partial", "PartiallyAvailable", true)]
    [InlineData("normal", "Active", true)]
    public void OnlyEligibleRulesHavePriority(string scenario, string status, bool wins)
    {
        var top = Rule("first", A);
        var lower = Rule("second", B);
        OrganizationStorageTarget[] targets =
        [
            Target(A, scanned: scenario != "pending"), Target(B),
            Target(SaddleBagKey, false), Target(PremiumSaddleBagKey, false),
        ];
        switch (scenario)
        {
            case "disabled": top.Enabled = false; break;
            case "none": top.MaterialCategories.Clear(); break;
            case "empty": top.AssignedRetainerKeys.Clear(); break;
            case "missing": top.AssignedRetainerKeys = [C]; break;
            case "saddle": top.AssignedRetainerKeys = [SaddleBagKey]; break;
            case "premium": top.AssignedRetainerKeys = [PremiumSaddleBagKey]; break;
            case "partial": top.AssignedRetainerKeys = [SaddleBagKey, C, A]; break;
        }

        var set = new OrganizationRuleSet([top, lower], targets);
        var fact = Fact();
        var winner = wins ? top : lower;
        Assert.Equal(status, set.States[0].Status.ToString());
        Assert.Equal(scenario is "missing" or "partial" ? 1 : 0, set.States[0].MissingTargets);
        Assert.Equal(wins, set.Resolve(fact).Overlaps);
        Assert.Same(winner, set.Resolve(fact).Winner!.Rule);
        Assert.Same(winner, RetainerOrganizationPlanner.MatchFirstActiveRule(set.Rules, fact, set.Available));
        var move = Assert.Single(Plan(set, targets, fact).Moves);
        Assert.Equal(winner.RuleId, move.MatchedRuleId);
        Assert.Equal([wins ? A : B], move.RuleCandidateRetainerKeys);
    }

    [Fact]
    public void FullWarehouseKeepsPriorityAndOnlyFallsThroughWithinTheWinningRule()
    {
        var first = Rule("first", A);
        var other = Rule("other", B);
        var bag = Page(InventoryScope.PlayerBag);
        var full = Page(InventoryScope.Retainer, 99, A, Bait + 1);
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 1, CachedItemCount = 1 }, Target(B), Target(C)];
        var set = new OrganizationRuleSet([first, other], targets);
        var plan = Plan(set, targets, Fact(), OrganizationSourceScopes.PlayerBag, bag, full);
        var blocked = Assert.Single(plan.Moves);
        Assert.Equal("first", blocked.MatchedRuleId);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, blocked.Effect);
        Assert.Equal(1, plan.OverflowByRuleId["first"]);
        Assert.Equal(4, plan.MatchedQuantities[Bait]);
        first.AssignedRetainerKeys.Add(C);
        var moved = Assert.Single(Plan(new([first, other], targets), targets, Fact(),
            OrganizationSourceScopes.PlayerBag, bag, full).Moves);
        Assert.Equal("first", moved.MatchedRuleId);
        Assert.Equal(C, moved.TargetRetainerKey);
    }

    [Fact]
    public void CountsFollowActualSourcesQualityAvailabilityAndCollectableExclusion()
    {
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(SaddleBagKey), Target(PremiumSaddleBagKey, scanned: false)];
        var set = new OrganizationRuleSet([Rule("first", A), Rule("second", B)], targets);
        var bag = Page(InventoryScope.PlayerBag);
        bag.Items.Add(new() { ItemId = Bait, Quantity = 2, IsHq = true, Slot = 1 });
        bag.Items.Add(new() { ItemId = Bait, Quantity = 30, IsCollectable = true, Slot = 2 });
        ContainerSnapshot[] pages = [bag, Page(InventoryScope.SaddleBag, 7), Page(InventoryScope.PremiumSaddleBag, 9),
            Page(InventoryScope.Retainer, 3, A)];
        var all = Plan(set, targets, Fact(), OrganizationSourceScopes.All, pages);
        Assert.Equal(16, all.MatchedQuantities[Bait]);
        Assert.Equal(1, all.AlreadyInPlaceCount);
        Assert.Equal(6, Plan(set, targets, Fact(), OrganizationSourceScopes.PlayerBag, pages).MatchedQuantities[Bait]);
        Assert.Empty(Plan(set, targets, Fact(), OrganizationSourceScopes.PremiumSaddleBag, pages).MatchedQuantities);
        var saddleOnly = all.Moves.First(m => m.SourceScope == InventoryScope.SaddleBag);
        var selected = RetainerOrganizationPlanner.BuildPlan(OrganizationSourceScopes.All, set,
            new() { CharacterKey = "player", Containers = [.. pages] }, targets, id => Fact(id),
            new HashSet<string> { saddleOnly.SelectionKey });
        var report = OrganizationConflictReport.ForPlan(set, selected);
        Assert.Equal(10, report.Quantity);
        Assert.Equal(1, report.InventoryKinds);
        Assert.Equal(7, Assert.Single(selected.Moves).TotalQuantity);
        Assert.Equal(1, set.ResolvedCount);
    }

    [Fact]
    public void PausedOrMissingGroupCannotTurnNameIntoAnUnrestrictedRule()
    {
        var rule = Rule("first", A);
        rule.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        rule.RequireWhitelistSelection = true;
        rule.NameKeywords = "拟饵";
        var store = new ManualOverrideStore();
        OrganizationRuleState State() => new OrganizationRuleSet([rule], [Target(A)], store).States[0];
        Assert.True(State().PausedGroup);
        Assert.Equal(OrganizationRuleStatus.NoConditions, State().Status);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, Fact()));
        rule.WhitelistGroupIds.Add("missing");
        Assert.True(State().MissingGroup);
        Assert.False(State().Active);
        rule.MaterialCategories.Add(MaterialCategoryGroup.FishingTackle);
        Assert.True(State().Active);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, Fact()));
        rule.MaterialCategories.Remove(MaterialCategoryGroup.FishingTackle);
        rule.TargetItemIds.Add(Bait);
        Assert.True(State().Active);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, Fact()));
    }
}
