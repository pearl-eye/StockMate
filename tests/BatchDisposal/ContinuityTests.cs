using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    private void AssertReceipt(int count, long quantity, int unknown, long gil, BatchDisposalStatus status)
    {
        Assert.Equal((count, quantity, unknown, gil, status), (this.service.CompletedSlots,
            this.service.CompletedQuantity, this.service.UnconfirmedQuantity, this.service.EstimatedGilGained, this.service.Status));
    }

    private void FinishConflict(Cell first, bool sale, bool stopped = false)
    {
        this.Finish();
        this.Expect(sale ? [Menu(first), Sell(first)] : [Drop(first)]);
        this.AssertReceipt(0, 0, first.Quantity, 0, stopped ? BatchDisposalStatus.Stopped : BatchDisposalStatus.Aborted);
        Assert.Empty(Navigation);
        Assert.Contains(sale ? Next : B, Cells);
        Assert.Contains("未确认", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("second")]
    [InlineData("gap")]
    public void D1_ReadExceptionCannotMaskAnotherReadableContradiction(string fault)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 2);
        RetainerGil = 320;
        ThrowRead = fault == "first";
        this.service.Advance(0.3);
        ThrowRead = fault == "second";
        if (fault == "gap") { ThrowRead = true; this.service.Advance(0.3); ThrowRead = false; }
        RetainerGil = 300;
        this.service.Advance(0.3);
        ThrowRead = false;
        Remove(R, paid: true);
        this.FinishConflict(R, true);
        Assert.Equal((100u, 320u), (Gil, RetainerGil));
    }

    [Theory]
    [InlineData("rollback-switch")]
    [InlineData("revert-only")]
    [InlineData("rollback-same")]
    [InlineData("player-rollback")]
    [InlineData("to-retainer")]
    [InlineData("to-player")]
    [InlineData("stock-missing")]
    [InlineData("page-missing")]
    [InlineData("pending-gap")]
    [InlineData("stopped")]
    [InlineData("prompt")]
    [InlineData("wrong-first")]
    [InlineData("other-amount")]
    public void D1_PaymentMustRemainOnOneRecipient(string scenario)
    {
        var first = scenario == "other-amount" ? R with { Quantity = 9, Id = 87 } : R;
        var amount = first == R ? 20u : 45u;
        this.Start(SellToNpcForGil, first, Next);
        this.Until(() => Commands.Count == 2);
        this.Expect(Menu(first), Sell(first));
        var playerFirst = scenario is "player-rollback" or "to-retainer";
        if (playerFirst) Gil += amount;
        else RetainerGil += scenario == "wrong-first" ? 25 : amount;
        Unreadable = scenario == "stock-missing";
        this.service.Advance(0.3);
        Assert.Equal(0, this.service.CompletedSlots);
        if (scenario == "stopped") this.service.Stop();
        if (scenario == "prompt") Show(first, "是否出售？");
        if (scenario == "pending-gap") { SellPending = true; this.service.Advance(0.3); SellPending = false; }
        if (scenario == "page-missing") MissingPage = RetainerPage3;
        Gil = 100;
        RetainerGil = 300;
        if (scenario is not ("to-player" or "to-retainer")) this.service.Advance(0.3);
        MissingPage = null;
        Unreadable = false;
        Prompt->IsVisible = false;
        var playerLast = scenario is "rollback-switch" or "to-player" or "player-rollback" or "stopped" or "prompt";
        if (scenario == "revert-only")
        {
            Assert.False(this.service.IsRunning);
            this.FinishConflict(first, sale: true);
            Assert.Equal((100u, 300u), (Gil, RetainerGil));
            return;
        }
        if (playerLast) Gil += amount;
        else RetainerGil += amount;
        Remove(first);
        this.service.Advance(0.3);
        this.FinishConflict(first, sale: true, stopped: scenario == "stopped");
        Assert.Equal(playerLast ? (100u + amount, 300u) : (100u, 300u + amount), (Gil, RetainerGil));
    }

    [Theory]
    [InlineData(false, "full")]
    [InlineData(true, "full")]
    [InlineData(false, "first-partial")]
    [InlineData(true, "first-partial")]
    [InlineData(false, "second-partial")]
    [InlineData(true, "second-partial")]
    [InlineData(true, "balance-busy")]
    [InlineData(true, "event-first")]
    [InlineData(false, "prompt")]
    [InlineData(true, "stopped")]
    [InlineData(false, "missing-gap")]
    public void D1_EmptySlotCannotRefillBeforeFinalReceipt(bool sale, string scenario)
    {
        var first = sale ? R : A;
        this.Start(sale ? SellToNpcForGil : Discard, first, sale ? Next : B);
        this.Until(() => Commands.Count == (sale ? 2 : 1));
        if (scenario == "event-first") Events.Notify(new InventoryItemRemovedArgs(Item(first)));
        if (scenario == "first-partial") MissingPage = Inventory4;
        if (scenario == "balance-busy") SellPending = true;
        if (scenario == "stopped") this.service.Stop();
        if (scenario == "prompt") Show(first);
        Assert.True(Cells.Remove(first));
        this.service.Advance(0.3);
        Assert.Equal(0, this.service.CompletedSlots);
        if (scenario == "missing-gap") { MissingPage = first.Type; this.service.Advance(0.3); }
        MissingPage = scenario == "second-partial" ? Inventory4 : null;
        Cells.Add(first);
        this.service.Advance(0.3);
        Prompt->IsVisible = SellPending = false;
        MissingPage = null;
        if (scenario == "event-first") { Cells.Remove(first); RetainerGil += 20; }
        else Remove(first, sale);
        this.service.Advance(0.3);
        this.FinishConflict(first, sale, scenario == "stopped");
        Assert.Equal((100u, sale ? 320u : 300u), (Gil, RetainerGil));
    }

    [Theory]
    [InlineData("event-before-empty")]
    [InlineData("payment-first")]
    [InlineData("empty-first")]
    [InlineData("payment-pending")]
    [InlineData("missing-target")]
    [InlineData("sorting")]
    [InlineData("unreadable")]
    [InlineData("pending")]
    [InlineData("other-page")]
    [InlineData("other-recipient-next")]
    [InlineData("no-event-yet")]
    [InlineData("manual")]
    [InlineData("stopped")]
    public void D1_AsynchronousResultsStayIndependentAndRequireCurrentProof(string scenario)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 2);
        var earlyEvent = scenario is "event-before-empty" or "empty-first";
        if (earlyEvent) Events.Notify(new InventoryItemRemovedArgs(Item(R)));
        if (scenario != "event-before-empty") Cells.Remove(R);
        if (scenario == "other-recipient-next") Gil = 120;
        else if (scenario is not ("empty-first" or "other-page")) RetainerGil = 320;
        if (scenario is "payment-first" or "payment-pending") Cells.Add(R);
        if (scenario == "manual") Show(R, "是否出售？");
        if (scenario == "stopped") this.service.Stop();
        this.service.Advance(0.3);
        if (scenario == "payment-pending") { SellPending = true; RetainerGil = 300; }
        if (scenario is "sorting" or "pending" or "missing-target" or "unreadable")
        {
            Sorting = scenario == "sorting";
            Pending = scenario == "pending";
            Unreadable = scenario == "unreadable";
            if (scenario == "missing-target") MissingPage = R.Type;
            Cells.Add(R);
        }
        if (scenario == "other-page") MissingPage = Inventory4;
        this.service.Advance(0.3);
        this.Expect(Menu(R), Sell(R));
        Assert.Equal((0, 0L), (this.service.CompletedSlots, this.service.EstimatedGilGained));
        Cells.Remove(R);
        if (!earlyEvent) Events.Notify(new InventoryItemRemovedArgs(Item(R)));
        if (scenario == "other-page") { RetainerGil = 320; this.service.Advance(0.3); Assert.Equal(0, this.service.CompletedSlots); }
        SellPending = Unreadable = Sorting = Pending = Prompt->IsVisible = false;
        MissingPage = null;
        if (scenario != "other-recipient-next") RetainerGil = 320;
        this.service.Advance(0.3);
        this.Expect(Menu(R), Sell(R));
        Assert.Equal((1, 4L, 20L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
        OnRequest = () => { Remove(Next); if (scenario == "other-recipient-next") RetainerGil += 20; else Gil += 20; };
        this.Finish();
        var partial = scenario is "manual" or "stopped";
        this.Expect(partial ? [Menu(R), Sell(R)] : [Menu(R), Sell(R), Menu(Next, 2), Sell(Next, 2)]);
        this.AssertReceipt(partial ? 1 : 2, partial ? 4 : 8, 0, partial ? 20 : 40, scenario switch
        {
            "manual" => BatchDisposalStatus.Aborted, "stopped" => BatchDisposalStatus.Stopped, _ => BatchDisposalStatus.Completed,
        });
        Assert.Equal((partial ? 100u : 120u, 320u), (Gil, RetainerGil));
        Assert.Equal(partial ? Array.Empty<string>() : ["关闭1", "返回"], Navigation);
    }
}
