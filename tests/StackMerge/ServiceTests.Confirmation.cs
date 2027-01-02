using StockMate.Inventory;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    [Fact]
    public void ConfirmedSeventyShrankToFour_NoSubsetAuthorized()
    {
        var source = RetainerHq with { Quantity = 70 };
        this.Start(this.Prepare(source, BagNq));
        Cells = [RetainerHq, BagNq];
        this.Finish();
        Assert.Empty(Commands);
        Assert.Equal(70, this.service.ConfirmedHqQuantity);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains("剩余未核实 70 件", this.service.LastSummaryMessage);
    }

    [Fact]
    public void SameTwoSlotsAndTotal_DifferentDistributionIsNotAuthorized()
    {
        var second = RetainerHq with { Slot = 4, Quantity = 70 };
        this.Start(this.Prepare(RetainerHq, second, BagNq));
        Cells = [RetainerHq with { Quantity = 5 }, second with { Quantity = 69 }, BagNq];
        this.Finish();
        Assert.Empty(Commands);
        Assert.Equal(74, this.service.ConfirmedHqQuantity);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void WrongPageSameSlotAndItem_NotAnAuthorizedReplacement()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        Cells[0] = RetainerHq with { InventoryType = RetainerPage2 };
        this.Finish();
        Assert.Empty(Commands);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Fact]
    public void PartialDeposit_CarriesOnlyTheRemainder()
    {
        var target = new Cell(RetainerPage1, 0, 997, false);
        this.Start(this.Prepare(BagHq, BagNq, target) with { Target = RetainerTarget });
        this.AssertComplete(4, 1);
        var deposits = Commands.Where(c => c.Destination.Scope == InventoryScope.Retainer).ToArray();
        Assert.Equal(2, deposits.Length);
        Assert.Equal(BagNq with { Quantity = 14 }, deposits[0].Source);
        Assert.Equal(target with { Quantity = 999 }, deposits[0].Destination);
        Assert.Equal(BagNq with { Quantity = 12 }, deposits[1].Source);
        Assert.Equal(target with { Slot = 1, Quantity = 12 }, deposits[1].Destination);
        Assert.Equal(1011, Cells.Sum(c => c.Quantity));
        Assert.All(Cells, cell => Assert.Equal(2ul, cell.RetainerId));
    }

    [Fact]
    public void PartialDeposit_NoMoreSpace_ReportsTwelveNotFourteen()
    {
        var target = new Cell(RetainerPage1, 0, 997, false);
        var request = this.Prepare(BagHq, BagNq, target);
        Fill(InventoryScope.Retainer);
        this.Start(request with { Target = RetainerTarget });
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains(BagNq with { Quantity = 12 }, Cells);
        Assert.Contains(target with { Quantity = 999 }, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("背包") && d.Contains("12 件"));
        Assert.Contains("检查背包中转", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("policy")]
    [InlineData("dialog")]
    [InlineData("pending")]
    [InlineData("cancel")]
    public void InvalidatedPreview_DoesNotStart(string change)
    {
        var request = this.Prepare(BagHq, BagNq);
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var approval, out var reason), reason);
        Assert.True(this.service.IsPreviewCurrent(approval!, out _));
        Assert.False(this.service.IsRunning);
        switch (change)
        {
            case "revision": this.inventory.SnapshotRevision++; break;
            case "policy": this.isProtected = true; break;
            case "dialog": Prompt = BagHq; break;
            case "pending": Pending = true; break;
            case "cancel": approval!.Cancel(); break;
        }
        Assert.False(this.service.IsPreviewCurrent(approval!, out _));
        Assert.False(this.service.TryStartConfirmed(approval!, false, out var message));
        Assert.NotEmpty(message);
        Assert.False(approval!.IsOpen);
        Assert.False(this.service.IsRunning);
        Assert.Empty(Commands);
    }

    [Fact]
    public void IdenticalPreview_SupersedesEarlierTicket()
    {
        var request = this.Prepare(BagHq, BagNq);
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var old, out _));
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var current, out _));
        Assert.False(this.service.TryStartConfirmed(old!, false, out _));
        Assert.False(old!.IsOpen);
        Assert.True(this.service.IsPreviewCurrent(current!, out _));
        Assert.False(this.service.IsRunning);
        Assert.Empty(Commands);
        Assert.True(this.service.TryStartConfirmed(current!, false, out _));
        Assert.False(current!.IsOpen);
        Assert.True(this.service.IsRunning);
        this.AssertComplete(4, 1);
        Assert.False(this.service.TryStartConfirmed(old, false, out _));
        Assert.DoesNotContain(Commands, c => c.Kind == "Confirm");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void WrongNqGain_NotCreditedOrRetried(int quantity)
    {
        this.Start(this.Prepare(BagHq, BagNq));
        IgnoreLower = true;
        this.AdvanceUntil(() => Commands.Count == 1);
        Cells[0] = BagHq with { Hq = false, Quantity = quantity };
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(0, this.service.LoweredStacksCount);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Fact]
    public void RevisionAfterOwnMove_LiveVerificationStillRequired()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => Commands.Count == 1);
        this.inventory.SnapshotRevision++;
        this.AssertComplete(4, 1);
        Assert.DoesNotContain(Commands, c => c.Kind == "Confirm");
    }

    [Fact]
    public void DelayedPromptHasNoCapturedIdentity_NoConfirmation()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        IgnoreLower = true;
        this.AdvanceUntil(() => Commands.Count == 1);
        this.service.Advance();
        Owned = true;
        Prompt = BagHq;
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(BagHq, Prompt);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains("弹窗归属", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedSaddleAndRetainerTarget_ManualOrAutomaticHandoff(bool retrieveOnly)
    {
        var target = new Cell(RetainerPage1, 0, 10, false);
        var saddle = new Cell(SaddleBag1, 4, 6, true);
        var request = this.Prepare(RetainerHq, target, saddle) with { Target = RetainerTarget };
        var mode = retrieveOnly ? StackMergeMode.RetrieveToBagOnly : Full;
        Assert.True(this.service.TryPreviewLowerQuality(mode, [request], Policy, out var approval, out var reason), reason);
        Assert.True(this.service.TryStartConfirmed(approval!, retrieveOnly, out var message), message);
        this.AssertComplete(10, 2);
        Assert.Equal(20, Cells.Sum(c => c.Quantity));
        Assert.All(Cells, c => Assert.False(c.Hq));
        if (retrieveOnly)
        {
            Assert.Contains(target, Cells);
            Assert.Equal(10, Cells.Where(c => c.Scope == InventoryScope.PlayerBag).Sum(c => c.Quantity));
            Assert.DoesNotContain(Commands, c => c.Destination.Scope == InventoryScope.Retainer);
        }
        else Assert.Equal(target with { Quantity = 20 }, Assert.Single(Cells));
    }

    [Fact]
    public void RetrieveOnly_OpensTargetRetainerForManualDeposit()
    {
        var target = new Cell(RetainerPage1, 0, 10, false);
        var request = this.Prepare(RetainerHq, target) with { Target = RetainerTarget };
        Assert.True(this.service.TryPreviewLowerQuality(StackMergeMode.RetrieveToBagOnly, [request], Policy,
            out var approval, out var reason), reason);
        Assert.True(this.service.TryStartConfirmed(approval!, true, out var message), message);
        this.AssertComplete(4, 1);
        Assert.Equal(2ul, this.inventory.ActiveRetainerId);
        Assert.Contains("已打开雇员", this.service.LastSummaryMessage);
        Assert.Contains(BagHq with { Hq = false }, Cells);
        Assert.Contains(target, Cells);
        Assert.DoesNotContain(Commands, c => c.Destination.Scope == InventoryScope.Retainer);
    }

    [Fact]
    public void ReentrantFrameworkUpdate_NoDuplicateDispatchOrAccounting()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        var nestedCalls = 0;
        DuringLower = () =>
        {
            nestedCalls++;
            this.service.Advance();
        };
        this.AssertComplete(4, 1);
        Assert.Equal(1, nestedCalls);
        Assert.Equal(new[] { "Lower", "Move" }, Commands.Select(c => c.Kind));
        Assert.Equal(BagNq with { Quantity = 14 }, Assert.Single(Cells));
    }

    [Fact]
    public void AcceptedPromptStillVisible_NoSecondConfirmationEvenOnTimeout()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = IgnoreLower = true;
        this.Finish();
        Assert.Equal(new[] { "Lower", "Confirm" }, Commands.Select(c => c.Kind));
        Assert.Equal(BagHq, Prompt);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
    }

    [Fact]
    public void ReplacedPrompt_SameSlotSameOwnerDifferentWindowCannotBeConfirmed()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        Assert.Equal(BagHq, Prompt);
        DialogId++;
        this.Finish();
        Assert.Equal(BagHq, Prompt);
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains("弹窗归属", this.service.LastSummaryMessage);
    }

    [Fact]
    public void PromptAppearingAfterTimeout_RemainsUntouched()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        IgnoreLower = true;
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Owned = true;
        Prompt = BagHq;
        this.service.Advance();
        Assert.Equal(BagHq, Prompt);
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void DisposeWithOpenPrompt_DetachesTicksAndDoesNotConfirm()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        this.service.Dispose();
        this.Finish();
        Assert.Equal(BagHq, Prompt);
        Assert.Equal(new[] { "Move", "Lower" }, Commands.Select(c => c.Kind));
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Fact]
    public void ConfirmedNqCoalescedIntoExcludedBagStack_DoNotDepositPersonalStock()
    {
        var request = this.Prepare(RetainerHq, BagNq, new Cell(RetainerPage1, 1, 10, false));
        IntoNq = true;
        this.Start(request with { Target = RetainerTarget, IncludePlayerBagPartials = false });
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Contains(BagNq with { Quantity = 14 }, Cells);
        Assert.Equal(new[] { "Move", "Lower" }, Commands.Select(c => c.Kind));
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("自留堆"));
    }
}
