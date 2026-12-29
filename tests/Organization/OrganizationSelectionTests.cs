using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed class OrganizationSelectionTests
{
    private const string Player = "player";
    private const string First = "first";
    private const string Second = "second";
    private const string Warehouse = "warehouse";
    private const uint Keep = 20001;
    private const uint Move = 20002;
    private static readonly DateTime Session = DateTime.UnixEpoch.AddDays(20);
    private static readonly OrganizationPlanningContext Ready = new(true, true);
    private readonly OrganizationSelection selection = new();
    private readonly CharacterInventorySnapshot snapshot = new() { CharacterKey = Player };
    private readonly OrganizationStorageTarget[] targets =
        [Target(First), Target(Second), Target(SaddleBagKey), Target(PremiumSaddleBagKey), Target(Warehouse)];

    public OrganizationSelectionTests() => this.selection.UpdateSession(Player, Session);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BagRefreshOnlyMovesTheOtherStackEvenWhenPreviewIsRedrawn(bool redraw)
    {
        var path = Path.Combine(Path.GetTempPath(), $"StockMate-selection-{Guid.NewGuid():N}");
        var inventory = new InventoryLifecycleCoordinator(new InventoryCacheStore(path),
            id => new ItemMetadata(id, $"物品{id}", 0, 33, false, 99), Session);
        inventory.SwitchCharacter(Player, Player, Session);
        var rules = this.Rules();
        OrganizationPlanResult Refresh()
        {
            var ready = inventory.IsLocalInventoryCurrent(false, false);
            var context = new OrganizationPlanningContext(ready, true);
            var stock = inventory.CurrentSnapshot!;
            this.selection.Reconcile(stock, context, rules.Available);
            return this.Plan(rules, stock, ready ? OrganizationSourceScopes.PlayerBag : OrganizationSourceScopes.None, context);
        }

        Assert.True(inventory.CommitAtomicPlayerScope(InventoryScope.PlayerBag,
            [[Stack(Keep, 4), Stack(Move, 1, 1)], [], [], []], Session));
        var keep = Assert.Single(Refresh().Moves, m => m.ItemId == Keep);
        this.selection.SetSelected(keep, false);
        Assert.Equal(Move, Assert.Single(Refresh().Moves).ItemId);
        var revision = this.selection.Revision;
        for (var i = 2; i <= 6; i++)
        {
            var now = Session.AddSeconds(i);
            inventory.NotifyScopesChanged(InventoryRefreshScopes.PlayerBag, now);
            Assert.False(inventory.IsLocalInventoryCurrent(false, false));
            if (redraw)
            {
                Assert.Empty(Refresh().Moves);
                Assert.Empty(Refresh().MatchedQuantities);
            }

            Assert.True(inventory.CommitAtomicPlayerScope(InventoryScope.PlayerBag,
                [[Stack(Keep, 4)], [Stack(Move, i, i)], [], []], now.AddMilliseconds(500)));
            var plan = Refresh();
            var move = Assert.Single(plan.Moves);
            Assert.Equal(Move, move.ItemId);
            Assert.Equal(i, move.TotalQuantity);
            Assert.True(move.CanExecute);
            Assert.Equal(i, OrganizationConflictReport.ForPlan(rules, plan).Quantity);
            Assert.Equal(revision, this.selection.Revision);
        }
    }

    [Theory]
    [InlineData(InventoryScope.SaddleBag, SaddleBagKey)]
    [InlineData(InventoryScope.PremiumSaddleBag, PremiumSaddleBagKey)]
    [InlineData(InventoryScope.Retainer, Warehouse)]
    public void MissingOrUnscannedSourceCannotConfirmRemoval(InventoryScope scope, string key)
    {
        var pages = this.AddPages(scope, key);
        pages[0].Items.Add(Stack(Keep, 2));
        var move = Assert.Single(this.Plan(this.Rules()).Moves);
        this.selection.SetSelected(move, false);
        pages[0].Items.Clear();
        var index = Array.FindIndex(this.targets, t => t.StorageKey == key);
        var original = this.targets[index];
        foreach (var unavailable in new[] { original with { IsAvailable = false }, original with { IsScannedThisSession = false } })
        {
            this.targets[index] = unavailable;
            var rules = this.Rules();
            this.selection.Reconcile(this.snapshot, Ready, rules.Available);
            Assert.True(this.selection.IsExcluded(move));
            Assert.Empty(this.Plan(rules).Moves);
        }

        this.targets[index] = original;
        pages[^1].Items.Add(Stack(Keep, 8, 4));
        var current = this.Rules();
        this.selection.Reconcile(this.snapshot, Ready, current.Available);
        Assert.Empty(this.Plan(current).Moves);
        pages[^1].Items.Clear();
        this.selection.Reconcile(this.snapshot, Ready, current.Available);
        Assert.False(this.selection.HasExclusions);
        pages[0].Items.Add(Stack(Keep, 3));
        Assert.True(Assert.Single(this.Plan(current).Moves).CanExecute);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("old")]
    [InlineData("unknown")]
    [InlineData("pending")]
    public void IncompleteOrPendingBagDoesNotProveDisappearance(string condition)
    {
        var pages = this.AddPages(InventoryScope.PlayerBag);
        var rules = this.Rules();
        pages[0].Items.Add(Stack(Keep, 1));
        var move = Assert.Single(this.Plan(rules).Moves);
        this.selection.SetSelected(move, false);
        pages[0].Items.Clear();
        if (condition == "duplicate") pages[^1].Page = 1;
        if (condition == "old") pages[^1].LastScannedAtUtc = Session.AddSeconds(-1);
        if (condition == "unknown") pages[^1].HasCollectableMetadata = false;
        this.selection.Reconcile(this.snapshot, new(condition != "pending", true), rules.Available);
        Assert.True(this.selection.IsExcluded(move));
    }

    [Fact]
    public void SourceAndQualityAreIndependentAcrossRetainersAndSaddleBags()
    {
        var bag = this.AddPages(InventoryScope.PlayerBag)[0];
        bag.Items.AddRange([Stack(Keep, 4), Stack(Keep, 2, 1, true)]);
        this.AddPages(InventoryScope.SaddleBag)[0].Items.Add(Stack(Keep, 5));
        this.AddPages(InventoryScope.PremiumSaddleBag)[0].Items.Add(Stack(Keep, 6));
        var retainer = this.AddPages(InventoryScope.Retainer, Warehouse)[0];
        retainer.Items.Add(Stack(Keep, 7));
        this.AddPages(InventoryScope.Retainer, "other")[0].Items.Add(Stack(Keep, 8));
        var targets = this.targets.Append(Target("other")).ToArray();
        var rules = this.Rules(targets);
        var plan = this.Plan(rules, targets: targets);
        Assert.Equal(6, plan.Moves.Count);
        foreach (var move in plan.Moves.Where(m => m.IsHq || m.SourceRetainerKey is SaddleBagKey or Warehouse))
        {
            this.selection.SetSelected(move, false);
        }

        this.selection.Reconcile(this.snapshot, Ready, rules.Available);
        var selected = this.Plan(rules, targets: targets);
        Assert.Equal([4, 6, 8], selected.Moves.Select(m => m.TotalQuantity).Order());
        Assert.Equal(18, OrganizationConflictReport.ForPlan(rules, selected).Quantity);
        retainer.Items.Clear();
        this.selection.Reconcile(this.snapshot, Ready, rules.Available);
        retainer.Items.Add(Stack(Keep, 1));
        Assert.Equal([1, 4, 6, 8], this.Plan(rules, targets: targets).Moves.Select(m => m.TotalQuantity).Order());
    }

    [Fact]
    public void ExclusionSurvivesTargetOutageSourceFilterAndRuleChanges()
    {
        this.AddPages(InventoryScope.PlayerBag)[0].Items.Add(Stack(Keep, 2));
        var move = Assert.Single(this.Plan(this.Rules()).Moves);
        this.selection.SetSelected(move, false);
        var rules = this.Rules();
        Assert.Empty(this.Plan(rules, scopes: OrganizationSourceScopes.Retainer).Moves);
        Assert.Empty(this.Plan(new OrganizationRuleSet([], this.targets)).Moves);
        this.targets[0] = Target(First) with { IsScannedThisSession = false };
        this.targets[1] = Target(Second) with { IsAvailable = false };
        var unavailable = this.Rules();
        this.selection.Reconcile(this.snapshot, Ready, unavailable.Available);
        Assert.Empty(this.Plan(unavailable).Moves);
        this.targets[1] = Target(Second);
        var rerouted = this.Rules();
        this.selection.Reconcile(this.snapshot, Ready, rerouted.Available);
        Assert.Empty(this.Plan(rerouted).Moves);
        this.targets[0] = Target(First);
        Assert.Empty(this.Plan(this.Rules()).Moves);
        this.selection.Reset();
        Assert.Equal(First, Assert.Single(this.Plan(this.Rules()).Moves).TargetRetainerKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExclusionFreesTheLastSlotForTheSameItemsAsTheConflictAndExecutionLists(bool hasExistingStack)
    {
        var bag = this.AddPages(InventoryScope.PlayerBag)[0];
        bag.Items.AddRange([Stack(Keep, 10), Stack(Move, 3, 1)]);
        var warehouse = this.AddPages(InventoryScope.Retainer, First)[0];
        if (hasExistingStack)
        {
            warehouse.Items.Add(Stack(Keep + 2, 99));
        }

        // 仓库只剩一格。原有物品可以腾出，已分给本次搬运的格子不能重复使用。
        var capacity = warehouse.Items.Count + 1;
        this.targets[0] = Target(First) with { MaxSlots = capacity, CachedItemCount = warehouse.Items.Count };
        var rules = this.Rules();
        var full = this.Plan(rules);
        Assert.Equal(hasExistingStack ? 1 : 0, full.OverflowByRuleId.GetValueOrDefault(First));
        Assert.Equal(hasExistingStack ? 0 : 1, full.AdditionalSlotsByRuleId.GetValueOrDefault(First));
        Assert.Equal(Move, Assert.Single(full.Moves, m => !m.CanExecute).ItemId);
        var keep = Assert.Single(full.Moves, m => m.CanExecute);
        Assert.Equal(Keep, keep.ItemId);
        this.selection.SetSelected(keep, false);
        var plan = this.Plan(rules);
        var report = OrganizationConflictReport.ForPlan(rules, plan);
        var executable = plan.Moves.Where(m => m.CanExecute).ToList();
        Assert.True(OrganizationTransfer.Validate(executable, out var reason), reason);
        var move = Assert.Single(executable);
        Assert.Equal(Move, move.ItemId);
        Assert.Equal(First, move.TargetRetainerKey);
        Assert.Equal(3, move.TotalQuantity);
        Assert.Equal(3, report.Quantity);
        Assert.Equal(1, report.InventoryKinds);
        Assert.Equal(2, report.RuleCount);
        Assert.False(plan.MatchedQuantities.ContainsKey(Keep));
        Assert.Empty(plan.OverflowByRuleId);
        Assert.Empty(plan.AdditionalSlotsByRuleId);
        Assert.Null(plan.CapacityWarning(First));
        Assert.Equal(capacity, Assert.Single(plan.RetainerProjections, p => p.RetainerKey == First).ProjectedUsedSlots);
    }

    [Fact]
    public void SplitTargetsShareOneChoiceAndAnExplicitResetRestoresBoth()
    {
        this.AddPages(InventoryScope.PlayerBag)[0].Items.AddRange([Stack(Keep, 99), Stack(Keep, 9, 1)]);
        this.targets[0] = Target(First) with { MaxSlots = 1 };
        var rules = new OrganizationRuleSet([new RetainerOrganizationRule
        {
            RuleId = First, TargetItemIds = [Keep], AssignedRetainerKeys = [First, Second],
        }], this.targets);
        var rows = this.Plan(rules).Moves;
        Assert.Equal(2, rows.Count);
        Assert.NotEqual(rows[0].TargetRetainerKey, rows[1].TargetRetainerKey);
        Assert.True(this.selection.SetSelected(rows[0], false));
        Assert.False(this.selection.SetSelected(rows[1], false));
        Assert.All(rows, row => Assert.True(this.selection.IsExcluded(row)));
        Assert.Empty(this.Plan(rules).Moves);
        this.selection.Reset();
        Assert.Equal(108, this.Plan(rules).Moves.Sum(m => m.TotalQuantity));
    }

    [Fact]
    public void StableExclusionsSurviveSlotChangesButNotACompleteEmptyBag()
    {
        var pages = this.AddPages(InventoryScope.PlayerBag);
        pages[0].Items.Add(Stack(Keep, 2));
        var rules = this.Rules();
        var keep = Assert.Single(this.Plan(rules).Moves);
        this.selection.SetSelected(keep, false);
        pages[0].Items.Clear();
        pages[^1].Items.Add(Stack(Keep, 6, 3));
        this.selection.Reconcile(this.snapshot, Ready, rules.Available);
        Assert.Empty(this.Plan(rules).Moves);
        pages[^1].Items.Clear();
        this.selection.Reconcile(this.snapshot, Ready, rules.Available);
        pages[1].Items.Add(Stack(Keep, 2));
        Assert.True(Assert.Single(this.Plan(rules).Moves).CanExecute);
    }

    [Fact]
    public void MissingRetainerIsNotReplacedByAnotherAvailableRetainer()
    {
        var stock = this.AddPages(InventoryScope.Retainer, Warehouse);
        stock[0].Items.Add(Stack(Keep, 1));
        var move = Assert.Single(this.Plan(this.Rules()).Moves);
        this.selection.SetSelected(move, false);
        stock[0].Items.Clear();
        var otherOnly = this.Rules([Target(First), Target(Second)]);
        this.selection.Reconcile(this.snapshot, Ready, otherOnly.Available);
        Assert.True(this.selection.IsExcluded(move));
        stock[0].Items.Add(Stack(Keep, 2));
        Assert.Empty(this.Plan(this.Rules()).Moves);
    }

    [Theory]
    [InlineData("another", 0)]
    [InlineData(Player, 1)]
    public void SessionTransitionResetsOnlyTheOldSelections(string player, int seconds)
    {
        this.selection.Sources = OrganizationSourceScopes.All;
        this.AddPages(InventoryScope.PlayerBag)[0].Items.Add(Stack(Keep, 2));
        var move = Assert.Single(this.Plan(this.Rules()).Moves);
        this.selection.SetSelected(move, false);
        Assert.False(this.selection.UpdateSession(Player, Session));
        Assert.True(this.selection.IsExcluded(move));
        Assert.False(this.selection.IsCurrent(player, Session.AddSeconds(seconds)));
        Assert.True(this.selection.UpdateSession(player, Session.AddSeconds(seconds)));
        Assert.False(this.selection.IsCurrent(Player, Session));
        Assert.False(this.selection.HasExclusions);
        Assert.Equal(OrganizationSourceScopes.PlayerBag, this.selection.Sources);
    }

    [Fact]
    public void ChangingOneSourceDoesNotForgetAPendingSourceOrItsExclusions()
    {
        this.AddPages(InventoryScope.SaddleBag)[0].Items.Add(Stack(Keep, 2));
        var bag = this.AddPages(InventoryScope.PlayerBag)[0];
        bag.Items.Add(Stack(Move, 3));
        var rules = this.Rules();
        var selection = this.selection;
        selection.SetSource(OrganizationSourceScopes.SaddleBag, true);
        var both = selection.Sources;
        var keep = Assert.Single(this.Plan(rules, scopes: both).Moves, m => m.ItemId == Keep);
        selection.SetSelected(keep, false);
        this.targets[2] = Target(SaddleBagKey) with { IsScannedThisSession = false };
        var pending = this.Rules();
        selection.Reconcile(this.snapshot, Ready, pending.Available);
        selection.SetSource(OrganizationSourceScopes.PlayerBag, false);
        Assert.Equal(OrganizationSourceScopes.SaddleBag, selection.Sources);
        Assert.Empty(this.Plan(pending, scopes: selection.Sources).Moves);
        selection.SetSource(OrganizationSourceScopes.PlayerBag, true);
        this.targets[2] = Target(SaddleBagKey);
        selection.Reconcile(this.snapshot, Ready, rules.Available);
        Assert.Equal(both, selection.Sources);
        Assert.Equal(Move, Assert.Single(this.Plan(rules, scopes: selection.Sources).Moves).ItemId);
        selection.Sources = OrganizationSourceScopes.PlayerBag;
        selection.Sources |= OrganizationSourceScopes.All;
        Assert.True(selection.IsExcluded(keep));
        selection.Reset();
        Assert.Equal(OrganizationSourceScopes.All, selection.Sources);
        Assert.Equal(2, this.Plan(rules, scopes: selection.Sources).Moves.Count);
    }

    [Theory]
    [InlineData(" 20002 ", "", "")]
    [InlineData("物品20002", "", "")]
    [InlineData("", Second, "")]
    [InlineData("", "", Second)]
    public void BulkSelectionChangesOnlyVisibleItems(string search, string rule, string target)
    {
        this.AddPages(InventoryScope.PlayerBag)[0].Items.AddRange([Stack(Keep, 2), Stack(Move, 5, 1)]);
        var rules = new OrganizationRuleSet(
            [new() { RuleId = First, AssignedRetainerKeys = [First], TargetItemIds = [Keep] },
             new() { RuleId = Second, AssignedRetainerKeys = [Second], TargetItemIds = [Move] }], this.targets);
        var rows = this.Plan(rules).Moves;
        var filter = new OrganizationMoveFilter(search, rule, target);
        var visible = filter.Apply(rows);
        Assert.Equal(Move, Assert.Single(visible).ItemId);
        var hidden = Assert.Single(rows, m => m.ItemId == Keep);
        foreach (var row in visible) this.selection.SetSelected(row, false);
        Assert.Equal(Keep, Assert.Single(this.Plan(rules).Moves).ItemId);
        this.selection.SetSelected(hidden, false);
        this.selection.Reconcile(this.snapshot, Ready, rules.Available);
        foreach (var row in visible) this.selection.SetSelected(row, true);
        Assert.True(this.selection.IsExcluded(hidden));
        Assert.Equal(Move, Assert.Single(this.Plan(rules).Moves).ItemId);
        Assert.Null(this.selection.SelectedKeys(visible));
        this.selection.Reset();
        Assert.Equal(2, this.Plan(rules).Moves.Count);
    }

    private static ItemStackSnapshot Stack(uint id, int quantity, int slot = 0, bool hq = false) =>
        new() { ItemId = id, Quantity = quantity, Slot = slot, IsHq = hq };

    private ContainerSnapshot[] AddPages(InventoryScope scope, string? key = null)
    {
        var pages = Enumerable.Range(1, InventoryValidityEvaluator.GetExpectedPageCount(scope)).Select(n =>
            new ContainerSnapshot { Scope = scope, RetainerKey = scope == InventoryScope.Retainer ? key : null,
                Page = n, LastScannedAtUtc = Session }).ToArray();
        this.snapshot.Containers.AddRange(pages);
        return pages;
    }

    private static OrganizationStorageTarget Target(string key) =>
        new(key, ResolveScope(key), key, 0, true, GetMaxSlots(key), 0, Session, true);

    private OrganizationRuleSet Rules(OrganizationStorageTarget[]? targets = null) =>
        new(new[] { First, Second }.Select(key => new RetainerOrganizationRule
        {
            RuleId = key, AssignedRetainerKeys = [key], TargetItemIds = [Keep, Move],
        }).ToArray(), targets ?? this.targets);

    private OrganizationPlanResult Plan(OrganizationRuleSet rules, CharacterInventorySnapshot? stock = null,
        OrganizationSourceScopes scopes = OrganizationSourceScopes.All, OrganizationPlanningContext? context = null,
        OrganizationStorageTarget[]? targets = null)
    {
        OrganizationPlanResult Build(IReadOnlySet<string>? keys) =>
            RetainerOrganizationPlanner.BuildPlan(scopes, rules, stock ?? this.snapshot, targets ?? this.targets,
                id => new(id, $"物品{id}", 0, 99, 33, false, MaterialUsageSummary.Empty, [], RuleVerdict.PendingReview, false, ""),
                keys, context: context ?? Ready);
        var full = Build(null);
        return this.selection.SelectedKeys(full.Moves) is { } keys ? Build(keys) : full;
    }
}
