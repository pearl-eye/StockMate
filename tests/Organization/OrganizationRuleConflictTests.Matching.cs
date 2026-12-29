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
    internal static OrganizationRuleConflict OnlyConfiguredPair(
        IReadOnlyList<RetainerOrganizationRule> rules, ManualOverrideStore store,
        Func<uint, OrganizationItemFact> resolve, params uint[] weapons)
    {
        var targets = rules.Select((rule, i) =>
        {
            rule.AssignedRetainerKeys = [$"retainer-{i}"];
            return Target(rule.AssignedRetainerKeys[0]);
        }).ToArray();
        var set = new OrganizationRuleSet(rules, targets, store);
        var configured = OrganizationRuleConflictDetector.FindConfiguredConflicts(set, store, weapons, resolve);
        var report = OrganizationConflictReport.ForPlan(set, OrganizationPlanResult.Empty, configured);
        return Assert.Single(Assert.Single(report.ByLowerRule).Value);
    }

    private static RetainerOrganizationRule Whitelist(string id, string target, params string[] groups)
    {
        var rule = Rule(id, target);
        rule.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        rule.WhitelistGroupIds = [.. groups];
        return rule;
    }

    private static RetainerOrganizationRule Pinned(string id, string target, params uint[] items)
    {
        var rule = Rule(id, target);
        rule.MaterialCategories.Clear();
        rule.TargetItemIds = [.. items];
        return rule;
    }

    private static void AssertPriority(OrganizationRuleSet set, OrganizationStorageTarget[] targets,
        OrganizationItemFact fact, OrganizationConflictReport report, int first, params int[] others)
    {
        var winner = set.States[first];
        var match = set.Resolve(fact);
        Assert.Same(winner, match.Winner);
        Assert.Same(winner.Rule, RetainerOrganizationPlanner.MatchFirstActiveRule(set.Rules, fact, set.Available));
        var plan = RetainerOrganizationPlanner.BuildPlan(OrganizationSourceScopes.PlayerBag, set.Rules,
            new() { CharacterKey = "player", Containers = [Page(InventoryScope.PlayerBag, id: fact.ItemId)] },
            targets, _ => fact);
        Assert.Equal(winner.Rule.RuleId, Assert.Single(plan.Moves).MatchedRuleId);
        Assert.Equal(others, match.Others.Select(s => s.Index));
        Assert.Equal(others.Length == 0 ? 0 : others.Length + 1, report.RuleCount);
        Assert.Equal(others.Length, report.ByLowerRule.Count);
        foreach (var index in others)
        {
            var lower = set.States[index];
            var pair = Assert.Single(report.ByLowerRule[lower.Rule.RuleId]);
            Assert.Same(winner, pair.Higher);
            Assert.Same(lower, pair.Lower);
            Assert.Equal([fact.ItemId], pair.OverlappingItemIds);
        }
    }

    [Fact]
    public void ThreeRulesReportOnlyTheActualWinnerAndKeepPinPriorityLocal()
    {
        var store = new ManualOverrideStore();
        store.AddRangeToGroup([Bait]);
        var category = Rule("category", A);
        var pin = Pinned("pin", B, Bait);
        pin.NameKeywords = "不会匹配";
        pin.MinItemLevel = 999;
        var group = Whitelist("list", SaddleBagKey, BuiltInWhitelistGroups.DefaultGroupId);
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(SaddleBagKey)];
        var set = new OrganizationRuleSet([category, pin, group], targets, store);
        var fact = Fact(store: store);
        var configured = OrganizationRuleConflictDetector.FindConfiguredConflicts(set, store, [], _ => fact);
        Assert.Equal(Bait, Assert.Single(configured).Key);
        var absent = OrganizationConflictReport.ForPlan(set, OrganizationPlanResult.Empty, configured);
        Assert.Equal(1, absent.ConfiguredOnlyKinds);
        Assert.Equal(0, absent.InventoryKinds);
        Assert.Equal(0, absent.Quantity);
        AssertPriority(set, targets, fact, absent, 0, 1, 2);

        var report = OrganizationConflictReport.ForPlan(set, Plan(set, targets, fact), configured);
        AssertPriority(set, targets, fact, report, 0, 1, 2);
        Assert.Equal(1, report.InventoryKinds);
        Assert.Equal(0, report.ConfiguredOnlyKinds);
        Assert.Equal(4, report.Quantity);
        Assert.Equal(1, set.ResolvedCount);
        Assert.All(report.ByLowerRule.Values, pairs => Assert.Equal(4, Assert.Single(pairs).Quantity));

        category.Enabled = false;
        var next = new OrganizationRuleSet([category, pin, group], targets, store);
        AssertPriority(next, targets, fact, OrganizationConflictReport.ForPlan(next, Plan(next, targets, fact)), 1, 2);
    }

    [Fact]
    public void SimilarRangesNeedRealInventoryAndRespectSourceSelection()
    {
        var food = Fact() with { DisplayName = "鲜鱼派", UiCategoryId = 46, ItemLevel = 710 };
        var all = Rule("all", SaddleBagKey);
        all.MaterialCategories = [MaterialCategoryGroup.Meals];
        var high = Rule("high", A);
        high.MaterialCategories = [MaterialCategoryGroup.Meals];
        high.MinItemLevel = 700;
        var detail = Rule("detail", B);
        detail.MaterialCategories.Clear();
        detail.UiCategoryIds = [46];
        detail.NameKeywords = "饵,鲜鱼";
        detail.MaxItemLevel = 710;
        OrganizationStorageTarget[] targets = [Target(SaddleBagKey), Target(A), Target(B)];
        var set = new OrganizationRuleSet([all, high, detail], targets);
        Assert.Empty(OrganizationRuleConflictDetector.FindConfiguredConflicts(set, new(), [], _ => throw new InvalidOperationException()));
        var page = Page(InventoryScope.SaddleBag, 17);
        var bag = Plan(set, targets, food, OrganizationSourceScopes.PlayerBag, page);
        Assert.Empty(OrganizationConflictReport.ForPlan(set, bag).ByLowerRule);
        var plan = Plan(set, targets, food, OrganizationSourceScopes.All, page);
        var report = OrganizationConflictReport.ForPlan(set, plan);
        Assert.Equal(17, report.Quantity);
        Assert.Equal(1, plan.AlreadyInPlaceCount);
        AssertPriority(set, targets, food, report, 0, 1, 2);
    }

    [Theory]
    [InlineData("match", true)]
    [InlineData("category", false)]
    [InlineData("expansion", false)]
    [InlineData("source", false)]
    [InlineData("master", false)]
    [InlineData("verdict", false)]
    [InlineData("score", false)]
    public void CraftingConditionsAreCheckedAgainstTheSameFactsAsThePlan(string condition, bool overlaps)
    {
        var fact = Fact() with
        {
            IsMaterialInScope = true, UiCategoryId = 48,
            Usage = new MaterialUsageSummary { DirectRecipeCount = 1, DirectMinLevel = 92, DirectMaxLevel = 97, MasterBookUsageCount = 1 },
            EffectiveSources = [AcquisitionSourceType.TimedGathering], EffectiveVerdict = RuleVerdict.PriorityKeep, DifficultyScore = 45,
        };
        var high = Rule("craft", A);
        high.MaterialCategories.Clear();
        high.IncludeCraftingMaterials = true;
        high.CraftingSubCategoryIds = [condition == "category" ? 49u : 48u];
        high.ExpansionBands = [condition == "expansion" ? UsageExpansionBand.Ew6x : UsageExpansionBand.Dt7x];
        high.Sources = [condition == "source" ? AcquisitionSourceType.NpcGilPurchase : AcquisitionSourceType.TimedGathering];
        high.RequireMasterOrExpert = true;
        if (condition == "master")
        {
            fact = fact with { Usage = new MaterialUsageSummary { DirectRecipeCount = 1, DirectMinLevel = 92 } };
        }

        high.VerdictFilter = condition == "verdict" ? OrganizationVerdictFilter.LowDifficultyOnly : OrganizationVerdictFilter.PriorityKeepOnly;
        high.MinDifficultyScore = 40;
        high.MaxDifficultyScore = condition == "score" ? 44 : 50;
        var pin = Pinned("pin", B, Bait);
        OrganizationStorageTarget[] targets = [Target(A), Target(B)];
        var set = new OrganizationRuleSet([high, pin], targets);
        var report = OrganizationConflictReport.ForPlan(set, Plan(set, targets, fact));
        AssertPriority(set, targets, fact, report, overlaps ? 0 : 1, overlaps ? [1] : []);
    }

    [Theory]
    [InlineData("match", true)]
    [InlineData("level", false)]
    [InlineData("name", false)]
    [InlineData("note", false)]
    [InlineData("disabled", false)]
    [InlineData("unassigned", false)]
    [InlineData("unscanned", false)]
    public void MultipleGroupMembershipAndRepeatedReferencesAreCountedOnce(string condition, bool overlaps)
    {
        var store = new ManualOverrideStore();
        var g1 = store.CreateGroup("钓饵").GroupId;
        var g2 = store.CreateGroup("常用").GroupId;
        store.AddRangeToGroup([Bait], g1, "捕鱼");
        store.AddRangeToGroup([Bait], g2);
        var high = Whitelist("high", A, g1, g1, g2);
        var low = Whitelist("low", B, g2);
        high.MaxItemLevel = condition == "level" ? 79 : 80;
        high.NameKeywords = condition == "name" ? "石蚕" : "拟饵";
        high.WhitelistNoteKeyword = condition == "note" ? "留用" : "捕鱼";
        high.Enabled = condition != "disabled";
        if (condition == "unassigned")
        {
            high.AssignedRetainerKeys.Clear();
        }

        OrganizationStorageTarget[] targets = [Target(A, scanned: condition != "unscanned"), Target(B)];
        var set = new OrganizationRuleSet([high, low], targets, store);
        var fact = Fact(store: store);
        var configured = OrganizationRuleConflictDetector.FindConfiguredConflicts(set, store, [], _ => fact);
        Assert.Equal(overlaps ? 1 : 0, configured.Count);
        var report = OrganizationConflictReport.ForPlan(set, Plan(set, targets, fact), configured);
        AssertPriority(set, targets, fact, report, overlaps ? 0 : 1, overlaps ? [1] : []);
        Assert.Equal(overlaps ? 4 : 0, report.Quantity);
    }

    [Fact]
    public void MultiItemReportSeparatesWinnersWithoutDoubleCountingConfigurationAndInventory()
    {
        var high = Pinned("top", A, Bait, Bait + 2);
        var name = Rule("name", B);
        name.MaterialCategories.Clear();
        name.NameKeywords = "石蚕";
        var lower = Pinned("low", C, Bait, Bait + 1, Bait + 2);
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(C)];
        var set = new OrganizationRuleSet([high, name, lower], targets);
        static OrganizationItemFact Resolve(uint id) =>
            id == Bait + 1 ? Fact(id) with { DisplayName = "石蚕" } : Fact(id);
        var configured = OrganizationRuleConflictDetector.FindConfiguredConflicts(set, new(), [], Resolve);
        var bag = Page(InventoryScope.PlayerBag, 7, id: Bait + 1);
        bag.Items.Add(new() { ItemId = Bait, Slot = 1, Quantity = 8 });
        var plan = RetainerOrganizationPlanner.BuildPlan(OrganizationSourceScopes.PlayerBag, set,
            new() { CharacterKey = "player", Containers = [bag] }, targets, Resolve);
        var report = OrganizationConflictReport.ForPlan(set, plan, configured);
        Assert.Equal(2, report.InventoryKinds);
        Assert.Equal(15, report.Quantity);
        Assert.Equal(1, report.ConfiguredOnlyKinds);
        Assert.Equal(3, report.RuleCount);
        var pairs = Assert.Single(report.ByLowerRule).Value;
        Assert.Equal(["top", "name"], pairs.Select(p => p.Higher.Rule.RuleId));
        Assert.Equal([Bait, Bait + 2], pairs[0].OverlappingItemIds);
        Assert.Equal(1, pairs[0].InventoryKinds);
        Assert.Equal(8, pairs[0].Quantity);
        Assert.Equal([Bait + 1], pairs[1].OverlappingItemIds);
        Assert.Equal(7, pairs[1].Quantity);
        Assert.Equal("name", Assert.Single(plan.Moves, m => m.ItemId == Bait + 1).MatchedRuleId);
    }

    [Fact]
    public void LegacyNoteAlsoWorksForItemsWithoutProtectionAndDoesNotBypassOtherFilters()
    {
        var store = new ManualOverrideStore();
        store.SetNote(Bait, "自用备料");
        var note = Rule("note", A);
        note.MaterialCategories.Clear();
        note.WhitelistNoteKeyword = " 备料 ";
        var pin = Pinned("pin", B, Bait);
        var fact = Fact(store: store);
        OrganizationStorageTarget[] targets = [Target(A), Target(B)];
        var set = new OrganizationRuleSet([note, pin], targets, store);
        Assert.False(fact.IsWhitelisted);
        Assert.Equal(Bait, Assert.Single(OrganizationRuleConflictDetector.FindConfiguredConflicts(set, store, [], _ => fact)).Key);
        note.RequireWhitelisted = true;
        var required = new OrganizationRuleSet([note, pin], targets, store);
        Assert.Empty(OrganizationRuleConflictDetector.FindConfiguredConflicts(required, store, [], _ => fact));
    }

    [Fact]
    public void AWeaponInPersonalGroupsHonorsSeriesRoleAndUnion()
    {
        var store = new ManualOverrideStore();
        store.AddRangeToGroup([Bait]);
        var all = Whitelist("all", A);
        var weapon = Whitelist("weapon", B);
        weapon.IncludeSpecialWeapons = true;
        weapon.SpecialWeaponGroups = [SpecialWeaponSeriesGroup.Ultimate];
        weapon.SpecialWeaponRoles = [SpecialWeaponRuleRole.OriginalWeapon];
        var combined = Whitelist("combined", C, BuiltInWhitelistGroups.DefaultGroupId);
        combined.IncludeSpecialWeapons = true;
        var fact = Fact(store: store) with
        {
            SpecialWeaponGroup = SpecialWeaponSeriesGroup.Ultimate, SpecialWeaponRole = SpecialWeaponItemRole.MainWeapon,
        };
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(C)];
        void Verify(OrganizationItemFact current, params int[] expected)
        {
            var set = new OrganizationRuleSet([all, weapon, combined], targets, store);
            var configured = OrganizationRuleConflictDetector.FindConfiguredConflicts(set, store, [Bait], _ => current);
            Assert.Equal(Bait, Assert.Single(configured).Key);
            var report = OrganizationConflictReport.ForPlan(set, Plan(set, targets, current), configured);
            AssertPriority(set, targets, current, report, 0, expected);
            Assert.Equal(1, report.InventoryKinds);
        }

        Verify(fact, 1, 2);
        Verify(fact with { SpecialWeaponRole = SpecialWeaponItemRole.Replica }, 2);
        Verify(fact with { SpecialWeaponGroup = SpecialWeaponSeriesGroup.CombatRelic }, 2);
        store.RemoveProtectionRange([Bait]);
        Verify(fact with { IsWhitelisted = false, WhitelistGroupIds = [] }, 1, 2);
    }
}
