using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static StockMate.Automation.RetainerAddonHelper;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    private static readonly Cell SecondOwner = R with { Owner = 3, Id = 43 };

    [Theory]
    [InlineData("different-owner", false)]
    [InlineData("different-owner", true)]
    [InlineData("different-window", false)]
    [InlineData("different-window", true)]
    public void D2_ReturnIdentityCannotDisappearBetweenUpdates(string kind, bool afterCloseRequest)
    {
        this.Start(SellToNpcForGil, SecondOwner, R);
        if (afterCloseRequest)
        {
            ClosePending = true;
            this.Until(() => Navigation.Count == 1);
        }
        if (kind == "different-owner") Active = 2;
        else Warehouse->Id++;
        ChangeAndRestore(kind == "different-owner" ? R : SecondOwner, "change");
        if (kind == "different-owner") Active = 3;
        else Warehouse->Id--;
        if (afterCloseRequest) { ClosePending = Warehouse->IsVisible = false; Select->IsVisible = true; }
        OnRequest = () => Remove(Commands.Last().Target, true);
        this.Finish();
        this.Expect();
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
        Assert.Equal(afterCloseRequest ? ["关闭1"] : Array.Empty<string>(), Navigation);
        Assert.Contains(R, Cells);
        Assert.Contains(SecondOwner, Cells);
    }

    [Theory]
    [InlineData("changed", true)]
    [InlineData("changed", false)]
    [InlineData("snapshot", true)]
    [InlineData("unload", true)]
    [InlineData("hide-notified", true)]
    public void D2_CloseRequestDoesNotEndObservationOfAReadyWarehouse(string phase, bool sale)
    {
        this.Start(sale ? SellToNpcForGil : Discard, SecondOwner, R);
        ClosePending = true;
        OnRequest = () => Remove(Commands.Last().Target, sale);
        this.Until(() => Navigation.Count == 1);
        Assert.Equal((3UL, true), (Active, Warehouse->IsVisible));
        Assert.Equal(new[] { "关闭1" }, Navigation);
        if (phase == "changed") ChangeAndRestore(SecondOwner, "change");
        if (phase == "snapshot")
        {
            Cells[0] = SecondOwner with { Quantity = 70 };
            this.service.Advance(0.1);
            Cells[0] = SecondOwner;
        }
        if (phase is "unload" or "hide-notified")
        {
            if (phase == "hide-notified") this.service.OnWindowChanged(InventoryRetainerAddon, false, closing: true);
            Unreadable = true;
            Events.Notify(new InventoryItemRemovedArgs(Item(SecondOwner)));
            Unreadable = false;
        }
        Warehouse->IsVisible = ClosePending = false;
        Select->IsVisible = true;
        this.Finish();
        if (phase is "unload" or "hide-notified")
        {
            this.Expect(Menu(R), Sell(R), Menu(SecondOwner, 2), Sell(SecondOwner, 2));
            this.AssertReceipt(2, 8, 0, 40, BatchDisposalStatus.Completed);
            Assert.Equal(new[] { "关闭1", "返回", "选择2", "关闭1", "返回", "选择3", "关闭1", "返回" }, Navigation);
            Assert.Equal((100u, 340u), (Gil, RetainerGil));
            return;
        }
        this.Expect();
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
        Assert.Equal(new[] { "关闭1" }, Navigation);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("menu")]
    [InlineData("other-identity")]
    [InlineData("window-id")]
    [InlineData("owner-lost")]
    public void D2_ObserverCannotUseTheBoundOwnerWhenAnotherIsActive(string phase)
    {
        var later = SecondOwner with { Slot = 8 };
        this.Start(SellToNpcForGil, R, later);
        if (phase == "menu") this.Until(() => Commands.Count == 1);
        if (phase == "window-id") Warehouse->Id++;
        else Active = phase switch { "other-identity" => 99UL, "owner-lost" => 0, _ => 3 };
        ChangeAndRestore(later, "change");
        if (phase == "window-id") Warehouse->Id--;
        Active = 2;
        OnRequest = () => Remove(Commands.Last().Target, true);
        this.Finish();
        this.Expect(phase == "menu" ? [Menu(R)] : []);
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData("added-after-open")]
    [InlineData("changed-back-after-open")]
    [InlineData("removed-different")]
    public void D2_LoadExemptionDoesNotApplyAfterDispatch(string phase)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 1);
        var other = Item(Next with { Id = 87 });
        Events.Notify(phase switch
        {
            "added-after-open" => new InventoryItemAddedArgs(Item(Next)),
            "removed-different" => new InventoryItemRemovedArgs(other),
            _ => (InventoryEventArgs)new InventoryItemChangedArgs(other, Item(Next)),
        });
        OnRequest = () => Remove(Commands.Last().Target, true);
        this.Finish();
        this.Expect(Menu(R));
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
        Assert.Empty(Navigation);
    }

    private static void ChangeAndRestore(Cell target, string mode)
    {
        var invalid = mode switch
        {
            "id" => target with { Id = 511 }, "hq" => target with { Hq = true },
            "collectable" => target with { Collectable = true }, _ => target with { Quantity = 70 },
        };
        var a = new InventoryItemChangedArgs(Item(target), Item(invalid));
        var b = new InventoryItemChangedArgs(Item(invalid), Item(target));
        if (mode == "batch") { Events.Notify(a, b); return; }
        var i = Cells.IndexOf(target);
        Cells[i] = invalid;
        if (mode == "remove") Events.Notify(new InventoryItemRemovedArgs(Item(target)));
        else if (mode == "move") Events.Notify(new InventoryComplexEventArgs(new InventoryItemRemovedArgs(Item(target)), Item(target with { Slot = 12 })));
        else Events.Notify(a);
        Cells[i] = target;
        Events.Notify(b);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void D2_ExactTwoOwnerReproduction(bool sale, bool initiallyOpen)
    {
        Load(R, SecondOwner);
        Active = initiallyOpen ? 3UL : 2UL;
        Assert.True(this.Begin(sale ? SellToNpcForGil : Discard, R, SecondOwner));
        OnRequest = () => Remove(Commands.Last().Target, sale);
        if (!initiallyOpen) this.Until(() => Active == 3 && Warehouse->IsVisible);
        Assert.True(Warehouse->IsVisible);
        Assert.Equal(3UL, Active);
        ChangeAndRestore(SecondOwner, "change");
        this.Finish();
        this.Expect(initiallyOpen ? [] : sale ? [Menu(R), Sell(R)] : [Drop(R)]);
        this.AssertReceipt(initiallyOpen ? 0 : 1, initiallyOpen ? 0 : 4, 0, !initiallyOpen && sale ? 20 : 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, !initiallyOpen && sale ? 320u : 300u), (Gil, RetainerGil));
        Assert.Equal(initiallyOpen ? Array.Empty<string>() : ["关闭1", "返回", "选择3"], Navigation);
        Assert.Contains(SecondOwner, Cells);
        Assert.Contains("乙", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("ignore-other-preview")]
    [InlineData("own-preview")]
    [InlineData("matching-add")]
    [InlineData("changed-on-load")]
    public void D2_PreviewChecksOnlyTheLoadedOwner(string kind)
    {
        Load(R, SecondOwner);
        var approval = this.Preview(Discard, SecondOwner);
        if (kind != "ignore-other-preview") Active = 3;
        if (kind == "matching-add") Events.Notify(new InventoryItemAddedArgs(Item(SecondOwner)));
        else if (kind == "changed-on-load") Events.Notify(new InventoryItemChangedArgs(Item(R), Item(SecondOwner)));
        else ChangeAndRestore(kind == "own-preview" ? SecondOwner : R, "change");
        Assert.Equal(kind != "own-preview", approval.IsOpen);
        this.Expect();
        Assert.Empty(Navigation);
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Idle);
    }

    [Theory]
    [InlineData(false, "initial")]
    [InlineData(true, "initial")]
    [InlineData(false, "refresh")]
    [InlineData(true, "batch")]
    [InlineData(false, "other-page")]
    [InlineData(true, "remove")]
    [InlineData(false, "move")]
    [InlineData(true, "hq")]
    [InlineData(false, "collectable")]
    [InlineData(true, "id")]
    [InlineData(false, "live")]
    [InlineData(true, "active-first")]
    public void D2_TargetAlreadyVisibleAtStartLosesAuthorization(bool sale, string phase)
    {
        var later = SecondOwner with { Type = RetainerPage5, Slot = 7, Id = 77 };
        var target = phase is "initial" or "refresh" ? SecondOwner : later;
        if (phase == "active-first") target = R;
        this.Start(sale ? SellToNpcForGil : Discard, phase == "active-first" ? R : SecondOwner,
            phase == "active-first" ? SecondOwner : R, later);
        if (phase == "refresh") WindowChanged!(InventoryRetainerAddon, true);
        if (phase == "other-page") MissingPage = RetainerPage7;
        if (phase == "live")
        {
            var i = Cells.IndexOf(later);
            Cells[i] = later with { Quantity = 70 };
            this.framework.Tick();
            Cells[i] = later;
        }
        else ChangeAndRestore(target, phase);
        MissingPage = null;
        OnRequest = () => Remove(Commands.Last().Target, sale);
        this.Finish();
        this.Expect();
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Empty(Navigation);
        Assert.Contains(target, Cells);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
        Assert.Contains("格", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData(false, "before-bind")]
    [InlineData(true, "before-bind")]
    [InlineData(true, "inside-selection")]
    [InlineData(false, "other-page")]
    [InlineData(true, "batch")]
    [InlineData(false, "second-slot")]
    [InlineData(true, "persistent")]
    [InlineData(true, "after-bind")]
    [InlineData(true, "live")]
    [InlineData(false, "remove")]
    [InlineData(false, "move")]
    public void D2_NewWarehouseObservedBeforeNavigationFinishes(bool sale, string phase)
    {
        var later = SecondOwner with { Slot = 8, Id = 77 };
        var target = phase == "second-slot" ? later : SecondOwner;
        this.Start(sale ? SellToNpcForGil : Discard, R, SecondOwner, later);
        OnRequest = () => Remove(Commands.Last().Target, sale);
        if (phase == "inside-selection") OnSelect = () => ChangeAndRestore(target, phase);
        this.Until(() => Active == 3 && Warehouse->IsVisible);
        this.Expect(sale ? [Menu(R), Sell(R)] : [Drop(R)]);
        if (phase == "other-page") MissingPage = RetainerPage6;
        if (phase is "before-bind" or "after-bind") this.service.Advance(0.3);
        if (phase == "after-bind") this.service.Advance(0.3);
        if (phase is "live" or "persistent")
        {
            var i = Cells.IndexOf(target);
            Cells[i] = target with { Quantity = 70 };
            this.framework.Tick();
            if (phase == "live") Cells[i] = target;
        }
        else if (phase != "inside-selection") ChangeAndRestore(target, phase);
        MissingPage = null;
        this.Finish();
        this.Expect(sale ? [Menu(R), Sell(R)] : [Drop(R)]);
        this.AssertReceipt(1, 4, 0, sale ? 20 : 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, sale ? 320u : 300u), (Gil, RetainerGil));
        Assert.Equal(new[] { "关闭1", "返回", "选择3" }, Navigation);
    }

    [Theory]
    [InlineData("added")]
    [InlineData("changed-on-load")]
    [InlineData("unchanged")]
    [InlineData("unrelated")]
    [InlineData("not-visible")]
    [InlineData("unloading")]
    [InlineData("other-owner")]
    [InlineData("same-slot-owner")]
    [InlineData("initial")]
    [InlineData("late-load")]
    [InlineData("late-change")]
    public void D2_NormalLoadingAndOtherOwnersDoNotRevokePendingTargets(string phase)
    {
        var otherCell = SecondOwner with { Id = 90, Slot = 16 };
        Load(R, SecondOwner, otherCell);
        if (phase is "initial" or "same-slot-owner") Active = 3;
        if (phase == "other-owner") Active = 9;
        var onlyFirst = phase is "other-owner" or "same-slot-owner";
        Assert.True(this.Begin(SellToNpcForGil, onlyFirst ? [R] : [R, SecondOwner]));
        if (phase == "initial") ChangeAndRestore(otherCell, phase);
        if (phase == "same-slot-owner") ChangeAndRestore(SecondOwner, phase);
        if (phase == "other-owner") Events.Notify(new InventoryItemChangedArgs(Item(R), Item(R with { Quantity = 70 })));
        OnRequest = () => Remove(Commands.Last().Target, true);
        if (!onlyFirst)
        {
            if (phase == "unloading") OnClose = () => Events.Notify(new InventoryItemRemovedArgs(Item(SecondOwner)));
            this.Until(() => Active == 3 && this.service.CompletedSlots == 1 && Warehouse->IsVisible);
            if (phase is "late-load" or "late-change") { this.service.Advance(0.3); this.service.Advance(0.3); }
            if (phase is "added" or "late-load") Events.Notify(new InventoryItemAddedArgs(Item(SecondOwner)));
            if (phase is "changed-on-load" or "late-change") Events.Notify(new InventoryItemChangedArgs(Item(R), Item(SecondOwner)));
            if (phase == "unrelated") ChangeAndRestore(otherCell, phase);
            if (phase == "not-visible")
            {
                Warehouse->IsVisible = false;
                ChangeAndRestore(SecondOwner, phase);
                Warehouse->IsVisible = true;
            }
        }
        this.Finish();
        this.Expect(onlyFirst ? [Menu(R), Sell(R)] : [Menu(R), Sell(R), Menu(SecondOwner, 2), Sell(SecondOwner, 2)]);
        this.AssertReceipt(onlyFirst ? 1 : 2, onlyFirst ? 4 : 8, 0, onlyFirst ? 20 : 40, BatchDisposalStatus.Completed);
        Assert.Equal((100u, onlyFirst ? 320u : 340u), (Gil, RetainerGil));
        Assert.Contains(otherCell, Cells);
        var nav = new List<string>();
        if (onlyFirst || phase == "initial") nav.AddRange(["关闭1", "返回", "选择2"]);
        nav.AddRange(["关闭1", "返回"]);
        if (!onlyFirst) nav.AddRange(["选择3", "关闭1", "返回"]);
        Assert.Equal(nav, Navigation);
    }
}
