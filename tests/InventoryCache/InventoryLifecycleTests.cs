using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Ipc;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryLifecycleTests : IDisposable
{
    private readonly string tempDir;

    public InventoryLifecycleTests()
    {
        this.tempDir = Path.Combine(Path.GetTempPath(), "StockMate-LifecycleTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(this.tempDir))
            {
                Directory.Delete(this.tempDir, recursive: true);
            }
        }
        catch
        {
            // 测试目录清理失败不影响断言结果。
        }
    }

    [Fact]
    public void IsCurrentCharacter_RejectsPreviousSnapshotWhileCharacterIsChanging()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        Assert.False(coordinator.IsCurrentCharacter(11));
        coordinator.SwitchCharacter(InventoryKeys.AnonymizeId(11), "角色甲", now);
        Assert.True(coordinator.IsCurrentCharacter(11));
        Assert.False(coordinator.IsCurrentCharacter(0));
        Assert.False(coordinator.IsCurrentCharacter(22));

        coordinator.SwitchCharacter(InventoryKeys.AnonymizeId(22), "角色乙", now.AddSeconds(1));
        Assert.True(coordinator.IsCurrentCharacter(22));
        Assert.False(coordinator.IsCurrentCharacter(11));
        coordinator.LeaveCharacter(now.AddSeconds(2));
        Assert.False(coordinator.IsCurrentCharacter(22));
    }

    [Fact]
    public void ReloginAndCharacterSwitch_AdvanceSessionStartedAtUtcSoOldScansBecomeHistorical()
    {
        var t0 = new DateTime(2026, 12, 29, 1, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);

        coordinator.SwitchCharacter("charA", "角色甲", t0);
        var retPages = Enumerable.Range(0, 7)
            .Select(i => new List<ItemStackSnapshot> { new() { ItemId = 1001, ItemName = "铜矿", Quantity = 10, Slot = i } })
            .ToList();
        Assert.True(coordinator.TryCommitRetainerCapture(
            "retA", "一号雇员", 0, retPages, allPagesLoaded: true, expectedItemCount: 7,
            allowEmptyOverwrite: false, retainerListConfirmed: true, t0.AddSeconds(5), equippedCapture: null, out _));

        var liveCtx1 = new InventoryLiveContext
        {
            SessionStartedAtUtc = coordinator.SessionStartedAtUtc,
            RetainerListReady = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["retA"] = new("retA", "一号雇员", 0, true),
            },
        };
        Assert.True(InventoryValidityEvaluator.EvaluateLogicalContainer(
            coordinator.CurrentSnapshot, InventoryScope.Retainer, "retA", liveCtx1).IsScannedThisSession);

        // 登出后重新登录同一角色：SessionStartedAtUtc 更新，上次扫描变为历史记录。
        var t1 = t0.AddMinutes(10);
        coordinator.LeaveCharacter(t1);
        Assert.Null(coordinator.CurrentSnapshot);

        var t2 = t0.AddMinutes(12);
        coordinator.SwitchCharacter("charA", "角色甲", t2);
        Assert.Equal(t2, coordinator.SessionStartedAtUtc);

        var liveCtx2 = new InventoryLiveContext
        {
            SessionStartedAtUtc = coordinator.SessionStartedAtUtc,
            RetainerListReady = true,
            LiveRetainers = liveCtx1.LiveRetainers,
        };
        var statusAfterRelogin = InventoryValidityEvaluator.EvaluateLogicalContainer(
            coordinator.CurrentSnapshot, InventoryScope.Retainer, "retA", liveCtx2);
        Assert.False(statusAfterRelogin.IsScannedThisSession);
        Assert.Equal(InventoryDataFreshness.Historical, statusAfterRelogin.Freshness);

        // 切换到角色乙，再切回角色甲，SessionStartedAtUtc 再次推进且角色快照相互隔离。
        var t3 = t0.AddMinutes(20);
        coordinator.SwitchCharacter("charB", "角色乙", t3);
        Assert.Equal(t3, coordinator.SessionStartedAtUtc);
        Assert.Equal("charB", coordinator.CurrentSnapshot!.CharacterKey);
        Assert.Empty(coordinator.CurrentSnapshot.Containers);
    }

    [Fact]
    public async Task SaveFailure_RetainsUnsavedStateAndRetriesAfterBackoffAndFlushNow()
    {
        var t0 = new DateTime(2026, 12, 29, 2, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var shouldFail = true;
        store.BeforePrimaryReplaceHook = () =>
        {
            if (shouldFail)
            {
                throw new IOException("模拟写入受阻");
            }
        };

        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(2001, 50), t0));
        Assert.True(coordinator.HasUnsavedChanges);

        // 触发异步保存，写入失败后必须保留 HasUnsavedChanges == true 并设置退避时间。
        Assert.True(coordinator.FlushSaveIfDue(t0.AddSeconds(2)));
        await WaitUntilIdleAsync(coordinator, t0.AddSeconds(2.1));

        Assert.True(coordinator.HasUnsavedChanges);
        Assert.Equal(1, coordinator.ConsecutiveSaveFailures);
        Assert.False(coordinator.FlushSaveIfDue(t0.AddSeconds(3))); // 退避期内不重复写入

        // 退避期结束后解除故障，自动重试成功并清除待保存状态。
        shouldFail = false;
        Assert.True(coordinator.FlushSaveIfDue(t0.AddSeconds(5)));
        await WaitUntilIdleAsync(coordinator, t0.AddSeconds(5.1));

        Assert.False(coordinator.HasUnsavedChanges);
        Assert.Equal(0, coordinator.ConsecutiveSaveFailures);

        var persisted = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(50, persisted.Characters["charA"].Containers[0].Items[0].Quantity);

        // 再次模拟失败后调用 FlushSaveNow，故障解除后立即落盘。
        shouldFail = true;
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(2001, 88), t0.AddSeconds(10)));
        Assert.False(coordinator.FlushSaveNow(t0.AddSeconds(10)));
        Assert.True(coordinator.HasUnsavedChanges);

        shouldFail = false;
        Assert.True(coordinator.FlushSaveNow(t0.AddSeconds(11)));
        Assert.False(coordinator.HasUnsavedChanges);

        var persisted2 = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(88, persisted2.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public void PlayerBagSuccess_DoesNotStopUnloadedSaddleBagAndPremiumSaddleBagFromRetrying()
    {
        var t0 = new DateTime(2026, 12, 29, 3, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        // 背包成功读取，普通鞍囊与高级鞍囊仍未加载。
        Assert.True(coordinator.ShouldAttemptPlayerBagRefresh(t0));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(3001, 5), t0));
        Assert.False(coordinator.IsPlayerBagRefreshPending);

        coordinator.RecordScopeRefreshFailed(InventoryScope.SaddleBag, t0);
        coordinator.RecordScopeRefreshFailed(InventoryScope.PremiumSaddleBag, t0);

        // 背包已完成，但普通鞍囊与高级鞍囊仍保持待重试状态。
        Assert.True(coordinator.IsSaddleBagRefreshPending);
        Assert.True(coordinator.IsPremiumSaddleBagRefreshPending);

        var t1 = t0.AddSeconds(1.1);
        Assert.False(coordinator.ShouldAttemptPlayerBagRefresh(t1));
        Assert.True(coordinator.ShouldAttemptSaddleBagRefresh(t1, isSaddleBagOpen: false));
        Assert.True(coordinator.ShouldAttemptPremiumSaddleBagRefresh(t1, premiumAvailable: true, isSaddleBagOpen: false));

        // 确认停用高级鞍囊后停止轮询，但保留已缓存的高级鞍囊历史记录。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakeTwoPages(3002, 7), t1));
        coordinator.SwitchCharacter("charA", "角色甲", t1.AddSeconds(10));
        Assert.False(coordinator.ShouldAttemptPremiumSaddleBagRefresh(t1.AddSeconds(10), premiumAvailable: false, isSaddleBagOpen: false));
        Assert.False(coordinator.IsPremiumSaddleBagRefreshPending);
        Assert.Contains(coordinator.CurrentSnapshot!.Containers, c => c.Scope == InventoryScope.PremiumSaddleBag && c.Items.Count == 1);
    }

    [Fact]
    public void ActiveRetainerKey_IsUnavailableDuringRetainerSwitch()
    {
        Assert.Equal(InventoryKeys.AnonymizeId(11), InventoryLifecycleCoordinator.ResolveActiveRetainerKey(11, 11));
        Assert.Null(InventoryLifecycleCoordinator.ResolveActiveRetainerKey(11, 0));
        Assert.Null(InventoryLifecycleCoordinator.ResolveActiveRetainerKey(11, 22));
        Assert.Null(InventoryLifecycleCoordinator.ResolveActiveRetainerKey(0, 22));
        Assert.Equal(InventoryKeys.AnonymizeId(22), InventoryLifecycleCoordinator.ResolveActiveRetainerKey(22, 22));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RetainerMutation_EmptyFallbackPreservesPreviousCaptureUntilAllPagesLoad(int expectedCount)
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("charA", "角色甲", now);
        List<ItemStackSnapshot>[] pages = [[new() { ItemId = 4002, Quantity = 12 }], [], [], [], [], [], []];
        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, pages, true, 1, false, true, now, new RetainerEquippedCapture(true, [9901]), out _));
        var revision = coordinator.SnapshotRevision;
        var snapshot = coordinator.CurrentSnapshot!;
        pages[0] = [];

        Assert.False(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, pages, allPagesLoaded: false, expectedCount,
            allowEmptyOverwrite: true, retainerListConfirmed: true, now.AddSeconds(1),
            new RetainerEquippedCapture(true, []), out _));
        Assert.Equal(revision, coordinator.SnapshotRevision);
        Assert.Equal(12, Assert.Single(snapshot.Containers[0].Items).Quantity);
        Assert.Equal([9901u], snapshot.RetainerEquippedByKey["ret1"].ItemIds);

        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, pages, allPagesLoaded: true, expectedCount,
            allowEmptyOverwrite: true, retainerListConfirmed: true, now.AddSeconds(2),
            new RetainerEquippedCapture(true, []), out _));
        Assert.All(snapshot.Containers, page => Assert.Empty(page.Items));
        Assert.Empty(snapshot.RetainerEquippedByKey["ret1"].ItemIds);
    }

    [Fact]
    public void TemporaryReadFailurePreservesHistory_WhileLegitimateEmptyReadClearsContainer()
    {
        var t0 = new DateTime(2026, 12, 29, 4, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        // 写入初始鞍囊和雇员缓存。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, MakeTwoPages(4001, 20), t0));
        var retPages = Enumerable.Range(0, 7)
            .Select(i => i == 0
                ? new List<ItemStackSnapshot> { new() { ItemId = 4002, ItemName = "金矿", Quantity = 12, Slot = 0 } }
                : new List<ItemStackSnapshot>())
            .ToList();
        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, retPages, allPagesLoaded: true, expectedItemCount: 1,
            allowEmptyOverwrite: false, retainerListConfirmed: true, t0,
            new RetainerEquippedCapture(true, [9901]), out _));

        // 鞍囊暂时无法读取（仅 1 页或失败）：必须保留历史记录。
        Assert.False(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [new List<ItemStackSnapshot>()], t0.AddSeconds(5)));
        Assert.Equal(20, coordinator.CurrentSnapshot!.Containers.First(c => c.Scope == InventoryScope.SaddleBag && c.Page == 1).Items[0].Quantity);

        // 雇员在未置位 IsLoaded 的回退模式下读到空仓库：必须拒绝覆盖非空历史缓存。
        var emptyRetPages = Enumerable.Range(0, 7).Select(_ => new List<ItemStackSnapshot>()).ToList();
        Assert.False(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, emptyRetPages, allPagesLoaded: false, expectedItemCount: 0,
            allowEmptyOverwrite: false, retainerListConfirmed: true, t0.AddSeconds(6),
            new RetainerEquippedCapture(false, []), out _));
        Assert.Single(coordinator.CurrentSnapshot.Containers.First(c => c.RetainerKey == "ret1" && c.Page == 1).Items);
        Assert.Equal([9901u], coordinator.CurrentSnapshot.RetainerEquippedByKey["ret1"].ItemIds);

        // 玩家实际清空鞍囊与雇员（全部页面 IsLoaded 且为空）：必须正确更新为空仓库。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], t0.AddSeconds(10)));
        Assert.Empty(coordinator.CurrentSnapshot.Containers.First(c => c.Scope == InventoryScope.SaddleBag && c.Page == 1).Items);

        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, emptyRetPages, allPagesLoaded: true, expectedItemCount: 0,
            allowEmptyOverwrite: true, retainerListConfirmed: true, t0.AddSeconds(10),
            new RetainerEquippedCapture(true, []), out var capturedStacks));
        Assert.Equal(0, capturedStacks);
        Assert.Empty(coordinator.CurrentSnapshot.Containers.First(c => c.RetainerKey == "ret1" && c.Page == 1).Items);
        Assert.Empty(coordinator.CurrentSnapshot.RetainerEquippedByKey["ret1"].ItemIds);
    }

    [Fact]
    public void UnchangedFreshScopeCommit_DoesNotBumpRevisionOrDirtyState()
    {
        var t0 = new DateTime(2026, 12, 29, 5, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(5001, 10), t0));
        Assert.True(coordinator.FlushSaveNow(t0));
        var revAfterFirst = coordinator.SnapshotRevision;

        // 同会话内完全一致的重复读取不得重复递增 Revision 或触发落盘。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(5001, 10), t0.AddSeconds(2), forceTimestampOverride: false));
        Assert.Equal(revAfterFirst, coordinator.SnapshotRevision);
        Assert.False(coordinator.HasUnsavedChanges);
    }

    [Fact]
    public async Task SwitchCharacter_BackfillsLegacyAlwaysCollectableItemsWithoutClearingCache()
    {
        var store = new InventoryCacheStore(this.tempDir);
        const string legacyJson = """
        {
          "Version": 1,
          "Characters": {
            "charA": {
              "CharacterKey": "charA",
              "CharacterName": "角色甲",
              "Containers": [
                {
                  "ContainerKey": "retainer-ret1-page-1",
                  "Scope": 3,
                  "Page": 1,
                  "RetainerKey": "ret1",
                  "RetainerName": "雇员甲",
                  "LastScannedAtUtc": "2026-10-01T00:00:00Z",
                  "Items": [
                    { "ItemId": 8801, "ItemName": "必定收藏品", "Quantity": 1, "IsHq": false, "Slot": 0 },
                    { "ItemId": 8802, "ItemName": "普通矿石", "Quantity": 20, "IsHq": false, "Slot": 1 }
                  ]
                }
              ]
            }
          }
        }
        """;
        await File.WriteAllTextAsync(store.FilePath, legacyJson);

        ItemMetadata Resolve(uint id) => id == 8801
            ? new ItemMetadata(id, "必定收藏品", 0, 0, false, 1, IsAlwaysCollectable: true, CanBeCollectable: true)
            : new ItemMetadata(id, "普通矿石", 0, 10, false, 999);

        var t0 = new DateTime(2026, 12, 29, 6, 0, 0, DateTimeKind.Utc);
        var coordinator = new InventoryLifecycleCoordinator(store, Resolve, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        var page = Assert.Single(coordinator.CurrentSnapshot!.Containers);
        Assert.False(page.HasCollectableMetadata);
        Assert.True(page.Items[0].IsCollectable);
        Assert.False(page.Items[1].IsCollectable);
    }

    [Fact]
    public async Task MutationDuringInFlightSave_SchedulesFollowUpSaveAndPersistsLatestVersion()
    {
        var t0 = new DateTime(2026, 12, 29, 7, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        using var enteredSave = new ManualResetEventSlim(false);
        using var allowFinish = new ManualResetEventSlim(false);
        var hookCount = 0;

        store.BeforePrimaryReplaceHook = () =>
        {
            if (Interlocked.Increment(ref hookCount) == 1)
            {
                enteredSave.Set();
                allowFinish.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(7101, 10), t0));
        Assert.True(coordinator.FlushSaveIfDue(t0.AddSeconds(2)));
        Assert.True(enteredSave.Wait(TimeSpan.FromSeconds(5)));

        // 第一次异步保存仍在进行时，主线程产生新变更。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(7101, 99), t0.AddSeconds(2.5)));
        allowFinish.Set();
        await WaitUntilIdleAsync(coordinator, t0.AddSeconds(3));

        // 第一次保存完成后，必须仍保留第二次变更的待保存状态并触发后续落盘。
        Assert.True(coordinator.HasUnsavedChanges);
        Assert.True(coordinator.FlushSaveIfDue(t0.AddSeconds(5)));
        await WaitUntilIdleAsync(coordinator, t0.AddSeconds(5.1));
        Assert.False(coordinator.HasUnsavedChanges);

        var persisted = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(99, persisted.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public void PruneRemovedRetainers_RemovesDismissedContainersAndEquippedOnly()
    {
        var t0 = new DateTime(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coordinator = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        var pages = Enumerable.Range(0, 7)
            .Select(i => i == 0
                ? new List<ItemStackSnapshot> { new() { ItemId = 7201, ItemName = "铜矿", Quantity = 10, Slot = 0 } }
                : new List<ItemStackSnapshot>())
            .ToList();

        Assert.True(coordinator.TryCommitRetainerCapture(
            "retKeep", "保留雇员", 0, pages, true, 1, false, true, t0, new RetainerEquippedCapture(true, [9001]), out _));
        Assert.True(coordinator.TryCommitRetainerCapture(
            "retDismissed", "已解雇雇员", 1, pages, true, 1, false, true, t0, new RetainerEquippedCapture(true, [9002]), out _));

        Assert.True(coordinator.PruneRemovedRetainers(new HashSet<string>(StringComparer.Ordinal) { "retKeep" }, t0.AddSeconds(5)));
        Assert.DoesNotContain(coordinator.CurrentSnapshot!.Containers, c => c.RetainerKey == "retDismissed");
        Assert.Contains(coordinator.CurrentSnapshot.Containers, c => c.RetainerKey == "retKeep");
        Assert.False(coordinator.CurrentSnapshot.RetainerEquippedByKey.ContainsKey("retDismissed"));
        Assert.True(coordinator.CurrentSnapshot.RetainerEquippedByKey.ContainsKey("retKeep"));
    }

    [Fact]
    public void LoginEmptyPages_PreserveWeaponsUntilConfirmedAndDoNotMaskHistoryInIpc()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        List<ItemStackSnapshot>[] weapons = [
            [new() { ItemId = 10056, Quantity = 1 }], [new() { ItemId = 10061, Quantity = 1 }],
        ];
        Assert.True(coordinator.TryCommitSaddleBagRead(InventoryScope.SaddleBag, weapons, now, 0));
        now = now.AddMinutes(1);
        coordinator.SwitchCharacter("A", "甲", now);
        var revision = coordinator.SnapshotRevision;
        Assert.False(coordinator.TryCommitSaddleBagRead(InventoryScope.SaddleBag, [[], []], now, 0));
        Assert.False(coordinator.ShouldAttemptSaddleBagRefresh(now.AddSeconds(5), false));
        Assert.False(coordinator.CanReuseSaddleBagCache(false));
        Assert.True(coordinator.IsSaddleBagRefreshPending);
        Assert.Equal(revision, coordinator.SnapshotRevision);
        Assert.True(coordinator.CanUseLiveScope(InventoryScope.PlayerBag, false, false));
        Assert.True(coordinator.CanUseLiveScope(InventoryScope.SaddleBag, true, true));
        Assert.False(coordinator.CanUseLiveScope(InventoryScope.SaddleBag, false, false));
        Assert.Equal([1, 1], Query());

        now = now.AddSeconds(6);
        Assert.True(coordinator.ShouldAttemptSaddleBagRefresh(now, true));
        Assert.False(coordinator.TryCommitSaddleBagRead(InventoryScope.SaddleBag, [[], []], now, 1));
        Assert.Equal([1, 1], Query());
        Assert.True(coordinator.TryCommitSaddleBagRead(InventoryScope.SaddleBag, weapons, now.AddMilliseconds(150), 1));
        Assert.True(coordinator.CanReuseSaddleBagCache(false));
        Assert.False(coordinator.CanReuseSaddleBagCache(true));
        Assert.False(coordinator.CanUseLiveScope(InventoryScope.PremiumSaddleBag, false, false));
        coordinator.NotifyScopesChanged(InventoryRefreshScopes.SaddleBag, now.AddSeconds(1));
        Assert.True(coordinator.TryCommitSaddleBagRead(InventoryScope.SaddleBag, [[], []], now.AddSeconds(2), 0));
        Assert.True(coordinator.CanUseLiveScope(InventoryScope.SaddleBag, false, false));
        Assert.All(coordinator.CurrentSnapshot!.Containers, page => Assert.Empty(page.Items));
        Assert.Equal([0, 0], Query());

        int[] Query() => StockMateIpcPlanner.BuildQueryItemsResponse(
            true, false, [10056u, 10061u], coordinator.CurrentSnapshot,
            _ => default(IpcLiveContainerCounts) with { HasLiveSaddleBag = coordinator.CanUseLiveScope(InventoryScope.SaddleBag, false, false) },
            liveContext: new InventoryLiveContext { PremiumSaddleBagAvailable = false }).Items.Select(i => i.SaddleBagNq).ToArray();
    }

    [Fact]
    public void ClosedSaddleBag_RetriesBrieflyAndAcceptsLatePagesWithoutAnInventoryEvent()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        const InventoryScope scope = InventoryScope.SaddleBag;
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [[], []], now, 0));
        Assert.False(coordinator.ShouldAttemptSaddleBagRefresh(now.AddMilliseconds(500), false));
        Assert.True(coordinator.ShouldAttemptSaddleBagRefresh(now.AddSeconds(1), false));
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [[], []], now.AddSeconds(1), 0));
        Assert.True(coordinator.ShouldAttemptSaddleBagRefresh(now.AddSeconds(2), false));
        var revision = coordinator.SnapshotRevision;
        Assert.True(coordinator.TryCommitSaddleBagRead(scope, [[new() { ItemId = 10056, Quantity = 1 }], []], now.AddSeconds(2), 0));
        Assert.True(coordinator.SnapshotRevision > revision);
        Assert.False(coordinator.ShouldAttemptSaddleBagRefresh(now.AddSeconds(3), false));
    }

    [Theory]
    [InlineData(InventoryScope.SaddleBag)]
    [InlineData(InventoryScope.PremiumSaddleBag)]
    public void SplitPages_KeepHistoryUntilTheOtherPageArrives(InventoryScope scope)
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        List<ItemStackSnapshot>[] weapons = [
            [new() { ItemId = 10056, Quantity = 1 }], [new() { ItemId = 10061, Quantity = 1 }],
        ];
        Assert.True(coordinator.TryCommitSaddleBagRead(scope, weapons, now, 0));
        now = now.AddMinutes(1);
        coordinator.SwitchCharacter("A", "甲", now);
        var revision = coordinator.SnapshotRevision;
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [[], []], now, 1));
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [[], []], now.AddMilliseconds(600), 1));
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [weapons[0], []], now.AddMilliseconds(750), 1));
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [weapons[0], []], now.AddMilliseconds(1100), 1));
        Assert.False(coordinator.CanUseLiveScope(scope, true, false));
        Assert.False(coordinator.CanUseLiveScope(scope, false, true));
        Assert.Equal(revision, coordinator.SnapshotRevision);
        Assert.True(coordinator.TryCommitSaddleBagRead(scope, weapons, now.AddMilliseconds(1200), 1));
        Assert.True(coordinator.CanUseLiveScope(scope, true, true));
    }

    [Theory]
    [InlineData(InventoryScope.SaddleBag)]
    [InlineData(InventoryScope.PremiumSaddleBag)]
    public void EmptySaddleBag_RequiresStableOpenWindowAndResetsAcrossCharacters(InventoryScope scope)
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        Assert.False(Read(0, 0));
        Assert.False(Read(100, 1));
        Assert.False(Read(400, 2));
        Assert.False(Read(600, 0));
        Assert.False(Read(900, 2));
        coordinator.SwitchCharacter("B", "乙", now.AddMilliseconds(1000));
        Assert.False(Read(1200, 2));
        Assert.False(coordinator.TryCommitSaddleBagRead(scope, [[]], now.AddMilliseconds(1350), 2));
        Assert.False(Read(1500, 2));
        Assert.False(Read(1650, 2));
        Assert.False(Read(2000, 2));
        Assert.True(Read(2500, 2));
        Assert.True(coordinator.CanUseLiveScope(scope, false, false));
        Assert.True(Read(2700, 0));
        coordinator.LeaveCharacter(now.AddSeconds(3));
        Assert.False(coordinator.CanUseLiveScope(scope, false, false));
        coordinator.SwitchCharacter("B", "乙", now.AddSeconds(4));
        Assert.False(Read(4100, 0));

        bool Read(int ms, nint window) => coordinator.TryCommitSaddleBagRead(scope, [[], []], now.AddMilliseconds(ms), window);
    }

    [Fact]
    public void SaddleCache_RequiresBothPagesAndOnlySubscribedScopes()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        Assert.False(coordinator.HasSaddleBagCache(false));
        Assert.False(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[]], now));
        Assert.False(coordinator.HasSaddleBagCache(false));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], now));
        Assert.True(coordinator.HasSaddleBagCache(false));
        Assert.False(coordinator.HasSaddleBagCache(true));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakeTwoPages(100, 3), now));
        Assert.True(coordinator.HasSaddleBagCache(true));

        coordinator.NotifyScopesChanged(InventoryRefreshScopes.PremiumSaddleBag, now);
        coordinator.RequestImmediateRefresh(now);
        Assert.True(coordinator.HasSaddleBagCache(false));
        Assert.False(coordinator.HasSaddleBagCache(true));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], now));
        Assert.True(coordinator.HasSaddleBagCache(true));
        coordinator.NotifyScopesChanged(InventoryRefreshScopes.SaddleBag, now);
        Assert.False(coordinator.HasSaddleBagCache(false));
    }

    [Fact]
    public void SaddleCache_RestoresOnlyTheCurrentCharactersCompletePagesAfterRestart()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 8), now));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, MakeTwoPages(200, 5), now));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], now));
        coordinator.LeaveCharacter(now.AddSeconds(1));

        var restored = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now.AddMinutes(1));
        restored.SwitchCharacter("B", "乙", now.AddMinutes(1));
        Assert.False(restored.HasSaddleBagCache(false));
        restored.SwitchCharacter("A", "甲", now.AddMinutes(2));
        Assert.True(restored.IsSaddleBagRefreshPending);
        Assert.True(restored.HasSaddleBagCache(true));
        Assert.Equal(8, restored.CurrentSnapshot!.Containers.Count);
        Assert.Equal(13, restored.CurrentSnapshot.Containers.SelectMany(c => c.Items).Sum(i => i.Quantity));
    }

    [Theory]
    [InlineData(false, true, 35, false)]
    [InlineData(true, false, 35, false)]
    [InlineData(true, true, 0, false)]
    [InlineData(true, true, 34, false)]
    [InlineData(true, true, 35, true)]
    public void LocalPage_RequiresLoadedContainerAndCompleteSlotBuffer(
        bool loaded, bool hasBuffer, int slots, bool expected)
    {
        Assert.Equal(expected, InventoryValidityEvaluator.IsLocalPageReady(loaded, hasBuffer, slots));
    }

    [Fact]
    public void LocalRefresh_RequiresAllAvailableScopesAndRejectsChangesDuringCleanup()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        Assert.False(coordinator.IsLocalInventoryCurrent(false, false));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 2), now));
        Assert.True(coordinator.IsLocalInventoryCurrent(false, false));
        Assert.False(coordinator.IsLocalInventoryCurrent(true, false));

        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], now));
        Assert.True(coordinator.IsLocalInventoryCurrent(true, false));
        Assert.False(coordinator.IsLocalInventoryCurrent(true, true));
        Assert.False(coordinator.ShouldAttemptPremiumSaddleBagRefresh(now, null, isSaddleBagOpen: true));
        Assert.True(coordinator.IsPremiumSaddleBagRefreshPending);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], now));
        Assert.True(coordinator.IsLocalInventoryCurrent(true, true));

        var revision = coordinator.SnapshotRevision;
        coordinator.NotifyScopesChanged(InventoryRefreshScopes.PlayerBag | InventoryRefreshScopes.PremiumSaddleBag, now);
        Assert.False(coordinator.IsLocalInventoryCurrent(true, false));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 2), now));
        Assert.Equal(InventoryRefreshScopes.PremiumSaddleBag, coordinator.PendingLocalScopes);
        Assert.True(coordinator.IsLocalInventoryCurrent(true, false));
        Assert.False(coordinator.IsLocalInventoryCurrent(true, true));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], now));
        Assert.Equal(InventoryRefreshScopes.None, coordinator.PendingLocalScopes);
        Assert.True(coordinator.IsLocalInventoryCurrent(true, true));
        Assert.Equal(revision, coordinator.SnapshotRevision);

        coordinator.SwitchCharacter("B", "乙", now.AddMinutes(1));
        Assert.False(coordinator.IsLocalInventoryCurrent(true, true));
        coordinator.SwitchCharacter("A", "甲", now.AddMinutes(2));
        Assert.True(coordinator.HasSaddleBagCache(true));
        Assert.False(coordinator.IsLocalInventoryCurrent(true, true));
    }

    [Fact]
    public void LocalRefresh_QueryItemsSeesOnlyCompletePagesAndClearsLastItemAfterSuccessfulRetry()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 2), now));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, MakeTwoPages(100, 5), now));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakeTwoPages(100, 7), now));
        Assert.True(coordinator.HasSaddleBagCache(true));

        var next = now.AddSeconds(1);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 8), next));
        Assert.False(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[]], next));
        Assert.False(coordinator.IsLocalInventoryCurrent(true, true));
        Assert.Equal(12, Query(premium: true).SaddleBagNq);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], next));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakeTwoPages(100, 3), next));
        Assert.True(coordinator.IsLocalInventoryCurrent(true, true));
        var current = Query(premium: true);
        Assert.Equal(8, current.BagNq);
        Assert.Equal(3, current.SaddleBagNq);
        Assert.Equal(0, Query(premium: false).SaddleBagNq);
        Assert.Equal(0, Query(premium: true, unlocked: false).SaddleBagNq);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], next));
        Assert.Equal(0, Query(premium: true).SaddleBagNq);

        IpcQueryItemEntry Query(bool premium, bool unlocked = true) =>
            Assert.Single(StockMateIpcPlanner.BuildQueryItemsResponse(
                true, false, [100u], coordinator.CurrentSnapshot, _ => default,
                liveContext: new InventoryLiveContext { PremiumSaddleBagAvailable = premium },
                saddleBagUnlocked: unlocked).Items);
    }

    [Theory]
    [InlineData(InventoryScope.SaddleBag)]
    [InlineData(InventoryScope.PremiumSaddleBag)]
    public void Organization_QueryTracksTransitAndRetainerDeposit(InventoryScope source)
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("A", "甲", now);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 3), now));
        Assert.True(coordinator.CommitAtomicPlayerScope(source, MakeTwoPages(100, 15), now));
        List<ItemStackSnapshot>[] pages = [[], [], [], [], [], [], []];
        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, pages, true, 0, true, true, now, null, out _));
        var revision = coordinator.SnapshotRevision;
        Assert.Equal((3, 15, 0), Query());

        var bag = MakeBagPages(100, 3);
        bag[1].Add(new ItemStackSnapshot { ItemId = 100, Quantity = 15, Slot = 2 });
        Assert.True(coordinator.CommitAtomicPlayerScope(source, [[], []], now.AddSeconds(1)));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, bag, now.AddSeconds(1)));
        Assert.True(coordinator.SnapshotRevision > revision);
        Assert.Equal((18, 0, 0), Query());

        revision = coordinator.SnapshotRevision;
        pages[5] = [new ItemStackSnapshot { ItemId = 100, Quantity = 15, Slot = 3 }];
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 3), now.AddSeconds(2)));
        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, pages, true, 0, true, true, now.AddSeconds(2), null, out _));
        Assert.True(coordinator.SnapshotRevision > revision);
        Assert.Equal((3, 0, 15), Query());

        (int, int, int) Query()
        {
            var entry = Assert.Single(StockMateIpcPlanner.BuildQueryItemsResponse(
                true, true, [100u], coordinator.CurrentSnapshot, _ => default,
                liveContext: new InventoryLiveContext { PremiumSaddleBagAvailable = true },
                saddleBagUnlocked: true).Items);
            return (entry.BagNq, entry.SaddleBagNq, entry.RetainerNq);
        }
    }

    private static ItemMetadata DefaultMeta(uint id) => new(id, $"物品{id}", 0, 10, false, 999);

    private static List<List<ItemStackSnapshot>> MakeBagPages(uint itemId, int qty) =>
    [
        [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = qty, Slot = 0 }],
        [],
        [],
        [],
    ];

    private static List<List<ItemStackSnapshot>> MakeTwoPages(uint itemId, int qty) =>
    [
        [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = qty, Slot = 0 }],
        [],
    ];

    private static async Task WaitUntilIdleAsync(InventoryLifecycleCoordinator coordinator, DateTime pollTime)
    {
        for (var i = 0; i < 200 && coordinator.HasPendingSaveTask; i++)
        {
            await Task.Delay(10);
        }

        coordinator.PollPendingSaveCompletion(pollTime);
    }
}
