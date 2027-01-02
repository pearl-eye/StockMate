using StockMate.Inventory;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static StockMate.Automation.RetainerAddonHelper;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData("sale")]
    [InlineData("discard")]
    [InlineData("unload")]
    [InlineData("manual")]
    [InlineData("no-dialog")]
    public void DelayedStopKeepsOnlyTheIssuedRequest(string phase)
    {
        var sale = phase == "sale";
        this.Start(sale ? SellToNpcForGil : Discard, sale ? R : A, sale ? Next : B);
        this.Until(() => Commands.Count == (sale ? 2 : 1));
        if (phase != "no-dialog") Show(sale ? R : A, sale ? "确认出售？" : "确认丢弃？");
        if (phase == "unload") this.shutdown.Cancel();
        else this.service.Stop();
        this.service.Advance(0.81);
        Assert.Equal(0, this.service.CompletedSlots);
        if (phase != "manual") Prompt->IsVisible = false;
        if (phase is not ("unload" or "manual")) Remove(sale ? R : A, sale);
        this.Finish();
        this.Expect(sale ? [Menu(R), Sell(R)] : [Drop(A)]);
        Assert.Equal(phase is "unload" or "manual" ? 0 : 1, this.service.CompletedSlots);
        Assert.Equal(phase is "unload" or "manual" ? 4 : 0, this.service.UnconfirmedQuantity);
        Assert.Equal(sale ? 20L : 0L, this.service.EstimatedGilGained);
        if (phase == "manual") Assert.Contains("窗口", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("old")]
    [InlineData("cooldown")]
    [InlineData("second-window")]
    public void LatePromptFromFirstOperationNeverConfirmsNext(string source)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        Remove(A);
        this.service.Advance();
        Assert.Equal(1, this.service.CompletedSlots);
        if (source == "pending") Pending = true;
        if (source == "second-window") this.Until(() => Commands.Count == 2);
        Show(A);
        if (source == "old") Prompt->IsVisible = false;
        this.framework.Tick();
        Pending = false;
        this.Finish();
        this.Expect(source == "second-window" ? [Drop(A), Drop(B, 2)] : [Drop(A)]);
        Assert.Equal((1, 4L, 0L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
        Assert.Equal(BatchDisposalStatus.Aborted, this.service.Status);
        Assert.Contains(B, Cells);
    }

    [Fact]
    public void RestartNeedsFreshAuthorizationAndCannotAcceptAnOldWindow()
    {
        Load(A, B);
        var ticket = this.Preview(Discard, A);
        Assert.True(this.service.TryStartConfirmed(ticket, out _));
        this.Until(() => Commands.Count == 1);
        Show(A);
        this.Finish();
        Assert.False(this.service.TryStartConfirmed(ticket, out _));
        Assert.False(this.Begin(Discard, B));
        this.Expect(Drop(A));
        Prompt->IsVisible = false;
        Assert.True(this.Begin(Discard, B));
        this.Until(() => Commands.Count == 2);
        Show(A);
        this.Finish();
        this.Expect(Drop(A), new("Discard", B, 2, 1));
        Assert.Equal(0, this.service.CompletedSlots);
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("retainer")]
    [InlineData("premium")]
    [InlineData("saddle")]
    [InlineData("read")]
    [InlineData("read-after")]
    [InlineData("trade")]
    [InlineData("reject")]
    [InlineData("dispose")]
    [InlineData("close")]
    [InlineData("transaction")]
    public void ReadOrRuntimeFailureIsBoundedAndCannotResume(string cause)
    {
        var cell = cause == "premium" ? A with { Type = PremiumSaddleBag2 } : cause == "saddle" ? A with { Type = SaddleBag1 } : R;
        var sale = cause is "trade" or "reject" or "transaction";
        this.Start(sale ? SellToNpcForGil : Discard, cell);
        if (cause is "read-after" or "close" or "dispose") this.Until(() => Commands.Count == 1);
        switch (cause)
        {
            case "retainer": this.inventory.Complete = false; break;
            case "premium": this.inventory.Premium = false; break;
            case "saddle": Saddle->IsVisible = false; break;
            case "read": case "read-after": ThrowRead = true; break;
            case "dispose": this.service.Dispose(); break;
            case "trade": SellPending = true; break;
            case "reject": Reject = true; break;
            case "close": Warehouse->IsVisible = false; break;
            case "transaction": Retainer->ShopEventHandler->StartingBuy = true; break;
        }
        this.Finish();
        this.inventory.Complete = this.inventory.Premium = true;
        ThrowRead = SellPending = false;
        Warehouse->IsVisible = true;
        this.service.Advance();
        if (cause == "reject") this.Expect(Menu(R), Sell(R));
        else this.Expect(cause is "read-after" or "close" or "dispose" ? [Drop(R)] : []);
        Assert.Equal(0, this.service.CompletedSlots);
        Assert.Equal(0L, this.service.EstimatedGilGained);
        Assert.Contains(cell, Cells);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("before-request")]
    [InlineData("after-request")]
    public void CurrentAndOtherRetainerCannotShareSelection(string phase)
    {
        var other = R with { Owner = 3 };
        this.Start(SellToNpcForGil, R, other);
        if (phase == "menu") this.Until(() => Commands.Count == 1);
        if (phase == "after-request") this.Until(() => Commands.Count == 2);
        Active = 3;
        this.framework.Tick();
        Active = 2;
        this.Finish();
        if (phase == "menu") this.Expect(Menu(R));
        else this.Expect(phase == "before-request" ? [] : [Menu(R), Sell(R)]);
        Assert.Equal((0, 0L), (this.service.CompletedSlots, this.service.EstimatedGilGained));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SkippedIneligibleEntriesRemainSeparateFromCompletedOnes(bool sale)
    {
        Load(R, Next);
        var action = sale ? SellToNpcForGil : Discard;
        var skipped = sale ? R.Request with { NpcSellPrice = 0 } : R.Request with { IsIndisposable = true };
        var ticket = this.service.Preview(action, R.Scope, [skipped, Next.Request]);
        Assert.True(this.service.TryStartConfirmed(ticket, out var reason), reason);
        OnRequest = () => Remove(Next, sale);
        this.Finish();
        this.Expect(sale ? [Menu(Next), Sell(Next)] : [Drop(Next)]);
        Assert.Equal((1, 1, 4L), (this.service.CompletedSlots, this.service.SkippedSlots, this.service.CompletedQuantity));
        Assert.Contains(R, Cells);
        Assert.Single(this.service.SkippedDetails);
    }
}
