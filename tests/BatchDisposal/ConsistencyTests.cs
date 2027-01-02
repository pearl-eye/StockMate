using Dalamud.Game.Inventory.InventoryEventArgTypes;
using StockMate.Inventory;
using Xunit;
using static StockMate.Automation.Game;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.RetainerAddonHelper;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData("old-menu")]
    [InlineData("missing-window")]
    [InlineData("agent-target")]
    [InlineData("reuse-while-opening")]
    [InlineData("disabled-during-read")]
    [InlineData("market-during-read")]
    [InlineData("retainer-lost")]
    [InlineData("unloaded-bag")]
    public void SaleContextMustRemainUsableAndUnambiguous(string fault)
    {
        this.Start(SellToNpcForGil, R);
        if (fault == "old-menu") ContextActive = true;
        if (fault == "missing-window") OnMenu = () => Context->IsVisible = false;
        if (fault == "agent-target") OnMenu = () => Agent->TargetInventorySlotId++;
        if (fault == "reuse-while-opening") OnMenu = () => this.service.OnWindowChanged(ContextMenuAddon, false, closing: true);
        if (fault == "disabled-during-read") Resolve = _ => { Disabled = true; return MenuText; };
        if (fault == "market-during-read") Resolve = _ => { Game.Market->IsVisible = true; return MenuText; };
        if (fault == "retainer-lost") Resolve = _ => { this.inventory.Available = false; return MenuText; };
        if (fault == "unloaded-bag") OnMenu = () => Unreadable = true;
        this.Finish();
        this.Expect(fault == "old-menu" ? [] : [Menu(R)]);
        Assert.Equal((0, 0L, 0), (this.service.CompletedSlots, this.service.EstimatedGilGained, this.service.UnconfirmedQuantity));
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("inventory")]
    [InlineData("cooldown")]
    [InlineData("dialog")]
    public void ObservedSlotChangeMustNotBeForgottenAfterRestoration(string phase)
    {
        var sale = phase == "menu";
        this.Start(sale ? SellToNpcForGil : Discard, sale ? R : A, sale ? Next : B);
        if (phase != "inventory") this.Until(() => Commands.Count == 1);
        if (phase == "cooldown") { Remove(A); this.service.Advance(); }
        if (phase == "dialog") Show(A);
        var target = sale ? R : phase == "cooldown" ? B : A;
        var invalid = target with { Quantity = 70 };
        Cells[Cells.IndexOf(target)] = invalid;
        Events.Notify(new InventoryItemChangedArgs(Item(target), Item(invalid)));
        Cells[Cells.IndexOf(invalid)] = target;
        if (sale) this.NoSuccess(Menu(R));
        else
        {
            this.Finish();
            this.Expect(phase == "inventory" ? [] : [Drop(A)]);
            Assert.Equal(phase == "cooldown" ? 1 : 0, this.service.CompletedSlots);
        }
        Assert.Contains(target, Cells);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("other")]
    public void NoUnexpectedSaleWhilePromptIsOpen(string variant)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 2);
        Show(variant == "other" ? Next : R, "确认出售？");
        this.service.Advance(0.9);
        Assert.True(Prompt->IsVisible);
        this.Expect(Menu(R), Sell(R));
        this.service.Stop();
        this.Finish();
        this.Expect(Menu(R), Sell(R));
        Assert.Equal((0, 4, 0L), (this.service.CompletedSlots, this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Contains("窗口", this.service.LastSummaryMessage);
    }

    [Fact]
    public void SaleReceiptAfterStopDoesNotReportBAsTheIssuedSlot()
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 2);
        this.service.Stop();
        Remove(R, true);
        this.Finish();
        this.Expect(Menu(R), Sell(R));
        Assert.Equal((1, 4L, 20L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
        Assert.Contains("第 1 页第 4 格", this.service.LastSummaryMessage);
        Assert.DoesNotContain("第 1 页第 7 格", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("market")]
    [InlineData("source")]
    public void WindowLifecycleDuringHoldCancelsOldTicket(string kind)
    {
        Load(A);
        var ticket = this.Preview(Discard, A);
        WindowChanged!(kind == "source" ? InventoryAddon : kind == "prompt" ? SelectYesnoAddon : RetainerSellAddon, false);
        var started = this.service.TryStartConfirmed(ticket, out _);
        this.service.Advance();
        this.Expect();
        Assert.False(started);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedInitialOwnershipDoesNotStartOrLeaveScanningSuspended(bool invalid)
    {
        Load(R);
        if (invalid) this.inventory.Complete = false;
        else Warehouse->Id = 0;
        var accepted = this.Begin(Discard, R);
        this.Finish();
        this.Expect();
        Assert.False(accepted);
        Assert.False(this.inventory.SuspendPassiveRetainerScan);
    }

    [Fact]
    public void TransientMenuChangeDuringWarehouseReadFailureCannotBeIgnored()
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 1);
        Unreadable = true;
        MenuText = "在市场出售";
        this.framework.Tick();
        MenuText = "委托雇员出售";
        Unreadable = false;
        this.NoSuccess(Menu(R));
    }
}
