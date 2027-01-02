using Dalamud.Game.Inventory.InventoryEventArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static StockMate.Automation.RetainerAddonHelper;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData(Inventory1, false)]
    [InlineData(Inventory4, false)]
    [InlineData(SaddleBag1, false)]
    [InlineData(SaddleBag2, false)]
    [InlineData(PremiumSaddleBag1, false)]
    [InlineData(PremiumSaddleBag2, false)]
    [InlineData(RetainerPage1, false)]
    [InlineData(RetainerPage7, false)]
    [InlineData(RetainerPage7, true)]
    public void IndependentSlotsRequireExactRemovalForEachRequest(InventoryType type, bool sale)
    {
        var first = A with { Type = type, Owner = type >= RetainerPage1 ? 2ul : 0ul };
        var other = first with { Slot = 8, Hq = true, Quantity = 7 };
        var last = first with { Slot = 9 };
        this.Start(sale ? SellToNpcForGil : Discard, last, other, first);
        OnRequest = () => Remove(Commands.Last().Target, sale);
        this.Finish();
        this.Expect(sale ? [Menu(first), Sell(first), Menu(other, 2), Sell(other, 2), Menu(last, 3), Sell(last, 3)]
            : [Drop(first), Drop(other, 2), Drop(last, 3)]);
        Assert.Equal((3, 15L, 0, sale ? 75L : 0L), (this.service.CompletedSlots, this.service.CompletedQuantity,
            this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Empty(Cells);
        Assert.Equal(BatchDisposalStatus.Completed, this.service.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsecutiveRetainersCannotShareTheSameSlotRequest(bool sale)
    {
        var second = R with { Owner = 3 };
        this.Start(sale ? SellToNpcForGil : Discard, R, second);
        OnRequest = () => Remove(Commands.Last().Target, sale);
        this.Finish();
        this.Expect(sale ? [Menu(R), Sell(R), Menu(second, 2), Sell(second, 2)] : [Drop(R), Drop(second, 2)]);
        Assert.Equal(new[] { "关闭1", "返回", "选择3", "关闭1", "返回" }, Navigation);
        Assert.Equal((2, 8L, sale ? 40L : 0L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
        Assert.Empty(Cells);
    }

    [Theory]
    [InlineData("quantity")]
    [InlineData("quality")]
    [InlineData("collectable")]
    [InlineData("replacement")]
    [InlineData("empty")]
    [InlineData("moved")]
    [InlineData("not-allowed")]
    [InlineData("unknown")]
    [InlineData("invalid-stack")]
    public void InvalidOriginalBeforeDispatchStopsWithoutRequest(string change)
    {
        this.Start(Discard, A, B);
        switch (change)
        {
            case "quantity": Cells[0] = A with { Quantity = 70 }; break;
            case "quality": Cells[0] = A with { Hq = true }; break;
            case "collectable": Cells[0] = A with { Collectable = true }; break;
            case "replacement": Cells[0] = A with { Id = 99 }; break;
            case "empty": Cells.Remove(A); break;
            case "moved": Cells[0] = A with { Slot = 19 }; break;
            case "not-allowed": this.inventory.Metadata[42] = new(42, "材料", 1, 5, true, 999); break;
            case "unknown": this.inventory.Metadata[42] = new(42, "", 1, 5, false, 999); break;
            case "invalid-stack": this.inventory.Metadata[42] = new(42, "材料", 1, 5, false, 1); break;
        }
        this.NoSuccess();
        Assert.Equal(0, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData("drop")]
    [InlineData("menu")]
    [InlineData("wait")]
    [InlineData("cooldown")]
    [InlineData("navigation")]
    public void StopAndUnloadingDoNotTouchResidualWindows(string phase)
    {
        var sell = phase is "menu" or "navigation";
        this.Start(sell ? SellToNpcForGil : Discard, sell ? R : A, sell ? Next : B);
        if (phase is "menu" or "wait" or "cooldown") this.Until(() => Commands.Count != 0);
        if (phase == "cooldown") { Remove(A); this.service.Advance(); }
        if (phase == "wait") Show(A);
        if (phase is "menu" or "wait" or "drop") this.service.Stop();
        else this.shutdown.Cancel();
        this.Finish();
        if (phase == "menu") { this.Expect(Menu(R)); Assert.True(Context->IsVisible); }
        else this.Expect(phase is "wait" or "cooldown" ? [Drop(A)] : []);
        Assert.Empty(Navigation);
        Assert.Equal(phase == "cooldown" ? 1 : 0, this.service.CompletedSlots);
        Assert.Equal(phase == "wait" ? 4 : 0, this.service.UnconfirmedQuantity);
        if (phase == "wait") Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("disabled")]
    [InlineData("handler")]
    [InlineData("market")]
    [InlineData("owner")]
    [InlineData("target")]
    [InlineData("submenu")]
    [InlineData("label")]
    [InlineData("hidden")]
    [InlineData("reuse")]
    [InlineData("swap-on-read")]
    [InlineData("stop-on-read")]
    [InlineData("unload-on-read")]
    [InlineData("protection-on-read")]
    [InlineData("timeout")]
    [InlineData("price")]
    public void MenuEvidenceMustSurviveFinalCallback(string change)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 1);
        switch (change)
        {
            case "identity": Context->Id++; break;
            case "disabled": Disabled = true; break;
            case "handler": Info->Handler = null; break;
            case "market": Info->CallbackParam = 2; break;
            case "owner": Agent->OwnerAddonId++; break;
            case "target": Agent->TargetInventorySlotId++; break;
            case "submenu": Agent->ContextItemSubmenuMask = 1; break;
            case "label": Resolve = _ => "在市场出售"; break;
            case "hidden": Context->IsVisible = false; break;
            case "reuse": WindowChanged!(ContextMenuAddon, false); break;
            case "swap-on-read": Resolve = _ => { Cells[0] = R with { Quantity = 70 }; return MenuText; }; break;
            case "stop-on-read": Resolve = _ => { this.service.Stop(); return MenuText; }; break;
            case "unload-on-read": Resolve = _ => { this.shutdown.Cancel(); return MenuText; }; break;
            case "protection-on-read": Resolve = _ => { this.rules.SetProtected(43, true); this.rules.SetProtected(43, false); return MenuText; }; break;
            case "timeout": this.service.Advance(3.1); break;
            case "price": this.inventory.Metadata[42] = new(42, "材料", 1, 0, false, 999); break;
        }
        this.Finish();
        this.Expect(Menu(R));
        Assert.Equal((0, 0L, 0), (this.service.CompletedSlots, this.service.EstimatedGilGained, this.service.UnconfirmedQuantity));
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData("no-event")]
    [InlineData("wrong-event")]
    [InlineData("duplicate")]
    [InlineData("different-cell")]
    [InlineData("into-bag")]
    [InlineData("move-event")]
    [InlineData("quantity-event")]
    [InlineData("missing-payment")]
    [InlineData("wrong-payment")]
    [InlineData("shop-pending")]
    [InlineData("window")]
    [InlineData("truncated")]
    public void AmbiguousSaleResultNeverCreditsGilOrContinues(string fault)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 2);
        if (fault == "no-event") Cells.Remove(R);
        else if (fault == "wrong-event") { Cells.Remove(R); Events.Notify(new InventoryItemRemovedArgs(Item(Next))); }
        else Remove(R);
        if (fault != "missing-payment") RetainerGil += 20;
        switch (fault)
        {
            case "duplicate": Events.Notify(new InventoryItemRemovedArgs(Item(R))); break;
            case "different-cell": Cells[0] = Next with { Slot = 13 }; break;
            case "into-bag": Cells.Add(A); break;
            case "move-event": Events.Notify(new InventoryComplexEventArgs(new InventoryItemRemovedArgs(Item(R)), Item(A))); break;
            case "quantity-event": Events.Notify(new InventoryItemChangedArgs(Item(R), Item(Next))); break;
            case "wrong-payment": RetainerGil++; break;
            case "shop-pending": SellPending = true; break;
            case "window": WindowChanged!(InventoryRetainerAddon, false); break;
            case "truncated": Unreadable = true; break;
        }
        this.NoSuccess(Menu(R), Sell(R));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.Contains("未确认", this.service.LastSummaryMessage);
    }
}
