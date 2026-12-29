using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationRuleConflictTests
{
    private static OrganizationFactRevision Inputs() =>
        new("player", 1, 1, true, new Dictionary<uint, SpecialWeaponClassification>());

    [Fact]
    public void UnchangedFramesAndStockRefreshReuseFactsAndConfiguration()
    {
        var store = new ManualOverrideStore();
        store.AddRangeToGroup([Bait, Bait + 1]);
        var reads = 0;
        var cache = new OrganizationRuleAnalysis(store, id =>
        {
            reads++;
            return Fact(id, store);
        });
        var revision = Inputs();
        RetainerOrganizationRule[] rules = [Whitelist("high", A), Pinned("pin", B, Bait, Bait + 1)];
        OrganizationStorageTarget[] targets = [Target(A), Target(B)];
        Assert.True(cache.Update(revision, 1, rules, targets));
        var configured = cache.Configured;
        var original = cache.RuleSet;
        Assert.Equal(2, reads);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "player",
            Containers = [Page(InventoryScope.PlayerBag, 7), Page(InventoryScope.Retainer, 5, B, Bait + 1)],
        };
        OrganizationPlanResult Preview(OrganizationSourceScopes sources) =>
            RetainerOrganizationPlanner.BuildPlan(sources, cache.RuleSet, snapshot, targets, cache.ResolveFact);
        var bag = Preview(OrganizationSourceScopes.PlayerBag);
        var report = cache.Dashboard(bag);
        Assert.Equal(7, report.Quantity);
        Assert.Equal(1, report.InventoryKinds);
        Assert.Equal(1, report.ConfiguredOnlyKinds);
        Assert.Equal([Bait, Bait + 1], Assert.Single(report.ByLowerRule["pin"]).OverlappingItemIds);
        for (var i = 0; i < 100; i++)
        {
            Assert.False(cache.Update(revision, 1, rules, [.. targets]));
            Assert.Same(report, cache.Dashboard(bag));
        }

        targets[0] = targets[0] with { CachedItemCount = 175, LastScannedAtUtc = DateTime.UtcNow };
        Assert.False(cache.Update(revision, 1, rules, targets));
        var all = cache.Dashboard(Preview(OrganizationSourceScopes.All));
        Assert.Equal(12, all.Quantity);
        Assert.Equal(2, all.InventoryKinds);
        Assert.Equal(0, all.ConfiguredOnlyKinds);
        snapshot.Containers[0] = Page(InventoryScope.PlayerBag, 3);
        Assert.Equal(3, cache.Dashboard(Preview(OrganizationSourceScopes.PlayerBag)).Quantity);
        Assert.Same(original, cache.RuleSet);
        Assert.Same(configured, cache.Configured);
        Assert.Equal(2, original.ResolvedCount);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void LargeWhitelistResolvesOnlyCrossRuleCandidatesAndReusesThemForInventory()
    {
        var store = new ManualOverrideStore();
        var groups = Enumerable.Range(0, 20).Select(i => store.CreateGroup($"分组{i}").GroupId).ToArray();
        var ids = Enumerable.Range(0, 3000).Select(i => Bait + (uint)i).ToArray();
        for (var i = 0; i < ids.Length; i++)
        {
            store.SetItemGroups(ids[i], [groups[i % 20], groups[(i + 1) % 20]]);
        }

        var reads = 0;
        var cache = new OrganizationRuleAnalysis(store, id =>
        {
            reads++;
            return Fact(id, store);
        });
        var revision = Inputs();
        var targets = Enumerable.Range(0, 10).Select(i => Target($"store-{i}")).ToArray();
        var rules = targets.Select((t, i) => Whitelist($"rule-{i}", t.StorageKey, groups[i * 2], groups[i * 2 + 1])).ToArray();
        Assert.True(cache.Update(revision, 1, rules, targets));
        Assert.Equal(1500, reads);
        Assert.Equal(1500, cache.Configured.Count);
        for (var i = 0; i < 3; i++)
        {
            rules[i].WhitelistGroupIds.Clear();
        }

        Assert.True(cache.Update(revision, 2, rules, targets));
        Assert.Equal(3000, reads);
        Assert.Equal(3000, cache.RuleSet.ResolvedCount);
        var report = cache.Dashboard(OrganizationPlanResult.Empty);
        Assert.Equal(3000, report.ConfiguredOnlyKinds);
        Assert.Equal(9, report.ByLowerRule.Count);
        Assert.All(report.ByLowerRule.Values, pairs => Assert.Equal(0, Assert.Single(pairs).Higher.Index));
        Assert.False(cache.Update(revision, 2, rules, targets));
        Assert.Same(report, cache.Dashboard(OrganizationPlanResult.Empty));
        Assert.Same(rules[0], cache.RuleSet.Resolve(cache.ResolveFact(Bait)).Winner!.Rule);
        Assert.Equal(3000, reads);
    }

    [Fact]
    public void PermissionScanAndRemovalChangesPromoteNextEligibleRuleWithoutReparsingFacts()
    {
        var store = new ManualOverrideStore();
        var reads = 0;
        var cache = new OrganizationRuleAnalysis(store, id => { reads++; return Fact(id); });
        var revision = Inputs();
        RetainerOrganizationRule[] rules =
        [
            Pinned("premium", PremiumSaddleBagKey, Bait), Pinned("normal", SaddleBagKey, Bait),
            Pinned("retainer", A, Bait), Pinned("last", B, Bait),
        ];
        var standard = Target(SaddleBagKey, false);
        var premium = Target(PremiumSaddleBagKey, false);

        void Verify(OrganizationStorageTarget[] targets, int first, params int[] others)
        {
            Assert.True(cache.Update(revision, 1, rules, targets));
            var plan = Plan(cache.RuleSet, targets, Fact());
            AssertPriority(cache.RuleSet, targets, Fact(), cache.Dashboard(plan), first, others);
            Assert.Equal(others.Length > 0, cache.Configured.ContainsKey(Bait));
        }

        Verify([standard, premium, Target(A), Target(B)], 2, 3);
        standard = Target(SaddleBagKey, scanned: false);
        Verify([standard, premium, Target(A), Target(B)], 2, 3);
        Assert.Equal(OrganizationRuleStatus.AwaitingScan, cache.RuleSet.States[1].Status);
        standard = Target(SaddleBagKey);
        Verify([standard, premium, Target(A), Target(B)], 1, 2, 3);
        premium = Target(PremiumSaddleBagKey);
        Verify([standard, premium, Target(A), Target(B)], 0, 1, 2, 3);
        Verify([standard, Target(PremiumSaddleBagKey, false), Target(A, false), Target(B)], 1, 3);
        Verify([Target(B)], 3);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void ReorderingEditingAssigningAndDeletingRulesUpdatesTheDisplayedWinner()
    {
        var rules = new RetainerOrganizationStore();
        var high = rules.AddRule("player", Pinned("first", A, Bait));
        var other = rules.AddRule("player", Pinned("second", B, Bait));
        var revision = Inputs();
        var cache = new OrganizationRuleAnalysis(new(), id => Fact(id));
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(C)];
        void Verify(string winner, string destination, string? lower)
        {
            Assert.True(cache.Update(revision, rules.Revision, rules.GetRules("player"), targets));
            var plan = Plan(cache.RuleSet, targets, Fact());
            var move = Assert.Single(plan.Moves);
            Assert.Equal(winner, move.MatchedRuleId);
            Assert.Equal(destination, move.TargetRetainerKey);
            Assert.Equal(winner, RetainerOrganizationPlanner.MatchFirstActiveRule(
                cache.RuleSet.Rules, Fact(), cache.RuleSet.Available)!.RuleId);
            var report = cache.Dashboard(plan);
            if (lower == null)
            {
                Assert.Empty(cache.Configured);
                Assert.Empty(report.ByLowerRule);
                return;
            }

            var pair = Assert.Single(report.ByLowerRule[lower]);
            Assert.Equal(winner, pair.Higher.Rule.RuleId);
            Assert.True(pair.Higher.Index < pair.Lower.Index);
            Assert.Equal([Bait], pair.OverlappingItemIds);
        }

        Verify(high.RuleId, A, other.RuleId);
        Assert.True(rules.MoveRule("player", 1, 0));
        Verify(other.RuleId, B, high.RuleId);
        Assert.True(rules.AssignRetainerToRule("player", C, other.RuleId, 0));
        Verify(other.RuleId, C, high.RuleId);
        Assert.True(rules.AssignRetainerToRule("player", B, other.RuleId, 0));
        Verify(other.RuleId, B, high.RuleId);
        other.Enabled = false;
        rules.TouchRevision();
        Verify(high.RuleId, A, null);
        other.Enabled = true;
        other.TargetItemIds.Clear();
        rules.TouchRevision();
        Verify(high.RuleId, A, null);
        other.TargetItemIds.Add(Bait);
        rules.TouchRevision();
        Verify(other.RuleId, B, high.RuleId);
        Assert.True(rules.UnassignRetainer("player", A));
        Verify(other.RuleId, B, null);
        Assert.True(rules.AssignRetainerToRule("player", A, high.RuleId));
        Verify(other.RuleId, B, high.RuleId);
        Assert.True(rules.RemoveRule("player", other.RuleId));
        Verify(high.RuleId, A, null);
    }

    [Fact]
    public void RenameClearAndDeleteGroupKeepOtherBranchesOfTheRule()
    {
        var rules = new RetainerOrganizationStore();
        var store = new ManualOverrideStore(organizationRules: rules);
        var id = store.CreateGroup("钓饵").GroupId;
        store.AddRangeToGroup([Bait], id);
        var group = rules.AddRule("player", Whitelist("list", A, id));
        rules.AddRule("player", Pinned("pin", B, Bait));
        var revision = Inputs();
        OrganizationStorageTarget[] targets = [Target(A), Target(B)];
        var cache = new OrganizationRuleAnalysis(store, item => Fact(item, store));
        void Check(bool configured, bool inventory)
        {
            Assert.True(cache.Update(revision, rules.Revision, rules.GetRules("player"), targets));
            Assert.Equal(configured, cache.Configured.ContainsKey(Bait));
            var plan = Plan(cache.RuleSet, targets, cache.ResolveFact(Bait));
            Assert.Equal(inventory ? 1 : 0, cache.Dashboard(plan).InventoryKinds);
            Assert.Equal(inventory ? A : B, Assert.Single(plan.Moves).TargetRetainerKey);
        }

        Check(true, true);
        Assert.True(store.RenameGroup(id, "稀有鱼"));
        Check(true, true);
        Assert.Equal("稀有鱼", group.FormatConditionSummary(resolveWhitelistGroupName: store.GetGroupName));
        Assert.Equal(1, store.RemoveRangeFromGroup([Bait], id));
        Check(false, false);
        store.AddRangeToGroup([Bait], id);
        Check(true, true);
        Assert.True(store.DeleteGroup(id));
        Check(false, false);
        Assert.True(cache.RuleSet.States[0].PausedGroup);
        Assert.Equal(OrganizationRuleStatus.NoConditions, cache.RuleSet.States[0].Status);
        group.MaterialCategories.Add(MaterialCategoryGroup.FishingTackle);
        rules.TouchRevision();
        Check(false, true);
    }

    [Fact]
    public void CharacterKnowledgePolicyAndCatalogArePartOfTheFactCacheKey()
    {
        var store = new ManualOverrideStore();
        var revision = Inputs() with { Ready = false };
        var reads = 0;
        var cache = new OrganizationRuleAnalysis(store, id =>
        {
            reads++;
            revision.Weapons.TryGetValue(id, out var weapon);
            return Fact(id) with { SpecialWeaponGroup = weapon?.Group, SpecialWeaponRole = weapon?.Role };
        });
        var weaponRule = Whitelist("weapon", C);
        weaponRule.IncludeSpecialWeapons = true;
        var pin1 = Pinned("first", A, Bait);
        var pin2 = Pinned("second", B, Bait);
        RetainerOrganizationRule[] rules = [weaponRule, pin1, pin2];
        void Check(int count, int expectedReads)
        {
            Assert.True(cache.Update(revision, 1, rules, [Target(A), Target(B), Target(C)]));
            var report = cache.Dashboard(OrganizationPlanResult.Empty);
            Assert.Equal(count, report.RuleCount);
            Assert.Equal(expectedReads, reads);
        }

        Check(0, 0);
        revision = revision with { Ready = true };
        Check(2, 1);
        revision = revision with { Knowledge = 2 };
        Check(2, 2);
        revision = revision with { Policy = 2 };
        Check(2, 3);
        revision = revision with { Weapons = new Dictionary<uint, SpecialWeaponClassification>
        {
            [Bait] = new(Bait, 1, "test", "绝境战", SpecialWeaponSeriesGroup.Ultimate, 1, "", "", 1, SpecialWeaponItemRole.MainWeapon, Bait),
        } };
        Check(3, 4);
        Assert.Same(weaponRule, cache.Configured[Bait].Winner!.Rule);
        revision = revision with { CharacterKey = "other" };
        rules = [pin2, pin1];
        Check(2, 5);
        Assert.Same(pin2, cache.Configured[Bait].Winner!.Rule);
        revision = revision with { Ready = false };
        Check(0, 5);
        Assert.Empty(cache.Configured);
        revision = revision with { Ready = true };
        Check(2, 6);
    }
}
