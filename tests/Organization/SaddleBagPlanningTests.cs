using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class SaddleBagPlanningTests
{
    private const string Saddle = OrganizationStorageKeys.SaddleBagKey;
    private const string Premium = OrganizationStorageKeys.PremiumSaddleBagKey;
    private const string Retainer = "0123456789abcdef";
    private const uint UniqueId = 14221;
    private static readonly DateTime Session = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(Saddle, false, true, false, "尚未解锁")]
    [InlineData(Saddle, null, false, false, "尚未确认")]
    [InlineData(Saddle, true, false, true, "")]
    [InlineData(Premium, false, true, false, "尚未解锁")]
    [InlineData(Premium, true, false, false, "未开通")]
    [InlineData(Premium, true, null, false, "尚未确认")]
    [InlineData(Premium, true, true, true, "")]
    public void PermissionAndBothCurrentPagesAreRequired(
        string key, bool? unlocked, bool? premium, bool usable, string reason)
    {
        var scope = OrganizationStorageKeys.ResolveScope(key);
        var live = new InventoryLiveContext { SessionStartedAtUtc = Session, PremiumSaddleBagAvailable = premium };
        var pages = new List<ContainerSnapshot> { Page(key, Stack(1001)), Page(key) };
        pages[1].Page = 2;
        OrganizationStorageTarget Evaluate(bool pending = false) => OrganizationStorageTarget.FromSaddleBag(
            InventoryValidityEvaluator.EvaluateLogicalContainerPages(scope, null, pages, live), unlocked, premium, pending);

        var target = Evaluate();
        Assert.Equal(usable, target.CanExecute);
        Assert.Contains(reason, target.UnavailableReason);
        Assert.Equal(1, target.CachedItemCount);
        Assert.False(Evaluate(pending: true).CanExecute);

        pages[1].LastScannedAtUtc = Session.AddDays(-1);
        Assert.False(Evaluate().CanExecute);
        pages.RemoveAt(1);
        Assert.False(Evaluate().CanExecute);
        Assert.NotEmpty(Evaluate().UnavailableReason);
    }

    [Fact]
    public void OldOrPendingInventoriesAreDisplayOnlyAndDoNotEnterFallbackPool()
    {
        var retainer = new RetainerScanInfo(0, Retainer, "雇员甲", true, true, true, Session, 1);
        var pending = OrganizationStorageTarget.FromRetainer(retainer, refreshPending: true);
        var stale = Target(Saddle) with { IsScannedThisSession = false };
        var snapshot = Snapshot(Page(Saddle, Stack(1001)), Page(Retainer, Stack(1001)), Page(null, Stack(1001)));

        var plan = Plan(snapshot, [Rule(1001, Saddle, Retainer, Premium)], [stale, pending, Target(Premium)]);
        var move = Assert.Single(plan.Moves);
        Assert.Equal(InventoryScope.PlayerBag, move.SourceScope);
        Assert.Equal(Premium, move.TargetRetainerKey);
        Assert.Equal([Premium], move.RuleCandidateRetainerKeys);
        Assert.All(plan.RetainerProjections.Where(p => p.RetainerKey != Premium), projection =>
        {
            Assert.False(projection.IsAvailable);
            Assert.Equal(1, projection.CurrentUsedSlots);
            Assert.Equal(1, projection.ProjectedUsedSlots);
        });
    }

    [Fact]
    public void WholeStacksSplitByTargetAndOverflowWithoutDoubleCounting()
    {
        var first = Page(null, Stack(1001, 30), Stack(1001, 50), Stack(1001, 50));
        var second = Page(null, Stack(1001, 70), Stack(1001, 100));
        second.Page = 2;
        var snapshot = Snapshot(first, second, Page(Saddle, Stack(1001, 70)), Page(Retainer, Stack(1001, 30)));
        var targets = new[] { Target(Saddle, 1), Target(Premium, 1), Target(Retainer, 1) };
        var rules = new[] { Rule(1001, Saddle, Premium, Retainer) };
        var plan = Plan(snapshot, rules, targets);

        Assert.Equal(3, plan.TotalActionableMoves);
        Assert.Equal(1, plan.TotalOverflowMoves);
        var saddle = Assert.Single(plan.Moves, move => move.TargetRetainerKey == Saddle);
        var premium = Assert.Single(plan.Moves, move => move.TargetRetainerKey == Premium);
        var retainer = Assert.Single(plan.Moves, move => move.TargetRetainerKey == Retainer);
        var overflow = Assert.Single(plan.Moves, move => !move.CanExecute);
        Assert.Equal([(1, 0, 30)], saddle.SourceSlots);
        Assert.Equal([(1, 1, 50), (1, 2, 50)], premium.SourceSlots);
        Assert.Equal([(2, 0, 70)], retainer.SourceSlots);
        Assert.Equal([(2, 1, 100)], overflow.SourceSlots);
        Assert.Equal(200, plan.Moves.Where(static move => move.CanExecute).Sum(static move => move.TotalQuantity));
        Assert.Equal(1, plan.Moves.Sum(static move => move.EstimatedNewTargetSlots));
        Assert.All(plan.RetainerProjections, projection => Assert.Equal(1, projection.ProjectedUsedSlots));

        var selectionKey = Assert.Single(plan.Moves.Select(static m => m.SelectionKey).Distinct());
        Assert.Equal(4, plan.Moves.Select(static m => m.EntryKey).Distinct().Count());
        Assert.Empty(Plan(snapshot, rules, targets, keys: []).Moves);
        Assert.Equal(4, Plan(snapshot, rules, targets, keys: [selectionKey]).Moves.Count);
    }

    [Fact]
    public void RuleOrderWinsOverPartialStacksAndDifferentQualityNeverMerges()
    {
        var snapshot = Snapshot(
            Page(null, Stack(1001, 50), Stack(1001, 10, hq: true)),
            Page(Premium, Stack(1001, 40)));
        var plan = Plan(snapshot, [Rule(1001, Saddle, Premium)], [Target(Saddle, 1), Target(Premium, 1)]);
        Assert.Equal(Saddle, Assert.Single(plan.Moves, static m => !m.IsHq).TargetRetainerKey);
        var blocked = Assert.Single(plan.Moves, static m => m.IsHq);
        Assert.False(blocked.CanExecute);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, blocked.Effect);
        Assert.Equal(0, blocked.EstimatedNewTargetSlots);
    }

    [Fact]
    public void WholeSourceSlotCanFillSeveralPartialStacksInOneTarget()
    {
        var snapshot = Snapshot(Page(null, Stack(1001, 40)), Page(Saddle, Stack(1001, 80), Stack(1001, 80)));
        var plan = Plan(snapshot, [Rule(1001, Saddle)], [Target(Saddle, 2)]);
        var move = Assert.Single(plan.Moves);
        Assert.Equal(OrganizationMoveEffect.StackIntoExisting, move.Effect);
        Assert.Equal(40, move.TotalQuantity);
        Assert.Equal(2, Assert.Single(plan.RetainerProjections).ProjectedUsedSlots);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlySuccessfulDeparturesMakeRoomForAnotherSource(bool hasSpace)
    {
        var snapshot = Snapshot(Page(null, Stack(1001)), Page(Saddle, Stack(1002)), Page(Premium, Stack(1003)));
        var plan = Plan(snapshot, [Rule(1001, Saddle), Rule(1002, Premium)],
            [Target(Saddle, 1), Target(Premium, hasSpace ? 2 : 1)]);
        Assert.Equal(hasSpace ? 2 : 0, plan.TotalActionableMoves);
        var saddle = Assert.Single(plan.RetainerProjections, static p => p.RetainerKey == Saddle);
        Assert.Equal(1, saddle.ProjectedUsedSlots);
        Assert.Equal(hasSpace ? 1 : 0, saddle.OutboundSlots);
        Assert.Equal(hasSpace ? 1 : 0, saddle.InboundNewSlots);
        if (hasSpace)
        {
            Assert.Equal(0, Assert.Single(plan.Moves, static m => m.SourceScope == InventoryScope.SaddleBag).ExecutionOrder);
            Assert.Equal(1, Assert.Single(plan.Moves, static m => m.SourceScope == InventoryScope.PlayerBag).ExecutionOrder);
        }
    }

    [Fact]
    public void MutualTransfersShareOneVacancyAcrossThreeRounds()
    {
        var snapshot = Snapshot(
            Page(Saddle, Stack(1001, 100), Stack(1001, 100)),
            Page(Premium, Stack(1002, 100)),
            Page(null, Stack(1004, 50)));
        var plan = Plan(snapshot, [Rule(1001, Premium), Rule(1002, Saddle), Rule(1004, Retainer)],
            [Target(Saddle, 2), Target(Premium, 2), Target(Retainer)]);
        Assert.Equal(4, plan.TotalActionableMoves);
        Assert.Equal(0, Assert.Single(plan.Moves, static m => m.ItemId == 1004).ExecutionOrder);
        Assert.Equal(1, Assert.Single(plan.Moves, static m => m.ItemId == 1002).ExecutionOrder);
        var split = plan.Moves.Where(static m => m.ItemId == 1001).OrderBy(static m => m.ExecutionOrder).ToList();
        Assert.Equal([0, 2], split.Select(static m => m.ExecutionOrder));
        Assert.Equal([0, 1], split.SelectMany(static m => m.SourceSlots).Select(static s => s.Slot));
        Assert.Single(split.Select(static m => m.SelectionKey).Distinct());
        Assert.Equal(2, split.Select(static m => m.EntryKey).Distinct().Count());
        Assert.All(plan.RetainerProjections, static p => Assert.True(p.ProjectedUsedSlots <= p.MaxSlots));
    }

    [Theory]
    [InlineData("bag", "已有同款珍稀")]
    [InlineData("armory", "已有同款珍稀")]
    [InlineData("unknown", "未能确认")]
    [InlineData("target", "目标仓库已有")]
    [InlineData("equippedRetainer", "目标仓库已有")]
    public void UniqueConflictIncludesUnselectedPlayerStockArmoryAndTarget(string location, string reason)
    {
        var snapshot = Snapshot(Page(Saddle, Stack(UniqueId)));
        switch (location)
        {
            case "bag":
                snapshot.Containers.Add(Page(null, Stack(UniqueId, hq: true)));
                break;
            case "armory":
                snapshot.ArmoryAndEquippedItemIds.Add(UniqueId);
                break;
            case "target":
                snapshot.Containers.Add(Page(Retainer, Stack(UniqueId, hq: true)));
                break;
            case "equippedRetainer":
                snapshot.RetainerEquippedByKey[Retainer] = new RetainerEquippedSnapshot { ItemIds = [UniqueId] };
                break;
        }

        var plan = Plan(snapshot, [Rule(UniqueId, Retainer)], [Target(Saddle), Target(Retainer)],
            OrganizationSourceScopes.SaddleBag, context: new(true, location != "unknown"));
        var move = Assert.Single(plan.Moves);
        Assert.True(move.IsUnique);
        Assert.False(move.CanExecute);
        Assert.Contains(reason, move.BlockedReason);
        Assert.Equal(0, plan.TotalOverflowMoves);
        Assert.All(plan.RetainerProjections, static projection => Assert.Equal(0, projection.NetSlotDelta));
    }

    [Fact]
    public void TransitReserveUsesOnlySelectedSuccessfulBagDepartures()
    {
        var snapshot = Snapshot(Page(Saddle, Stack(1001, 100)));
        for (var page = 1; page <= 4; page++)
        {
            var items = Enumerable.Range(0, page == 4 ? 34 : 35).Select(_ => Stack(2000)).ToArray();
            if (page == 1)
            {
                items[0] = Stack(1002);
            }

            var bag = Page(null, items);
            bag.Page = page;
            snapshot.Containers.Add(bag);
        }

        var rules = new[] { Rule(1001, Retainer), Rule(1002, Premium) };
        var targets = new[] { Target(Saddle), Target(Retainer), Target(Premium) };
        var plan = Plan(snapshot, rules, targets);
        Assert.Equal(2, plan.TotalActionableMoves);
        var transfer = Assert.Single(plan.Moves, static m => m.ItemId == 1001);
        Assert.Equal(1, transfer.ExecutionOrder);
        var selected = Plan(snapshot, rules, targets, keys: [transfer.SelectionKey]);
        var blocked = Assert.Single(selected.Moves);
        Assert.Equal(OrganizationMoveEffect.Blocked, blocked.Effect);
        Assert.Contains("背包中转", blocked.BlockedReason);
        Assert.Equal(0, selected.TotalActionableMoves);
        Assert.All(selected.RetainerProjections, static p => Assert.Equal(0, p.NetSlotDelta));

        var direct = Plan(snapshot, [Rule(1001, Premium)], targets, OrganizationSourceScopes.SaddleBag);
        Assert.True(Assert.Single(direct.Moves).CanExecute);
    }

    [Fact]
    public void PendingBagAndUnsafeItemsCannotConsumeCapacity()
    {
        var snapshot = Snapshot(Page(null, Stack(1001), Stack(1002), Stack(1003), Stack(1004)));
        snapshot.Containers[0].Items[1].IsCollectable = true;
        snapshot.Containers[0].HasCollectableMetadata = false;
        var rule = Rule(1001, Saddle);
        rule.TargetItemIds = [1001, 1002, 1003, 1004];
        var plan = Plan(snapshot, [rule], [Target(Saddle)], context: new(false, true));
        var move = Assert.Single(plan.Moves);
        Assert.Equal(1001u, move.ItemId);
        Assert.False(move.CanExecute);
        Assert.Contains("背包尚未完整读取", move.BlockedReason);
        Assert.Equal(0, Assert.Single(plan.RetainerProjections).ProjectedUsedSlots);
    }

    private static OrganizationPlanResult Plan(
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<RetainerOrganizationRule> rules,
        IReadOnlyList<OrganizationStorageTarget> targets,
        OrganizationSourceScopes scopes = OrganizationSourceScopes.All,
        HashSet<string>? keys = null,
        OrganizationPlanningContext? context = null) =>
        RetainerOrganizationPlanner.BuildPlan(scopes, rules, snapshot, targets, FactFor, keys, context: context);

    private static RetainerOrganizationRule Rule(uint itemId, params string[] keys) => new()
    {
        RuleId = $"r{itemId}",
        TargetItemIds = [itemId],
        AssignedRetainerKeys = [.. keys],
    };

    private static OrganizationStorageTarget Target(string key, int maxSlots = 70) => new(
        key, OrganizationStorageKeys.ResolveScope(key), key, 0, true, maxSlots, 0, IsScannedThisSession: true);

    private static OrganizationItemFact FactFor(uint itemId) => new(
        itemId, $"物品{itemId}", 0u, itemId == UniqueId ? 1u : 100u, 33u, false,
        MaterialUsageSummary.Empty, [], RuleVerdict.HighDifficulty, false, string.Empty,
        IsUnique: itemId == UniqueId, IsQuestOrUnmovable: itemId == 1003, CanBeCollectable: itemId == 1004);

    private static CharacterInventorySnapshot Snapshot(params ContainerSnapshot[] pages) =>
        new() { Containers = [.. pages] };

    private static ItemStackSnapshot Stack(uint itemId, int quantity = 1, bool hq = false) =>
        new() { ItemId = itemId, Quantity = quantity, IsHq = hq };

    private static ContainerSnapshot Page(string? key, params ItemStackSnapshot[] items)
    {
        for (var slot = 0; slot < items.Length; slot++)
        {
            items[slot].Slot = slot;
        }

        return new ContainerSnapshot
        {
            Scope = key is null ? InventoryScope.PlayerBag : OrganizationStorageKeys.ResolveScope(key),
            RetainerKey = key == Retainer ? key : null,
            Page = 1,
            LastScannedAtUtc = Session.AddMinutes(1),
            Items = [.. items],
        };
    }
}
