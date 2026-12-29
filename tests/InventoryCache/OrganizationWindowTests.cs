using StockMate.Automation;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class OrganizationWindowTests
{
    private static readonly InventoryWindowState Normal = new(new(1, 2, 0, "InventoryBuddy"), true, true, true);
    private static readonly InventoryWindowState Player = new(new(3, 4, 0, "Inventory"), true, true, true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalOnly_NoBellOrAutomaticOpeningRequired(bool premium)
    {
        var game = new World { AutoBell = false, NearbyBell = 0, Premium = premium, DelayedReads = 2 };
        game.Begin(false, true, premium);
        game.Visit(true);
        game.Visit(true);
        game.Finish();
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
        Assert.Equal([premium, premium, premium], game.Reads);
        Assert.Empty(game.BellChecks);
    }

    [Fact]
    public void ExistingSaddle_RefreshesBothScopesWithoutReopeningOrClosing()
    {
        var game = new World { Saddle = Normal, Bag = Player };
        game.Begin(false, true, false);
        game.Visit(true);
        Assert.True(game.Windows.CanExtend(false, true, true, out _));
        game.Visit(true);
        game.Finish();
        Assert.Empty(game.Actions);
        Assert.Equal([false, true], game.Reads);
        Assert.Equal(Normal, game.Saddle);
        Assert.Equal(Player, game.Bag);
    }

    [Fact]
    public void MixedPlan_ReturnsToOriginalBellAndWaitsForCooldown()
    {
        var game = new World { ActiveRetainer = 8, BellOpen = true, AutoBell = false };
        game.Begin(true, true, true);
        game.Visit(true);
        Assert.True(game.Windows.CanReachBell(out _));
        game.BellCoolingDown = true;
        game.WaitFor(false, 8);
        Assert.False(game.BellPending);
        game.BellCoolingDown = false;
        game.Visit(false);
        game.Visit(true);
        game.Finish();
        Assert.Equal(["return", "-list", "+saddle", "-saddle", "resume", "-list", "+saddle", "-saddle", "resume"], game.Actions);
        Assert.True(game.BellOpen);
        Assert.All(game.BellChecks.Skip(2), static address => Assert.Equal((nint)55, address));
    }

    [Fact]
    public void MixedPlan_RestoresOriginalSaddleAndBagTabs()
    {
        var game = new World
        {
            Saddle = Normal with { Window = Normal.Window with { TabIndex = 1 } },
            Bag = Player with { Window = Player.Window with { TabIndex = 3 } },
        };
        game.Begin(true, true, true);
        game.Visit(false);
        game.Finish();
        Assert.Equal(["-saddle", "+list", "-list", "+saddle", "tab-saddle", "+bag", "tab-bag"], game.Actions);
        Assert.Equal(1, game.Saddle.Window.TabIndex);
        Assert.Equal(3, game.Bag.Window.TabIndex);
    }

    [Fact]
    public void NewBell_RequiresAutoOpenUnlessPreviouslyEngaged()
    {
        var game = new World { AutoBell = false };
        Assert.False(game.Windows.CanStart(true, true, false, out var reason));
        Assert.Contains("传唤铃", reason);
        game.AutoBell = true;
        game.NearbyBell = 0;
        Assert.False(game.Windows.CanStart(true, true, false, out _));
        game.NearbyBell = 55;
        game.Begin(true, false, false);
        game.Visit(false);
        game.Finish();
        Assert.Equal(["+list", "-list"], game.Actions);
    }

    [Fact]
    public void BellCheck_BeforeWithdrawalRejectsReplacementAndLostRange()
    {
        var game = new World();
        game.Begin(false, true, true);
        game.Visit(true);
        Assert.True(game.Windows.CanExtend(true, false, false, out _));
        game.NearbyBell = 56;
        Assert.False(game.Windows.CanReachBell(out var reason));
        Assert.Contains("交互范围", reason);
        game.NearbyBell = 0;
        Assert.False(game.Windows.CanReachBell(out _));
        Assert.Equal(["+saddle"], game.Actions);
    }

    [Fact]
    public void LockedSaddleOrPremiumRevocation_StopsBeforeMoves()
    {
        var game = new World { Unlocked = false };
        Assert.False(game.Windows.CanStart(false, true, false, out _));
        game.Unlocked = true;
        game.Premium = false;
        game.Begin(false, true, false);
        game.Visit(true);
        Assert.False(game.Windows.CanExtend(false, true, true, out var error));
        Assert.Contains("高级", error);
        game.Premium = true;
        Assert.True(game.Windows.CanExtend(false, true, true, out _));
        game.Visit(true);
        game.Premium = false;
        Assert.False(game.Windows.Check(out _));
    }

    [Theory]
    [InlineData("close")]
    [InlineData("tab")]
    [InlineData("replace")]
    [InlineData("bag")]
    [InlineData("zone")]
    [InlineData("character")]
    [InlineData("combat")]
    [InlineData("other")]
    public void ManualTakeoverOrSessionChange_DoesNotClosePlayerWindow(string action)
    {
        var game = new World { Bag = Player };
        game.Begin(false, true, true);
        game.Visit(true);
        switch (action)
        {
            case "close": game.Saddle = default; break;
            case "tab": game.Saddle = Normal with { Window = Normal.Window with { TabIndex = 1 } }; break;
            case "replace": game.Saddle = Normal with { Window = Normal.Window with { Id = 12 } }; break;
            case "bag": game.Bag = default; break;
            case "zone": game.Session = game.Session with { Territory = 99 }; break;
            case "character": game.Session = game.Session with { Owner = 22 }; break;
            case "combat": game.BlockReason = "战斗中"; break;
            case "other": game.BellOpen = true; break;
        }

        Assert.False(game.Windows.Check(out var error));
        Assert.NotEmpty(error);
        Assert.False(game.Windows.Restore(game.Now, out _, out error));
        Assert.NotEmpty(error);
        game.Windows.Reset();
        Assert.Equal(["+saddle"], game.Actions);
    }

    [Fact]
    public void OpeningTimeout_DoesNotResendShow()
    {
        var game = new World { DelayShow = true };
        game.Begin(false, true, false);
        game.WaitFor(true, 40);
        Assert.False(game.Windows.Ensure(true, game.Now.AddSeconds(6), out _, out var error));
        Assert.Contains("超时", error);
        Assert.Equal(["+saddle"], game.Actions);
    }

    [Fact]
    public void ManualCloseWhilePagesPending_DoesNotReopenOrHide()
    {
        var game = new World { DelayedReads = int.MaxValue };
        game.Begin(false, true, false);
        game.WaitFor(true, 4);
        Assert.NotEmpty(game.Reads);
        game.Saddle = default;
        Assert.False(game.Windows.Ensure(true, game.Now, out _, out var reason));
        Assert.Contains("关闭", reason);
        Assert.Equal(["+saddle"], game.Actions);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void BagClosedByPlayerWhileSaddleLoading_StopsWithoutReopening(int ticks)
    {
        var game = new World { Bag = Player, DelayedReads = int.MaxValue };
        game.Begin(false, true, false);
        game.WaitFor(true, ticks);
        Assert.True(game.Saddle.Visible);
        game.Bag = default;
        Assert.False(game.Windows.Check(out var error));
        Assert.Contains("背包已关闭", error);
        Assert.False(game.Windows.Restore(game.Now, out _, out error));
        Assert.NotEmpty(error);
        Assert.Equal(["+saddle"], game.Actions);
    }

    [Fact]
    public void BagClosedWithSaddle_RestoresOriginalTab()
    {
        var game = new World { Bag = Player with { Window = Player.Window with { TabIndex = 2 } } };
        game.Begin(false, true, false);
        game.Visit(true);
        game.Finish();
        Assert.Equal(["+saddle", "-saddle", "+bag", "tab-bag"], game.Actions);
        Assert.Equal(2, game.Bag.Window.TabIndex);
    }

    [Fact]
    public void BellClosesDuringAccess_DoesNotIssueSecondInteraction()
    {
        var game = new World();
        game.Begin(true, true, false);
        game.Visit(false);
        game.BellOpen = false;
        Assert.False(game.Windows.Ensure(true, game.Now, out _, out var reason));
        Assert.Contains("关闭", reason);
        Assert.Equal(["+list"], game.Actions);
    }

    [Fact]
    public void BellOpenedByUserBeforeAutomaticInteraction_DoesNotCloseIt()
    {
        var game = new World();
        game.Begin(true, true, false);
        game.WaitFor(false, 1);
        game.BellOpen = true;
        game.Windows.CancelPendingBell();
        Assert.True(game.BellPending);
        game.BellPending = false;
        Assert.False(game.Windows.Check(out _));
        Assert.False(game.Windows.Restore(game.Now, out _, out var reason));
        Assert.NotEmpty(reason);
        Assert.True(game.BellOpen);
        Assert.Equal(["+list"], game.Actions);
    }

    [Fact]
    public void CancelWhileSearching_DoesNotSendBellInteraction()
    {
        var game = new World();
        game.Begin(true, false, false);
        game.WaitFor(false, 1);
        Assert.True(game.Windows.Restore(game.Now, out _, out _));
        Assert.False(game.BellPending);
        Assert.Equal(["+list", "stop"], game.Actions);
    }

    [Fact]
    public void StopBeforeNextUpdate_CancelsSearchBeforeBellPoll()
    {
        var game = new World();
        game.Begin(true, false, false);
        game.WaitFor(false, 1);
        Assert.True(game.BellPending);
        game.Windows.CancelPendingBell();
        // Advance 在分仓恢复窗口前先轮询传唤铃，模拟两个 Update 订阅的实际顺序。
        game.Finish();
        Assert.False(game.BellInteractionSent);
        Assert.Equal(["+list", "stop"], game.Actions);
    }

    [Fact]
    public void StopAfterBellInteraction_WaitsForListBeforeClosing()
    {
        var game = new World();
        game.Begin(true, false, false);
        game.WaitFor(false, 1);
        game.BellInteractionSent = true;
        game.Windows.CancelPendingBell();
        Assert.True(game.BellPending);
        game.Finish();
        Assert.Equal(["+list", "-list"], game.Actions);
    }

    [Fact]
    public void RepeatedStop_PreservesRequestToRestoreOriginalList()
    {
        var game = new World { BellOpen = true, AutoBell = false };
        game.Begin(true, true, false);
        game.Visit(true);
        game.WaitForRestore(3);
        Assert.True(game.BellPending);
        game.Windows.CancelPendingBell();
        game.Finish();
        Assert.True(game.BellOpen);
        Assert.Equal(["-list", "+saddle", "-saddle", "resume"], game.Actions);
    }

    [Fact]
    public void BagHiddenByRetainerWarehouse_RestoresOriginalTab()
    {
        var game = new World { Bag = Player with { Window = Player.Window with { TabIndex = 2 } } };
        game.Begin(true, false, false);
        game.Visit(false);
        game.ActiveRetainer = 1;
        game.Bag = default;
        Assert.True(game.Windows.Check(out _));
        game.ActiveRetainer = 0;
        game.Finish();
        Assert.Equal(["+list", "-list", "+bag", "tab-bag"], game.Actions);
        Assert.Equal(2, game.Bag.Window.TabIndex);
    }

    [Fact]
    public void CancellationBeforeVisible_WaitsForWindowButDoesNotRequireLoadedPages()
    {
        var game = new World { DelayShow = true, DelayedReads = int.MaxValue };
        game.Begin(false, true, false);
        game.WaitFor(true, 3);
        Assert.False(game.Windows.Restore(game.Now, out _, out var error));
        Assert.Empty(error);
        game.Saddle = Normal;
        game.Finish();
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
        Assert.Empty(game.Reads);
    }

    [Fact]
    public void Reset_CancelsOnlyOwnPendingBellRequest()
    {
        var game = new World { BellPending = true };
        Assert.False(game.Windows.CanStart(true, false, false, out _));
        game.Windows.Reset();
        Assert.True(game.BellPending);
        game.BellPending = false;
        game.Begin(true, false, false);
        game.WaitFor(false, 1);
        Assert.True(game.BellPending);
        game.Windows.Reset();
        Assert.False(game.BellPending);
        Assert.Equal(["+list", "stop"], game.Actions);
    }

    private sealed class World : IOrganizationWindowRuntime
    {
        public World() => this.Windows = new(this);

        internal OrganizationWindows Windows { get; }
        internal DateTime Now { get; private set; } = DateTime.UtcNow;
        internal List<string> Actions { get; } = [];
        internal List<bool> Reads { get; } = [];
        internal List<nint> BellChecks { get; } = [];
        internal nint NearbyBell { get; set; } = 55;
        internal bool DelayShow { get; init; }
        internal int DelayedReads { get; set; }

        public LocalInventorySession Session { get; set; } = new(10, 20, DateTime.UtcNow);
        public string BlockReason { get; set; } = string.Empty;
        public bool Unlocked { get; set; } = true;
        public bool Premium { get; set; } = true;
        public bool AutoBell { get; set; } = true;
        public bool BellOpen { get; set; }
        public bool BellPending { get; set; }
        public bool BellInteractionSent { get; set; }
        public bool BellCoolingDown { get; set; }
        public string BellMessage => string.Empty;
        public InventoryWindow List => this.BellOpen && this.ActiveRetainer == 0 ? new(7, 8) : default;
        public ulong ActiveRetainer { get; set; }
        public InventoryWindowState Saddle { get; set; }
        public InventoryWindowState Bag { get; set; }
        public bool CanShowSaddle => !this.BellOpen;
        public bool CanAct(DateTime now) => true;

        public nint FindBell(nint required, bool preview)
        {
            this.BellChecks.Add(required);
            return required == 0 || required == this.NearbyBell ? this.NearbyBell : 0;
        }

        public bool StartBell(nint address, bool resume, out string reason)
        {
            Assert.Equal(this.NearbyBell, address);
            Assert.False(this.Saddle.Open || this.BellOpen || this.BellPending || this.BellCoolingDown);
            Assert.True(resume || this.AutoBell);
            this.Actions.Add(resume ? "resume" : "+list");
            this.BellInteractionSent = false;
            this.BellPending = true;
            reason = string.Empty;
            return true;
        }

        public void StopBell()
        {
            this.Actions.Add("stop");
            this.BellPending = false;
        }

        public bool ReturnToList(ulong id, DateTime now, bool begin, out string error)
        {
            Assert.Equal(this.ActiveRetainer, id);
            this.Actions.Add("return");
            this.ActiveRetainer = 0;
            error = string.Empty;
            return true;
        }

        public void CloseList(DateTime now)
        {
            Assert.True(this.BellOpen);
            Assert.Equal(0UL, this.ActiveRetainer);
            this.Actions.Add("-list");
            this.BellOpen = false;
        }

        public bool SetSaddleOpen(bool open, DateTime now)
        {
            Assert.False(this.BellOpen || this.BellPending);
            this.Actions.Add(open ? "+saddle" : "-saddle");
            this.Saddle = open && !this.DelayShow ? Normal : default;
            if (!open)
            {
                this.Bag = default;
            }

            return true;
        }

        public bool ReadSaddle(bool premium)
        {
            Assert.True(this.Saddle.Ready && this.Saddle.AgentActive);
            this.Reads.Add(premium);
            return this.DelayedReads-- <= 0;
        }

        public bool RestoreTab(bool saddle, InventoryWindow original, InventoryWindow current)
        {
            this.Actions.Add(saddle ? "tab-saddle" : "tab-bag");
            var window = current with { TabIndex = original.TabIndex };
            if (saddle)
            {
                this.Saddle = this.Saddle with { Window = window };
            }
            else
            {
                this.Bag = this.Bag with { Window = window };
            }

            return true;
        }

        public bool ShowBag()
        {
            this.Actions.Add("+bag");
            this.Bag = Player;
            return true;
        }

        internal void Begin(bool bell, bool saddle, bool premium)
        {
            Assert.True(this.Windows.CanStart(bell, saddle, premium, out var error), error);
            this.Windows.Begin(bell, saddle, premium);
        }

        internal void Visit(bool saddle) => this.Advance(saddle, 70, true);
        internal void WaitFor(bool saddle, int ticks) => this.Advance(saddle, ticks, false);
        internal void WaitForRestore(int ticks) => this.Advance(null, ticks, false);
        internal void Finish() => this.Advance(null, 70, true);

        private void Advance(bool? saddle, int ticks, bool expectComplete)
        {
            for (var i = 0; i < ticks; i++)
            {
                this.Now = this.Now.AddMilliseconds(250);
                if (this.BellPending)
                {
                    this.BellInteractionSent = true;
                    this.BellPending = false;
                    this.BellOpen = true;
                }

                Assert.True(this.Windows.Check(out var error), error);
                var done = saddle.HasValue
                    ? this.Windows.Ensure(saddle.Value, this.Now, out _, out error)
                    : this.Windows.Restore(this.Now, out _, out error);
                Assert.Empty(error);
                if (done)
                {
                    Assert.True(expectComplete);
                    return;
                }
            }

            Assert.False(expectComplete);
        }
    }
}
