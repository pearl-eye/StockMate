using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationExecutionTests
{
    private const string Bag = "";
    private const string Normal = SaddleBagKey;
    private const string Premium = PremiumSaddleBagKey;
    private const string A = "retainer-a";
    private const string B = "retainer-b";
    private const uint Fish = 2001;
    private const uint Food = 2002;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PluginShutdownPreventsFurtherTransfersWhileUiIsClosing(bool alreadyMoving)
    {
        using var shutdown = new CancellationTokenSource();
        var game = new Game { ShutdownToken = shutdown.Token };
        if (!alreadyMoving)
        {
            shutdown.Cancel();
        }

        game.AfterMove = _ => shutdown.Cancel();
        var result = game.Run(game.Plan(Bag, Normal, [15, 25]));

        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Contains("插件卸载", result.Step);
        Assert.Equal(alreadyMoving ? 1 : 0, game.Moves.Count);
        Assert.Equal(alreadyMoving, result.Step.Contains("待确认"));
        Assert.Equal(0, result.Completed);
    }

    [Theory]
    [InlineData(Bag, Normal, false, false)]
    [InlineData(Bag, Premium, false, false)]
    [InlineData(Bag, A, true, false)]
    [InlineData(Normal, Premium, false, false)]
    [InlineData(Premium, Normal, false, false)]
    [InlineData(Normal, A, true, true)]
    [InlineData(Premium, A, true, true)]
    [InlineData(A, Normal, true, true)]
    [InlineData(A, Premium, true, true)]
    [InlineData(A, B, true, true)]
    public void AllDirectionsUseOnlyRequiredWindowsAndRefreshBothEnds(string from, string to, bool bell, bool transit)
    {
        var game = new Game { Delay = 4, BusyTicks = 5, ReturnCode = 19 };
        var selected = game.Plan(from, to, [22]);
        var result = game.Run(selected);

        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Equal(bell, game.Visits.Any(k => !IsAnySaddleBagKey(k)));
        Assert.Equal(transit ? 2 : 1, game.Moves.Count);
        Assert.Equal(to, game.Visits.First());
        Assert.Equal(22, result.Completed);
        Assert.Equal(22, game.Query(to));
        Assert.Equal(0, game.Query(from));
        Assert.True(game.Restored);
        Assert.Empty(result.Remaining);
        Assert.Equal(new[] { from, to }.Where(k => k != Bag).Order(), game.Sorts.Order());
        Assert.Equal(game.Sorts.Count, result.Sorted);
    }

    [Fact]
    public void RealPreviewFeedsTheExecutorWithSeparateSourceSlotsAndOrderedDestinations()
    {
        var game = new Game();
        game.Put(Normal, 37, Fish, 99);
        game.Put(Normal, 42, Fish, 99);
        game.LeaveEmpty(Premium, 1);
        game.Put(Bag, 0, Fish, 12);
        var snapshot = new CharacterInventorySnapshot
        {
            Containers =
            [
                new ContainerSnapshot
                {
                    Scope = InventoryScope.SaddleBag,
                    Page = 2,
                    Items = [new() { ItemId = Fish, Slot = 2, Quantity = 99 }, new() { ItemId = Fish, Slot = 7, Quantity = 99 }],
                },
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PremiumSaddleBag,
                    Page = 1,
                    Items = Enumerable.Range(0, 35).Select(i => new ItemStackSnapshot { ItemId = Food, Slot = i, Quantity = 99 }).ToList(),
                },
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PremiumSaddleBag,
                    Page = 2,
                    Items = Enumerable.Range(0, 34).Select(i => new ItemStackSnapshot { ItemId = Food, Slot = i, Quantity = 99 }).ToList(),
                },
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items = [new() { ItemId = Fish, Slot = 0, Quantity = 12 }],
                },
            ],
        };
        var targets = new[] { Normal, Premium, A }.Select(k =>
            new OrganizationStorageTarget(k, ResolveScope(k), k, 0, true, GetMaxSlots(k), 0, IsScannedThisSession: true)).ToArray();
        var plan = RetainerOrganizationPlanner.BuildPlan(OrganizationSourceScopes.SaddleBag,
            [new RetainerOrganizationRule { TargetItemIds = [Fish], AssignedRetainerKeys = [Premium, A] }],
            snapshot, targets, id => new OrganizationItemFact(id, "鱼饵", 0, 99, 33, false,
                MaterialUsageSummary.Empty, [], RuleVerdict.HighDifficulty, false, ""));
        Assert.Equal(2, plan.TotalActionableMoves);
        var result = game.Run(plan.Moves.ToArray());
        Assert.Equal(198, result.Completed);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(12, game.Query(Bag));
        Assert.Equal(99, game.Query(Premium));
        Assert.Equal(99, game.Query(A));
        Assert.Equal(0, game.Query(Normal));
    }

    [Fact]
    public void MixedPlanDepositsFirstAndPreservesOriginalStacksAcrossFourBatches()
    {
        var game = new Game();
        game.Put(Bag, 0, Fish, 9);
        game.Put(Bag, 1, Fish, 7, hq: true);
        var direct = game.Plan(Bag, Premium, [15], Food, offset: 2);
        game.LeaveEmpty(Bag, 14);
        var many = game.Plan(Normal, A, Enumerable.Repeat(99, 50).ToArray());
        var result = game.Run(many, direct);

        Assert.Equal(4965, result.Completed);
        Assert.Equal(0, result.Skipped);
        Assert.Equal((Bag, Premium, 15), game.Moves.First());
        Assert.Equal(1, game.MinBagFree);
        var batches = new List<int>();
        var batch = 0;
        foreach (var move in game.Moves)
        {
            if (move.From == Normal)
            {
                batch++;
            }
            else if (batch > 0)
            {
                batches.Add(batch);
                batch = 0;
            }
        }

        Assert.Equal([14, 14, 14, 8], batches);
        Assert.Equal(4950, game.Query(A));
        Assert.Equal(9, game.Query(Bag));
        Assert.Equal(7, game.Query(Bag, hq: true));
        Assert.Equal(3, game.Sorts.Count);
        Assert.Equal(3, game.Sorts.Distinct().Count());
    }

    [Fact]
    public void MultipleSourcesAndQualitiesUseExactPositionsAndAllowPartialStacks()
    {
        var game = new Game();
        game.Put(Bag, 0, Fish, 95);
        game.Put(Normal, 31, Fish, 6);
        game.Put(A, 0, Fish, 98);
        game.Put(A, 1, Fish, 95);
        game.Put(A, 2, Fish, 79, hq: true);
        var first = game.Plan(Normal, A, [2, 3], offset: 35);
        var second = game.Plan(Premium, A, [5], hq: true);
        var reverse = game.Plan(A, Normal, [33], Food, offset: 10);
        var result = game.Run(first, second, reverse);

        Assert.Equal(43, result.Completed);
        Assert.Equal(95, game.Query(Bag));
        Assert.Equal(198, game.Query(A));
        Assert.Equal(84, game.Query(A, hq: true));
        Assert.Equal(6, game.Query(Normal));
        Assert.Equal(33, game.Query(Normal, Food));
        Assert.Empty(result.Remaining);
        Assert.Equal(3, game.Sorts.Distinct().Count());
    }

    [Fact]
    public void OnlyVerifiedTransitCanMergeEvenWithPlayerPartialAndOneReservedSlot()
    {
        var game = new Game();
        game.Put(Bag, 4, Fish, 50);
        game.LeaveEmpty(Bag, 2);
        var result = game.Run(game.Plan(Normal, A, [40, 41, 43]));
        Assert.Equal(124, game.Query(A));
        Assert.Equal(50, game.Query(Bag));
        Assert.Equal(1, game.MinBagFree);
        Assert.Contains((Normal, Bag, 18), game.Moves);
        Assert.Equal(124, result.Completed);
    }

    [Fact]
    public void UnexpectedAutoMergeReportsOnlyTheDeltaAndNeverDepositsTheOriginal()
    {
        var game = new Game();
        game.Put(Bag, 0, Fish, 34);
        game.AfterMove = _ =>
        {
            game.Put(Bag, 1, 0, 0);
            game.Put(Bag, 0, Fish, 45);
        };
        var result = game.Run(game.Plan(Normal, A, [11]));
        Assert.Single(game.Moves);
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Contains("×11（背包第 1 页第 1 格，原有 34 件）", Assert.Single(result.Remaining));
        Assert.Equal(45, game.Query(Bag));
        Assert.Equal(0, game.Query(A));
        Assert.Equal(0, game.Query(Normal));
    }

    [Fact]
    public void OneRemainingBagSlotSkipsWithoutRetry()
    {
        var game = new Game();
        game.LeaveEmpty(Bag, 1);
        var result = game.Run(game.Plan(A, Normal, [7]));
        Assert.Empty(game.Moves);
        Assert.Contains("背包中转", Assert.Single(result.Log.SkippedDetails));
        Assert.Empty(game.Sorts);
    }

    [Fact]
    public void WaitForEarlierRoundToReleaseDestinationSpace()
    {
        var game = new Game();
        var inbound = game.Plan(Bag, Normal, [2], round: 1);
        var outbound = game.Plan(Normal, Premium, [3], Food);
        game.LeaveEmpty(Normal, 0);
        var result = game.Run(inbound, outbound);
        Assert.Equal(5, result.Completed);
        Assert.Equal((Normal, Premium, 3), game.Moves.First());
        Assert.Equal(0, result.Skipped);
    }

    [Fact]
    public void DestinationWithEnoughPartialStacksDoesNotNeedEmptySlot()
    {
        var game = new Game();
        game.Put(A, 0, Fish, 96);
        game.Put(A, 1, Fish, 97);
        game.LeaveEmpty(A, 0);
        var result = game.Run(game.Plan(Premium, A, [5]));
        Assert.Equal(5, result.Completed);
        Assert.Equal(198, game.Query(A));
        Assert.Equal(3, game.Moves.Count);
    }

    [Fact]
    public void RuleFallbackSkipsInaccessibleTargetsAndNeverVisitsEarlierOrUnrelatedOnes()
    {
        var game = new Game();
        game.LeaveEmpty(Normal, 0);
        game.Unavailable.Add(A);
        var plan = game.Plan(Bag, Normal, [12], candidates: [B, Normal, A, Premium]);
        var result = game.Run(plan);
        Assert.Equal(12, game.Query(Premium));
        Assert.Equal(0, result.Skipped);
        Assert.DoesNotContain(A, game.Visits);
        Assert.DoesNotContain(B, game.Visits);
        Assert.Equal([Premium], game.Sorts);
    }

    [Fact]
    public void UnusedRetainerFallbackDoesNotRequireBell()
    {
        var game = new Game { InRange = false };
        var result = game.Run(game.Plan(Bag, Premium, [5], candidates: [Premium, B]));
        Assert.Equal(5, result.Completed);
        Assert.False(game.Access.Bell);
        Assert.True(game.Access.Premium);
    }

    [Fact]
    public void CrossWindowFallbackIsCheckedBeforeWithdrawal()
    {
        var game = new Game();
        game.LeaveEmpty(Normal, 0);
        var result = game.Run(game.Plan(A, Normal, [21], candidates: [Normal, Premium]));
        Assert.Equal(21, result.Completed);
        Assert.Equal(21, game.Query(Premium));
        Assert.True(game.Access.Premium);
        Assert.DoesNotContain(Normal, game.Sorts);
    }

    [Fact]
    public void AllFullPreventsWithdrawalsIncludingOutstandingReservations()
    {
        var game = new Game();
        game.LeaveEmpty(A, 1);
        game.LeaveEmpty(B, 0);
        var result = game.Run(game.Plan(Normal, A, [99, 99], candidates: [A, B]));
        Assert.Equal(1, result.Skipped);
        Assert.Equal(99, game.Query(A));
        Assert.Equal(99, game.Query(Normal));
        Assert.Equal(0, game.Query(Bag));
        Assert.Equal(2, game.Moves.Count);
    }

    [Theory]
    [InlineData("玩家背包")]
    [InlineData("已装备")]
    [InlineData("兵装库")]
    [InlineData("目标仓库")]
    [InlineData("目标雇员")]
    public void UniqueConflictIgnoresQualityAndPreventsWithdrawal(string where)
    {
        var game = new Game();
        if (where == "目标仓库")
        {
            game.Put(Premium, 0, Fish, 1, hq: true);
        }
        else
        {
            game.UniqueConflict = where;
        }

        var result = game.Run(where == "目标雇员"
            ? game.Plan(Premium, A, [1], unique: true)
            : game.Plan(A, Premium, [1], unique: true));
        Assert.Empty(game.Moves);
        Assert.Equal(1, result.Skipped);
        Assert.Contains("珍稀", Assert.Single(result.Log.SkippedDetails));
    }

    [Fact]
    public void StopWhilePendingVerifiesLastMoveAndReportsPageSlotAndCount()
    {
        var game = new Game { BusyTicks = 6 };
        game.LeaveEmpty(Bag, 2);
        game.AfterMove = session => session.Stop();
        var result = game.Run(game.Plan(A, Premium, [22, 33]));
        Assert.Equal(OrganizationExecStatus.Stopped, result.Status);
        Assert.Single(game.Moves);
        Assert.Contains("×22（背包第 4 页第 34 格）", Assert.Single(result.Remaining));
        Assert.Equal(22, game.Query(Bag));
        Assert.Equal(33, game.Query(A));
        Assert.Empty(game.Sorts);
        Assert.True(game.Restored);
    }

    [Theory]
    [InlineData(Bag, Normal)]
    [InlineData(Bag, A)]
    [InlineData(Normal, Premium)]
    public void InterruptedDirectMoveReportsUnconfirmedQuantityAndSlotsWithoutTransit(string from, string to)
    {
        var game = new Game();
        game.Put(to, 4, Fish, 94, hq: true);
        game.AfterMove = _ => game.Error = "进入战斗";
        var result = game.Run(game.Plan(from, to, [12], hq: true, offset: 37));

        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Equal((from, to, 5), Assert.Single(game.Moves));
        Assert.Equal(0, result.Completed);
        Assert.Empty(result.Remaining);
        Assert.Contains("进入战斗", result.Step);
        Assert.Contains($"物品{Fish} HQ ×5 的搬运结果待确认", result.Step);
        Assert.Contains($"{game.Name(from)}第 2 页第 3 格", result.Step);
        Assert.Contains($"{game.Name(to)}第 1 页第 5 格", result.Step);
        Assert.Contains(result.Log.RecentLogs, line => line.Contains(result.Step));
    }

    [Theory]
    [InlineData("角色切换")]
    [InlineData("进入战斗")]
    [InlineData("玩家手动关闭")]
    [InlineData("权限失效")]
    public void UserTakesOverAfterWithdrawal(string reason)
    {
        var game = new Game();
        game.AfterCapture = key => { if (key == Bag) game.Error = reason; };
        var result = game.Run(game.Plan(Normal, B, [22]));
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Single(game.Moves);
        Assert.False(game.Restored);
        Assert.Contains(reason, result.Step);
        Assert.Contains("×22", Assert.Single(result.Remaining));
        Assert.Equal(22, game.Query(Bag));
        Assert.Equal(0, game.Query(Normal));
    }

    [Fact]
    public void CannotLeaveBellRangeBetweenPreflightAndWithdrawal()
    {
        var game = new Game { InRange = false };
        var result = game.Run(game.Plan(Premium, A, [17]));
        Assert.Empty(game.Moves);
        Assert.Contains("传唤铃", result.Step);
    }

    [Fact]
    public void MissingTargetPageTimesOutBeforeWithdrawal()
    {
        var game = new Game { MissingPage = A };
        var result = game.Run(game.Plan(Normal, A, [9]));
        Assert.Contains("超时", result.Step);
        Assert.Empty(game.Moves);
        Assert.Empty(game.Sorts);
    }

    [Fact]
    public void UnchangedDirectSaddleMoveCanUseOneProtectedBagSlotInSameWindow()
    {
        var game = new Game { RejectDirectSaddleMove = true };
        game.Put(Bag, 0, Fish, 11);
        game.LeaveEmpty(Bag, 2);
        var result = game.Run(game.Plan(Normal, Premium, [12]));
        Assert.Equal(12, result.Completed);
        Assert.Equal(11, game.Query(Bag));
        Assert.Equal(12, game.Query(Premium));
        Assert.Equal(3, game.Moves.Count);
        Assert.False(game.Access.Bell);
        Assert.Empty(result.Remaining);
    }

    [Fact]
    public void RefusedMoveNeverCountsEvenWhenReturnCodeIsZero()
    {
        var game = new Game { Reject = true };
        var result = game.Run(game.Plan(Bag, Premium, [12]));
        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Single(game.Moves);
        Assert.Equal(0, result.Completed);
        Assert.Equal(1, result.Skipped);
        Assert.Empty(game.Sorts);
    }

    [Fact]
    public void ChangedSourceOrCollectableAbortsBeforeMoving()
    {
        var game = new Game();
        var plan = game.Plan(Premium, Normal, [5]);
        game.Put(Premium, 0, Fish, 5, collectable: true);
        var result = game.Run(plan);
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Empty(game.Moves);
    }

    [Fact]
    public void SnapshotChangedByPlayerDuringMoveNeverTriggersASecondMove()
    {
        var game = new Game();
        game.AfterMove = _ => game.Put(Bag, 1, Food, 9);
        var result = game.Run(game.Plan(A, Normal, [7]));
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Single(game.Moves);
        Assert.Contains("待确认", Assert.Single(result.Remaining));
    }

    [Fact]
    public void CacheFailureStopsBeforeFollowingMove()
    {
        var game = new Game { FailCapture = Bag };
        var result = game.Run(game.Plan(A, Normal, [7]));
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Single(game.Moves);
        Assert.Single(result.Remaining);
        Assert.Equal(0, game.Query(A));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SortingIsOptionalAndBounded(bool enabled)
    {
        var game = new Game { AutoSort = enabled, StuckSort = true };
        var result = game.Run(game.Plan(Normal, Premium, [7]));
        Assert.Equal(enabled ? 2 : 0, game.Sorts.Count);
        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Equal(7, result.Completed);
        Assert.True(game.Restored);
    }

    [Fact]
    public void DuplicateSourcePositionsFailValidation()
    {
        var game = new Game();
        var plan = game.Plan(Bag, A, [13]);
        Assert.False(OrganizationTransfer.Validate([plan, plan], out _));
    }

    private sealed partial class Game : IOrganizationRuntime
    {
        private readonly Dictionary<string, OrganizationSlot[]> live = [];
        private readonly Dictionary<string, OrganizationSlot[]> cache = [];
        private readonly List<string> keys = [Bag, Normal, Premium, A, B];
        private string? current;
        private int loading;
        private int pendingTicks;
        private OrganizationExecution? execution;

        public Game()
        {
            foreach (var key in this.keys)
            {
                var size = key == Bag ? 140 : GetMaxSlots(key);
                this.live[key] = new OrganizationSlot[size];
                for (var slot = 0; slot < size; slot++)
                {
                    this.Put(key, slot, 0, 0);
                }
            }
        }

        internal int Delay { get; init; }
        internal int BusyTicks { get; init; }
        internal int ReturnCode { get; init; }
        internal int MinBagFree { get; private set; } = 140;
        internal string? MissingPage { get; init; }
        internal string? FailCapture { get; init; }
        internal string Error { get; set; } = "";
        internal string UniqueConflict { get; set; } = "";
        internal bool InRange { get; init; } = true;
        internal bool AutoSort { get; init; } = true;
        internal CancellationToken ShutdownToken { get; init; }
        internal bool StuckSort { get; init; }
        internal bool Reject { get; init; }
        internal bool RejectDirectSaddleMove { get; init; }
        internal bool Restored { get; private set; }
        internal List<string> Unavailable { get; } = [];
        internal List<string> Visits { get; } = [];
        internal List<string> Sorts { get; } = [];
        internal List<(string From, string To, int Quantity)> Moves { get; } = [];
        internal Action<OrganizationExecution>? AfterMove { get; set; }
        internal Action<string>? AfterCapture { get; set; }
        internal OrganizationAccess Access { get; private set; }
        public bool Pending => this.pendingTicks > 0;

        internal void Put(string key, int position, uint item, int n, bool hq = false, bool collectable = false)
        {
            var size = key == Bag || IsAnySaddleBagKey(key) ? 35 : 25;
            var page = position / size;
            this.live[key][position] = new(new(this.keys.IndexOf(key) * 10 + page, page + 1, position % size, n),
                item, hq, collectable);
        }

        internal OrganizationMoveEntry Plan(string from, string to, int[] stacks, uint item = Fish,
            bool hq = false, int offset = 0, bool unique = false, string[]? candidates = null, int round = 0)
        {
            var sources = new List<(int, int, int)>();
            foreach (var quantity in stacks)
            {
                this.Put(from, offset, item, quantity, hq);
                var spec = this.live[from][offset++].Spec;
                sources.Add((spec.Page, spec.Slot, spec.Quantity));
            }

            return new()
            {
                EntryKey = from + to, ItemId = item, DisplayName = $"物品{item}", IconId = 0,
                IsHq = hq, TotalQuantity = stacks.Sum(), SourceSlotCount = stacks.Length,
                StackSize = unique ? 1u : 99u, SourceSlots = sources, IsUnique = unique,
                SourceScope = from == Bag ? InventoryScope.PlayerBag : ResolveScope(from),
                SourceRetainerKey = from == Bag ? null : from, SourceName = from, TargetScope = ResolveScope(to),
                TargetRetainerKey = to, TargetRetainerName = to, MatchedRuleId = "1", MatchedRuleName = "物品",
                RuleCandidateRetainerKeys = candidates ?? [to], Effect = OrganizationMoveEffect.UseEmptySlot,
                EstimatedNewTargetSlots = 1, ExecutionOrder = round,
            };
        }

        internal void LeaveEmpty(string key, int count)
        {
            var slots = this.live[key];
            var fill = slots.Count(s => s.ItemId == 0) - count;
            for (var i = 0; i < slots.Length && fill > 0; i++)
            {
                if (slots[i].ItemId == 0)
                {
                    this.Put(key, i, 9001, 99);
                    fill--;
                }
            }
        }

        internal int Query(string key, uint item = Fish, bool hq = false) =>
            this.cache[key].Where(s => s.ItemId == item && s.Hq == hq).Sum(s => s.Spec.Quantity);

        internal OrganizationExecution Run(params OrganizationMoveEntry[] plans) => this.RunCore(plans, null);

        internal OrganizationExecution RunTransfer(InventoryTransferPlan plan) => this.RunCore(plan.Moves, plan);

        private OrganizationExecution StartExecution(IReadOnlyList<OrganizationMoveEntry> plans, InventoryTransferPlan? transfer)
        {
            Assert.True(OrganizationTransfer.Validate(plans, out var reason), reason);
            this.Access = OrganizationAccess.For(plans.SelectMany(p => new[] { p.SourceRetainerKey ?? Bag, p.TargetRetainerKey! }));
            foreach (var key in this.keys)
            {
                this.cache[key] = this.live[key].ToArray();
            }

            return this.execution = new OrganizationExecution(this, plans, this.AutoSort, DateTime.UnixEpoch, transfer);
        }

        private OrganizationExecution RunCore(IReadOnlyList<OrganizationMoveEntry> plans, InventoryTransferPlan? transfer)
        {
            var now = DateTime.UnixEpoch;
            var active = this.StartExecution(plans, transfer);
            for (var i = 0; i < 3000 && active.Status == OrganizationExecStatus.Running; i++)
            {
                this.pendingTicks--;
                active.Tick(now, this.ShutdownToken);
                now = now.AddMilliseconds(100);
            }

            Assert.NotEqual(OrganizationExecStatus.Running, active.Status);
            return active;
        }

        public bool Check(out string reason) => (reason = this.Error).Length == 0;
        public bool CanWithdrawTo(string target, bool fromSaddle, out string reason) =>
            (reason = this.InRange || IsAnySaddleBagKey(target) || !fromSaddle ? "" : "远离传唤铃").Length == 0;
        public bool CanCarryUnique(uint id, out string reason) =>
            (reason = this.UniqueConflict.Length > 0 && this.UniqueConflict != "目标雇员" ? this.UniqueConflict + "已有珍稀物品" : "").Length == 0;
        public bool CanReceiveUnique(string key, uint id, out string reason) =>
            (reason = this.UniqueConflict == "目标雇员" ? "目标雇员已装备珍稀物品" : "").Length == 0;
        public string Name(string key) => key == Bag ? "玩家背包" : key;

        public bool Extend(string key, out string reason)
        {
            if (this.Unavailable.Contains(key))
            {
                reason = "权限不足";
                return false;
            }

            this.Access = this.Access.With(key);
            reason = "";
            return true;
        }

        public bool Ensure(string key, DateTime now, out string step, out string error)
        {
            Assert.True(IsAnySaddleBagKey(key) ? this.Access.Saddle : this.Access.Bell);
            Assert.True(key != Premium || this.Access.Premium);
            step = "等待加载";
            error = "";
            if (this.current != key)
            {
                this.current = key;
                this.Visits.Add(key);
                this.loading = this.Delay;
            }

            return this.loading-- <= 0;
        }

        public bool Restore(DateTime now, out string step, out string error)
        {
            Assert.False(this.Pending);
            step = error = "";
            return this.Restored = true;
        }

        public bool Read(string key, out OrganizationSlot[] slots)
        {
            Assert.True(key == Bag || key == this.current || (IsAnySaddleBagKey(key) && IsAnySaddleBagKey(this.current)));
            slots = this.live[key].ToArray();
            return key != this.MissingPage;
        }

        public bool Capture(string key)
        {
            if (key == this.FailCapture)
            {
                return false;
            }

            this.cache[key] = this.live[key].ToArray();
            this.AfterCapture?.Invoke(key);
            return true;
        }

        public bool Move(OrganizationMoveEntry item, LiveSlotSpec src, LiveSlotSpec dst, out int code)
        {
            Assert.False(this.Pending);
            code = this.ReturnCode;
            var from = this.keys[src.ContainerKey / 10];
            var to = this.keys[dst.ContainerKey / 10];
            var n = Math.Min(src.Quantity, (int)item.StackSize - dst.Quantity);
            this.Moves.Add((from, to, n));
            if (!this.Reject && !(this.RejectDirectSaddleMove && IsAnySaddleBagKey(from) && IsAnySaddleBagKey(to)))
            {
                var sourceIndex = Array.FindIndex(this.live[from], s => s.Spec == src);
                var targetIndex = Array.FindIndex(this.live[to], s => s.Spec == dst);
                this.Put(from, sourceIndex, src.Quantity == n ? 0 : item.ItemId, src.Quantity - n, src.Quantity != n && item.IsHq);
                this.Put(to, targetIndex, item.ItemId, n + dst.Quantity, item.IsHq);
                this.MinBagFree = Math.Min(this.MinBagFree, this.live[Bag].Count(s => s.ItemId == 0));
                this.pendingTicks = this.BusyTicks;
            }

            this.AfterMove?.Invoke(this.execution!);
            return true;
        }

        public bool Sort(string key)
        {
            this.Sorts.Add(key);
            return true;
        }

        public bool SortFinished(string key) => !this.StuckSort;
    }
}
