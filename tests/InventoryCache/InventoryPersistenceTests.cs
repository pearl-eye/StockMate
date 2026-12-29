using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Inventory;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryPersistenceTests : IDisposable
{
    private readonly string tempDir;

    public InventoryPersistenceTests()
    {
        this.tempDir = Path.Combine(Path.GetTempPath(), "StockMate-PersistenceTests-" + Guid.NewGuid().ToString("N"));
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
        }
    }

    [Fact]
    public async Task SingleMutation_DebouncesForOnePointFiveSecondsWithoutBumpingRevisionOnSave()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var writes = 0;
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1001, 15), t0));
        var revAfterCommit = coord.SnapshotRevision;
        Assert.Equal(t0, coord.FirstUnsavedDirtyUtc);
        Assert.Equal(t0, coord.LastDirtyUtc);

        // 尚未满 1.5 秒防抖期：不启动落盘
        Assert.False(coord.FlushSaveIfDue(t0.AddSeconds(1.0)));
        Assert.Equal(0, writes);
        Assert.True(coord.HasUnsavedChanges);

        // 达到 1.5 秒：启动一次异步落盘，且保存本身不得改变 SnapshotRevision
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(1.5)));
        await WaitUntilIdleAsync(coord, t0.AddSeconds(1.6));

        Assert.Equal(1, writes);
        Assert.False(coord.HasUnsavedChanges);
        Assert.Equal(revAfterCommit, coord.SnapshotRevision);
        Assert.Equal(DateTime.MinValue, coord.FirstUnsavedDirtyUtc);

        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(15, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task ShortBurstChanges_MergeIntoSingleWrite()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 5, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var writes = 0;
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        // 2 秒内连续发生 20 次背包变动（间隔 0.1 秒）
        for (var i = 1; i <= 20; i++)
        {
            var t = t0.AddMilliseconds(i * 100);
            Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1002, i), t));
            Assert.False(coord.FlushSaveIfDue(t));
        }

        Assert.Equal(0, writes);

        // 停止操作 1.5 秒后合并为 1 次写入并落盘最新数量 20
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(3.6)));
        await WaitUntilIdleAsync(coord, t0.AddSeconds(3.7));

        Assert.Equal(1, writes);
        Assert.False(coord.HasUnsavedChanges);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(20, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task ContinuousMutations_PersistPeriodicallyAtMaxSaveDelayCeiling()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 10, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var writes = 0;
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        // 持续 36 秒每 0.8 秒改动一次（永不满足 1.5 秒静默窗口），最长等待上限 12 秒应触发周期落盘
        var t = t0;
        for (var step = 1; step <= 45; step++)
        {
            t = t0.AddSeconds(step * 0.8);
            Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1003, step), t));
            if (coord.FlushSaveIfDue(t))
            {
                await WaitUntilIdleAsync(coord, t);
            }
        }

        Assert.InRange(writes, 2, 4);

        // 停止操作后静默 1.5 秒完成最后一次追写
        var finalTime = t.AddSeconds(1.6);
        if (coord.HasUnsavedChanges)
        {
            Assert.True(coord.FlushSaveIfDue(finalTime));
            await WaitUntilIdleAsync(coord, finalTime);
        }

        Assert.False(coord.HasUnsavedChanges);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(45, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public void UnchangedInventoryAndRepeatedSaves_PerformZeroDiskWrites()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 15, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var writes = 0;
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1004, 10), t0));
        Assert.True(coord.FlushSaveNow(t0));
        Assert.Equal(1, writes);
        var rev = coord.SnapshotRevision;

        // 重复提交相同数据与多次重复保存均不得再次写盘或改变版本
        for (var i = 1; i <= 5; i++)
        {
            var t = t0.AddSeconds(i * 5);
            Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1004, 10), t, forceTimestampOverride: false));
            Assert.False(coord.FlushSaveIfDue(t));
            Assert.False(coord.RequestImmediateSave(t));
            Assert.True(coord.FlushSaveNow(t));
        }

        Assert.Equal(1, writes);
        Assert.Equal(rev, coord.SnapshotRevision);
        Assert.False(coord.HasUnsavedChanges);
    }

    [Fact]
    public async Task MutationDuringInFlightSave_PreservesDirtyWindowAndPersistsFollowUpVersion()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 20, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var v1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseV1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callIndex = 0;

        store.BeforeAcquireSaveLockHook = async (_, _) =>
        {
            if (Interlocked.Increment(ref callIndex) == 1)
            {
                v1Entered.TrySetResult();
                await releaseV1.Task.ConfigureAwait(false);
            }
        };

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1005, 11), t0));
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(2)));
        await v1Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 写入期间产生新改动
        var tMut = t0.AddSeconds(2.5);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1005, 77), tMut));

        releaseV1.TrySetResult();
        await WaitUntilIdleAsync(coord, t0.AddSeconds(3.0));

        Assert.True(coord.HasUnsavedChanges);
        Assert.Equal(tMut, coord.FirstUnsavedDirtyUtc);

        // 等待 1.5 秒静默窗口后写入最新版本 77
        Assert.False(coord.FlushSaveIfDue(t0.AddSeconds(3.5)));
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(4.1)));
        await WaitUntilIdleAsync(coord, t0.AddSeconds(4.2));

        Assert.False(coord.HasUnsavedChanges);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(77, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task DelayedOlderAsyncSave_NeverOverwritesNewerImmediateSave()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 25, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var v1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseV1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long v1Version = 0;

        store.BeforeAcquireSaveLockHook = async (version, _) =>
        {
            if (Interlocked.CompareExchange(ref v1Version, version, 0) == 0)
            {
                v1Entered.TrySetResult();
                // 刻意忽略取消令牌，模拟旧异步任务被线程池延迟，在更新版本落盘后才到达存储层
                await releaseV1.Task.ConfigureAwait(false);
            }
        };

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1006, 10), t0));
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(2)));
        await v1Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 主线程产生新版本 999 并执行同步 FlushSaveNow
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1006, 999), t0.AddSeconds(2.5)));
        Assert.True(coord.FlushSaveNow(t0.AddSeconds(2.6)));
        Assert.False(coord.HasUnsavedChanges);
        Assert.Equal(coord.DirtyVersion, store.LastWrittenVersion);

        // 释放被延迟的旧异步任务：版本围栏必须拦截旧写入，磁盘保持 999 且不产生误报失败
        releaseV1.TrySetResult();
        await Task.Delay(50);
        coord.PollPendingSaveCompletion(t0.AddSeconds(3.0));

        Assert.Equal(0, coord.ConsecutiveSaveFailures);
        Assert.False(coord.HasUnsavedChanges);

        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(999, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task FlushSaveNow_WhenInFlightAlreadyHasLatestVersion_AwaitsWithoutDoubleWrite()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 28, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;

        store.BeforeAcquireSaveLockHook = async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
        };
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1006, 55), t0));
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(2)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var flushTask = Task.Run(() => coord.FlushSaveNow(t0.AddSeconds(2.1)));
        release.TrySetResult();
        Assert.True(await flushTask.WaitAsync(TimeSpan.FromSeconds(3)));

        Assert.Equal(1, writes);
        Assert.False(coord.HasUnsavedChanges);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(55, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task RequestImmediateSave_ReusesInFlightLatestVersionAndSupersedesStaleVersionNonBlocking()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 30, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var enteredV1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseV1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var seenV1 = 0;

        store.BeforeAcquireSaveLockHook = async (_, ct) =>
        {
            if (Interlocked.Increment(ref seenV1) == 1)
            {
                enteredV1.TrySetResult();
                await releaseV1.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        };
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1007, 5), t0));

        // 首次非阻塞立即保存启动后台任务
        Assert.True(coord.RequestImmediateSave(t0));
        await enteredV1.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 同一版本再次请求立即保存：复用在途任务，不触发取消也不额外复制
        Assert.True(coord.RequestImmediateSave(t0.AddMilliseconds(50)));
        Assert.False(coord.IsImmediateSaveRequested);

        // 产生新改动后再请求立即保存：取消旧任务并标记立即追写
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1007, 88), t0.AddMilliseconds(100)));
        Assert.True(coord.RequestImmediateSave(t0.AddMilliseconds(100)));
        Assert.True(coord.IsImmediateSaveRequested);

        await WaitUntilIdleAsync(coord, t0.AddMilliseconds(150));
        // 旧任务被取消不计入写入失败，下一帧 FlushSaveIfDue 立刻无需等待 1.5 秒即写入 88
        Assert.Equal(0, coord.ConsecutiveSaveFailures);
        Assert.True(coord.HasUnsavedChanges);
        Assert.True(coord.FlushSaveIfDue(t0.AddMilliseconds(160)));
        await WaitUntilIdleAsync(coord, t0.AddMilliseconds(200));

        Assert.Equal(1, writes);
        Assert.False(coord.HasUnsavedChanges);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(88, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task FileLockAndFailureRecovery_BackoffAndThrottleErrorLogsThenRecover()
    {
        var clock = new DateTime(2026, 12, 29, 10, 35, 0, DateTimeKind.Utc);
        var storeErrors = 0;
        var coordWarnings = 0;
        var attempts = 0;
        var fail = true;

        var store = new InventoryCacheStore(
            this.tempDir,
            logError: (_, _) => Interlocked.Increment(ref storeErrors),
            utcNow: () => clock);
        store.BeforePrimaryReplaceHook = () =>
        {
            Interlocked.Increment(ref attempts);
            if (fail)
            {
                throw new IOException("模拟文件持续占用");
            }
        };

        var coord = new InventoryLifecycleCoordinator(
            store,
            DefaultMeta,
            clock,
            logWarning: _ => Interlocked.Increment(ref coordWarnings));
        coord.SwitchCharacter("charA", "角色甲", clock);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1008, 33), clock));

        // 持续 180 秒每秒轮询一次：按 2/4/8/16/30 秒指数退避重试，且 5 分钟节流窗内只记录 1 次错误与 1 次警告
        for (var sec = 0; sec <= 180; sec++)
        {
            clock = new DateTime(2026, 12, 29, 10, 35, 0, DateTimeKind.Utc).AddSeconds(sec);
            if (coord.FlushSaveIfDue(clock))
            {
                await WaitUntilIdleAsync(coord, clock);
            }
        }

        Assert.True(coord.HasUnsavedChanges);
        Assert.InRange(attempts, 6, 10);
        Assert.Equal(1, storeErrors);
        Assert.Equal(1, coordWarnings);

        // 解除占用后推进到下次重试点，自动恢复落盘并清零失败计数
        fail = false;
        clock = coord.NextSaveRetryUtc.AddSeconds(1);
        Assert.True(coord.FlushSaveIfDue(clock));
        await WaitUntilIdleAsync(coord, clock);

        Assert.False(coord.HasUnsavedChanges);
        Assert.Equal(0, coord.ConsecutiveSaveFailures);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(33, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public void RealOsFileLock_FailsGracefullyAndRecoversAfterRelease()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 38, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1009, 10), t0));
        Assert.True(coord.FlushSaveNow(t0));

        // 独占锁定主缓存文件，验证写入失败保留旧文件与待保存状态
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1009, 44), t0.AddSeconds(2)));
        using (new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(coord.FlushSaveNow(t0.AddSeconds(2)));
            Assert.True(coord.HasUnsavedChanges);
            Assert.Equal(1, coord.ConsecutiveSaveFailures);
        }

        // 解锁后立即恢复保存且无残留临时文件
        Assert.True(coord.FlushSaveNow(t0.AddSeconds(5)));
        Assert.False(coord.HasUnsavedChanges);
        Assert.Equal(0, coord.ConsecutiveSaveFailures);
        Assert.Empty(Directory.GetFiles(this.tempDir, "*.tmp"));

        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(44, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public void FinalCapture_TimeoutBeforeStartMakesLateCallbackHarmless()
    {
        Action? queued = null;
        var captured = false;
        InventoryLifecycleCoordinator.RunFinalCapture(
            () => captured = true,
            action =>
            {
                queued = action;
                return Task.Delay(TimeSpan.FromSeconds(5));
            },
            TimeSpan.Zero);

        Assert.NotNull(queued);
        queued();
        Assert.False(captured);
    }

    [Fact]
    public async Task FinalCapture_TimeoutAfterStartWaitsForCaptureToFinish()
    {
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(5);
        var captured = false;
        var shutdown = Task.Run(() =>
        {
            InventoryLifecycleCoordinator.RunFinalCapture(
                () =>
                {
                    started.Set();
                    Assert.True(finish.Wait(limit));
                    captured = true;
                },
                action =>
                {
                    var task = Task.Run(action);
                    Assert.True(started.Wait(limit));
                    dispatched.SetResult();
                    return task;
                },
                TimeSpan.Zero);
            return captured;
        });

        try
        {
            await dispatched.Task.WaitAsync(limit);
            Assert.NotSame(shutdown, await Task.WhenAny(shutdown, Task.Delay(50)));
        }
        finally
        {
            finish.Set();
        }

        Assert.True(await shutdown.WaitAsync(limit));
    }

    [Fact]
    public void FinalCapture_PropagatesOriginalCaptureError()
    {
        var error = new InvalidOperationException("采集失败");
        var actual = Assert.Throws<InvalidOperationException>(() =>
            InventoryLifecycleCoordinator.RunFinalCapture(
                () => throw error, action => Task.Run(action), TimeSpan.FromSeconds(5)));
        Assert.Same(error, actual);
    }

    [Fact]
    public void PendingDebouncedInventoryChangedOnExit_CapturesLoadedScopesAndPreservesUnloadedOrChangedCharacter()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 40, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(2001, 10), t0));
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.SaddleBag, MakeTwoPages(2002, 20), t0));
        Assert.True(coord.FlushSaveNow(t0));

        // 触发最后一次 InventoryChanged（仍在 0.3 秒防抖期内），随后模拟立即卸载
        var tChange = t0.AddSeconds(5);
        coord.NotifyScopesChanged(InventoryRefreshScopes.PlayerBag | InventoryRefreshScopes.SaddleBag | InventoryRefreshScopes.Retainer, tChange);
        Assert.True(coord.HasPendingContainerCapture);
        Assert.False(coord.ShouldAttemptPlayerBagRefresh(tChange.AddMilliseconds(100)));
        Assert.False(coord.ShouldAttemptRetainerRefresh(tChange.AddMilliseconds(100)));
        Assert.True(coord.ShouldAttemptRetainerRefresh(tChange.AddMilliseconds(160)));

        // 退出时：背包已加载（最新数量 99），鞍囊未加载（读取返回 false 必须保留 20），雇员合法清空（IsLoaded=true）
        var captured = coord.TryCapturePendingBeforeExit(
            canSafelyReadCurrentCharacter: () => true,
            tryCaptureLoadedLocalScope: scope => scope switch
            {
                InventoryScope.PlayerBag => coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(2001, 99), tChange.AddMilliseconds(100)),
                InventoryScope.SaddleBag => false,
                _ => false,
            },
            tryCaptureLoadedActiveRetainer: () => coord.TryCommitRetainerCapture(
                "ret1", "一号雇员", 0, [[], [], [], [], [], [], []],
                allPagesLoaded: true, expectedItemCount: 0, allowEmptyOverwrite: true,
                retainerListConfirmed: true, tChange.AddMilliseconds(100), equippedCapture: null, out _));

        Assert.Equal(2, captured);
        Assert.True(coord.FlushSaveNow(tChange.AddMilliseconds(100)));

        var loaded = new InventoryCacheStore(this.tempDir).Load();
        var charA = loaded.Characters["charA"];
        Assert.Equal(99, charA.Containers.First(c => c.Scope == InventoryScope.PlayerBag && c.Page == 1).Items[0].Quantity);
        Assert.Equal(20, charA.Containers.First(c => c.Scope == InventoryScope.SaddleBag && c.Page == 1).Items[0].Quantity);
        Assert.Equal(7, charA.Containers.Count(c => c.Scope == InventoryScope.Retainer && c.RetainerKey == "ret1"));
        Assert.All(charA.Containers.Where(c => c.Scope == InventoryScope.Retainer), c => Assert.Empty(c.Items));

        // 若退出时角色身份已变化或已登出，必须跳过采集，绝不将新角色数据写入旧角色缓存
        coord.NotifyScopesChanged(InventoryRefreshScopes.PlayerBag, tChange.AddSeconds(1));
        var readCalled = false;
        var skipped = coord.TryCapturePendingBeforeExit(
            canSafelyReadCurrentCharacter: () => false,
            tryCaptureLoadedLocalScope: _ => { readCalled = true; return true; },
            tryCaptureLoadedActiveRetainer: () => { readCalled = true; return true; });

        Assert.Equal(0, skipped);
        Assert.False(readCalled);
    }

    [Fact]
    public async Task MultiCharacterSwitchesWithInFlightAsyncSaves_IsolateDataAndPersistAllCharacters()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 45, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);

        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(3001, 11), t0));

        // 切至角色乙时对角色甲发起非阻塞立即保存，随即修改角色乙
        coord.SwitchCharacter("charB", "角色乙", t0.AddSeconds(1));
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(3002, 22), t0.AddSeconds(1.2)));

        // 再切至角色丙并修改，随后登出同步落盘
        coord.SwitchCharacter("charC", "角色丙", t0.AddSeconds(2));
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(3003, 33), t0.AddSeconds(2.2)));
        coord.LeaveCharacter(t0.AddSeconds(3));
        await WaitUntilIdleAsync(coord, t0.AddSeconds(3.1));

        // 重复登出与重复保存保持幂等
        coord.LeaveCharacter(t0.AddSeconds(4));
        Assert.True(coord.FlushSaveNow(t0.AddSeconds(4)));
        Assert.False(coord.HasUnsavedChanges);

        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(3, loaded.Characters.Count);
        Assert.Equal(3001u, loaded.Characters["charA"].Containers[0].Items[0].ItemId);
        Assert.Equal(11, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
        Assert.Equal(3002u, loaded.Characters["charB"].Containers[0].Items[0].ItemId);
        Assert.Equal(22, loaded.Characters["charB"].Containers[0].Items[0].Quantity);
        Assert.Equal(3003u, loaded.Characters["charC"].Containers[0].Items[0].ItemId);
        Assert.Equal(33, loaded.Characters["charC"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task HighVolumeMutationsAcrossCharacters_BoundWriteCountAndPreserveFinalConsistency()
    {
        var t0 = new DateTime(2026, 12, 29, 11, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var writes = 0;
        store.BeforePrimaryReplaceHook = () => Interlocked.Increment(ref writes);

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        // 60 秒内持续高频发生 200 次改动（每 0.3 秒一次）
        var t = t0;
        for (var i = 1; i <= 200; i++)
        {
            t = t0.AddMilliseconds(i * 300);
            Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(4001, i), t));
            if (coord.FlushSaveIfDue(t))
            {
                await WaitUntilIdleAsync(coord, t);
            }
        }

        // 最终同步保存，验证总写盘次数远低于 200 次且周期落盘已生效
        Assert.True(coord.FlushSaveNow(t.AddSeconds(1)));
        Assert.InRange(writes, 4, 8);
        Assert.False(coord.HasUnsavedChanges);

        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(200, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task LegacyV1CacheAndCorruptPrimary_StillRecoverCleanlyWithStreamingReader()
    {
        var store = new InventoryCacheStore(this.tempDir);
        const string legacyV1 = """
        {
          "Version": 1,
          "Characters": {
            "charLegacy": {
              "CharacterKey": "charLegacy",
              "CharacterName": "老用户",
              "Containers": [
                {
                  "ContainerKey": "player-bag-1",
                  "Scope": 0,
                  "Page": 1,
                  "LastScannedAtUtc": "2026-08-01T00:00:00Z",
                  "Items": [
                    { "ItemId": 9001, "ItemName": "老材料", "Quantity": 64, "IsHq": true, "Slot": 3 }
                  ]
                }
              ]
            }
          }
        }
        """;
        await File.WriteAllTextAsync(store.BackupPath, legacyV1);
        await File.WriteAllTextAsync(store.FilePath, "{broken");

        var loaded = store.Load();
        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, store.LastLoadOutcome);
        var page = Assert.Single(loaded.Characters["charLegacy"].Containers);
        Assert.False(page.HasCollectableMetadata);
        Assert.Equal(64, page.Items[0].Quantity);
        Assert.True(page.Items[0].IsHq);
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
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (coordinator.HasPendingSaveTask)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Pending inventory save task did not complete in time.");
            }

            await Task.Delay(5);
        }

        coordinator.PollPendingSaveCompletion(pollTime);
    }
}
