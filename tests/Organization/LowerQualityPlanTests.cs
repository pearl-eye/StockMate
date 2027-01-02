using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class LowerQualityPlanTests
{
    private static readonly DateTime Login = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly StackMergeTarget Bag = new(InventoryScope.PlayerBag, "bag", null, "背包");

    [Theory]
    [InlineData(UsageExpansionBand.Ew6x, LowerQualityExpansionScope.LegacyUpTo6x, true, true)]
    [InlineData(UsageExpansionBand.Ew6x, LowerQualityExpansionScope.EarlyUpTo5x, true, false)]
    [InlineData(UsageExpansionBand.Shb5x, LowerQualityExpansionScope.EarlyUpTo5x, true, true)]
    [InlineData(UsageExpansionBand.Dt7x, LowerQualityExpansionScope.LegacyUpTo6x, true, false)]
    [InlineData(UsageExpansionBand.Dt7x, LowerQualityExpansionScope.AllExpansions, true, true)]
    [InlineData(UsageExpansionBand.None, LowerQualityExpansionScope.AllExpansions, true, true)]
    [InlineData(UsageExpansionBand.None, LowerQualityExpansionScope.AllExpansions, false, false)]
    [InlineData(UsageExpansionBand.None, LowerQualityExpansionScope.EarlyUpTo5x, true, false)]
    [InlineData((UsageExpansionBand)8, LowerQualityExpansionScope.LegacyUpTo6x, true, false)]
    public void ScopeRequiresReadyKnowledgeAndExcludesProtectedItems(UsageExpansionBand band,
        LowerQualityExpansionScope scope, bool ready, bool allowed)
    {
        Assert.Equal(allowed, StackMergePlanner.IsEligibleForLowerQuality(band, scope, false, ready, out _));
        Assert.False(StackMergePlanner.IsEligibleForLowerQuality(band, scope, true, ready, out _));
    }

    [Theory]
    [InlineData("historical")]
    [InlineData("partial")]
    [InlineData("unconfirmed")]
    [InlineData("fallback")]
    [InlineData("metadata")]
    [InlineData("duplicate")]
    [InlineData("missingBag")]
    [InlineData("invalidSlot")]
    public void OnlyCompleteCurrentScansCanAuthorize(string defect)
    {
        var snapshot = Inventory();
        var page = snapshot.Containers.First(p => p.Scope == InventoryScope.Retainer);
        if (defect == "historical") page.LastScannedAtUtc = Login.AddDays(-1);
        if (defect == "partial") snapshot.Containers.RemoveAt(8);
        if (defect == "missingBag") snapshot.Containers.RemoveAt(2);
        if (defect == "metadata") page.HasCollectableMetadata = false;
        if (defect == "duplicate") snapshot.Containers.Add(page.CreateDeepClone());
        if (defect == "invalidSlot") page.Items[0].Slot = 25;
        var context = Context(defect != "unconfirmed");
        var report = StackFragmentationAnalyzer.Analyze(snapshot, Meta, liveContext: context);
        Assert.Equal(defect == "duplicate" ? 8 : 4, Assert.Single(report.MixedQualityGroups).HqQuantity);
        Assert.False(Build(snapshot, out var plan, out var reason, context, defect != "fallback"));
        Assert.Null(plan);
        Assert.Contains(defect == "missingBag" ? "背包" : "雇员", reason);
    }

    [Fact]
    public void ConfirmedValuesAreIndependentAndCannotBeReplayed()
    {
        var snapshot = Inventory();
        Assert.True(Build(snapshot, out var plan, out _));
        var ticket = new StackMergeConfirmation(plan!);
        var original = snapshot.Containers[4].Items.Single();
        original.Slot++;
        Assert.Equal(3, Assert.Single(plan!.Lines[42].Stacks, s => s.Hq).Slot);
        Assert.True(Build(snapshot, out var different, out _));
        Assert.False(ticket.TryConsume(different!));
        original.Slot--;
        Assert.True(Build(snapshot, out var same, out _));
        Assert.False(ticket.TryConsume(same!));
        var fresh = new StackMergeConfirmation(plan);
        Assert.True(fresh.TryConsume(same!));
        Assert.False(fresh.TryConsume(same!));
        var cancelled = new StackMergeConfirmation(plan);
        cancelled.Cancel();
        Assert.False(cancelled.TryConsume(same!));
    }

    [Fact]
    public void ExclusionsAndActualSavingsAreCalculatedFromTheExactSlots()
    {
        var snapshot = Inventory();
        snapshot.Containers[0].Items.AddRange([Stack(999, 2), Stack(70, 3), Stack(1, 4, collectible: true)]);
        Assert.True(Build(snapshot, out var plan, out _, includeBag: false));
        var line = plan!.Lines[42];
        Assert.Equal((1074, 4, 1, 999, 70, 1, 0), (line.TotalHq, line.PlannedQuantity, line.PlannedStacks,
            line.FullHq, line.ExcludedBagHq, line.CollectableHq, line.SavedSlots));
        Assert.Single(line.Sources);
        Assert.Contains("甲", line.Sources.Single());
        Assert.Contains("4", line.Sources.Single());
    }

    [Fact]
    public void CannotAuthorizeCollectablesOrUnknownItemFacts()
    {
        foreach (var metadata in new[] { Meta(42) with { IsAlwaysCollectable = true }, Meta(42) with { StackSize = 1 },
            Meta(42) with { IsUnique = true }, Meta(42) with { IsIndisposable = true } })
        {
            Assert.False(new StackMergePolicy(metadata, UsageExpansionBand.Arr2x, false)
                .Allows(42, 999, LowerQualityExpansionScope.AllExpansions, out _));
        }
    }

    [Theory]
    [InlineData(false, 1, 4, false)]
    [InlineData(true, 2, 4, false)]
    [InlineData(true, 1, 70, false)]
    [InlineData(true, 1, 4, true)]
    public void FallbackOrIncompleteRetainerReadCannotProveOwnership(bool loaded, int expected, int liveQty, bool valid)
    {
        var pages = Enumerable.Range(0, 7).Select(_ => new List<ItemStackSnapshot>()).ToArray();
        pages[0].Add(Stack(4, 3));
        var slots = Enumerable.Range(0, 175).Select(i => new OrganizationSlot(
            new(10000 + i / 25, i / 25 + 1, i % 25, i == 3 ? liveQty : 0), i == 3 ? 42u : 0u, i == 3, false)).ToArray();
        Assert.Equal(valid, StackMergeScan.Matches(loaded, true, expected, pages, slots));
        Assert.False(StackMergeScan.Matches(loaded, false, expected, pages, slots));
        Assert.False(StackMergeScan.Matches(loaded, true, expected, pages, slots[..^1]));
    }

    [Fact]
    public void AQuantityChangeWithoutRevisionInvalidatesPreview()
    {
        var snapshot = Inventory();
        Assert.True(Build(snapshot, out var plan, out _));
        var changed = snapshot.Containers[4].Items[0];
        changed.Quantity = 70;
        Assert.True(Build(snapshot, out var current, out _));
        Assert.NotEqual(plan!.Lines[42].PlannedQuantity, current!.Lines[42].PlannedQuantity);
        Assert.False(new StackMergeConfirmation(plan).TryConsume(current));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(0, false)]
    public void OnlyExactHqToNqConversionIsCounted(int gain, bool pass)
    {
        var snapshot = Inventory();
        var confirmed = snapshot.Containers[4].Items.Single();
        snapshot.Containers[4].Items.Clear();
        snapshot.Containers.RemoveAll(p => p.Scope == InventoryScope.Retainer);
        snapshot.Containers[0].Items.Add(confirmed);
        Assert.True(Build(snapshot, out var plan, out _));
        var guard = new StackMergeGuard(plan!.Lines[42]);
        OrganizationSlot[] before = [Slot(1, 10, false), Slot(3, 4, true)];
        OrganizationSlot[] after = [Slot(1, 10 + gain, false), Slot(3, 0, false)];
        var outcome = guard.VerifyLower(before, after, before[1].Spec);
        Assert.Equal(pass, outcome == MergeCheck.Verified);
        Assert.Equal(pass ? 4 : 0, guard.Lowered);
        Assert.NotEqual(MergeCheck.Verified, guard.VerifyLower(before, after, before[1].Spec));
        Assert.Equal(pass ? 4 : 0, guard.Lowered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AutoStackAfterRetrievalRequiresEveryUnitInDestinationAuthorized(bool includeBag)
    {
        var snapshot = Inventory();
        snapshot.Containers[0].Items.Add(Stack(70, 5));
        Assert.True(Build(snapshot, out var plan, out _, includeBag: includeBag));
        var guard = new StackMergeGuard(plan!.Lines[42]);
        OrganizationSlot[] src = [Slot(3, 4, true, 10000)];
        OrganizationSlot[] dst = [Slot(0, 0, false), Slot(1, 10, false), Slot(5, 70, true)];
        var move = new StackMergeMove("a", "", true, src, dst, src[0].Spec, dst[0].Spec);
        OrganizationSlot[] after = [dst[0], dst[1], Slot(5, 74, true)];
        var result = guard.VerifyMove(move, [Slot(3, 0, false, 10000)], after, out var detail);
        if (!includeBag)
        {
            Assert.Equal(MergeCheck.Invalid, result);
            Assert.Contains("74", detail);
            Assert.Empty(guard.Candidates("", true, after));
        }
        else
        {
            Assert.Equal(MergeCheck.Verified, result);
            Assert.Equal(after[2].Spec, Assert.Single(guard.Candidates("", true, after)));
            Assert.Equal(MergeCheck.Verified, guard.VerifyLower(after, [dst[0], dst[1], Slot(5, 74, false)], after[2].Spec));
        }
        Assert.Equal(includeBag ? 74 : 0, guard.Lowered);
    }

    private static OrganizationSlot Slot(int index, int quantity, bool hq, int type = 0) =>
        new(new(type, 1, index, quantity), quantity == 0 ? 0u : 42u, hq, false);

    [Fact]
    public void DuplicateScanCoordinatesCannotSubstituteForAnotherStack()
    {
        var pages = Enumerable.Range(0, 7).Select(_ => new List<ItemStackSnapshot>()).ToArray();
        pages[0].AddRange([Stack(4, 3), Stack(4, 3)]);
        var live = Enumerable.Range(0, 175).Select(i => new OrganizationSlot(
            new(10000 + i / 25, i / 25 + 1, i % 25, i is 3 or 4 ? 4 : 0), i is 3 or 4 ? 42u : 0u, i is 3 or 4, false)).ToArray();
        Assert.False(StackMergeScan.Matches(true, true, 2, pages, live));
    }

    [Fact]
    public void ZeroReportedRetainerSlotsCannotAuthorizeNonemptyPages()
    {
        var zero = new InventoryLiveContext
        {
            SessionStartedAtUtc = Login, RetainerListReady = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState> { ["a"] = new("a", "甲", 1, true, 0) },
        };
        Assert.False(Build(Inventory(), out _, out _, zero));
    }

    [Theory]
    [InlineData(22, 22, 2, 0, 3, "是否降低品质？", true)]
    [InlineData(22, 22, 2, 0, 3, "丢弃还是降低品质？", false)]
    [InlineData(22, 22, 2, 0, 3, "", false)]
    [InlineData(22, 22, 2, 0, 3, "是否确认？", false)]
    [InlineData(22, 22, 2, 0, 4, "是否降低品质？", false)]
    [InlineData(22, 22, 2, 1, 3, "是否降低品质？", false)]
    [InlineData(22, 22, 1, 0, 3, "是否降低品质？", false)]
    [InlineData(22, 23, 2, 0, 3, "是否降低品质？", false)]
    [InlineData(23, 22, 2, 0, 3, "是否降低品质？", false)]
    [InlineData(23, 23, 2, 0, 3, "是否降低品质？", false)]
    public void NativePromptRequiresOperationWindowAndBlockedSlot(uint addon, uint blocking, int kind,
        int type, int slot, string text, bool allowed)
    {
        Assert.Equal(allowed, StackMergeGuard.MatchesPrompt(22, new(0, 1, 3, 4), addon, blocking, kind, type, slot, text));
        Assert.False(StackMergeGuard.MatchesPrompt(0, new(0, 1, 3, 4), 0, 0, kind, type, slot, text));
    }

    [Fact]
    public void AForeignOrExcludedBagStackCannotBecomeAnAuthorizedDestination()
    {
        var snapshot = Inventory();
        snapshot.Containers[0].Items.Add(Stack(70, 5));
        Assert.True(Build(snapshot, out var plan, out _, includeBag: false));
        var guard = new StackMergeGuard(plan!.Lines[42]);
        var source = Slot(3, 4, true, 10000);
        var personal = Slot(5, 70, true);
        var step = guard.Plan("a", "", true, [source], [Slot(3, 0, false), Slot(4, 0, false), personal], 4, 1);
        Assert.Equal(StackTransferDecisionKind.Move, step.Kind);
        Assert.Equal((10000, 3, 4), (step.Source.ContainerKey, step.Source.Slot, step.Source.Quantity));
        Assert.Equal((0, 3, 0), (step.Destination.ContainerKey, step.Destination.Slot, step.Destination.Quantity));
        Assert.Equal(StackTransferDecisionKind.NeedMoreSpace, guard.Plan("a", "", true, [source],
            [Slot(3, 0, false), personal], 4, 1).Kind);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void LiveWhitelistAndSpecialWeaponPolicyGuardTheSameMaterial(bool manual, bool weapon)
    {
        var store = new StockMate.Rules.ManualOverrideStore();
        if (manual) Assert.True(store.SetProtected(42, true));
        var effective = StockMate.Rules.ManualOverrideEvaluator.IsProtected(store.Get(42), weapon);
        var policy = new StackMergePolicy(Meta(42), UsageExpansionBand.Sb4x, effective);
        Assert.Equal(!manual && !weapon, policy.Allows(42, 999, LowerQualityExpansionScope.AllExpansions, out _));
    }

    [Fact]
    public void DelayedDestinationMustMatchTheOriginalReceiptAndCannotBeCommittedTwice()
    {
        Assert.True(Build(Inventory(), out var plan, out _));
        var guard = new StackMergeGuard(plan!.Lines[42]);
        OrganizationSlot[] src = [Slot(3, 4, true, 10000)];
        OrganizationSlot[] dst = [Slot(0, 0, false), Slot(1, 10, false)];
        OrganizationSlot[] empty = [Slot(3, 0, false, 10000)];
        OrganizationSlot[] arrived = [Slot(0, 4, true), dst[1]];
        var move = new StackMergeMove("a", "", true, src, dst, src[0].Spec, dst[0].Spec);
        Assert.Equal(MergeCheck.Waiting, guard.VerifyMove(move, empty, dst, out _));
        Assert.Empty(guard.Candidates("", true, arrived));
        Assert.Equal(MergeCheck.Verified, guard.VerifyMove(move, empty, arrived, out _));
        Assert.Equal(arrived[0].Spec, Assert.Single(guard.Candidates("", true, arrived)));
        Assert.Equal(MergeCheck.Invalid, guard.VerifyMove(move, empty, arrived, out _));
        Assert.Equal("a", Assert.Single(guard.TransitSources));
        Assert.Contains("甲", Assert.Single(guard.Remaining(false)));
    }

    private static InventoryLiveContext Context(bool ready = true) => new()
    {
        SessionStartedAtUtc = Login, RetainerListReady = ready,
        LiveRetainers = new Dictionary<string, LiveRetainerState> { ["a"] = new("a", "甲", 1, true, 1) },
    };

    private static ItemMetadata Meta(uint id) => new(id, "材料", 0, 1, false, 999);

    private static ItemStackSnapshot Stack(int qty, int slot, bool hq = true, bool collectible = false) =>
        new() { ItemId = 42, Quantity = qty, IsHq = hq, IsCollectable = collectible, Slot = slot };

    private static CharacterInventorySnapshot Inventory()
    {
        var snapshot = new CharacterInventorySnapshot { CharacterKey = "u" };
        foreach (var scope in new[] { InventoryScope.PlayerBag, InventoryScope.Retainer })
        {
            for (var i = 1; i <= InventoryValidityEvaluator.GetExpectedPageCount(scope); i++)
                snapshot.Containers.Add(new() { Scope = scope, Page = i, LastScannedAtUtc = Login,
                    RetainerKey = scope == InventoryScope.Retainer ? "a" : null });
        }
        snapshot.Containers[0].Items.Add(Stack(10, 1, false));
        snapshot.Containers[4].Items.Add(Stack(4, 3));
        return snapshot;
    }

    private static bool Build(CharacterInventorySnapshot snapshot, out StackMergePlan? plan, out string reason,
        InventoryLiveContext? context = null, bool verified = true, bool includeBag = true)
    {
        context ??= Context();
        var group = StackFragmentationAnalyzer.Analyze(snapshot, Meta, liveContext: context).MixedQualityGroups.Single();
        StackMergeItemRequest request = new(42, "材料", false, 999, Bag, group.Locations, 1, includeBag, true);
        return StackMergePlan.TryCreate(new("u", Login), 1, StackMergeMode.FullConsolidate,
            LowerQualityExpansionScope.LegacyUpTo6x, [request], snapshot, context,
            id => new(Meta(id), UsageExpansionBand.Arr2x, false), _ => verified, _ => true, out plan, out reason);
    }
}
