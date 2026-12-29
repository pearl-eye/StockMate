using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationRuleConflictTests
{
    private const string D = "warehouse-d";
    private const string E = "warehouse-e";
    private const uint Filler = Bait + 7;

    private static ContainerSnapshot UniqueSource(string key, bool hq = false)
    {
        var page = Page(ResolveScope(key), 1, key);
        page.Items[0].IsHq = hq;
        return page;
    }

    private static IEnumerable<ContainerSnapshot> FilledPages(string? key, int count, uint id = Filler)
    {
        for (var start = 0; start < count; start += 35)
        {
            var page = new ContainerSnapshot
            {
                Scope = key == null ? InventoryScope.PlayerBag : ResolveScope(key),
                RetainerKey = key != null && !IsAnySaddleBagKey(key) ? key : null,
                Page = 1 + start / 35,
            };
            for (var i = 0; i < 35 && start + i < count; i++)
            {
                page.Items.Add(new() { ItemId = id, Slot = i, Quantity = 99 });
            }

            yield return page;
        }
    }

    private static RetainerCapacityProjection Projection(OrganizationPlanResult plan, string key) =>
        Assert.Single(plan.RetainerProjections, p => p.RetainerKey == key);

    private static void AssertCapacity(OrganizationPlanResult plan, int[] counts, int extra = 0)
    {
        Assert.Equal(counts, plan.RetainerProjections.Select(p => p.OverflowSlotCount));
        Assert.All(plan.RetainerProjections, p =>
            Assert.InRange(p.OverflowSlotCount, 0, Math.Min(p.CurrentUsedSlots - p.OutboundSlots, p.MaxSlots - p.InboundNewSlots)));
        Assert.Equal(counts.Sum(), plan.OverflowByRuleId.GetValueOrDefault("first"));
        Assert.Equal(extra, plan.AdditionalSlotsByRuleId.GetValueOrDefault("first"));
        Assert.Equal(counts.Sum() + extra > 0, plan.CapacityWarning("first") != null);
        Assert.All(plan.Moves.Where(m => !m.CanExecute), move =>
        {
            Assert.Null(move.TargetRetainerKey);
            Assert.Equal(0, move.EstimatedNewTargetSlots);
            Assert.NotEmpty(move.BlockedReason);
        });
    }

    private static OrganizationPlanResult UniqueCapacity(OrganizationStorageTarget[] targets, string[] keys,
        ContainerSnapshot[] pages, string? equipped = null)
    {
        var snapshot = new CharacterInventorySnapshot { CharacterKey = "player", Containers = [.. pages] };
        if (equipped != null)
        {
            snapshot.RetainerEquippedByKey[equipped] = new RetainerEquippedSnapshot { ItemIds = [Bait] };
        }

        return RetainerOrganizationPlanner.BuildPlan(OrganizationSourceScopes.All,
            [Rule("first", keys), Rule("later", E)], snapshot, targets,
            id => id == Bait ? Fact() with { IsUnique = true, StackSize = 1 } : Fact(id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UniqueReservationsFollowRuleOrderAcrossSourcesAndIgnoreQuality(bool twoTargets, bool hq)
    {
        OrganizationStorageTarget[] targets =
        [
            Target(A) with { MaxSlots = 2 }, Target(D) with { MaxSlots = 2 }, Target(B), Target(C), Target(E),
        ];
        string[] keys = twoTargets ? [A, D] : [A];
        ContainerSnapshot[] sources = [UniqueSource(B), UniqueSource(C, hq)];
        var plan = UniqueCapacity(targets, keys,
            [.. sources, .. FilledPages(A, 2), .. (twoTargets ? FilledPages(D, 2) : [])]);
        AssertCapacity(plan, [1, twoTargets ? 1 : 0, 0, 0, 0]);
        Assert.Equal(0, plan.TotalActionableMoves);
        Assert.Equal(keys.Length, plan.TotalOverflowMoves);
        Assert.All(plan.Moves, m =>
        {
            Assert.Equal("first", m.MatchedRuleId);
            Assert.DoesNotContain(E, m.RuleCandidateRetainerKeys);
        });
        Assert.All(plan.RetainerProjections, p => Assert.Equal(0, p.OutboundSlots + p.InboundNewSlots));
        if (!twoTargets)
        {
            var duplicate = Assert.Single(plan.Moves, m => m.Effect == OrganizationMoveEffect.Blocked);
            Assert.Contains("珍稀", duplicate.BlockedReason);
            Assert.Contains("预留", duplicate.BlockedReason);
        }

        var actual = UniqueCapacity(targets, keys, sources);
        Assert.Equal(keys, actual.Moves.Where(m => m.CanExecute).Select(m => m.TargetRetainerKey));
        Assert.Empty(actual.OverflowByRuleId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeldAndEquippedRareItemsBlockReservationEvenWhenAnotherTargetIsFull(bool equipped)
    {
        OrganizationStorageTarget[] targets =
        [
            Target(A), Target(B), Target(C), Target(D) with { MaxSlots = 2 }, Target(E),
        ];
        var pages = new List<ContainerSnapshot> { UniqueSource(B), UniqueSource(C, true) };
        if (!equipped)
        {
            pages.Add(UniqueSource(A, true));
        }

        pages.AddRange(FilledPages(D, 2));
        var plan = UniqueCapacity(targets, [A, D], [.. pages], equipped ? A : null);
        AssertCapacity(plan, [0, 0, 0, 1, 0]);
        Assert.Equal(1, plan.TotalOverflowMoves);
        Assert.Equal(0, plan.TotalActionableMoves);
        Assert.All(plan.Moves, m => Assert.Contains("目标仓库已有同款珍稀物品", m.BlockedReason));
    }

    [Fact]
    public void AppliedAndReservedCopiesStaySeparateAcrossBothSaddlesAndRetainers()
    {
        OrganizationStorageTarget[] targets =
        [
            Target(A), Target(SaddleBagKey) with { MaxSlots = 2 }, Target(PremiumSaddleBagKey) with { MaxSlots = 2 },
            Target(B), Target(C), Target(D), Target(E),
        ];
        var plan = UniqueCapacity(targets, [A, SaddleBagKey, PremiumSaddleBagKey],
            [UniqueSource(B), UniqueSource(C, true), UniqueSource(D), UniqueSource(E, true),
                .. FilledPages(SaddleBagKey, 2), .. FilledPages(PremiumSaddleBagKey, 2)]);
        AssertCapacity(plan, [0, 1, 1, 0, 0, 0, 0]);
        Assert.Equal(A, Assert.Single(plan.Moves, m => m.CanExecute).TargetRetainerKey);
        Assert.Equal(1, plan.RetainerProjections.Sum(p => p.InboundNewSlots));
        Assert.Equal(1, plan.RetainerProjections.Sum(p => p.OutboundSlots));
        Assert.Equal(2, plan.TotalOverflowMoves);
        Assert.Contains("珍稀", Assert.Single(plan.Moves, m => m.Effect == OrganizationMoveEffect.Blocked).BlockedReason);
    }

    [Fact]
    public void OccupiedAndEquippedTargetsCannotBeFreedForAnotherUniqueCopy()
    {
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(C), Target(D), Target(E)];
        var plan = UniqueCapacity(targets, [A, D], [UniqueSource(A), UniqueSource(B), UniqueSource(C, true)], D);
        AssertCapacity(plan, [0, 0, 0, 0, 0]);
        Assert.All(plan.Moves, m => Assert.Equal(OrganizationMoveEffect.Blocked, m.Effect));
        Assert.Equal(0, plan.TotalActionableMoves);
    }

    [Theory]
    [InlineData(70, 70, 70, 1, 0)]
    [InlineData(0, 70, 0, 1, 70)]
    [InlineData(0, 69, 0, 0, 71)]
    public void SeventyOneStacksUseOnlyAvailablePhysicalSaddleSlots(int normal, int premium,
        int missingNormal, int missingPremium, int moved)
    {
        OrganizationStorageTarget[] targets = [Target(SaddleBagKey), Target(PremiumSaddleBagKey)];
        var set = new OrganizationRuleSet([Rule("first", SaddleBagKey, PremiumSaddleBagKey)], targets);
        var plan = Plan(set, targets, Fact(), OrganizationSourceScopes.PlayerBag,
            [.. FilledPages(null, 71, Bait), .. FilledPages(SaddleBagKey, normal), .. FilledPages(PremiumSaddleBagKey, premium)]);
        AssertCapacity(plan, [missingNormal, missingPremium]);
        Assert.Equal(moved * 99, plan.Moves.Where(m => m.CanExecute).Sum(m => m.TotalQuantity));
        if (missingNormal > 0)
        {
            var row = Assert.Single(plan.Moves);
            Assert.Contains("腾出 70 格", row.BlockedReason);
            Assert.Contains("腾出 1 格", row.BlockedReason);
            Assert.Equal(71, row.SourceSlotCount);
        }
    }

    [Theory]
    [InlineData(false, 2, 3, 1)]
    [InlineData(true, 0, 2, 4)]
    public void CustomCapacitiesFollowOrderAndSkipUnavailableWarehouses(bool reverse, int a, int b, int saddle)
    {
        OrganizationStorageTarget[] targets =
        [
            Target(A) with { MaxSlots = 2 }, Target(B) with { MaxSlots = 3 }, Target(SaddleBagKey) with { MaxSlots = 4 },
            Target(C, available: false), Target(PremiumSaddleBagKey, scanned: false),
        ];
        string[] keys = [C, A, B, PremiumSaddleBagKey, SaddleBagKey];
        if (reverse)
        {
            Array.Reverse(keys);
        }

        var plan = Plan(new([Rule("first", keys)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag,
            [.. FilledPages(null, 6, Bait), .. FilledPages(A, 2), .. FilledPages(B, 3), .. FilledPages(SaddleBagKey, 4)]);
        AssertCapacity(plan, [a, b, saddle, 0, 0]);
        Assert.Equal(0, plan.TotalActionableMoves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverflowBeyondAllExistingTargetsNeedsAdditionalStorage(bool two)
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 2 }, Target(B) with { MaxSlots = 1 }, Target(C)];
        var first = two ? Rule("first", A, B) : Rule("first", A);
        var plan = Plan(new([first, Rule("later", C)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag,
            [.. FilledPages(null, 5, Bait), .. FilledPages(A, 2), .. FilledPages(B, 1)]);
        AssertCapacity(plan, [2, two ? 1 : 0, 0], two ? 2 : 3);
        var move = Assert.Single(plan.Moves);
        Assert.Contains("添加目标仓库", move.BlockedReason);
        Assert.Contains(two ? "198 件" : "297 件", move.BlockedReason);
        Assert.Contains("共缺 5 格", plan.CapacityWarning("first"));
        Assert.DoesNotContain(C, move.RuleCandidateRetainerKeys);
    }

    [Fact]
    public void AlreadyPlannedInboundAndOutboundSlotsAreNotAvailableTwice()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 2 }, Target(B)];
        var send = new RetainerOrganizationRule { RuleId = "send", TargetItemIds = [Filler], AssignedRetainerKeys = [B] };
        var plan = Plan(new([send, Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.All,
            [.. FilledPages(null, 4, Bait), .. FilledPages(A, 2)]);
        AssertCapacity(plan, [0, 0], 2);
        var warehouse = Projection(plan, A);
        Assert.Equal(2, warehouse.OutboundSlots);
        Assert.Equal(2, warehouse.InboundNewSlots);
        Assert.Equal(2, warehouse.ProjectedUsedSlots);
        var deposit = Assert.Single(plan.Moves, m => m.TargetRetainerKey == A);
        Assert.Equal(1, deposit.ExecutionOrder);
        Assert.Equal(198, deposit.TotalQuantity);
        Assert.Contains("添加", plan.CapacityWarning("first"));
    }

    [Fact]
    public void ItemsOfDifferentKindsAndQualitiesCompeteForOneBudgetAndRecomputeAfterDeselect()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 2 }];
        var bag = Page(InventoryScope.PlayerBag, 60);
        bag.Items.Add(new() { ItemId = Bait, Slot = 1, IsHq = true, Quantity = 30 });
        bag.Items.Add(new() { ItemId = Bait + 1, Slot = 2, Quantity = 50 });
        var rules = new OrganizationRuleSet([Rule("first", A)], targets);
        var snapshot = new CharacterInventorySnapshot { CharacterKey = "p", Containers = [bag, .. FilledPages(A, 2)] };
        OrganizationPlanResult Build(HashSet<string>? selected) => RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.PlayerBag, rules, snapshot, targets, id => Fact(id), selected);
        var full = Build(null);
        AssertCapacity(full, [2], 1);
        Assert.Contains("添加", Assert.Single(full.Moves, m => m.IsHq).BlockedReason);
        var reduced = Build(full.Moves.Where(m => m.ItemId == Bait).Select(m => m.SelectionKey).ToHashSet());
        AssertCapacity(reduced, [2]);
        AssertCapacity(Build([]), [0]);
        AssertCapacity(Build(null), [2], 1);
    }

    [Fact]
    public void ARealMergeProtectsOnlyTheOriginalStacksItActuallyTouches()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 2 }];
        var original = Page(InventoryScope.Retainer, 90, A);
        original.Items.Add(new() { ItemId = Bait, Quantity = 70, Slot = 1 });
        var bag = Page(InventoryScope.PlayerBag, 9);
        bag.Items.Add(new() { ItemId = Bait + 1, Quantity = 99, Slot = 1 });
        bag.Items.Add(new() { ItemId = Bait + 1, Quantity = 99, Slot = 2 });
        var plan = Plan(new([Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag, bag, original);
        AssertCapacity(plan, [1], 1);
        Assert.Equal(OrganizationMoveEffect.StackIntoExisting, Assert.Single(plan.Moves, m => m.CanExecute).Effect);
        Assert.Equal(0, Projection(plan, A).InboundNewSlots);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void SharingPartialSpaceRequiresKeepingItsOriginalSlot(bool spare, int extra)
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = spare ? 2 : 1 }, Target(SaddleBagKey)];
        var original = Page(InventoryScope.Retainer, 79, A);
        if (spare)
        {
            original.Items.Add(new() { ItemId = Filler, Slot = 1, Quantity = 99 });
        }

        var plan = Plan(new([Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.All,
            original, Page(InventoryScope.PlayerBag, 60), Page(InventoryScope.SaddleBag, 59));
        AssertCapacity(plan, [1, 0], extra);
        Assert.Equal(0, plan.TotalActionableMoves);
        Assert.Equal(!spare, plan.Moves.Any(m => m.BlockedReason.Contains("添加")));
    }

    [Fact]
    public void WholeSourceCannotUseFragmentsOfTwoSeparateTargets()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 1 }, Target(B) with { MaxSlots = 1 }];
        var bag = Page(InventoryScope.PlayerBag, 59);
        bag.Items.Add(new() { ItemId = Bait, Slot = 1, Quantity = 59 });
        bag.Items.Add(new() { ItemId = Bait, Slot = 2, Quantity = 60 });
        var plan = Plan(new([Rule("first", A, B)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag,
            [bag, .. FilledPages(A, 1), .. FilledPages(B, 1)]);
        AssertCapacity(plan, [1, 1], 1);
        Assert.Contains("还有 60 件", Assert.Single(plan.Moves).BlockedReason);
    }

    [Fact]
    public void PreservingSeveralPartialStacksDoesNotExcludeAnotherItemThatCanFit()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 3 }];
        var target = Page(InventoryScope.Retainer, 79, A);
        target.Items.Add(new() { ItemId = Bait, Slot = 1, Quantity = 79 });
        target.Items.Add(new() { ItemId = Filler, Slot = 2, Quantity = 99 });
        var bag = Page(InventoryScope.PlayerBag, 65);
        bag.Items.Add(new() { ItemId = Bait, Slot = 1, Quantity = 65 });
        bag.Items.Add(new() { ItemId = Bait + 1, Slot = 2, Quantity = 99 });
        var plan = Plan(new([Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag, bag, target);
        AssertCapacity(plan, [3]);
        Assert.Contains("腾出 2 格", Assert.Single(plan.Moves, m => m.ItemId == Bait).BlockedReason);
        Assert.DoesNotContain(plan.Moves, m => m.BlockedReason.Contains("添加"));

        bag.Items.RemoveAt(2);
        var single = Plan(new([Rule("first", A)], targets), targets, Fact(), OrganizationSourceScopes.PlayerBag, bag, target);
        AssertCapacity(single, [1]);
    }

    [Fact]
    public void AdditionalStorageForUniqueItemsMustUseDifferentWarehouses()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 1 }, Target(B), Target(C), Target(E)];
        var plan = UniqueCapacity(targets, [A],
            [Page(InventoryScope.PlayerBag, 99, id: Bait + 1), UniqueSource(B), UniqueSource(C, true)]);
        AssertCapacity(plan, [0, 0, 0, 0], 2);
        Assert.Equal(1, plan.TotalActionableMoves);
        Assert.All(plan.Moves.Where(m => m.IsUnique), m => Assert.Contains("每个仓库", m.BlockedReason));
        Assert.Contains("合计", plan.CapacityWarning("first"));
    }

    [Fact]
    public void OrdinaryAndUniqueShareTheSamePhysicalSlotLimit()
    {
        OrganizationStorageTarget[] targets = [Target(A) with { MaxSlots = 1 }, Target(B) with { MaxSlots = 1 }, Target(C), Target(E)];
        var bag = Page(InventoryScope.PlayerBag, 99, id: Bait + 1);
        var plan = UniqueCapacity(targets, [A, B], [bag, .. FilledPages(A, 1), .. FilledPages(B, 1), UniqueSource(C)]);
        AssertCapacity(plan, [1, 1, 0, 0]);
        Assert.Contains(Target(B).Name, Assert.Single(plan.Moves, m => m.IsUnique).BlockedReason);
        Assert.Equal(0, plan.TotalActionableMoves);
    }
}
