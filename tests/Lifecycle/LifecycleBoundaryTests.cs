using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.NativeUi;
using StockMate.Presentation;
using StockMate.Ui;
using Xunit;

namespace StockMate.Lifecycle.Tests;

public sealed class LifecycleBoundaryTests
{
    [Fact]
    public async Task UiHost_SynchronousReadyBackendWithConcurrentSwitchesAndStyles_DoesNotDeadlockOrStickActivationTask()
    {
        var configuredEngine = UiRenderEngine.ImGui;
        var configuredStyle = NativeWindowStylePreset.Standard;
        var backend = new SyncReadyNativeBackend();

        await using var host = new StockMateUiHost(
            () => configuredEngine,
            e => configuredEngine = e,
            () => configuredStyle,
            s => configuredStyle = s,
            () => RecipeNoteDockMode.Auto,
            () => { },
            _ => { },
            _ => { },
            _ => { },
            (_, _, _) => new NoOpImGuiSurface(),
            _ => backend,
            TimeSpan.FromSeconds(2));

        // 并发反复切换引擎与原生风格：验证无 stateLock <-> backendControlLock 死锁，且激活任务正常收敛。
        var tasks = new List<Task>();
        for (var i = 0; i < 6; i++)
        {
            var worker = i;
            tasks.Add(Task.Run(() =>
            {
                for (var n = 0; n < 40; n++)
                {
                    host.SwitchAttachedEngine((n + worker) % 2 == 0
                        ? UiRenderEngine.NativeAddonToolkit
                        : UiRenderEngine.ImGui);
                    host.SwitchNativeStyle((NativeWindowStylePreset)(n % 4));
                }
            }));
        }

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

        host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (host.IsNativeInitializing && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.False(host.IsNativeInitializing);
        Assert.Equal(UiRenderEngine.NativeAddonToolkit, host.ActiveAttachedEngine);
        Assert.True(backend.IsActive);

        // 就绪后再次切回再切回原生，应走同步快路径且不再重复 TryInitializeAsync。
        var callsBefore = backend.InitCalls;
        host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        Assert.Equal(callsBefore, backend.InitCalls);
        Assert.True(backend.IsActive);
    }

    [Fact]
    public async Task UiHost_InitializeAsyncExternalCancellation_CancelsNewInitCtsAfterMidStartupToggle()
    {
        var configuredEngine = UiRenderEngine.NativeAddonToolkit;
        var configuredStyle = NativeWindowStylePreset.Standard;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTokenObserved = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attemptNo = 0;

        var backend = new DelegateNativeBackend(async ct =>
        {
            var current = Interlocked.Increment(ref attemptNo);
            if (current == 1)
            {
                firstEntered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    firstCanceled.TrySetResult();
                    throw;
                }
            }
            else
            {
                secondTokenObserved.TrySetResult(ct);
                secondEntered.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }

            return true;
        });

        await using var host = new StockMateUiHost(
            () => configuredEngine,
            e => configuredEngine = e,
            () => configuredStyle,
            s => configuredStyle = s,
            () => RecipeNoteDockMode.Auto,
            () => { },
            _ => { },
            _ => { },
            _ => { },
            (_, _, _) => new NoOpImGuiSurface(),
            _ => backend,
            TimeSpan.FromSeconds(2));

        using var externalCts = new CancellationTokenSource();
        var initTask = host.InitializeAsync(externalCts.Token);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 启动中途快速切回 ImGui 再切回 Native，使宿主创建新的 activeInitCts（cts2）。
        host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        await firstCanceled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 此时取消外部启动令牌：必须取消最新的 cts2，令 InitializeAsync 及时抛出 OperationCanceledException。
        externalCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initTask.WaitAsync(TimeSpan.FromSeconds(3)));
        var secondToken = await secondTokenObserved.Task;
        Assert.True(secondToken.IsCancellationRequested);
    }

    [Fact]
    public async Task NativeUiLifecycleCore_TrackAddonAfterDispose_ImmediatelyDisposesLateAddon()
    {
        var platform = new SimpleNativePlatform();
        var core = new NativeUiLifecycleCore(platform, _ => { }, _ => { }, _ => { }, (_, _) => { });
        Assert.True(await core.TryInitializeAsync(CancellationToken.None));
        await core.DisposeAsync();

        var disposedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateAddon = new TrackingAddon(onDispose: () => disposedTcs.TrySetResult());
        core.TrackAddon(lateAddon);

        await disposedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, lateAddon.DisposeCount);
    }

    [Fact]
    public async Task NativeUiLifecycleCore_CloseForRebuildAbsorbsNonCancelExceptionAndStillClosesSibling()
    {
        var platform = new SimpleNativePlatform();
        var warnings = new ConcurrentQueue<string>();
        await using var core = new NativeUiLifecycleCore(platform, _ => { }, warnings.Enqueue, _ => { }, (_, _) => { });
        Assert.True(await core.TryInitializeAsync(CancellationToken.None));

        var badAddon = new TrackingAddon(throwOnDispose: new InvalidOperationException("addon close boom"));
        var goodAddon = new TrackingAddon();
        core.TrackAddon(badAddon);
        core.TrackAddon(goodAddon);

        // 非取消异常不得中断风格重建，另一个健康窗体必须继续关闭且两项都从跟踪表移除。
        await core.CloseForRebuildAsync(CancellationToken.None, badAddon, goodAddon).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, badAddon.DisposeCount);
        Assert.Equal(1, goodAddon.DisposeCount);
        Assert.NotEmpty(warnings);

        // 卸载时不会对已移除的窗体再次调用 DisposeAsync。
        await core.DisposeAsync();
        Assert.Equal(1, badAddon.DisposeCount);
        Assert.Equal(1, goodAddon.DisposeCount);
    }

    private sealed class NoOpImGuiSurface : IImGuiUiSurface
    {
        public void ToggleMainWindow() { }
        public void OpenMainWindow(NavPage? page = null) { }
        public void OpenItemUsageModal(uint itemId) { }
        public void LocateItemInPlayerBag(uint itemId) { }
        public void OpenOrganizationBagReturn() { }
        public void Draw(bool suppressBellQuickBar, bool suppressRecipeNoteOverlay) { }
        public void Dispose() { }
    }

    private sealed class SyncReadyNativeBackend : INativeUiBackend
    {
        private int initCalls;
        public int InitCalls => Volatile.Read(ref this.initCalls);
        public bool IsReady { get; private set; }
        public bool IsActive { get; private set; }
        public bool IsBellQuickBarVisible => this.IsReady && this.IsActive;
        public bool IsRecipeNoteVisible => this.IsReady && this.IsActive;
        public string? FailureReason => null;

        public Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref this.initCalls);
            this.IsReady = true;
            return Task.FromResult(true);
        }

        public void SetActive(bool active) => this.IsActive = active;
        public void ApplyStylePreset(NativeWindowStylePreset preset) { }
        public ValueTask DisposeAsync()
        {
            this.IsReady = false;
            this.IsActive = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class DelegateNativeBackend(Func<CancellationToken, Task<bool>> onInit) : INativeUiBackend
    {
        public bool IsReady { get; private set; }
        public bool IsBellQuickBarVisible => false;
        public bool IsRecipeNoteVisible => false;
        public string? FailureReason => null;

        public async Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
        {
            var ok = await onInit(cancellationToken).ConfigureAwait(false);
            this.IsReady = ok;
            return ok;
        }

        public void SetActive(bool active) { }
        public void ApplyStylePreset(NativeWindowStylePreset preset) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TrackingAddon(Exception? throwOnDispose = null, Action? onDispose = null) : IAsyncDisposable
    {
        private int disposeCount;
        public int DisposeCount => Volatile.Read(ref this.disposeCount);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref this.disposeCount);
            onDispose?.Invoke();
            if (throwOnDispose is not null)
            {
                return ValueTask.FromException(throwOnDispose);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class SimpleNativePlatform : INativeUiPlatformAdapter
    {
        public bool IsFrameworkUnloading => false;
        public Task<IReadOnlyList<string>> InitExpansionAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
        public void UninitExpansion() { }
        public Task InitToolkitAsync(CancellationToken ct) => Task.CompletedTask;
        public Task DisposeToolkitAsync() => Task.CompletedTask;
        public void SubscribeFrameworkUpdate(Action callback) { }
        public void UnsubscribeFrameworkUpdate(Action callback) { }
        public Task RunOnMainThreadAsync(Action action, CancellationToken ct)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
