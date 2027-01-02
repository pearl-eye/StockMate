using StockMate.Inventory;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData("cancel")]
    [InlineData("replaced")]
    [InlineData("protect")]
    [InlineData("relogin")]
    [InlineData("zone")]
    [InlineData("shutdown")]
    [InlineData("other-window")]
    public void PreviewCannotSurviveCancellationOrLossOfIdentity(string cause)
    {
        Load(A, B);
        var ticket = this.Preview(Discard, A);
        switch (cause)
        {
            case "cancel": ticket.Cancel(); break;
            case "replaced": this.Preview(Discard, B); break;
            case "protect": this.rules.SetProtected(A.Id, true); this.rules.SetProtected(A.Id, false); break;
            case "relogin": this.inventory.SessionStartedAtUtc = DateTime.UtcNow; break;
            case "zone": this.client.TerritoryType++; break;
            case "shutdown": this.shutdown.Cancel(); break;
            case "other-window": Show(B); break;
        }
        Assert.False(this.service.TryStartConfirmed(ticket, out _));
        this.framework.Tick();
        this.Expect();
        Assert.False(this.service.IsRunning);
        Assert.False(ticket.IsOpen);
    }

    [Fact]
    public void ApprovalIsFrozenAndCannotBeReplayed()
    {
        Load(A, B);
        var selection = new List<BatchDisposalSlotRequest> { A.Request };
        var ticket = this.service.Preview(Discard, A.Scope, selection);
        selection[0] = B.Request;
        Assert.True(this.service.TryStartConfirmed(ticket, out var reason), reason);
        this.Until(() => Commands.Count == 1);
        this.service.Stop();
        this.Finish();
        Assert.False(this.service.TryStartConfirmed(ticket, out _));
        this.Expect(Drop(A));
        Assert.Contains(B, Cells);
    }

    private readonly BellInteractService bell = new();

    [Theory]
    [InlineData("close")]
    [InlineData("other")]
    [InlineData("missed-frame")]
    public void PopupDismissedWhilePreparingStopsOnlyItsOwnBell(string cause)
    {
        var modal = new StockMate.Windows.DisposalConfirmModal(this.service);
        Dalamud.Bindings.ImGui.ImGui.CloseButton = false;
        Dalamud.Bindings.ImGui.ImGui.Frame = 42;
        Assert.True(modal.DrawFrame());
        Cells.Add(R);
        Assert.False(this.Prepare(R));
        Assert.True(this.bell.IsPending);
        if (cause == "other") this.bell.RequestNumber++;
        Dalamud.Bindings.ImGui.ImGui.CloseButton = cause != "missed-frame";
        Dalamud.Bindings.ImGui.ImGui.Frame += cause == "missed-frame" ? 2 : 1;
        Assert.False(modal.DrawFrame());
        this.Finish();
        this.Expect();
        Assert.Equal(cause == "other" ? ["传唤铃"] : new[] { "传唤铃", "取消传唤铃" }, Navigation);
        Assert.Equal(cause == "other", this.bell.IsPending);
    }

    [Theory]
    [InlineData("dialog")]
    [InlineData("talk")]
    [InlineData("bell")]
    [InlineData("source-ready-hidden")]
    [InlineData("source-menu-hidden")]
    [InlineData("hidden-callback")]
    [InlineData("during-bag")]
    [InlineData("during-saddle")]
    public void IncompatibleWindowCannotStartOrDispatch(string cause)
    {
        var sale = cause is "source-menu-hidden" or "hidden-callback";
        if (sale || cause is "source-ready-hidden" or "during-bag" or "during-saddle")
        {
            var first = cause == "during-saddle" ? A with { Type = First(InventoryScope.SaddleBag) } : A;
            this.Start(sale ? SellToNpcForGil : Discard, sale ? R : first);
            if (sale) this.Until(() => Commands.Count == 1);
            if (cause == "hidden-callback") Resolve = _ => { Hidden = true; return MenuText; };
            else if (cause is "during-bag" or "during-saddle") Talk->IsVisible = true;
            else Hidden = true;
            this.NoSuccess(sale ? [Menu(R)] : []);
            Assert.Equal(0, this.service.UnconfirmedQuantity);
        }
        else
        {
            Cells.Add(A);
            Select->IsVisible = cause == "dialog";
            Talk->IsVisible = cause == "talk";
            Bell->IsVisible = cause == "bell";
            Assert.False(this.Prepare(A));
            this.Finish();
            this.Expect();
        }
        Assert.Empty(Navigation);
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("market")]
    [InlineData("hidden")]
    [InlineData("disabled")]
    public void StopOwnPendingBellWhenPreparationBecomesUnsafe(string reason)
    {
        Cells.Add(R);
        Assert.False(this.Prepare(R));
        Assert.True(this.bell.IsPending);
        if (reason == "prompt") Show(B);
        if (reason == "market") Game.Market->IsVisible = true;
        if (reason == "hidden") Hidden = true;
        if (reason == "disabled") this.bell.AutoOpenEnabled = false;
        this.service.Advance();
        Assert.False(this.Prepare(R));
        this.Finish();
        this.Expect();
        Assert.Equal(new[] { "传唤铃", "取消传唤铃" }, Navigation);
        Assert.False(this.bell.IsPending);
    }

    private bool Prepare(Cell cell, BatchDisposalAction action = Discard) =>
        this.service.PrepareSource(action, cell.Scope, this.bell, out _);

    [Theory]
    [InlineData("cancel")]
    [InlineData("replaced")]
    [InlineData("session")]
    [InlineData("timeout")]
    [InlineData("dispose")]
    public void CancelOnlyTheBellRequestStartedByThisPreview(string cause)
    {
        Cells.Add(R);
        Assert.False(this.Prepare(R, SellToNpcForGil));
        Assert.True(this.bell.IsPending);
        if (cause == "replaced") this.bell.RequestNumber++;
        if (cause == "session") this.inventory.SessionStartedAtUtc = DateTime.UtcNow;
        if (cause == "timeout") this.service.Advance(13);
        if (cause is "session" or "timeout") Assert.False(this.Prepare(R, SellToNpcForGil));
        else if (cause == "dispose") this.service.Dispose();
        else this.service.EndPreparation();
        Assert.Equal(cause == "replaced", this.bell.IsPending);
        this.service.EndPreparation();
        this.Finish();
        this.Expect();
        Assert.Equal(cause == "replaced" ? ["传唤铃"] : new[] { "传唤铃", "取消传唤铃" }, Navigation);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("closed-again")]
    [InlineData("switch-zone")]
    [InlineData("protected")]
    [InlineData("replay")]
    [InlineData("prompt")]
    [InlineData("reenter")]
    public void PreparingSourceCannotAuthorizeOrReopenIt(string cause)
    {
        Cells.Add(A);
        if (cause == "reenter") OnOpen = () => { OnOpen = null; this.Prepare(A); };
        Assert.False(this.Prepare(A));
        Bag->IsVisible = true;
        Assert.True(this.Prepare(A));
        var ticket = this.Preview(Discard, A);
        switch (cause)
        {
            case "closed-again": Bag->IsVisible = false; Assert.False(this.Prepare(A)); break;
            case "switch-zone": this.client.TerritoryType++; break;
            case "protected": this.rules.SetProtected(A.Id, true); this.rules.SetProtected(A.Id, false); break;
            case "prompt": Show(A); break;
            case "replay": this.Preview(Discard, A); break;
            default: this.service.EndPreparation(); break;
        }
        Assert.False(this.service.TryStartConfirmed(ticket, out _));
        this.Finish();
        this.Expect();
        Assert.Equal(new[] { "背包" }, Navigation);
        Assert.Equal(0, this.service.UnconfirmedQuantity);
    }

    [Theory]
    [InlineData(InventoryScope.PlayerBag)]
    [InlineData(InventoryScope.SaddleBag)]
    [InlineData(InventoryScope.PremiumSaddleBag)]
    [InlineData(InventoryScope.Retainer)]
    public void AutomaticSourceOpensOnceBeforeConfirmationAndCompletesBothSlots(InventoryScope scope)
    {
        var sale = scope == InventoryScope.Retainer;
        var action = sale ? SellToNpcForGil : Discard;
        var first = sale ? R : A with { Type = First(scope) };
        var second = sale ? Next : B with { Type = First(scope) };
        Cells.AddRange([first, second]);
        var expected = sale ? "传唤铃" : scope == InventoryScope.PlayerBag ? "背包" : "鞍囊";
        Assert.False(this.Prepare(first, action));
        for (var i = 0; i < 4; i++)
        {
            this.service.Advance(0.15);
            Assert.False(this.Prepare(first, action));
        }
        this.Expect();
        Assert.Equal(new[] { expected }, Navigation);
        if (sale) { this.bell.IsPending = false; Bell->IsVisible = true; }
        else
        {
            var source = scope == InventoryScope.PlayerBag ? Bag : Saddle;
            source->IsVisible = source->NotReady = true;
            Assert.False(this.Prepare(first, action));
            source->NotReady = false;
        }
        Assert.True(this.Prepare(first, action));
        var ticket = this.Preview(action, first, second);
        this.service.Advance();
        this.Expect();
        Assert.True(this.service.TryStartConfirmed(ticket, out var message), message);
        OnRequest = () => Remove(Commands.Last().Target, sale);
        this.Finish();
        this.Expect(sale ? [Menu(first), Sell(first), Menu(second, 2), Sell(second, 2)] : [Drop(first), Drop(second, 2)]);
        Assert.Equal(sale ? ["传唤铃", "选择2", "关闭1", "返回"] : new[] { expected }, Navigation);
        Assert.Equal((BatchDisposalStatus.Completed, 2, 8L, 0, sale ? 40L : 0L),
            (this.service.Status, this.service.CompletedSlots, this.service.CompletedQuantity,
                this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("timeout")]
    [InlineData("transition")]
    [InlineData("already-open")]
    [InlineData("disabled-bell")]
    [InlineData("external-bell")]
    [InlineData("hidden")]
    [InlineData("duplicate")]
    [InlineData("combat")]
    [InlineData("locked")]
    [InlineData("premium")]
    [InlineData("prompt")]
    [InlineData("second-prompt")]
    [InlineData("pending")]
    [InlineData("unload")]
    public void AutomaticSourceNeverRetriesOrTakesOverOtherWindows(string cause)
    {
        var cell = cause switch
        {
            "disabled-bell" or "external-bell" => R,
            "locked" or "premium" => A with { Type = First(InventoryScope.PremiumSaddleBag) },
            _ => A,
        };
        Cells.Add(cell);
        switch (cause)
        {
            case "reject": RejectOpen = true; break;
            case "already-open": Bag->IsVisible = true; break;
            case "transition": Activating = true; break;
            case "disabled-bell": this.bell.AutoOpenEnabled = false; break;
            case "external-bell": this.bell.IsPending = true; break;
            case "hidden": Hidden = true; break;
            case "duplicate": Duplicate = true; break;
            case "combat": this.condition.Current = Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat; break;
            case "locked": Locked = true; break;
            case "premium": this.inventory.Premium = false; break;
            case "second-prompt": Show(B, instance: 2); Instance = 1; break;
            case "prompt": Show(B); break;
            case "pending": Pending = true; break;
            case "unload": this.shutdown.Cancel(); break;
        }
        for (var i = 0; i < 4; i++) Assert.Equal(cause == "already-open", this.Prepare(cell));
        if (cause == "timeout")
        {
            this.service.Advance(13);
            Bag->IsVisible = true;
            Assert.False(this.Prepare(cell));
        }
        this.Finish();
        this.Expect();
        Assert.Equal(cause is "reject" or "timeout" ? ["背包"] : Array.Empty<string>(), Navigation);
        Assert.Equal(cause == "external-bell", this.bell.IsPending);
        Assert.Equal((0, 0L, 0), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.UnconfirmedQuantity));
    }

    private DisposalConfirmation Preview(BatchDisposalAction action, params Cell[] cells) =>
        this.service.Preview(action, cells[0].Scope, cells.Select(c => c.Request).ToArray());
}
