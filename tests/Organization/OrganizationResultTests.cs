using StockMate.Automation;
using StockMate.Inventory;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationExecutionTests
{
    private static OrganizationSession Owner => new("char", Session);

    private sealed partial class Game
    {
        internal OrganizationRun StartTransfer(InventoryTransferPlan plan) =>
            new(Owner, this.StartExecution(plan.Moves, plan), OrganizationPlanMode.CrossRetainerReorganize, plan.Moves.Count);

        internal OrganizationRun StartRun(bool quick, string from = A, string to = Normal, int quantity = 17)
        {
            this.Put(from, 0, Fish, quantity);
            var transfer = quick ? this.Preview(to, this.Select(from, 0)) : null;
            var moves = transfer?.Moves ?? [this.Plan(from, to, [quantity])];
            return new(Owner, this.StartExecution(moves, transfer),
                from == Bag ? OrganizationPlanMode.BagToRetainers : OrganizationPlanMode.CrossRetainerReorganize,
                moves.Count);
        }
    }

    private static void Complete(OrganizationRun run)
    {
        for (var i = 0; run.IsRunning && i < 300; i++)
        {
            run.Tick(Owner, DateTime.UnixEpoch.AddMilliseconds(i * 100), default);
        }

        Assert.False(run.IsRunning);
        run.Finish(_ => { });
        Assert.Null(run.Active);
    }

    private static DateTime TickUntilFirstMove(OrganizationRun run, Game game)
    {
        var now = DateTime.UnixEpoch;
        for (var i = 0; game.Moves.Count == 0 && i < 100; i++)
        {
            run.Tick(Owner, now, default);
            now = now.AddMilliseconds(100);
        }

        Assert.Single(game.Moves);
        return now;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LastResultIsVisibleOnlyToItsCharacterAndSession(bool quick, bool cancel)
    {
        var store = new InventoryCacheStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var cache = new InventoryLifecycleCoordinator(store, id => new(id, "鱼饵", 0, 0, false, 99), Session);
        cache.SwitchCharacter("char", "甲", Session);
        var snapshot = cache.CurrentSnapshot;
        var game = new Game();
        if (cancel)
        {
            game.AfterMove = active => active.Stop();
        }

        var run = game.StartRun(quick);
        OrganizationRun? Visible() => run.ForSession(new(cache.ActiveCharacterKey, cache.SessionStartedAtUtc));
        Assert.Same(run, Visible());
        Complete(run);
        Assert.Same(run, Visible());
        Assert.Equal(quick, run.Transfer != null);
        Assert.Equal(cancel ? OrganizationExecStatus.Stopped : OrganizationExecStatus.Completed, run.Progress.Status);
        Assert.Equal(cancel ? 0 : 17, run.Progress.Completed);
        Assert.Equal(cancel, run.Summary.Contains("中转物品"));
        Assert.NotEmpty(run.Log.RecentLogs);
        if (cancel)
        {
            Assert.Contains("×17", Assert.Single(run.Remaining));
        }
        else
        {
            Assert.Empty(run.Remaining);
        }

        Assert.Null(run.ForSession(new("other", Session)));
        Assert.Null(run.ForSession(default));
        Assert.Same(run, Visible());
        cache.LeaveCharacter(Session.AddSeconds(1));
        Assert.Null(Visible());
        cache.SwitchCharacter("other", "乙", Session.AddSeconds(2));
        Assert.Null(Visible());
        cache.LeaveCharacter(Session.AddSeconds(3));
        cache.SwitchCharacter("char", "甲", Session.AddSeconds(4));
        Assert.Same(snapshot, cache.CurrentSnapshot);
        Assert.Null(Visible());
    }

    [Theory]
    [InlineData(false, "登出")]
    [InlineData(true, "切换角色")]
    [InlineData(false, "重新登录")]
    [InlineData(true, "卸载")]
    public void SessionLossStillAbortsAndRecordsPendingWithdrawal(bool quick, string reason)
    {
        var game = new Game();
        var run = game.StartRun(quick);
        var now = TickUntilFirstMove(run, game);
        var current = reason switch
        {
            "切换角色" => new OrganizationSession("other", Session),
            "重新登录" => new OrganizationSession("char", Session.AddMinutes(1)),
            _ => default,
        };
        Assert.Null(run.ForSession(current));
        Assert.True(run.IsRunning);
        run.Tick(current, now, new CancellationToken(reason == "卸载"));
        Assert.False(run.IsRunning);
        var log = new List<string>();
        run.Finish(log.Add);
        run.Finish(log.Add);
        Assert.Equal([run.Summary, .. run.Remaining], log);
        Assert.Equal(OrganizationExecStatus.Aborted, run.Progress.Status);
        Assert.Contains(reason == "卸载" ? "插件卸载" : "登录状态", run.Summary);
        Assert.Contains("待确认", Assert.Single(run.Remaining));
        Assert.Null(run.Active);
        Assert.Null(run.ForSession(current));
        run.Tick(current, now.AddSeconds(1), default);
        Assert.Single(game.Moves);
    }

    [Fact]
    public void PreviewSkipsStayWithTheTransferThatProducedThem()
    {
        var game = new Game();
        game.Put(A, 0, Fish, 17);
        game.Put(A, 25, Fish, 11);
        game.Put(Normal, 0, Fish, 88);
        game.LeaveEmpty(Normal, 0);
        var run = game.StartTransfer(game.Preview(Normal, game.Select(A, 0, 25)));
        Complete(run);
        Assert.Equal(11, run.Progress.Completed);
        Assert.Empty(run.Log.SkippedDetails);
        var transfer = Assert.IsType<OrganizationRun.TransferSummary>(run.ForSession(Owner)!.Transfer);
        Assert.Equal(InventoryScope.Retainer, transfer.SourceScope);
        Assert.Equal(17, transfer.SkippedQuantity);
        Assert.Contains("空间不足", Assert.Single(transfer.PreviewSkips));
        Assert.Null(run.ForSession(new("char", Session.AddHours(1))));
        var next = game.StartRun(true, Bag, B, 4);
        Complete(next);
        Assert.Empty(next.Transfer!.PreviewSkips);
        Assert.Equal(4, next.Progress.Completed);
    }

    [Fact]
    public void ShutdownLogsUnconfirmedDirectMoveWithoutTreatingItAsTransit()
    {
        var game = new Game();
        var run = game.StartRun(false, Bag, A);
        var now = TickUntilFirstMove(run, game);
        run.Tick(default, now, new CancellationToken(true));
        var lines = new List<string>();
        run.Finish(lines.Add);
        Assert.Empty(run.Remaining);
        Assert.Contains("待确认", Assert.Single(lines));
        Assert.Equal(OrganizationExecStatus.Aborted, run.Progress.Status);
        Assert.Null(run.Active);
    }

    [Theory]
    [InlineData("切换地图")]
    [InlineData("连接中断")]
    public void AbortedTransferRetainsOnlyThisSessionsConfirmedTransit(string reason)
    {
        var game = new Game();
        var run = game.StartRun(true);
        game.AfterCapture = key =>
        {
            if (key == Bag)
            {
                game.Error = reason;
            }
        };
        Complete(run);
        Assert.Equal(OrganizationExecStatus.Aborted, run.Progress.Status);
        Assert.Contains(reason, run.Summary);
        Assert.Contains("×17", Assert.Single(run.ForSession(Owner)!.Remaining));
        Assert.Null(run.ForSession(new("char", Session.AddMinutes(1))));
        Assert.Null(run.ForSession(new("other", Session)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NextTaskStartsWithoutOldSummaryLogSkipsOrTransit(bool quickFirst)
    {
        var game = new Game { AfterMove = active => active.Stop() };
        var first = game.StartRun(quickFirst);
        Complete(first);
        Assert.Single(first.Remaining);
        Assert.NotEmpty(first.Summary);

        var failed = new Game { Reject = true }.StartRun(!quickFirst, Bag, B);
        Assert.Empty(failed.Summary);
        Assert.Empty(failed.Remaining);
        Assert.Empty(failed.Log.RecentLogs);
        Assert.NotSame(first.Log, failed.Log);
        Assert.Equal(!quickFirst, failed.Transfer != null);
        Complete(failed);
        Assert.Single(failed.Log.SkippedDetails);
        Assert.Null(failed.ForSession(new("other", Session)));

        var next = new Game().StartRun(quickFirst, Bag, A, 3);
        Assert.Empty(next.Log.SkippedDetails);
        Assert.Empty(next.Summary);
        Assert.Equal(0, next.Progress.Skipped);
        Complete(next);
        Assert.Equal(OrganizationExecStatus.Completed, next.Progress.Status);
        Assert.Equal(3, next.Progress.Completed);
        Assert.Equal(1, next.Progress.CompletedMoves);
        Assert.Empty(next.Log.SkippedDetails);
        Assert.Empty(next.Remaining);
        Assert.DoesNotContain("中转", next.Summary);
        Assert.DoesNotContain(next.Log.RecentLogs, line => line.Contains("×17"));
    }
}
