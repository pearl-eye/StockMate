using StockMate.Inventory;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    [Theory]
    [InlineData("before")]
    [InlineData("transit")]
    [InlineData("dialog")]
    public void Stop_NeverDispatchesAnotherAction(string phase)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        if (phase == "transit") this.AdvanceUntil(() => Commands.Count == 1);
        if (phase == "dialog") this.AdvanceUntil(() => Prompt != null);
        this.service.Stop();
        this.Finish();
        Assert.Equal(StackMergeStatus.Stopped, this.service.Status);
        Assert.Equal(phase == "before" ? 0 : phase == "transit" ? 1 : 2, Commands.Count);
        Assert.DoesNotContain(Commands, c => c.Kind == "Confirm");
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void OwnedPrompt_AcceptedOnce()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AssertComplete(4, 1);
        Assert.Equal(BagHq, Assert.Single(Commands, c => c.Kind == "Confirm").Source);
        Assert.Equal(new[] { "Move", "Lower", "Confirm", "Move" }, Commands.Select(c => c.Kind));
    }

    [Theory]
    [InlineData("unowned")]
    [InlineData("changed")]
    [InlineData("rejected")]
    [InlineData("protected")]
    public void InvalidPromptContext_NoAutoConfirmOrRetry(string cause)
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = true;
        Owned = cause != "unowned";
        this.AdvanceUntil(() => Prompt != null);
        if (cause == "changed") Cells[0] = BagHq with { Quantity = 70 };
        if (cause == "rejected") Prompt = null;
        if (cause == "protected") this.isProtected = true;
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DelayedOrMissingResult_NoDuplicateAction(bool response)
    {
        this.Start(this.Prepare(BagHq, BagNq));
        IgnoreLower = true;
        this.AdvanceUntil(() => Commands.Count == 1);
        this.service.Advance();
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Single(Commands);
        if (response)
        {
            Cells[0] = BagHq with { Hq = false };
            this.AssertComplete(4, 1);
        }
        else
        {
            this.Finish();
            Assert.Single(Commands);
            Assert.Equal(0, this.service.LoweredQuantity);
            Assert.NotEmpty(this.service.RemainingDetails);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void NonConservingTransfer_DoesNotAuthorizeTransit(int delta)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        QuantityError = delta;
        this.Finish();
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData("character")]
    [InlineData("session")]
    [InlineData("zone")]
    [InlineData("retainer")]
    [InlineData("shutdown")]
    public void RuntimeIdentityChanged_NoFurtherAction(string reason)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => Active == 2);
        switch (reason)
        {
            case "character": this.player.ContentId++; break;
            case "session": this.inventory.SessionStartedAtUtc = DateTime.UtcNow; break;
            case "zone": this.client.TerritoryType++; break;
            case "retainer": Active = this.inventory.ActiveRetainerId = 3; break;
            case "shutdown": this.shutdown.Cancel(); break;
        }
        this.Finish();
        Assert.Empty(Commands);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void OrdinaryAcrossRetainers_RetrievesAndDepositsWithoutChangingQuality()
    {
        var source = RetainerHq with { RetainerId = 3 };
        var target = RetainerHq with { Quantity = 10 };
        this.Requests(source, target);
        var group = Assert.Single(StackFragmentationAnalyzer.Analyze(this.inventory.CurrentSnapshot,
            this.inventory.GetItemMetadata, liveContext: this.inventory.GetLiveContext()).MergeableGroups);
        StackMergeItemRequest request = new(42, "材料", true, 999, RetainerTarget, group.Locations, 1);
        Assert.True(this.service.TryStart(Full, [request], false, out var message), message);
        this.Finish();
        Assert.Equal(new[] { "Move", "Move" }, Commands.Select(c => c.Kind));
        Assert.Equal(source, Commands[0].Source);
        Assert.Equal(target with { Quantity = 14 }, Assert.Single(Cells));
    }

    [Fact]
    public void ReplayedConfirmation_AndBareRequestsAreRejected()
    {
        var request = this.Prepare(BagHq, BagNq);
        Assert.False(this.service.TryStart(Full, [request], false, out _));
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var confirmation, out var reason), reason);
        Assert.True(this.service.TryStartConfirmed(confirmation!, false, out var message), message);
        Assert.False(this.service.TryStartConfirmed(confirmation!, false, out _));
        this.AssertComplete(4, 1);
        var count = Commands.Count;
        Cells = [BagHq, BagNq];
        Assert.False(this.service.TryStartConfirmed(confirmation!, false, out _));
        this.service.Advance();
        Assert.False(this.service.IsRunning);
        Assert.Equal(count, Commands.Count);
    }

    [Theory]
    [InlineData(false, Inventory1)]
    [InlineData(true, Inventory1)]
    [InlineData(false, RetainerPage1)]
    [InlineData(true, RetainerPage1)]
    [InlineData(false, SaddleBag1)]
    [InlineData(true, PremiumSaddleBag1)]
    public void OrdinaryMerge_UsesOriginalEntryPoint(bool hq, FFXIVClientStructs.FFXIV.Client.Game.InventoryType type)
    {
        var source = new Cell(type, 3, 4, hq);
        var destination = BagNq with { Hq = hq };
        this.Requests(source, destination);
        var group = Assert.Single(StackFragmentationAnalyzer.Analyze(this.inventory.CurrentSnapshot,
            this.inventory.GetItemMetadata, liveContext: this.inventory.GetLiveContext()).MergeableGroups);
        StackMergeItemRequest request = new(42, "材料", hq, 999, Bag, group.Locations, 1);
        Assert.True(this.service.TryStart(Full, [request], false, out var message), message);
        this.Finish();
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Equal(0, this.service.LoweredStacksCount);
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Equal(destination with { Quantity = 14 }, Assert.Single(Cells));
    }
}
