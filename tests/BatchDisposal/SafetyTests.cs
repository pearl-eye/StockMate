using Dalamud.Game.ClientState.Conditions;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Fact]
    public void B_OnlyOneSlotWasApprovedSameNameIdQualityAndQuantity()
    {
        var other = A with { Slot = 4 };
        Load(A, other);
        Assert.True(this.Begin(Discard, A));
        OnRequest = () => Show(A);
        this.Until(() => Commands.Count == 1);
        Show(other);
        this.NoSuccess(Drop(A));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.Equal(other, PromptTarget);
        Assert.Contains(other, Cells);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("unloaded")]
    [InlineData("menu")]
    [InlineData("market")]
    public void RejectPreexistingWindowsWithoutTouchingThem(string window)
    {
        Load(R);
        if (window == "menu") Context->IsVisible = true;
        else if (window == "market") Game.Market->IsVisible = true;
        else { Show(Next); Prompt->NotReady = window == "unloaded"; }
        var accepted = this.Begin(SellToNpcForGil, R);
        this.Finish();
        this.Expect();
        Assert.Empty(Navigation);
        Assert.False(accepted);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("more")]
    [InlineData("replaced")]
    [InlineData("quality")]
    [InlineData("collectable")]
    [InlineData("moved")]
    [InlineData("unreadable")]
    [InlineData("timeout")]
    [InlineData("pending")]
    public void UnprovenRemovalCannotStartNextSlot(string change)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        Cells[0] = change switch
        {
            "partial" => A with { Quantity = 3 }, "more" => A with { Quantity = 70 },
            "replaced" => A with { Id = 44 }, "quality" => A with { Hq = true },
            "collectable" => A with { Collectable = true }, "moved" => A with { Slot = 15 }, _ => A,
        };
        Unreadable = change == "unreadable";
        Pending = change == "pending";
        if (Pending) Cells.Remove(A);
        this.NoSuccess(Drop(A));
        Assert.Contains("未确认", this.service.LastSummaryMessage);
        Assert.Contains(B, Cells);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("relogin")]
    [InlineData("zone")]
    [InlineData("combat")]
    [InlineData("logout")]
    [InlineData("zoning")]
    [InlineData("shutdown")]
    public void IdentityLossWhileWaitingDoesNotClick(string change)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        Show(A);
        switch (change)
        {
            case "role": this.player.ContentId++; break;
            case "relogin": this.inventory.SessionStartedAtUtc = DateTime.UtcNow; break;
            case "zone": this.client.TerritoryType++; break;
            case "combat": this.condition.Current = ConditionFlag.InCombat; break;
            case "logout": this.client.IsLoggedIn = false; break;
            case "zoning": this.condition.Current = ConditionFlag.BetweenAreas; break;
            case "shutdown": this.framework.IsFrameworkUnloading = true; break;
        }
        this.NoSuccess(Drop(A));
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("丢弃材料？")]
    [InlineData("是否扔掉材料？")]
    [InlineData("出售材料？")]
    [InlineData("降低品质？")]
    [InlineData("是否以 20 金币购买？")]
    [InlineData("")]
    [InlineData("市场上架？")]
    public void LateWindowAlwaysRequiresManualReview(string text)
    {
        this.Start(Discard, A, B);
        this.Until(() => Commands.Count == 1);
        this.service.Advance(1.6);
        Show(B, text);
        this.NoSuccess(Drop(A));
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("保护当前")]
    [InlineData("保护后续")]
    [InlineData("批量保护")]
    [InlineData("自动保护")]
    [InlineData("撤销人工结论")]
    public void TransientProtectionBetweenFramesStopsBeforeFirstRequest(string change)
    {
        if (change == "撤销人工结论")
        {
            this.special = A.Id;
            this.config.AutoProtectSpecialWeapons = true;
            Assert.True(this.rules.SetVerdictOverride(A.Id, ManualVerdictOverride.ForceLowDifficulty));
        }
        this.Start(Discard, A, B);
        if (change == "自动保护")
        {
            this.special = A.Id;
            this.config.AutoProtectSpecialWeapons = true;
            this.config.AutoProtectSpecialWeapons = false;
        }
        else if (change == "撤销人工结论")
        {
            Assert.True(this.rules.Clear(A.Id));
            Assert.True(this.rules.SetVerdictOverride(A.Id, ManualVerdictOverride.ForceLowDifficulty));
        }
        else if (change == "批量保护")
        {
            Assert.Equal(2, this.rules.AddRangeToGroup([99, 42]).NewlyProtectedCount);
            Assert.Equal(2, this.rules.ClearAllProtection());
        }
        else
        {
            var id = change == "保护当前" ? A.Id : B.Id;
            Assert.True(this.rules.SetProtected(id, true));
            Assert.True(this.rules.SetProtected(id, false));
        }
        this.NoSuccess();
        Assert.Contains("保护", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("出售到市场")]
    [InlineData("出售")]
    [InlineData("商店购买并出售")]
    [InlineData("委托雇员出售并调整售价")]
    [InlineData("雇员回购出售")]
    [InlineData("购买")]
    public void AmbiguousMenuNeverFires(string label)
    {
        this.Start(SellToNpcForGil, R);
        MenuText = label;
        this.NoSuccess(Menu(R));
        Assert.True(Context->IsVisible);
    }

    [Fact]
    public void ReentrantRequestIsNeverRepeated()
    {
        this.Start(Discard, A, B);
        OnRequest = () => { OnRequest = null; this.framework.Tick(); };
        this.NoSuccess(Drop(A));
    }
}
