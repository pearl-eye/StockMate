using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using static StockMate.Automation.Game;
using static StockMate.Automation.BatchDisposalAction;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

// 生产状态机和导航共用同一时钟，测试只控制时间及外部事件。
internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => this.now;
    internal void Advance(double seconds) => this.now = this.now.AddSeconds(seconds);
}

public sealed partial class BatchDisposalService
{
    internal (long Task, int Sequence, bool Issued, uint Owner) ObservedRequest() => this.operation is { } request
        ? (request.Task, request.Sequence, request.Issued, request.Source.Id) : default;

    internal void Advance(double seconds = 0.4)
    {
        ((TestClock)this.clock).Advance(seconds);
        this.framework.Tick();
    }
}

public sealed unsafe partial class DisposalTests : IDisposable
{
    private static readonly Cell A = new(Inventory1, 3);
    private static readonly Cell B = new(Inventory1, 5, 43, Name: "布料");
    private static readonly Cell R = new(RetainerPage1, 3, Owner: 2);
    private static readonly Cell Next = new(RetainerPage1, 6, 43, Owner: 2);
    private readonly ICondition condition = new();
    private readonly IFramework framework = new();
    private readonly IClientState client = new();
    private readonly IPlayerState player = new();
    private readonly InventoryScanService inventory = new();
    private readonly ManualOverrideStore rules = new();
    private readonly Configuration config = new() { AutoProtectSpecialWeapons = false };
    private readonly BatchDisposalService service;
    private readonly CancellationTokenSource shutdown = new();
    private uint special = 0;

    public DisposalTests()
    {
        Reset();
        this.service = new(this.framework, new(), this.condition, this.client, this.player, new(), new(), this.inventory,
            () => false, Events, id => Resolve(id),
            id => ManualOverrideEvaluator.IsProtected(this.rules.Get(id), this.config.AutoProtectSpecialWeapons && id == this.special),
            this.shutdown.Token, new TestClock());
        Observe = this.service.ObservedRequest;
        WindowChanged = (name, refresh) => this.service.OnWindowChanged(name, refresh, name == RetainerAddonHelper.ContextMenuAddon && !refresh);
        this.rules.Changed += this.service.OnProtectionChanged;
        this.config.AutoProtectionChanged += this.service.OnProtectionChanged;
    }

    public void Dispose()
    {
        WindowChanged = null;
        this.rules.Changed -= this.service.OnProtectionChanged;
        this.config.AutoProtectionChanged -= this.service.OnProtectionChanged;
        this.service.Dispose();
        this.shutdown.Dispose();
    }

    private bool Begin(BatchDisposalAction action, params Cell[] cells) =>
        this.service.TryStartConfirmed(this.Preview(action, cells), out _);

    private void Start(BatchDisposalAction action, params Cell[] cells)
    {
        Load(cells);
        Assert.True(this.Begin(action, cells));
        this.Expect();
    }

    private void Until(Func<bool> done)
    {
        for (var i = 0; i < 65 && this.service.IsRunning && !done(); i++) this.service.Advance();
        Assert.True(done(), this.service.CurrentStepDescription + this.service.LastSummaryMessage + string.Join(";", Commands));
    }

    private void Finish()
    {
        this.Until(() => !this.service.IsRunning);
        Assert.False(this.inventory.SuspendPassiveRetainerScan);
        var issued = Commands.ToArray();
        var actions = Navigation.ToArray();
        for (var i = 0; i < 4; i++) this.service.Advance();
        this.Expect(issued);
        Assert.Equal(actions, Navigation);
    }

    private void Expect(params Command[] expected)
    {
        var actual = string.Join(" → ", Commands.Select(c => $"{c.Task}/{c.Sequence}:{c.Kind} #{c.Target.Id} "
            + $"{(c.Target.Hq ? "HQ" : "NQ")}x{c.Target.Quantity} C={c.Target.Collectable} "
            + $"{c.Target.Owner}:{c.Target.Type}[{c.Target.Slot}] 窗口={c.Window}/{c.Instance}/{c.Generation}"));
        Assert.True(expected.SequenceEqual(Commands), $"预期 {expected.Length} 条，实际 {Commands.Count} 条：{actual}。{this.service.LastSummaryMessage}");
    }

    private void NoSuccess(params Command[] expected)
    {
        this.Finish();
        this.Expect(expected);
        Assert.Equal(0, this.service.CompletedSlots);
        Assert.Equal(0L, this.service.CompletedQuantity);
        Assert.Equal(0L, this.service.EstimatedGilGained);
        Assert.Equal(BatchDisposalStatus.Aborted, this.service.Status);
    }

    private static Command Drop(Cell cell, int seq = 1) => new("Discard", cell, Sequence: seq);
    private static Command Menu(Cell cell, int seq = 1) => new("Menu", cell, Sequence: seq);
    private static Command Sell(Cell cell, int seq = 1) => new("Sell", cell, Sequence: seq);

