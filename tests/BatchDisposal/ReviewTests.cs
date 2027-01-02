using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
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
    [InlineData("before")]
    [InlineData("menu")]
    [InlineData("issued")]
    [InlineData("cooldown")]
    [InlineData("receipt")]
    [InlineData("from")]
    public void ReviewChangedLaterSlotRevokesAllUnsentRequests(string when)
    {
        var sale = when is "menu" or "receipt";
        var first = sale ? R : A;
        var later = sale ? Next : B;
        var third = later with { Slot = 8, Id = 44 };
        this.Start(sale ? SellToNpcForGil : Discard, first, later, third);
        if (when != "before") this.Until(() => Commands.Count == (when == "receipt" ? 2 : 1));
        if (when == "cooldown") { Remove(first); this.service.Advance(); }
        var moved = third with { Slot = 10 };
        Cells[Cells.IndexOf(third)] = moved;
        var removal = new InventoryItemRemovedArgs(Item(third));
        Events.Notify(when == "from" ? new InventoryComplexEventArgs(removal, Item(moved)) : removal);
        Cells[Cells.IndexOf(moved)] = third;
        Events.Notify(new InventoryEventArgs(Item(third)));
        if (when is "issued" or "receipt" or "from") Remove(first, sale);
        OnRequest = () => Remove(Commands.Last().Target, sale);
        this.Finish();
        this.Expect(when switch { "before" => [], "menu" => [Menu(R)], "receipt" => [Menu(R), Sell(R)], _ => [Drop(A)] });
        var credited = when is "before" or "menu" ? 0 : 1;
        Assert.Equal((credited, 4L * credited, 0, when == "receipt" ? 20L : 0L),
            (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Contains(third, Cells);
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData("menu-page")]
    [InlineData("bag-page")]
    [InlineData("later")]
    [InlineData("saddle")]
    [InlineData("bag")]
    public void ReviewPartialReadDoesNotHideAnObservedChange(string when)
    {
        var sale = when == "menu-page";
        var first = sale ? R : when == "saddle" ? A with { Type = SaddleBag1 } : A;
        var second = first with { Slot = 9, Id = 43 };
        this.Start(sale ? SellToNpcForGil : Discard, first, second);
        if (sale) this.Until(() => Commands.Count == 1);
        MissingPage = when == "bag-page" ? Inventory4 : when == "bag" ? null : Inventory2;
        var changed = when == "later" ? 1 : 0;
        var original = Cells[changed];
        Cells[changed] = original with { Quantity = 70 };
        this.service.Advance();
        MissingPage = null;
        Cells[changed] = original;
        this.NoSuccess(sale ? [Menu(R)] : []);
        Assert.Equal(0, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("balance")]
    [InlineData("missing")]
    [InlineData("payment-first")]
    public void ReviewContradictionDuringVerificationCannotLaterCountAsSuccess(string fault)
    {
        var sale = fault is "balance" or "payment-first";
        var cell = sale ? R : A;
        this.Start(sale ? SellToNpcForGil : Discard, cell, sale ? Next : B);
        this.Until(() => Commands.Count == (sale ? 2 : 1));
        if (fault == "prompt") Show(cell);
        if (fault == "missing") MissingPage = Inventory2;
        if (fault == "balance") Unreadable = true;
        if (sale) RetainerGil += 25;
        else Cells[0] = cell with { Quantity = 3 };
        this.service.Advance();
        MissingPage = null;
        Unreadable = Prompt->IsVisible = false;
        RetainerGil = 300;
        Cells[0] = cell;
        Remove(cell, sale);
        this.NoSuccess(sale ? [Menu(R), Sell(R)] : [Drop(A)]);
        Assert.Equal(4, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewPreviousSessionCannotPublishOldSummary(bool failedStart)
    {
        this.Start(Discard, R);
        this.service.Stop();
        this.Finish();
        Assert.Contains("甲", this.service.LastSummaryMessage);
        this.player.ContentId++;
        this.inventory.ActiveCharacterKey = this.inventory.CurrentSnapshot.CharacterKey = InventoryKeys.AnonymizeId(this.player.ContentId);
        this.inventory.SessionStartedAtUtc = DateTime.UtcNow;
        this.inventory.Available = !failedStart;
        Assert.Equal(!failedStart, this.Begin(Discard, R));
        this.Expect();
        Assert.DoesNotContain("甲", this.service.LastSummaryMessage);
        this.service.Stop();
        this.Finish();
        this.Expect();
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("shutdown")]
    public void ReviewOneCloseCannotAlsoCloseAnotherWarehouse(string fault)
    {
        this.Start(Discard, R);
        OnRequest = () => Remove(R);
        OnClose = () =>
        {
            Select->IsVisible = false;
            LargeWarehouse->IsVisible = true;
            WindowChanged!(InventoryRetainerLargeAddon, false);
            if (fault == "shutdown") this.shutdown.Cancel();
        };
        this.Finish();
        this.Expect(Drop(R));
        Assert.Equal(new[] { "关闭1" }, Navigation);
        Assert.True(LargeWarehouse->IsVisible);
        Assert.Equal((1, 4L, 0L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("id")]
    [InlineData("changed")]
    public void ReviewBagOwnerMustBeKnownAndStableDuringHold(string fault)
    {
        Load(A);
        if (fault == "closed") Bag->IsVisible = false;
        if (fault == "id") Bag->Id = 0;
        var ticket = this.Preview(Discard, A);
        if (fault == "changed") Bag->Id++;
        var started = this.service.TryStartConfirmed(ticket, out _);
        this.service.Advance();
        this.Expect();
        Assert.False(started);
        Assert.False(ticket.IsOpen);
        Assert.Equal(0, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData("another")]
    [InlineData("pending")]
    [InlineData("manual")]
    public void ReviewWindowWarningSurvivesOtherStopReasons(string fault)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        if (fault == "another") this.rules.SetProtected(43, true);
        if (fault == "pending") Pending = true;
        if (fault == "manual") this.service.Stop();
        Show(B);
        this.Finish();
        this.Expect(Drop(A));
        Assert.Equal((0, 0L, 4, 0L), (this.service.CompletedSlots, this.service.CompletedQuantity,
            this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Contains("确认窗口", this.service.LastSummaryMessage);
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("missing")]
    [InlineData("sale-label")]
    [InlineData("old-agent")]
    public void ReviewInventoryAgentMustAgreeWithTheCurrentRequest(string fault)
    {
        if (fault == "old-agent")
        {
            this.Start(Discard, A);
            ContextActive = true;
            this.NoSuccess();
            return;
        }
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count == 1);
        if (fault == "missing") Agent->TargetInventorySlot = null;
        if (fault == "stale") Agent->TargetInventorySlot = Slot(Next.Type, Next.Slot);
        if (fault == "sale-label") Resolve = _ => { Agent->TargetInventorySlot = Slot(Next.Type, Next.Slot); return MenuText; };
        this.NoSuccess(Menu(R));
        Assert.Equal(0, this.service.UnconfirmedQuantity);
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData(Inventory1)]
    [InlineData(SaddleBag2)]
    [InlineData(PremiumSaddleBag1)]
    [InlineData(RetainerPage7)]
    public void ReviewPromptRequiresManualCheckForEverySource(FFXIVClientStructs.FFXIV.Client.Game.InventoryType type)
    {
        var cell = A with { Type = type, Owner = type == RetainerPage7 ? 2UL : 0UL };
        var other = cell with { Id = B.Id, Slot = 6 };
        Load(cell, other);
        Assert.True(this.Begin(Discard, cell));
        OnRequest = () => { Show(cell); Show(other); };
        this.NoSuccess(Drop(cell));
        Assert.True(Prompt->IsVisible);
        Assert.Equal((27, 1, 2, other), ((int)Prompt->Id, Instance, Generation, PromptTarget));
        Assert.Contains(other, Cells);
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData("change")]
    [InlineData("restore")]
    public void ReviewCooldownDoesNotHideObservedSlotAnomaly(string change)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        Remove(A);
        this.service.Advance();
        Cells[0] = B with { Id = 99 };
        this.service.Advance(0.1);
        if (change == "restore") Cells[0] = B;
        this.Finish();
        this.Expect(Drop(A));
        Assert.Equal((1, 4L, 0, 0L), (this.service.CompletedSlots, this.service.CompletedQuantity,
            this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
    }

    [Theory]
    [InlineData("reopen")]
    [InlineData("reused")]
    [InlineData("foreign")]
    [InlineData("not-main")]
    [InlineData("no-response")]
    [InlineData("after-close")]
    public void ReviewExitCannotCloseAnUnownedOrReopenedWindow(string fault)
    {
        this.Start(Discard, R);
        OnRequest = () => Remove(R);
        this.Until(() => this.service.CompletedSlots == 1);
        this.service.Advance();
        this.service.Advance();
        Assert.Empty(Navigation);
        if (fault == "reopen") Warehouse->Id++;
        if (fault == "reused") WindowChanged!(InventoryRetainerAddon, false);
        if (fault == "no-response") IgnoreClose = true;
        var alreadyClosed = fault is "foreign" or "after-close" or "not-main";
        if (alreadyClosed) this.service.Advance();
        if (fault == "foreign") Active = 0;
        if (fault == "not-main") Text[7] = "是否购买？";
        if (fault == "after-close") { Select->IsVisible = false; Warehouse->IsVisible = true; }
        this.Finish();
        this.Expect(Drop(R));
        Assert.Equal(alreadyClosed || IgnoreClose ? ["关闭1"] : Array.Empty<string>(), Navigation);
        Assert.Equal((1, 4L, 0, 0L), (this.service.CompletedSlots, this.service.CompletedQuantity,
            this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Equal(BatchDisposalStatus.Aborted, this.service.Status);
    }

    [Theory]
    [InlineData("hide")]
    [InlineData("reuse")]
    [InlineData("replace")]
    [InlineData("prompt")]
    [InlineData("shutdown")]
    [InlineData("stop")]
    [InlineData("click")]
    [InlineData("hidden-on-down")]
    [InlineData("hidden-on-click")]
    public void ReviewTalkReentryCannotSendFurtherEvents(string fault)
    {
        this.Start(Discard, R);
        OnRequest = () => Remove(R);
        this.Until(() => Navigation.Count == 1);
        Select->IsVisible = false;
        Talk->IsVisible = true;
        OnTalk = type =>
        {
            if (type != (fault is "click" or "hidden-on-click" ? AtkEventType.MouseClick : AtkEventType.MouseDown)) return;
            if (fault == "hide" || fault == "click") Talk->IsVisible = false;
            if (fault is "hidden-on-down" or "hidden-on-click") Hidden = true;
            if (fault == "reuse") WindowChanged!(TalkAddon, false);
            if (fault == "replace") Talk->Id++;
            if (fault == "prompt") Show(B);
            if (fault == "shutdown") this.shutdown.Cancel();
            if (fault == "stop") this.service.Stop();
        };
        this.service.Advance();
        if (fault is "hidden-on-down" or "hidden-on-click")
        {
            Hidden = false;
            this.service.Advance();
        }
        this.service.Stop();
        this.Finish();
        this.Expect(Drop(R));
        Assert.Equal(fault is "click" or "hidden-on-click" ? ["关闭1", "MouseDown", "MouseClick"] : new[] { "关闭1", "MouseDown" }, Navigation);
        Assert.Equal(1, this.service.CompletedSlots);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewFailureOfOneSubscriptionCannotLeakTheOther(bool construction)
    {
        var host = new IFramework { ThrowOnRemove = !construction };
        var events = new IGameInventory { ThrowOnAdd = construction };
        BatchDisposalService Build() => new(host, new(), this.condition, this.client, this.player, new(), new(), this.inventory,
            () => false, events, id => "", _ => false, this.shutdown.Token, new TestClock());
        if (construction) Assert.Throws<InvalidOperationException>(() => Build());
        else
        {
            using var instance = Build();
            try { instance.Dispose(); } catch (InvalidOperationException) { /* 模拟订阅者释放失败，仍需检查另一项 */ }
        }
        host.Tick();
        this.Expect();
        Assert.Equal((0, 0), (host.ListenerCount, events.ListenerCount));
    }
}
