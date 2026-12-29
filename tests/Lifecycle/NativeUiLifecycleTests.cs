using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.NativeUi;
using Xunit;

namespace StockMate.Lifecycle.Tests;

public sealed class NativeUiLifecycleTests
{
    [Fact]
    public async Task CancellingStyleChangeKeepsOnlyUnfinishedWindowsForShutdown()
    {
        var platform = new FakeNativePlatform();
        var core = CreateCore(platform);
        Assert.True(await core.TryInitializeAsync(default));
        var bell = new FakeTrackedAddon { HangOnDispose = true };
        var recipe = new FakeTrackedAddon();
        core.TrackAddon(bell);
        core.TrackAddon(recipe);

        using var cancellation = new CancellationTokenSource();
        var closing = core.CloseForRebuildAsync(cancellation.Token, bell, recipe);
        Assert.Equal(1, bell.DisposeCount);
        Assert.Equal(1, recipe.DisposeCount);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closing.WaitAsync(TimeSpan.FromSeconds(2)));

        bell.HangOnDispose = false;
        await core.DisposeAsync();
        Assert.Equal(2, bell.DisposeCount);
        Assert.Equal(1, recipe.DisposeCount);
        Assert.Equal(0, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task ConcurrentInitializeCallsOnlyInitializeUnderlyingPlatformOnce()
    {
        var platform = new FakeNativePlatform();
        var expansionGate = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        platform.InitExpansionHandler = _ => expansionGate.Task;

        await using var core = CreateCore(platform);

        var t1 = core.TryInitializeAsync(CancellationToken.None);
        var t2 = core.TryInitializeAsync(CancellationToken.None);

        expansionGate.SetResult([]);
        var results = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(3));

        Assert.All(results, Assert.True);
        Assert.True(core.IsReady);
        Assert.Equal(1, platform.ExpansionInitCount);
        Assert.Equal(1, platform.ToolkitInitCount);
        Assert.Equal(1, platform.SubscribeCount);
        Assert.Equal(1, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task CriticalSignatureFailureRollsBackExpansionAndAllowsLaterRetry()
    {
        var platform = new FakeNativePlatform();
        var attempt = 0;
        platform.InitExpansionHandler = _ =>
        {
            var n = Interlocked.Increment(ref attempt);
            return Task.FromResult<IReadOnlyList<string>>(
                n == 1
                    ? ["FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitBase.Show"]
                    : []);
        };

        await using var core = CreateCore(platform);

        var first = await core.TryInitializeAsync(CancellationToken.None);
        Assert.False(first);
        Assert.False(core.IsReady);
        Assert.Contains("关键原生 GUI 签名", core.FailureReason);
        Assert.Equal(1, platform.ExpansionInitCount);
        Assert.Equal(1, platform.ExpansionUninitCount);
        Assert.Equal(0, platform.ToolkitInitCount);
        Assert.Equal(0, platform.ActiveSubscriptions);

        // 修复后重试应成功
        var second = await core.TryInitializeAsync(CancellationToken.None);
        Assert.True(second);
        Assert.True(core.IsReady);
        Assert.Equal(2, platform.ExpansionInitCount);
        Assert.Equal(1, platform.ToolkitInitCount);
        Assert.Equal(1, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task ToolkitInitFailureCleansUpBothToolkitAndExpansion()
    {
        var platform = new FakeNativePlatform
        {
            InitToolkitHandler = _ => throw new InvalidOperationException("toolkit boom"),
        };

        await using var core = CreateCore(platform);

        var ok = await core.TryInitializeAsync(CancellationToken.None);
        Assert.False(ok);
        Assert.False(core.IsReady);
        Assert.Equal(1, platform.ExpansionInitCount);
        Assert.Equal(1, platform.ExpansionUninitCount);
        Assert.Equal(1, platform.ToolkitInitCount);
        Assert.Equal(1, platform.ToolkitDisposeCount);
        Assert.Equal(0, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task TimedOutToolkitRollbackBlocksRetryUntilOldCleanupFinishes()
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var platform = new FakeNativePlatform
        {
            InitToolkitHandler = _ => throw new InvalidOperationException("toolkit boom"),
            ToolkitDisposeTask = cleanup.Task,
        };
        await using var core = CreateCore(platform, liveTimeout: TimeSpan.FromMilliseconds(40));

        Assert.False(await core.TryInitializeAsync(default).WaitAsync(TimeSpan.FromSeconds(2)));
        platform.InitToolkitHandler = null;
        Assert.False(await core.TryInitializeAsync(default).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(core.IsReady);
        Assert.Equal(1, platform.ExpansionInitCount);
        Assert.Equal(0, platform.ExpansionUninitCount);
        Assert.Equal(1, platform.ToolkitInitCount);
        Assert.Equal(1, platform.ToolkitDisposeCount);

        cleanup.SetResult();
        Assert.True(await core.TryInitializeAsync(default));
        Assert.Equal(1, platform.ExpansionUninitCount);
        Assert.Equal(2, platform.ExpansionInitCount);
        Assert.Equal(2, platform.ToolkitInitCount);
        Assert.Equal(1, platform.ToolkitDisposeCount);
        Assert.Equal(1, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task UnloadReusesPendingToolkitRollbackWithoutWaitingForever()
    {
        var platform = new FakeNativePlatform { ToolkitDisposeTask = new TaskCompletionSource().Task };
        var core = CreateCore(platform, TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(40));
        Assert.True(await core.TryInitializeAsync(default));
        await core.ResetAfterFailureAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, platform.ExpansionUninitCount);

        platform.IsFrameworkUnloading = true;
        await core.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(core.IsDisposed);
        Assert.Equal(1, platform.ToolkitDisposeCount);
        Assert.Equal(1, platform.ExpansionUninitCount);
        Assert.Equal(0, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task ResetAfterAddonCreationFailureRollsBackAddonsUpdateHookToolkitAndExpansion()
    {
        var platform = new FakeNativePlatform();
        await using var core = CreateCore(platform);

        Assert.True(await core.TryInitializeAsync(CancellationToken.None));
        var partialAddon = new FakeTrackedAddon();
        core.TrackAddon(partialAddon);

        // 模拟第二个原生窗体创建失败，调用 ResetAfterFailureAsync 完整回滚
        await core.ResetAfterFailureAsync("创建窗体失败");

        Assert.False(core.IsReady);
        Assert.False(core.IsDisposed);
        Assert.Equal("创建窗体失败", core.FailureReason);
        Assert.Equal(1, partialAddon.DisposeCount);
        Assert.Equal(0, platform.ActiveSubscriptions);
        Assert.Equal(1, platform.ToolkitDisposeCount);
        Assert.Equal(1, platform.ExpansionUninitCount);

        // 回滚后仍允许重新初始化
        Assert.True(await core.TryInitializeAsync(CancellationToken.None));
        Assert.True(core.IsReady);
        Assert.Equal(1, platform.ActiveSubscriptions);
    }

    [Fact]
    public async Task DisposeContinuesWhenOneAddonThrowsAndIsIdempotentUnderConcurrency()
    {
        var platform = new FakeNativePlatform();
        var core = CreateCore(platform);
        Assert.True(await core.TryInitializeAsync(CancellationToken.None));

        var throwingAddon = new FakeTrackedAddon { ThrowOnDispose = new InvalidOperationException("addon 1 fail") };
        var healthyAddon = new FakeTrackedAddon();
        core.TrackAddon(throwingAddon);
        core.TrackAddon(healthyAddon);

        var d1 = core.DisposeAsync().AsTask();
        var d2 = core.DisposeAsync().AsTask();
        await Task.WhenAll(d1, d2).WaitAsync(TimeSpan.FromSeconds(3));

        Assert.True(core.IsDisposed);
        Assert.False(core.IsReady);
        Assert.Equal(1, throwingAddon.DisposeCount);
        Assert.Equal(1, healthyAddon.DisposeCount);
        Assert.Equal(1, platform.ToolkitDisposeCount);
        Assert.Equal(1, platform.ExpansionUninitCount);
        Assert.Equal(0, platform.ActiveSubscriptions);

        // 卸载后不再接受新的延迟回调
        var deferredRan = false;
        core.EnqueueDeferred(() => deferredRan = true);
        platform.TickFrameworkUpdate();
        Assert.False(deferredRan);
    }

    [Fact]
    public async Task DisposeFinishesWithinBoundedTimeoutWhenFrameworkStopsUpdating()
    {
        var platform = new FakeNativePlatform();
        var core = CreateCore(
            platform,
            liveTimeout: TimeSpan.FromMilliseconds(120),
            unloadingTimeout: TimeSpan.FromMilliseconds(60));

        Assert.True(await core.TryInitializeAsync(CancellationToken.None));
        var hungAddon = new FakeTrackedAddon { HangOnDispose = true };
        core.TrackAddon(hungAddon);

        // 模拟游戏退出：Framework 停止更新且 RunOnMainThread 永不返回
        platform.IsFrameworkUnloading = true;
        platform.HangMainThreadRuns = true;
        platform.ToolkitDisposeTask = new TaskCompletionSource().Task;

        await core.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(core.IsDisposed);
        Assert.Equal(0, platform.ActiveSubscriptions);
        Assert.Equal(1, platform.ExpansionUninitCount);
    }

    [Fact]
    public async Task CancellationDuringToolkitInitRollsBackPartialStateAndAllowsSubsequentInit()
    {
        var platform = new FakeNativePlatform();
        var enteredToolkit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempt = 0;
        platform.InitToolkitHandler = async ct =>
        {
            if (Interlocked.Increment(ref attempt) == 1)
            {
                enteredToolkit.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
        };

        await using var core = CreateCore(platform);
        using var cts = new CancellationTokenSource();

        var initTask = core.TryInitializeAsync(cts.Token);
        await enteredToolkit.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initTask);
        Assert.False(core.IsReady);
        Assert.Equal(1, platform.ToolkitDisposeCount);
        Assert.Equal(1, platform.ExpansionUninitCount);
        Assert.Equal(0, platform.ActiveSubscriptions);

        // 取消回滚后再次初始化可正常成功
        Assert.True(await core.TryInitializeAsync(CancellationToken.None));
        Assert.True(core.IsReady);
        Assert.Equal(1, platform.ActiveSubscriptions);
    }

    private static NativeUiLifecycleCore CreateCore(
        FakeNativePlatform platform,
        TimeSpan? liveTimeout = null,
        TimeSpan? unloadingTimeout = null) => new(
        platform,
        _ => { },
        _ => { },
        _ => { },
        (_, _) => { },
        liveTimeout,
        unloadingTimeout);

    private sealed class FakeTrackedAddon : IAsyncDisposable
    {
        private int disposeCount;
        public int DisposeCount => Volatile.Read(ref this.disposeCount);
        public Exception? ThrowOnDispose { get; set; }
        public bool HangOnDispose { get; set; }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref this.disposeCount);
            if (this.ThrowOnDispose is not null)
            {
                throw this.ThrowOnDispose;
            }

            if (this.HangOnDispose)
            {
                return new ValueTask(new TaskCompletionSource().Task);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeNativePlatform : INativeUiPlatformAdapter
    {
        private readonly ConcurrentDictionary<Action, byte> subscribers = new();
        private int expansionInitCount;
        private int expansionUninitCount;
        private int toolkitInitCount;
        private int toolkitDisposeCount;
        private int subscribeCount;

        public bool IsFrameworkUnloading { get; set; }
        public bool HangMainThreadRuns { get; set; }
        public Task ToolkitDisposeTask { get; set; } = Task.CompletedTask;

        public Func<CancellationToken, Task<IReadOnlyList<string>>>? InitExpansionHandler { get; set; }
        public Func<CancellationToken, Task>? InitToolkitHandler { get; set; }

        public int ExpansionInitCount => Volatile.Read(ref this.expansionInitCount);
        public int ExpansionUninitCount => Volatile.Read(ref this.expansionUninitCount);
        public int ToolkitInitCount => Volatile.Read(ref this.toolkitInitCount);
        public int ToolkitDisposeCount => Volatile.Read(ref this.toolkitDisposeCount);
        public int SubscribeCount => Volatile.Read(ref this.subscribeCount);
        public int ActiveSubscriptions => this.subscribers.Count;

        public Task<IReadOnlyList<string>> InitExpansionAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref this.expansionInitCount);
            return this.InitExpansionHandler is not null
                ? this.InitExpansionHandler(cancellationToken)
                : Task.FromResult<IReadOnlyList<string>>([]);
        }

        public void UninitExpansion() => Interlocked.Increment(ref this.expansionUninitCount);

        public Task InitToolkitAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref this.toolkitInitCount);
            return this.InitToolkitHandler is not null
                ? this.InitToolkitHandler(cancellationToken)
                : Task.CompletedTask;
        }

        public Task DisposeToolkitAsync()
        {
            Interlocked.Increment(ref this.toolkitDisposeCount);
            return this.ToolkitDisposeTask;
        }

        public void SubscribeFrameworkUpdate(Action callback)
        {
            Interlocked.Increment(ref this.subscribeCount);
            this.subscribers[callback] = 0;
        }

        public void UnsubscribeFrameworkUpdate(Action callback)
            => this.subscribers.TryRemove(callback, out _);

        public Task RunOnMainThreadAsync(Action action, CancellationToken cancellationToken)
        {
            if (this.HangMainThreadRuns)
            {
                return new TaskCompletionSource().Task;
            }

            cancellationToken.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }

        public void TickFrameworkUpdate()
        {
            foreach (var callback in this.subscribers.Keys)
            {
                callback();
            }
        }
    }
}