    [Theory]
    [InlineData("different")]
    [InlineData("same")]
    [InlineData("reuse")]
    [InlineData("quality")]
    [InlineData("name")]
    public void AB_DiscardPromptReplacedBeforeObservationNeverTouchesB(string change)
    {
        this.Start(Discard, A, B);
        OnRequest = () => Show(A);
        this.Until(() => Commands.Count != 0);
        this.Expect(Drop(A));
        Prompt->IsVisible = false;
        var other = change switch
        {
            "different" => B,
            "name" => B with { Name = A.Name },
            "quality" => A with { Hq = true },
            _ => A with { Slot = 5 },
        };
        Show(other, instance: change == "reuse" ? 1 : 2);
        this.NoSuccess(Drop(A));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.True(Prompt->IsVisible);
        Assert.Equal(other, PromptTarget);
    }

    [Theory]
    [InlineData("需要支付 500 金币。")]
    [InlineData("是否购买？价格为 100 金币。")]
    [InlineData("是否回购？价格为 10 金币。")]
    [InlineData("是否在市场出售？")]
    [InlineData("是否出售材料？")]
    public void C_SaleMustNotAcceptAnotherTransaction(string text)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count >= 2);
        Show(Next, text);
        this.NoSuccess(Menu(R), Sell(R));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void D_NoProofPersistentDialogIsUntouchedEvenAfterCooldown(bool rejectYes, bool box)
    {
        this.Start(Discard, A);
        OnRequest = () => Show(A, box: box);
        this.Until(() => Commands.Count > 0);
        KeepDialog = true;
        Reject = rejectYes;
        foreach (var seconds in new[] { 0.05, 0.81, 0.81, 1.9 }) this.service.Advance(seconds);
        this.NoSuccess(Drop(A));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.True(Prompt->IsVisible);
    }

    [Fact]
    public void E_CheckboxReplacementCannotFireYesOnReusedAddress()
    {
        this.Start(Discard, A, B);
        OnRequest = () => Show(A);
        OnChecked = () => Show(B);
        this.NoSuccess(Drop(A));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.Equal(A, PromptTarget);
    }

    [Theory]
    [InlineData("different")]
    [InlineData("quantity")]
    [InlineData("protected")]
    [InlineData("owner")]
    [InlineData("warehouse")]
    public void F_SaleRechecksItemBeforeMenuCallback(string change)
    {
        this.Start(SellToNpcForGil, R, Next);
        this.Until(() => Commands.Count > 0);
        this.Expect(Menu(R));
        switch (change)
        {
            case "different": Cells[0] = R with { Id = 41 }; break;
            case "quantity": Cells[0] = R with { Quantity = 70 }; break;
            case "protected": Assert.True(this.rules.SetProtected(42, true)); break;
            case "owner": Active = 3; break;
            case "warehouse": Warehouse->Id++; break;
        }
        this.NoSuccess(Menu(R));
        Assert.Equal(0, this.service.UnconfirmedQuantity);
        Assert.True(Context->IsVisible);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void G_ProtectionWhileWaitingNeverAllowsOldConfirmation(int frames)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        Assert.True(this.rules.SetProtected(42, true));
        for (var i = 0; i < frames; i++) this.framework.Tick();
        Assert.True(this.rules.SetProtected(42, false));
        Show(A);
        this.NoSuccess(Drop(A));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
    }

    [Fact]
    public void H_TwoIndependentNoPromptDiscards()
    {
        this.Start(Discard, A, B);
        OnRequest = () => Remove(Cells[0]);
        this.Finish();
        this.Expect(Drop(A), Drop(B, 2));
        Assert.Equal(2, this.service.CompletedSlots);
        Assert.Equal((8L, 0, 0L), (this.service.CompletedQuantity, this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Equal(BatchDisposalStatus.Completed, this.service.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void I_ReturnCannotAcceptActualBuyback(bool unrelated)
    {
        Load(R, Next);
        if (unrelated) { Active = 3; Warehouse->IsVisible = false; Select->IsVisible = true; }
        Assert.True(this.Begin(SellToNpcForGil, R));
        OnRequest = () => Remove(R, paid: true);
        OnExit = () => Show(Next, "是否花费金币回购？");
        this.Until(() => PromptTarget != null);
        this.Finish();
        this.Expect(unrelated ? [] : [Menu(R), Sell(R)]);
        Assert.Equal(unrelated ? 0 : 1, this.service.CompletedSlots);
        Assert.Equal((unrelated ? 0L : 4L, 0), (this.service.CompletedQuantity, this.service.UnconfirmedQuantity));
        Assert.Equal(unrelated ? ["返回"] : new[] { "关闭1", "返回" }, Navigation);
        Assert.Equal(unrelated ? 0L : 20L, this.service.EstimatedGilGained);
        Assert.True(Prompt->IsVisible);
    }

    [Fact]
    public void J_StoppedRequestCanOnlyCreditAOnce()
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count > 0);
        this.service.Stop();
        Remove(A);
        this.Finish();
        this.Expect(Drop(A));
        Assert.Equal(1, this.service.CompletedSlots);
        Assert.Equal((4L, 0, 0L), (this.service.CompletedQuantity, this.service.UnconfirmedQuantity, this.service.EstimatedGilGained));
        Assert.Equal(BatchDisposalStatus.Stopped, this.service.Status);
        Assert.Contains(B, Cells);
    }
}
