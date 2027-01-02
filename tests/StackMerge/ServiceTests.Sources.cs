using StockMate.Inventory;
using StockMate.Knowledge;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    private void AssertComplete(int quantity, int stacks)
    {
        this.Finish();
        Assert.True(this.service.Status == StackMergeStatus.Completed, this.service.LastSummaryMessage);
        Assert.Equal(quantity, this.service.ConfirmedHqQuantity);
        Assert.Equal(quantity, this.service.LoweredQuantity);
        Assert.Equal(stacks, this.service.LoweredStacksCount);
        Assert.Equal(stacks, Commands.Count(c => c.Kind == "Lower"));
        Assert.Equal(quantity, Commands.Where(c => c.Kind == "Lower").Sum(c => c.Source.Quantity));
        Assert.Empty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData(Inventory1)]
    [InlineData(Inventory4)]
    [InlineData(RetainerPage7)]
    [InlineData(SaddleBag1)]
    [InlineData(PremiumSaddleBag2)]
    public void EachSource_LowersOnlyItsConfirmedStack(FFXIVClientStructs.FFXIV.Client.Game.InventoryType type)
    {
        var source = new Cell(type, 24, 4, true);
        this.Start(this.Prepare(source, BagNq));
        this.AssertComplete(4, 1);
        Assert.Equal(source, Commands[0].Source);
        Assert.Equal(14, Assert.Single(Cells).Quantity);
    }

    [Fact]
    public void SameSlotOnTwoRetainers_IsNotTheSameSource()
    {
        var other = RetainerHq with { RetainerId = 3, Quantity = 7 };
        this.Start(this.Prepare(RetainerHq, other, BagNq));
        this.AssertComplete(11, 2);
        Assert.Equal(new[] { RetainerHq, other }, Commands.Where(c => c.Kind == "Move" && c.Source.Hq).Select(c => c.Source));
        Assert.Equal(21, Assert.Single(Cells).Quantity);
    }

    [Fact]
    public void MixedSources_SwitchesFromBellToSaddle()
    {
        var saddle = new Cell(SaddleBag2, 3, 2, true);
        var premium = new Cell(PremiumSaddleBag2, 3, 5, true);
        this.Start(this.Prepare(RetainerHq, saddle, premium, BagHq, BagNq));
        this.AssertComplete(15, 4);
        Assert.Contains(Commands, c => c.Source == RetainerHq);
        Assert.Contains(Commands, c => c.Source == saddle);
        Assert.Contains(Commands, c => c.Source == premium);
        Assert.Equal(25, Assert.Single(Cells).Quantity);
    }

    [Fact]
    public void IndependentItems_UseSeparateBudgets()
    {
        var second = BagHq with { ItemId = 43, Slot = 2, Quantity = 6 };
        var requests = this.Requests(BagHq, BagNq, second, BagNq with { ItemId = 43, Slot = 3 });
        Assert.Equal(2, requests.Length);
        this.StartAll(requests);
        this.AssertComplete(10, 2);
        Assert.Contains(Commands, c => c.Kind == "Lower" && c.Source == BagHq);
        Assert.Contains(Commands, c => c.Kind == "Lower" && c.Source == second);
        Assert.Equal(new[] { 14, 16 }, Cells.OrderBy(c => c.ItemId).Select(c => c.Quantity));
    }

    [Fact]
    public void ReusesFreedTransitSlot_WithoutReusingAuthorization()
    {
        var other = RetainerHq with { Slot = 4, Quantity = 6 };
        var request = this.Prepare(RetainerHq, other, BagNq);
        Fill(InventoryScope.PlayerBag, leave: 2);
        this.Start(request);
        this.AssertComplete(10, 2);
        Assert.Equal(20, Assert.Single(Cells, c => c.ItemId == 42).Quantity);
    }

    [Fact]
    public void TwoRounds_DepositFreesTransitSlotForRemainingSource()
    {
        var source = RetainerHq with { RetainerId = 3 };
        var second = source with { ItemId = 43, Slot = 5, Quantity = 6 };
        var target = new Cell(RetainerPage1, 0, 10, false);
        var requests = this.Requests(source, second, target, target with { ItemId = 43, Slot = 1 });
        Fill(InventoryScope.PlayerBag, leave: 2);
        this.StartAll(requests.Select(r => r with { Target = RetainerTarget }).ToArray());
        this.AssertComplete(10, 2);
        Assert.Equal(new[] { 3ul, 0ul, 3ul, 0ul },
            Commands.Where(c => c.Kind == "Move").Select(c => c.Source.RetainerId));
        Assert.Equal(new[] { 14, 16 }, Cells.Where(c => c.RetainerId == 2).OrderBy(c => c.ItemId).Select(c => c.Quantity));
    }

    [Fact]
    public void ServerMergedIntoExistingNq_ExactDeltaCountsOnce()
    {
        var request = this.Prepare(BagHq, BagNq);
        IntoNq = true;
        this.Start(request);
        this.AssertComplete(4, 1);
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(BagNq with { Quantity = 14 }, Assert.Single(Cells));
    }

    [Fact]
    public void RetrieveOnly_LeavesMaterialInBag()
    {
        this.Start(this.Prepare(RetainerHq, BagNq), StackMergeMode.RetrieveToBagOnly);
        this.AssertComplete(4, 1);
        Assert.Equal(BagNq with { Quantity = 14 }, Assert.Single(Cells));
    }

    [Theory]
    [InlineData("less")]
    [InlineData("different-id")]
    [InlineData("nq")]
    [InlineData("moved")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("split")]
    [InlineData("full")]
    [InlineData("collectable")]
    public void ChangedSource_NeverFallsBackToItemId(string change)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        Cells = change switch
        {
            "less" => [RetainerHq with { Quantity = 3 }, BagNq],
            "different-id" => [RetainerHq with { ItemId = 43 }, BagNq],
            "nq" => [RetainerHq with { Hq = false }, BagNq],
            "moved" => [RetainerHq with { Slot = 4 }, BagNq],
            "missing" => [BagNq],
            "extra" => [RetainerHq, RetainerHq with { Slot = 5 }, BagNq],
            "split" => [RetainerHq with { Quantity = 3 }, RetainerHq with { Slot = 5, Quantity = 1 }, BagNq],
            "full" => [RetainerHq with { Quantity = 999 }, BagNq],
            "collectable" => [RetainerHq, BagNq],
            _ => throw new ArgumentException(change),
        };
        if (change == "collectable") Collectable = RetainerHq;
        this.Finish();
        Assert.Empty(Commands);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IncompleteRead_WaitsForCompletePageSetOrStops(bool recovers)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        Unreadable = InventoryScope.Retainer;
        this.AdvanceUntil(() => Active == 2);
        this.service.Advance();
        this.service.Advance();
        Assert.Empty(Commands);
        if (recovers)
        {
            Unreadable = null;
            this.AssertComplete(4, 1);
        }
        else
        {
            this.Finish();
            Assert.Empty(Commands);
            Assert.NotEmpty(this.service.RemainingDetails);
        }
    }

    [Fact]
    public void ChangedAfterVerifiedMove_NoLowerOrConfirm()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        Cells[Cells.IndexOf(BagHq)] = BagHq with { Quantity = 70 };
        this.Finish();
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    private static StackMergeTarget RetainerTarget => new(InventoryScope.Retainer,
        $"ret:{InventoryScanService.Key}", InventoryScanService.Key, "甲");

    [Fact]
    public void BagExcluded_ExistingHqRemainsUntouched()
    {
        var personal = BagHq with { Quantity = 70 };
        var request = this.Prepare(RetainerHq, personal, new Cell(RetainerPage1, 2, 10, false));
        this.Start(request with { IncludePlayerBagPartials = false, Target = RetainerTarget });
        this.AssertComplete(4, 1);
        Assert.Contains(personal, Cells);
        Assert.DoesNotContain(Commands, c => c.Source == personal || c.RequestedTarget == personal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProtectionAtPreview_NoAuthorization(bool manual)
    {
        var request = this.Prepare(BagHq, BagNq);
        this.isProtected = manual;
        if (!manual) this.expansion = UsageExpansionBand.Dt7x;
        Assert.False(this.service.TryPreviewLowerQuality(Full, [request], Policy, out _, out var reason));
        Assert.NotEmpty(reason);
        Assert.Empty(Commands);
    }

    private static void Fill(InventoryScope scope, int leave = 0)
    {
        var perPage = scope == InventoryScope.Retainer ? 25 : 35;
        var capacity = InventoryValidityEvaluator.GetExpectedPageCount(scope) * perPage;
        for (var index = 0; index < capacity - leave; index++)
        {
            var type = Cell.First(scope) + index / perPage;
            var slot = index % perPage;
            if (!Cells.Any(c => c.InventoryType == type && c.Slot == slot))
                Cells.Add(new(type, slot, 999, false, 100));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FullBag_DoesNotRetrieve(int freeSlots)
    {
        var request = this.Prepare(RetainerHq, BagNq);
        Fill(InventoryScope.PlayerBag, freeSlots);
        this.Start(request);
        this.Finish();
        Assert.Empty(Commands);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Fact]
    public void FullDestination_NeverOverwritesOccupiedSlot()
    {
        var request = this.Prepare(BagHq, BagNq, new Cell(RetainerPage1, 0, 999, false, 100));
        Fill(InventoryScope.Retainer);
        this.Start(request with { Target = RetainerTarget });
        this.Finish();
        Assert.DoesNotContain(Commands, c => c.Destination.Scope == InventoryScope.Retainer);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains("背包中转", this.service.LastSummaryMessage);
        Assert.Contains(this.service.RemainingDetails, row => row.Contains("背包") && row.Contains("14 件"));
        Assert.Equal(175, Cells.Count(c => c.Scope == InventoryScope.Retainer && c.ItemId == 100));
        Assert.Equal(14, Cells.Where(c => c.ItemId == 42).Sum(c => c.Quantity));
    }
}
