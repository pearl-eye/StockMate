using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Ipc;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationExecutionTests
{
    private static readonly DateTime Session = DateTime.UnixEpoch.AddDays(1);

    [Theory]
    [InlineData(Bag, Normal, false)]
    [InlineData(Bag, Premium, false)]
    [InlineData(Bag, A, true)]
    [InlineData(Normal, Premium, false)]
    [InlineData(Premium, Normal, false)]
    [InlineData(Normal, A, true)]
    [InlineData(Premium, A, true)]
    [InlineData(A, Normal, true)]
    [InlineData(A, Premium, true)]
    [InlineData(A, B, true)]
    public void QuickTransferUsesExactPagesAndQualityWithoutRuleAssignments(string from, string to, bool bell)
    {
        var game = new Game { AutoSort = false };
        var rules = new RetainerOrganizationStore();
        var rule = rules.AddRule("char", new() { AssignedRetainerKeys = [to], WhitelistGroupIds = ["group"] });
        var revision = rules.Revision;
        game.Put(from, 0, Fish, 22);
        game.Put(from, 1, Fish, 13, true);
        game.Put(from, 40, Fish, 17);
        game.Put(from, 43, Fish, 5);
        game.Put(to, 5, Fish, 90);
        game.Put(to, 7, Fish, 10, true);
        var source = game.Select(from, 0, 40) with { IsProtected = true };
        var plan = game.Preview(to, source);
        var move = Assert.Single(plan.Moves);
        Assert.Equal([to], move.RuleCandidateRetainerKeys);
        Assert.Empty(move.MatchedRuleId);
        Assert.Equal(source.Slots, move.SourceSlots);
        Assert.Equal(1, plan.AddedSlots);
        Assert.Equal(9, plan.MergedQuantity);
        Assert.Equal(39, plan.Quantity);
        var result = game.RunTransfer(plan);
        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Equal(39, result.Completed);
        Assert.Equal(bell, game.Access.Bell);
        Assert.Equal(5, game.Query(from));
        Assert.Equal(13, game.Query(from, hq: true));
        Assert.Equal(129, game.Query(to));
        Assert.Equal(10, game.Query(to, hq: true));
        Assert.Equal(revision, rules.Revision);
        Assert.Same(rule, rules.FindAssignedRule("char", to));
        Assert.Equal(["group"], rule.WhitelistGroupIds);
    }

    [Fact]
    public void RejectedTransferReportsFailureAndRestoresWindows()
    {
        var game = new Game { AutoSort = false, Reject = true };
        game.Put(Bag, 0, Fish, 12);
        var result = game.RunTransfer(game.Preview(A, game.Select(Bag, 0)));

        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Contains("转存失败", result.Step);
        Assert.Equal(0, result.Completed);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(12, game.Query(Bag));
        Assert.Equal(0, game.Query(A));
        Assert.True(game.Restored);
    }

    [Fact]
    public void TransferWithLiveUniqueConflictReportsOnlyConfirmedDeposits()
    {
        var game = new Game { AutoSort = false };
        game.Put(Bag, 0, Fish, 12);
        game.Put(Bag, 1, Food, 1);
        var unique = game.Select(Bag, 1);
        var plan = game.Preview(A, game.Select(Bag, 0),
            unique with { Item = unique.Item with { IsUnique = true, StackSize = 1 } });
        Assert.Equal(13, plan.Quantity);

        game.UniqueConflict = "目标雇员";
        var result = game.RunTransfer(plan);
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Contains("部分物品未转存", result.Step);
        Assert.Equal(12, result.Completed);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(12, game.Query(A));
        Assert.Equal(1, game.Query(Bag, Food));
        Assert.True(game.Restored);
    }

    [Fact]
    public void ChangedSecondRowInTheSameWarehouseStopsBeforeMovingTheFirst()
    {
        var game = new Game();
        game.Put(A, 0, Fish, 8);
        game.Put(A, 50, Food, 9);
        var plan = game.Preview(Normal, game.Select(A, 0), game.Select(A, 50));
        game.Put(A, 50, Food, 10);
        var result = game.RunTransfer(plan);
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Contains("重新预览", result.Step);
        Assert.Empty(game.Moves);
        Assert.Equal(10, game.Query(A, Food));
    }

    [Fact]
    public void SeveralRetainersShareOneStackBudgetWithoutTouchingPersonalStock()
    {
        var game = new Game();
        game.Put(A, 45, Fish, 30);
        game.Put(B, 166, Fish, 39);
        game.Put(Bag, 2, Fish, 12);
        game.Put(Normal, 0, Fish, 30);
        game.Put(Premium, 0, Fish, 16);
        game.LeaveEmpty(Normal, 0);
        var plan = game.Preview(Normal, game.Select(A, 45), game.Select(B, 166), game.Select(Normal, 0));
        Assert.Equal(2, plan.Moves.Count);
        Assert.Equal(69, plan.MergedQuantity);
        Assert.Equal(0, plan.AddedSlots);
        Assert.Equal(30, plan.SkippedQuantity);
        Assert.Contains("已在", plan.Lines[2].Reason);
        var result = game.RunTransfer(plan);
        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Equal(69, result.Completed);
        Assert.Equal(12, game.Query(Bag));
        Assert.Equal(16, game.Query(Premium));
        Assert.Equal(99, game.Query(Normal));
        Assert.Empty(result.Remaining);
    }

    [Fact]
    public void FullTargetAcceptsOnlyWholeSourceSlotsThatFitAndNeverFallsBack()
    {
        var game = new Game();
        game.Put(A, 0, Fish, 17);
        game.Put(A, 25, Fish, 11);
        game.Put(Normal, 0, Fish, 93);
        game.Put(Normal, 1, Fish, 92);
        game.Put(Normal, 2, Fish, 2, true);
        game.Put(Normal, 3, Fish, 2, collectable: true);
        game.LeaveEmpty(Normal, 0);
        var plan = game.Preview(Normal, game.Select(A, 0, 25));
        Assert.Equal(17, plan.SkippedQuantity);
        Assert.Equal(11, plan.MergedQuantity);
        Assert.Equal(0, plan.AddedSlots);
        Assert.Contains("空间不足", plan.Lines[0].Reason);
        Assert.Equal((2, 0, 11), Assert.Single(Assert.Single(plan.Moves).SourceSlots));
        Assert.Equal(11, game.RunTransfer(plan).Completed);
        Assert.Equal(17, game.Query(A));
        Assert.Equal(0, game.Query(Premium));
        Assert.Empty(game.Preview(Normal, game.Select(A, 0)).Moves);
        Assert.Empty(game.Preview(A, game.Select(A, 0)).Moves);
    }

    [Fact]
    public void EmptyTargetAndNewStacksAreSharedAcrossSourcesWithoutDoubleCountingMerges()
    {
        var game = new Game();
        game.Put(A, 0, Fish, 40);
        game.Put(B, 0, Fish, 45);
        var plan = game.Preview(Premium, game.Select(A, 0), game.Select(B, 0));
        Assert.Equal(1, plan.AddedSlots);
        Assert.Equal(0, plan.MergedQuantity);
        Assert.Empty(plan.Contents);
        Assert.Equal(85, game.RunTransfer(plan).Completed);
        Assert.Single(game.Snapshot().Containers.SelectMany(c => c.Items));
    }

    [Theory]
    [InlineData("过期")]
    [InlineData("缺页")]
    [InlineData("未标记")]
    [InlineData("重复")]
    [InlineData("未扫描")]
    [InlineData("无权限")]
    [InlineData("未解锁")]
    [InlineData("来源过期")]
    [InlineData("背包缺页")]
    [InlineData("来源不可用")]
    [InlineData("来源换格")]
    [InlineData("来源数量")]
    [InlineData("背包待扫描")]
    public void UnconfirmedInventoryIsNeverExecutable(string issue)
    {
        var game = new Game();
        game.Put(A, 0, Fish, 8);
        var to = issue == "未解锁" ? Normal : Premium;
        var snapshot = game.Snapshot();
        var target = snapshot.Containers.First(c => c.Scope == ResolveScope(to));
        var source = snapshot.Containers.First(c => c.RetainerKey == A);
        var targets = Game.Targets();
        var index = targets.FindIndex(t => t.StorageKey == to);
        switch (issue)
        {
            case "过期": target.LastScannedAtUtc = Session.AddTicks(-1); break;
            case "缺页": snapshot.Containers.Remove(target); break;
            case "未标记": target.HasCollectableMetadata = false; break;
            case "重复": snapshot.Containers.Add(target); break;
            case "未扫描": targets[index] = targets[index] with { IsScannedThisSession = false }; break;
            case "未解锁":
            case "无权限": targets[index] = targets[index] with { IsAvailable = false }; break;
            case "来源过期": source.LastScannedAtUtc = default; break;
            case "背包缺页": snapshot.Containers.RemoveAt(0); break;
            case "来源不可用": targets.RemoveAll(t => t.StorageKey == A); break;
            case "来源换格": source.Items[0].Slot++; break;
            case "来源数量": source.Items[0].Quantity++; break;
        }

        var plan = InventoryTransferPlanner.Build(snapshot, Session, new(issue != "背包待扫描", true), targets,
            targets.Single(t => t.StorageKey == to), [game.Select(A, 0)]);
        Assert.Empty(plan.Moves);
        Assert.NotEmpty(Assert.Single(plan.Lines).Reason);
        Assert.Equal(8, plan.SkippedQuantity);
    }

    [Theory]
    [InlineData("任务道具")]
    [InlineData("水晶")]
    [InlineData("收藏品")]
    [InlineData("固定收藏品")]
    [InlineData("重复格")]
    [InlineData("品质变化")]
    [InlineData("背包珍稀")]
    [InlineData("兵装库珍稀")]
    [InlineData("目标珍稀")]
    [InlineData("雇员装备")]
    [InlineData("背包预留")]
    public void UnsafeSourcesAndUniqueConflictsAreExplainedBeforeStarting(string issue)
    {
        var game = new Game();
        game.Put(Normal, 0, issue == "水晶" ? 10u : Fish, 1, collectable: issue == "收藏品");
        var row = game.Select(Normal, 0);
        var snapshot = game.Snapshot();
        switch (issue)
        {
            case "任务道具": row = row with { Item = row.Item with { UiCategoryId = 62 } }; break;
            case "固定收藏品": row = row with { Item = row.Item with { IsAlwaysCollectable = true } }; break;
            case "重复格": row = row with { Quantity = 2, Slots = [row.Slots[0], row.Slots[0]] }; break;
            case "品质变化": row = row with { IsHq = true }; break;
            case "背包珍稀": game.Put(Bag, 0, Fish, 1, true); snapshot = game.Snapshot(); break;
            case "兵装库珍稀": snapshot.ArmoryAndEquippedItemIds.Add(Fish); break;
            case "目标珍稀": game.Put(A, 44, Fish, 1, true); snapshot = game.Snapshot(); break;
            case "雇员装备": snapshot.RetainerEquippedByKey[A].ItemIds.Add(Fish); break;
            case "背包预留": game.LeaveEmpty(Bag, 1); snapshot = game.Snapshot(); break;
        }

        row = row with { Item = row.Item with { IsUnique = issue.Contains("珍稀") || issue == "雇员装备" } };
        var targets = Game.Targets();
        var plan = InventoryTransferPlanner.Build(snapshot, Session, new(true, true), targets,
            targets.Single(t => t.StorageKey == A), [row]);
        Assert.Empty(plan.Moves);
        Assert.NotEmpty(Assert.Single(plan.Lines).Reason);
    }

    [Fact]
    public void MixedCollectablesSkipOnlyMarkedSlotsAndReportTheSkippedQuantity()
    {
        var game = new Game();
        game.Put(Bag, 0, Fish, 4);
        game.Put(Bag, 1, Fish, 1, collectable: true);
        var plan = game.Preview(Normal, game.Select(Bag, 0, 1));
        Assert.Equal(1, plan.SkippedQuantity);
        Assert.Equal(4, game.RunTransfer(plan).Completed);
        Assert.Equal(1, game.Query(Bag));
    }

    [Fact]
    public void ConfirmIsSingleUseAndRejectsChangedSelectionCapacitySessionAndConcurrentAutomation()
    {
        var game = new Game();
        game.Put(Bag, 3, Fish, 12);
        game.Put(Bag, 4, Fish, 12);
        var selection = game.Select(Bag, 3);
        var plan = game.Preview(A, selection);
        var confirm = new InventoryTransferConfirmation(plan);
        Assert.False(confirm.TryConfirm(plan, true, out _));
        Assert.False(confirm.TryConfirm(game.Preview(A, game.Select(Bag, 4)), false, out _));
        Assert.False(confirm.TryConfirm(game.Preview(B, selection), false, out _));
        game.Put(A, 0, Food, 30);
        Assert.False(confirm.TryConfirm(game.Preview(A, selection), false, out _));
        game.Put(A, 0, 0, 0);
        game.Put(Bag, 3, Fish, 13);
        Assert.False(confirm.TryConfirm(game.Preview(A, selection), false, out _));
        game.Put(Bag, 3, Fish, 12);
        Assert.False(confirm.TryConfirm(new("other", Session, plan.Target, plan.Contents, plan.Lines), false, out _));
        Assert.False(confirm.TryConfirm(new("char", Session.AddDays(1), plan.Target, plan.Contents, plan.Lines), false, out _));
        Assert.True(confirm.TryConfirm(game.Preview(A, selection), false, out _));
        Assert.False(confirm.TryConfirm(plan, false, out _));
    }

    [Theory]
    [InlineData(Bag)]
    [InlineData(Normal)]
    public void LiveTargetDriftEvenWithSpaceStopsBeforeFirstMove(string from)
    {
        var game = new Game();
        game.Put(from, 0, Fish, 8);
        var plan = game.Preview(A, game.Select(from, 0));
        game.Put(A, 0, Food, 1);
        var result = game.RunTransfer(plan);
        Assert.Equal(OrganizationExecStatus.Aborted, result.Status);
        Assert.Contains("重新预览", result.Step);
        Assert.Empty(game.Moves);
        Assert.Equal(1, game.Query(A, Food));
    }

    [Theory]
    [InlineData("取消")]
    [InlineData("角色切换")]
    [InlineData("战斗")]
    [InlineData("窗口关闭")]
    [InlineData("切换地图")]
    [InlineData("目标变化")]
    public void InterruptionAfterWithdrawalReportsOnlyTransitAndLeavesPersonalItems(string issue)
    {
        var game = new Game();
        game.Put(Bag, 0, Fish, 3);
        game.Put(A, 0, Fish, 17);
        var plan = game.Preview(Normal, game.Select(A, 0));
        game.AfterCapture = key =>
        {
            if (key == Bag)
            {
                if (issue == "目标变化")
                {
                    game.Put(Normal, 3, Food, 1);
                }
                else if (issue != "取消")
                {
                    game.Error = issue;
                }
            }
        };
        if (issue == "取消")
        {
            game.AfterMove = run => run.Stop();
        }

        var result = game.RunTransfer(plan);
        Assert.Equal(issue == "取消" ? OrganizationExecStatus.Stopped : OrganizationExecStatus.Aborted, result.Status);
        Assert.Equal(0, result.Completed);
        Assert.Equal(20, game.Query(Bag));
        Assert.Contains("×17", Assert.Single(result.Remaining));
        Assert.Single(game.Moves);
    }

    [Theory]
    [InlineData(Normal, A)]
    [InlineData(B, Premium)]
    public void CapturesUpdateRevisionAndIpcLocationsIncludingEmptySources(string from, string to)
    {
        var game = new Game { AutoSort = false };
        game.Put(Bag, 3, Fish, 6, true);
        game.Put(from, 44, Fish, 20, true);
        var plan = game.Preview(to, game.Select(from, 44));
        var store = new InventoryCacheStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var cache = new InventoryLifecycleCoordinator(store, id => new(id, "鱼饵", 0, 0, false, 99), Session);
        cache.SwitchCharacter("char", "甲", Session);
        var tick = 0;
        void Capture(string key)
        {
            var scope = key == Bag ? InventoryScope.PlayerBag : ResolveScope(key);
            var now = Session.AddSeconds(++tick);
            var pages = game.Snapshot().Containers.Where(c => c.Scope == scope
                && (scope != InventoryScope.Retainer || c.RetainerKey == key)).Select(c => c.Items).ToList();
            Assert.True(scope == InventoryScope.Retainer
                ? cache.TryCommitRetainerCapture(key, key, 0, pages, true, 0, true, true, now, null, out _)
                : cache.CommitAtomicPlayerScope(scope, pages, now));
        }

        IpcQueryItemEntry Query() => Assert.Single(StockMateIpcPlanner.BuildQueryItemsResponse(
            true, true, [Fish], cache.CurrentSnapshot, _ => default,
            liveContext: new InventoryLiveContext { PremiumSaddleBagAvailable = true }, saddleBagUnlocked: true).Items);

        Capture(Bag);
        Capture(from);
        Capture(to);
        var revision = cache.SnapshotRevision;
        var transitObserved = false;
        game.AfterCapture = key =>
        {
            Capture(key);
            if (key == Bag && game.Query(Bag, hq: true) > 6)
            {
                Assert.True(cache.SnapshotRevision > revision);
                Assert.Equal(26, Query().BagHq);
                revision = cache.SnapshotRevision;
                transitObserved = true;
            }
        };

        Assert.Equal(20, game.RunTransfer(plan).Completed);
        Assert.True(transitObserved);
        Assert.True(cache.SnapshotRevision > revision);
        var entry = Query();
        Assert.Equal(6, entry.BagHq);
        Assert.Equal(to == A ? 20 : 0, entry.RetainerHq);
        Assert.Equal(to == Premium ? 20 : 0, entry.SaddleBagHq);
        Assert.Equal(0, entry.SaddleBagNq + entry.BagNq + entry.RetainerNq);
    }

    private sealed partial class Game
    {
        internal static List<OrganizationStorageTarget> Targets() =>
            new[] { A, B, Normal, Premium }.Select((key, i) => new OrganizationStorageTarget(
                key, ResolveScope(key), key, i, true, GetMaxSlots(key), 0, Session, true)).ToList();

        internal CharacterInventorySnapshot Snapshot()
        {
            var snapshot = new CharacterInventorySnapshot { CharacterKey = "char", ArmoryScannedAtUtc = Session };
            foreach (var (key, slots) in this.live)
            {
                var scope = key == Bag ? InventoryScope.PlayerBag : ResolveScope(key);
                if (scope == InventoryScope.Retainer)
                {
                    snapshot.RetainerEquippedByKey[key] = new() { ScannedAtUtc = Session };
                }

                foreach (var page in slots.GroupBy(s => s.Spec.Page))
                {
                    snapshot.Containers.Add(new()
                    {
                        Scope = scope,
                        RetainerKey = scope == InventoryScope.Retainer ? key : null,
                        Page = page.Key,
                        LastScannedAtUtc = Session,
                        Items = page.Where(s => s.ItemId != 0).Select(s => new ItemStackSnapshot
                        {
                            Slot = s.Spec.Slot, ItemId = s.ItemId, Quantity = s.Spec.Quantity,
                            IsHq = s.Hq, IsCollectable = s.Collectable,
                        }).ToList(),
                    });
                }
            }

            return snapshot;
        }

        internal InventoryTransferSelection Select(string key, params int[] positions)
        {
            var slots = positions.Select(p => this.live[key][p]).ToArray();
            var scope = key == Bag ? InventoryScope.PlayerBag : ResolveScope(key);
            var item = new OrganizationItemFact(slots[0].ItemId, "鱼饵", 0, 99, 47, false,
                MaterialUsageSummary.Empty, [], RuleVerdict.PendingReview, false, "");
            return new(scope, scope == InventoryScope.Retainer ? key : null, key, item, slots[0].Hq,
                false, slots.Sum(s => s.Spec.Quantity), slots.Select(s => (s.Spec.Page, s.Spec.Slot, s.Spec.Quantity)).ToArray());
        }

        internal InventoryTransferPlan Preview(string key, params InventoryTransferSelection[] rows)
        {
            var targets = Targets();
            return InventoryTransferPlanner.Build(this.Snapshot(), Session, new(true, true),
                targets, targets.Single(t => t.StorageKey == key), rows);
        }
    }
}
