using System.Text.Json;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Ipc;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class LocalInventoryRequestTests
{
    private static readonly InventoryWindowState Bag = new(new(1, 10, 0, "Inventory"), true, true, true);
    private static readonly InventoryWindowState Saddle = new(new(2, 20, 0, "InventoryBuddy"), true, true, true);

    [Theory]
    [InlineData(true, true, 7)]
    [InlineData(true, false, 3)]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    public void Refresh_IgnoresCompleteCacheAndPublishesOnlyAvailableScopes(bool unlocked, bool premium, int saddleQuantity)
    {
        var game = new Game { Unlocked = unlocked, Premium = premium };
        game.SeedCache();
        Assert.True(game.Cache.HasSaddleBagCache(true));
        var start = game.Service.StartRefresh();
        Assert.True(start.Started);
        Assert.Equal("Pending", game.Service.GetRefreshStatus(start.RequestId).Status);
        Assert.True(game.Suspended);
        Assert.Empty(game.Actions);

        var status = game.Finish(start.RequestId);
        Assert.Equal("Ready", status.Status);
        Assert.Equal(4, status.PlayerBag.PagesRead);
        Assert.Equal(unlocked ? "Ready" : "Skipped", status.SaddleBag.Status);
        Assert.Equal(unlocked && premium ? "Ready" : "Skipped", status.PremiumSaddleBag.Status);
        Assert.Equal(unlocked && premium ? 2 : 0, status.PremiumSaddleBag.PagesRead);
        Assert.Equal(2, game.Query().BagNq);
        Assert.Equal(saddleQuantity, game.Query().SaddleBagNq);
        Assert.Equal(unlocked ? ["+bag", "+saddle", "-saddle", "-bag"] : new[] { "+bag", "-bag" }, game.Actions);
        Assert.Equal(unlocked ? premium ? 3 : 2 : 1, game.Reads.Count);
        Assert.Single(game.Notices);
        using var json = JsonDocument.Parse(StockMateIpcJson.Serialize(status));
        Assert.Equal(start.RequestId, json.RootElement.GetProperty("requestId").GetString());
        Assert.Equal("Ready", json.RootElement.GetProperty("playerBag").GetProperty("status").GetString());
    }

    [Fact]
    public void Refresh_UnchangedCountsCompleteWithUniqueIdsAndNoRevisionIncrement()
    {
        var game = new Game();
        var first = game.Service.StartRefresh();
        Assert.Equal("Ready", game.Finish(first.RequestId).Status);
        var revision = game.Cache.SnapshotRevision;
        var second = game.Service.StartRefresh();
        Assert.NotEqual(first.RequestId, second.RequestId);
        Assert.Equal("Ready", game.Finish(second.RequestId).Status);
        Assert.Equal(revision, game.Cache.SnapshotRevision);
        Assert.Equal(2, game.Reads.Count(x => x == InventoryScope.SaddleBag));

        game.Quantities[InventoryScope.SaddleBag] = 0;
        Assert.Equal("Ready", game.Finish(game.Service.StartRefresh().RequestId).Status);
        Assert.Equal(0, game.Query().SaddleBagNq);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PreexistingWindows_AreReusedAndLeftOpen(bool bag, bool saddle)
    {
        var game = new Game { PlayerWindow = bag ? Bag : default, SaddleWindow = saddle ? Saddle : default };
        Assert.Equal("Ready", game.Finish(game.Service.StartRefresh().RequestId).Status);
        Assert.Equal(bag, game.PlayerWindow.Open);
        Assert.Equal(saddle, game.SaddleWindow.Open);
        Assert.Equal(bag ? 0 : 2, game.Actions.Count(a => a.EndsWith("bag")));
        Assert.Equal(saddle ? 0 : 2, game.Actions.Count(a => a.EndsWith("saddle")));
    }

    [Fact]
    public void OriginalBag_ClosedAlongWithSaddleBeforeAgentExits_RestoresOriginalTabOnlyOnce()
    {
        var original = Bag with { Window = Bag.Window with { TabIndex = 2 } };
        var game = new Game { PlayerWindow = original, AutoHide = false };
        var start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("-saddle"));
        game.PlayerWindow = default;
        game.SaddleWindow = new(default, true, false, false);
        game.Tick();
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
        game.SaddleWindow = default;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(original, game.PlayerWindow);
        Assert.Equal(["+saddle", "-saddle", "+bag", "restore"], game.Actions);
    }

    [Fact]
    public void OriginalBag_ManuallyClosedWhileSaddleStillVisible_IsNotReopened()
    {
        var game = new Game { PlayerWindow = Bag, AutoHide = false };
        var start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("-saddle"));
        game.PlayerWindow = default;
        game.Tick();
        game.SaddleWindow = default;

        Assert.Equal("Interrupted", game.Finish(start.RequestId).Status);
        Assert.False(game.PlayerWindow.Open);
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
    }

    [Fact]
    public void LinkedClose_WaitsForOwnedBagAgentWithoutSendingAnotherHide()
    {
        var game = new Game();
        var start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("-saddle"));
        game.PlayerWindow = new(default, true, false, false);
        game.Tick();
        Assert.True(game.Service.IsRunning);
        game.PlayerWindow = default;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "+saddle", "-saddle"], game.Actions);
    }

    [Fact]
    public void ActiveBagAgentWithoutWindow_OpensOnceAndFinishesEvenIfAgentStaysActive()
    {
        var hidden = new InventoryWindowState(default, true, false, false);
        var game = new Game { PlayerWindow = hidden, Unlocked = false, AutoHide = false };
        var start = game.Service.StartRefresh();
        game.Tick(100);
        Assert.Empty(game.Actions);
        Assert.Empty(game.Reads);

        game.Until(() => game.Actions.Contains("-bag"));
        game.PlayerWindow = hidden;
        game.Tick(100);
        Assert.True(game.Service.IsRunning);
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "-bag"], game.Actions);
        Assert.Equal([InventoryScope.PlayerBag], game.Reads);
    }

    [Fact]
    public void ActiveBagAgentAppearingAfterStart_DoesNotPreventRefresh()
    {
        var game = new Game();
        var start = game.Service.StartRefresh();
        game.PlayerWindow = new(default, true, false, false);
        game.Tick(100);
        Assert.Empty(game.Actions);
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "+saddle", "-saddle", "-bag"], game.Actions);
    }

    [Fact]
    public void SlowBagOpen_AfterActiveAgentWait_DoesNotRepeatShowOrLoseOwnership()
    {
        var game = new Game { PlayerWindow = new(default, true, false, false), AutoShow = false, Unlocked = false };
        var start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("+bag"));
        game.Tick(750);
        Assert.Empty(game.Reads);
        game.PlayerWindow = Bag;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "-bag"], game.Actions);
    }

    [Fact]
    public void MultipleBagLayouts_OnlyUseTheRemainingVisibleWindow()
    {
        var game = new Game { PlayerWindow = new(default, true, false, false, MultipleVisible: true) };
        var start = game.Service.StartRefresh();
        game.Tick(100);
        game.Tick(750);
        Assert.Empty(game.Actions);
        Assert.Empty(game.Reads);
        game.PlayerWindow = Bag;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
        Assert.Equal(Bag, game.PlayerWindow);
    }

    [Fact]
    public void CancelDuringBagAgentWait_LeavesWindowsUntouched()
    {
        var game = new Game { PlayerWindow = new(default, true, false, false) };
        var start = game.Service.StartRefresh();
        game.Tick(100);
        Assert.True(game.Service.CancelRefresh(start.RequestId));
        Assert.Equal("Cancelled", game.Finish(start.RequestId).Status);
        Assert.Empty(game.Actions);
        Assert.Empty(game.Reads);
    }

    [Fact]
    public void AgentAlreadyOpening_DoesNotAcquireWindowAndWaitsForReady()
    {
        var game = new Game { PlayerWindow = new(default, true, false, false) };
        var start = game.Service.StartRefresh();
        game.Tick();
        game.PlayerWindow = Bag with { Ready = false, CanHide = false };
        game.Tick();
        Assert.Empty(game.Actions);
        Assert.Empty(game.Reads);
        game.PlayerWindow = Bag;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
    }

    [Fact]
    public void UnknownUnlock_DoesNotReportSkippedAndCanRecoverBeforeTimeout()
    {
        var game = new Game { Unlocked = null };
        var start = game.Service.StartRefresh();
        game.Tick();
        game.Tick();
        Assert.Equal("NotRead", game.Service.ActiveRefresh!.SaddleBag.Status);
        Assert.Equal(["+bag"], game.Actions);
        game.Unlocked = true;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        game.Unlocked = null;
        var timedOut = game.Finish(game.Service.StartRefresh().RequestId);
        Assert.Equal("PartialFailure", timedOut.Status);
        Assert.Contains("解锁", timedOut.Message);
    }

    [Fact]
    public void Cancel_BlockedWindowWaitsUntilSafeToCloseAndManualCloseRemainsCancelled()
    {
        var game = new Game();
        var start = game.Service.StartRefresh();
        game.Until(() => game.SaddleWindow.Open);
        game.SaddleWindow = Saddle with { CanHide = false };
        Assert.True(game.Service.CancelRefresh(start.RequestId));
        Assert.Equal(["+bag", "+saddle"], game.Actions);
        game.PendingOperations = true;
        game.SaddleWindow = Saddle;
        game.Tick();
        Assert.Equal(["+bag", "+saddle"], game.Actions);
        game.PendingOperations = false;
        game.SaddleWindow = default;
        Assert.Equal("Cancelled", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "+saddle", "-bag"], game.Actions);
    }

    [Fact]
    public void WaitsForLoadedPages_AndOnlyRetriesIncompleteScopes()
    {
        var game = new Game { Premium = null };
        game.Failures[InventoryScope.PlayerBag] = 1;
        game.Failures[InventoryScope.PremiumSaddleBag] = 2;
        var start = game.Service.StartRefresh();
        game.Until(() => game.Reads.Contains(InventoryScope.SaddleBag));
        Assert.True(game.Service.IsRunning);
        Assert.DoesNotContain(InventoryScope.PremiumSaddleBag, game.Reads);
        game.Premium = true;
        game.Tick();
        Assert.Equal("Waiting", game.Service.ActiveRefresh!.PremiumSaddleBag.Status);
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(2, game.Reads.Count(x => x == InventoryScope.PlayerBag));
        Assert.Single(game.Reads, x => x == InventoryScope.SaddleBag);
        Assert.Equal(3, game.Reads.Count(x => x == InventoryScope.PremiumSaddleBag));
    }

    [Fact]
    public void IncompleteSaddleBag_KeepsOldStockAndReportsPartialFailure()
    {
        var game = new Game { Premium = true };
        game.SeedCache();
        game.Failures[InventoryScope.SaddleBag] = 100;
        var status = game.Finish(game.Service.StartRefresh().RequestId);
        Assert.Equal("PartialFailure", status.Status);
        Assert.Equal("Ready", status.PlayerBag.Status);
        Assert.Equal("Failed", status.SaddleBag.Status);
        Assert.Equal(0, status.SaddleBag.PagesRead);
        Assert.Contains("第 2 页", status.Message);
        Assert.Equal("Ready", status.PremiumSaddleBag.Status);
        Assert.Equal(94, game.Query().SaddleBagNq);
        Assert.False(game.SaddleWindow.Open);
        Assert.False(game.PlayerWindow.Open);
    }

    [Fact]
    public void LateChanges_RecaptureBeforeClosingAndPreventStaleSuccessDuringClose()
    {
        var game = new Game();
        var start = game.Service.StartRefresh();
        game.Until(() => game.Service.ActiveRefresh!.Step == "核对库存");
        game.Quantities[InventoryScope.PlayerBag] = 45;
        game.Cache.NotifyScopesChanged(InventoryRefreshScopes.PlayerBag, DateTime.UtcNow);
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(45, game.Query().BagNq);

        game.Actions.Clear();
        start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("-saddle"));
        game.Cache.NotifyScopesChanged(InventoryRefreshScopes.SaddleBag, DateTime.UtcNow);
        Assert.Equal("Interrupted", game.Finish(start.RequestId).Status);
    }

    [Fact]
    public void Capture_WaitsForBothWindowAndAgentToClose()
    {
        var game = new Game { AutoHide = false };
        var start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("-saddle"));
        game.SaddleWindow = new(default, true, false, false);
        game.Tick();
        Assert.DoesNotContain("-bag", game.Actions);
        game.SaddleWindow = default;
        game.Tick();
        Assert.Contains("-bag", game.Actions);
        game.PlayerWindow = new(default, true, false, false);
        game.Tick();
        Assert.True(game.Service.GetRefreshStatus(start.RequestId).IsRunning);
        game.PlayerWindow = default;
        Assert.Equal("Ready", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "+saddle", "-saddle", "-bag"], game.Actions);
    }

    [Fact]
    public void OverlappingRequests_OnlyTheAcceptedIdCanCancelEvenBeforeWindowAppears()
    {
        var game = new Game { AutoShow = false };
        var start = game.Service.StartRefresh();
        game.Tick();
        var rejected = game.Service.StartRefresh();
        Assert.False(rejected.Started);
        Assert.Equal("Busy", rejected.Status);
        Assert.Empty(rejected.RequestId);
        Assert.Equal("Busy", game.Service.Ensure());
        game.Service.Cancel();
        Assert.False(game.Service.CancelRefresh(rejected.RequestId));
        Assert.False(game.Service.CancelRefresh("unknown"));
        Assert.True(game.Service.CancelRefresh(start.RequestId));
        Assert.Equal("Cancelling", game.Service.ActiveRefresh!.Status);
        Assert.False(game.Service.CancelRefresh(start.RequestId));
        Assert.Equal("Busy", game.Service.StartRefresh().Status);
        game.PlayerWindow = Bag;
        Assert.Equal("Cancelled", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "-bag"], game.Actions);
        Assert.Empty(game.Reads);
        var next = game.Service.StartRefresh();
        Assert.False(game.Service.CancelRefresh(start.RequestId));
        Assert.True(game.Service.CancelRefresh(next.RequestId));
        Assert.Equal("Cancelled", game.Finish(next.RequestId).Status);
    }

    [Fact]
    public void Timeout_MissingWindowOrBlockedClose_StopsWaitingAndNeverReportsSuccess()
    {
        var game = new Game { AutoShow = false };
        var start = game.Service.StartRefresh();
        game.Tick();
        game.Tick(8000);
        Assert.True(game.Service.IsRunning);
        game.Tick(2000);
        Assert.Equal("TimedOut", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag"], game.Actions);

        game = new Game { AutoHide = false };
        start = game.Service.StartRefresh();
        game.Until(() => game.Actions.Contains("-saddle"));
        Assert.Equal("TimedOut", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "+saddle", "-saddle", "-bag"], game.Actions);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("relogin")]
    [InlineData("zone")]
    [InlineData("logout")]
    [InlineData("address")]
    [InlineData("id")]
    [InlineData("tab")]
    [InlineData("manualClose")]
    public void ChangedOwnerMapOrWindow_DoesNotSendHide(string change)
    {
        var game = new Game();
        var start = game.Service.StartRefresh();
        game.Tick();
        game.Tick(30);
        switch (change)
        {
            case "owner": game.Session = game.Session with { Owner = 3 }; break;
            case "relogin": game.Session = game.Session with { StartedUtc = DateTime.UtcNow.AddDays(1) }; break;
            case "zone": game.Session = game.Session with { Territory = 3 }; break;
            case "logout": game.Session = default; break;
            case "address": game.PlayerWindow = Bag with { Window = Bag.Window with { Address = 88 } }; break;
            case "id": game.PlayerWindow = Bag with { Window = Bag.Window with { Id = 88 } }; break;
            case "tab": game.PlayerWindow = Bag with { Window = Bag.Window with { TabIndex = 2 } }; break;
            case "manualClose": game.PlayerWindow = default; break;
        }

        var status = game.Finish(start.RequestId);
        Assert.Equal(change is "owner" or "relogin" or "logout" ? "CharacterChanged" : "Interrupted", status.Status);
        Assert.Equal(["+bag"], game.Actions);
        Assert.Empty(game.Reads);
    }

    [Fact]
    public void UnsafeConditions_BlockStartAndInterruptBeforeOpeningSaddle()
    {
        var game = new Game { OtherRunning = true };
        Assert.Equal("Busy", game.Service.StartRefresh().Status);
        game.OtherRunning = false;
        var session = game.Session;
        game.Session = default;
        Assert.Equal("NotReady", game.Service.StartRefresh().Status);
        game.Session = session;
        game.BlockReason = "过场动画";
        Assert.Equal("Blocked", game.Service.StartRefresh().Status);
        game.BlockReason = "";
        var start = game.Service.StartRefresh();
        game.Tick();
        game.BlockReason = "战斗中";
        Assert.Equal("Interrupted", game.Finish(start.RequestId).Status);
        Assert.Equal(["+bag", "-bag"], game.Actions);
    }

    [Fact]
    public void Ensure_OpensOnceToCheckAnEmptyLoginSnapshotAndWaitsForBothBags()
    {
        var game = new Game { Premium = true };
        var now = game.Session.StartedUtc;
        Assert.True(game.Cache.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], now));
        Assert.True(game.Cache.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], now));
        game.Session = game.Session with { StartedUtc = now.AddMinutes(2) };
        game.Cache.SwitchCharacter("A", "甲", game.Session.StartedUtc);
        game.Quantities[InventoryScope.SaddleBag] = 0;
        game.Quantities[InventoryScope.PremiumSaddleBag] = 0;
        Assert.Equal("Pending", game.Service.Ensure());
        game.Tick(250);
        game.Tick(150);
        Assert.True(game.Service.IsRunning);
        Assert.False(game.Cache.CanReuseSaddleBagCache(false));
        game.Tick(250);
        Assert.True(game.Service.IsRunning);
        game.Quantities[InventoryScope.SaddleBag] = 2;
        game.Tick(150);
        game.Until(() => !game.Service.IsRunning);
        Assert.Equal("Ready", game.Service.Ensure());
        Assert.Equal("Ready", game.Service.Ensure());
        Assert.Equal(2, game.Query().SaddleBagNq);
        Assert.True(game.Cache.CanReuseSaddleBagCache(true));
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
        Assert.True(game.Reads.Count(s => s == InventoryScope.PremiumSaddleBag) >= 4);
    }

    [Fact]
    public void Ensure_ReusesCacheAndPreservesLegacyResultsAndCancellation()
    {
        var game = new Game { Unlocked = false };
        Assert.Equal("Unavailable", game.Service.Ensure());
        game.Unlocked = true;
        game.SeedCache();
        Assert.Equal("Ready", game.Service.Ensure());
        Assert.Empty(game.Actions);
        game.Cache.NotifyScopesChanged(InventoryRefreshScopes.SaddleBag, DateTime.UtcNow);
        Assert.Equal("Pending", game.Service.Ensure());
        Assert.Null(game.Service.ActiveRefresh);
        Assert.Equal("Busy", game.Service.StartRefresh().Status);
        Assert.False(game.Service.CancelRefresh(""));
        game.Service.Cancel();
        game.Until(() => !game.Service.IsRunning);
        Assert.Equal(["+saddle", "-saddle"], game.Actions);
        Assert.Equal("Pending", game.Service.Ensure());
        game.Until(() => !game.Service.IsRunning);
        Assert.Equal("Ready", game.Service.Ensure());
        Assert.Empty(game.Notices);

        game.Cache.NotifyScopesChanged(InventoryRefreshScopes.SaddleBag, DateTime.UtcNow);
        game.AutoShow = false;
        Assert.Equal("Pending", game.Service.Ensure());
        game.Until(() => !game.Service.IsRunning);
        Assert.Equal("Failed", game.Service.Ensure());
    }

    [Fact]
    public void History_IsBoundedAndOldReadyDoesNotApplyToAnotherSession()
    {
        var game = new Game { Unlocked = false };
        var first = game.Service.StartRefresh();
        game.Finish(first.RequestId);
        string last = "";
        for (var i = 0; i < 32; i++)
        {
            last = game.Service.StartRefresh().RequestId;
            game.Finish(last);
        }

        Assert.Equal("NotFound", game.Service.GetRefreshStatus(first.RequestId).Status);
        Assert.Equal("Ready", game.Service.GetRefreshStatus(last).Status);
        game.Session = default;
        Assert.Equal("CharacterChanged", game.Service.GetRefreshStatus(last).Status);
    }

    [Fact]
    public async Task Dispose_CancelsActiveRequestAndUnsubscribes()
    {
        var game = new Game();
        game.Service.StartRefresh();
        game.Until(() => game.SaddleWindow.Open);
        await game.Service.DisposeAsync();
        Assert.Equal(["+bag", "+saddle", "-saddle", "-bag"], game.Actions);
        Assert.False(game.Service.IsRunning);
        Assert.False(game.Suspended);
        Assert.Null(game.Update);
        Assert.Empty(game.Notices);
    }

    private sealed class Game : ILocalInventoryRuntime
    {
        public Game()
        {
            var store = new InventoryCacheStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            this.Cache = new InventoryLifecycleCoordinator(store, _ => default!, this.Session.StartedUtc);
            this.Cache.SwitchCharacter("A", "甲", this.Session.StartedUtc);
            this.Service = new(this, this.Notices.Add, ex => throw ex);
        }

        internal LocalInventoryService Service { get; }
        internal InventoryLifecycleCoordinator Cache { get; }
        internal List<string> Notices { get; } = [];
        internal List<string> Actions { get; } = [];
        internal List<InventoryScope> Reads { get; } = [];
        internal Dictionary<InventoryScope, int> Failures { get; } = [];
        internal Dictionary<InventoryScope, int> Quantities { get; } = new()
        {
            [InventoryScope.PlayerBag] = 2, [InventoryScope.SaddleBag] = 3, [InventoryScope.PremiumSaddleBag] = 4,
        };

        internal InventoryWindowState PlayerWindow { get; set; }
        internal InventoryWindowState SaddleWindow { get; set; }
        internal bool AutoHide { get; set; } = true;
        internal bool AutoShow { get; set; } = true;
        internal bool Suspended { get; private set; }
        internal Action? Update { get; private set; }
        public long Now { get; private set; }
        public LocalInventorySession Session { get; set; } = new(1, 2, DateTime.UtcNow);
        public bool OtherRunning { get; set; }
        public string BlockReason { get; set; } = "";
        public bool ChangingArea { get; set; }
        public bool PendingOperations { get; set; }
        public bool? Unlocked { get; set; } = true;
        public bool? Premium { get; set; } = false;
        public InventoryRefreshScopes PendingScopes => this.Cache.PendingLocalScopes;

        public bool IsCurrent(bool unlocked, bool premium) => this.Cache.IsLocalInventoryCurrent(unlocked, premium);

        public bool TryCapture(InventoryScope scope, out string reason)
        {
            this.Reads.Add(scope);
            if (this.Failures.GetValueOrDefault(scope) > 0)
            {
                this.Failures[scope]--;
                this.Cache.RecordScopeRefreshFailed(scope, DateTime.UtcNow);
                reason = "第 2 页未加载。";
                return false;
            }

            reason = "";
            return this.Commit(scope, this.Quantities[scope]);
        }

        public bool TryEnsureSaddleBags(bool premium) => this.Cache.CanReuseSaddleBagCache(premium);

        public InventoryWindowState GetWindow(bool saddleBag) => saddleBag ? this.SaddleWindow : this.PlayerWindow;

        public bool Show(bool saddleBag)
        {
            this.Actions.Add(saddleBag ? "+saddle" : "+bag");
            if (this.AutoShow)
            {
                if (saddleBag)
                {
                    this.SaddleWindow = Saddle;
                }
                else
                {
                    this.PlayerWindow = Bag;
                }
            }

            return true;
        }

        public bool Hide(bool saddleBag)
        {
            this.Actions.Add(saddleBag ? "-saddle" : "-bag");
            if (this.AutoHide)
            {
                if (saddleBag)
                {
                    this.SaddleWindow = default;
                }
                else
                {
                    this.PlayerWindow = default;
                }
            }

            return true;
        }

        public bool RestoreTab(InventoryWindow original, InventoryWindow current)
        {
            this.Actions.Add("restore");
            this.PlayerWindow = Bag with { Window = original };
            return true;
        }

        public void Watch(Action? update, bool suspendPassiveScan)
        {
            this.Suspended = suspendPassiveScan;
            this.Update = update;
        }

        public Task RunCleanup(Func<bool> step)
        {
            for (var i = 0; i < 20 && !step(); i++)
            {
                this.Now += 150;
            }

            return Task.CompletedTask;
        }

        internal void SeedCache()
        {
            foreach (var scope in this.Quantities.Keys)
            {
                Assert.True(this.Commit(scope, 90));
            }
        }

        internal IpcQueryItemEntry Query() =>
            Assert.Single(StockMateIpcPlanner.BuildQueryItemsResponse(
                true, false, [100u], this.Cache.CurrentSnapshot, _ => default,
                liveContext: new InventoryLiveContext { PremiumSaddleBagAvailable = this.Premium },
                saddleBagUnlocked: this.Unlocked != false).Items);

        internal void Tick(int ms = 250)
        {
            this.Now += ms;
            this.Update?.Invoke();
        }

        internal void Until(Func<bool> done)
        {
            for (var i = 0; i < 90 && !done(); i++)
            {
                this.Tick();
            }

            Assert.True(done());
        }

        internal IpcLocalInventoryStatus Finish(string id)
        {
            this.Until(() => !this.Service.IsRunning);
            Assert.Null(this.Update);
            Assert.False(this.Suspended);
            var status = this.Service.GetRefreshStatus(id);
            Assert.False(status.IsRunning);
            return status;
        }

        private bool Commit(InventoryScope scope, int quantity)
        {
            var pages = Enumerable.Range(0, InventoryValidityEvaluator.GetExpectedPageCount(scope))
                .Select(_ => new List<ItemStackSnapshot>()).ToArray();
            if (quantity > 0)
            {
                pages[0].Add(new ItemStackSnapshot { ItemId = 100, Quantity = quantity });
            }

            var now = this.Session.StartedUtc.AddMilliseconds(this.Now);
            return scope == InventoryScope.PlayerBag
                ? this.Cache.CommitAtomicPlayerScope(scope, pages, now)
                : this.Cache.TryCommitSaddleBagRead(scope, pages, now,
                    this.SaddleWindow.Ready ? this.SaddleWindow.Window.Address : 0);
        }
    }
}
