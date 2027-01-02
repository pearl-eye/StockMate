using Dalamud.Game.Inventory.InventoryEventArgTypes;
using StockMate.Inventory;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData("missing-page")]
    [InlineData("bad-size")]
    [InlineData("null-slot")]
    [InlineData("null-buffer")]
    [InlineData("wrong-page")]
    [InlineData("sorting")]
    [InlineData("symbolic")]
    [InlineData("pending")]
    public void NoDispatchBeforeReliableReadAndNoRepeatAfterRecovery(string fault)
    {
        this.Start(Discard, A);
        Unreadable = fault == "missing-page";
        MissingSlot = fault == "null-slot";
        MissingBuffer = fault == "null-buffer";
        WrongSize = fault == "bad-size";
        WrongPage = fault == "wrong-page";
        Sorting = fault == "sorting";
        Symbolic = fault == "symbolic";
        Pending = fault == "pending";
        this.service.Advance();
        this.Expect();
        Assert.True(this.service.IsRunning);
        Unreadable = MissingSlot = MissingBuffer = WrongSize = WrongPage = Sorting = Symbolic = Pending = false;
        OnRequest = () => Remove(A);
        this.Finish();
        this.Expect(Drop(A));
        Assert.Equal((1, 4L), (this.service.CompletedSlots, this.service.CompletedQuantity));
    }

    [Theory]
    [InlineData("old-prompt")]
    [InlineData("old-menu")]
    [InlineData("market")]
    [InlineData("agent")]
    [InlineData("saddle")]
    [InlineData("warehouse")]
    [InlineData("bag")]
    [InlineData("refresh")]
    public void LostWindowBetweenUpdatesCannotRecoverOnSameAddress(string change)
    {
        var cell = change == "saddle" ? A with { Type = SaddleBag2 } : change == "warehouse" ? R : A;
        this.Start(Discard, cell);
        switch (change)
        {
            case "old-prompt": Show(B); Prompt->IsVisible = false; break;
            case "old-menu": Context->IsVisible = true; break;
            case "market": WindowChanged!(RetainerSellAddon, false); break;
            case "agent": Agent->BlockingAddonId = 19; break;
            case "saddle": WindowChanged!(InventoryBuddyAddon, false); break;
            case "warehouse": WindowChanged!(InventoryRetainerAddon, false); break;
            case "bag": WindowChanged!(InventoryAddon, false); break;
            case "refresh": WindowChanged!(SelectYesnoAddon, true); break;
        }
        this.NoSuccess();
        Assert.Contains(cell, Cells);
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("callback-throws")]
    [InlineData("sale-throws")]
    [InlineData("sale-false")]
    [InlineData("sale-pending")]
    [InlineData("protected")]
    [InlineData("stop-during-request")]
    [InlineData("stop-delayed")]
    public void AmbiguousNativeReturnAllowsOnlyAnExactLateResult(string change)
    {
        var sale = change.StartsWith("sale");
        var cell = sale ? R : A;
        this.Start(sale ? SellToNpcForGil : Discard, cell, sale ? Next : B);
        Reject = change == "sale-false";
        OnRequest = () =>
        {
            if (change is "callback-throws" or "sale-throws") throw new InvalidOperationException("模拟原生返回异常");
            if (change == "stop-during-request") this.service.Stop();
            if (change == "protected") { this.rules.SetProtected(42, true); this.rules.SetProtected(42, false); }
        };
        this.Until(() => Commands.Count >= (sale ? 2 : 1));
        if (change is "receipt" or "stop-delayed" or "sale-pending") this.service.Stop();
        if (change == "sale-pending") SellPending = true;
        Unreadable = change == "receipt";
        this.service.Advance(0.81);
        Assert.Equal(0, this.service.CompletedSlots);
        Remove(cell, sale);
        this.service.Advance(0.81);
        if (SellPending || Unreadable) Assert.Equal(0, this.service.CompletedSlots);
        SellPending = Unreadable = false;
        this.Finish();
        this.Expect(sale ? [Menu(R), Sell(R)] : [Drop(A)]);
        Assert.Equal((1, 4L, 0, sale ? 20L : 0L), (this.service.CompletedSlots, this.service.CompletedQuantity,
            this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.NotEqual(BatchDisposalStatus.Completed, this.service.Status);
    }

    [Theory]
    [InlineData("other-owner")]
    [InlineData("wrong-quantity")]
    [InlineData("expired")]
    [InlineData("while-closed")]
    [InlineData("late-new-task")]
    public void RemovalFromUnknownOriginIsNotCredited(string cause)
    {
        this.Start(Discard, R, Next);
        this.Until(() => Commands.Count == 1);
        if (cause == "other-owner") Active = 3;
        if (cause == "while-closed") Warehouse->IsVisible = false;
        if (cause == "late-new-task") { Show(Next); Prompt->IsVisible = false; }
        Cells.Remove(R);
        if (cause != "late-new-task") Events.Notify(new InventoryItemRemovedArgs(Item(cause == "wrong-quantity" ? R with { Quantity = 1 } : R)));
        Active = 2; Warehouse->IsVisible = true;
        if (cause == "expired") this.service.Advance(3.6);
        this.NoSuccess(Drop(R));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("balance")]
    [InlineData("agent")]
    [InlineData("replaced-during-open")]
    [InlineData("false")]
    public void SaleMenuTransientContradictionCannotBeReused(string change)
    {
        this.Start(SellToNpcForGil, R);
        if (change == "replaced-during-open") OnMenu = () => WindowChanged!(ContextMenuAddon, false);
        this.Until(() => Commands.Count > 0);
        if (change == "cancel") { Context->IsVisible = false; this.framework.Tick(); Context->IsVisible = true; }
        if (change == "balance")
        {
            SellPending = true;
            Cells[0] = R with { Quantity = 70 };
            this.framework.Tick();
            Cells[0] = R;
            SellPending = false;
        }
        if (change == "agent")
        {
            Unreadable = true;
            Agent->TargetInventorySlotId++;
            this.framework.Tick();
            Agent->TargetInventorySlotId--;
            Unreadable = false;
        }
        if (change == "false") ContextActive = false;
        this.NoSuccess(Menu(R));
        Assert.Equal(0, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData("invalid-action")]
    [InlineData("mixed")]
    [InlineData("duplicate")]
    [InlineData("duplicate-key")]
    [InlineData("negative")]
    [InlineData("zero")]
    [InlineData("bad-page")]
    [InlineData("sell-bag")]
    [InlineData("protected")]
    [InlineData("missing-retainer")]
    [InlineData("not-discardable")]
    [InlineData("not-sellable")]
    public void InvalidOrProtectedSelectionNeverStarts(string change)
    {
        Load(A);
        var request = change switch
        {
            "mixed" => R.Request, "negative" => A.Request with { Slot = -1 }, "zero" => A.Request with { ExpectedQuantity = 0 },
            "bad-page" => A.Request with { Page = 5 }, "missing-retainer" => R.Request with { RetainerKey = "" },
            "not-discardable" => A.Request with { IsIndisposable = true }, "not-sellable" => R.Request with { NpcSellPrice = 0 },
            _ => A.Request,
        };
        if (change == "protected") this.rules.SetProtected(42, true);
        if (change is "not-sellable" or "missing-retainer") { Active = 2; Warehouse->IsVisible = true; }
        var action = change is "sell-bag" or "not-sellable" ? SellToNpcForGil : change == "invalid-action" ? (BatchDisposalAction)9 : Discard;
        BatchDisposalSlotRequest[] selection = change switch
        {
            "duplicate" => [request, request], "duplicate-key" => [request, request with { RetainerKey = "" }], _ => [request],
        };
        var ticket = this.service.Preview(action, change == "mixed" ? A.Scope : request.Scope, selection);
        var started = this.service.TryStartConfirmed(ticket, out _);
        this.framework.Tick();
        this.Expect();
        Assert.False(started);
        Assert.False(this.service.IsRunning);
    }
}
