using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Ui;
using Xunit;

namespace StockMate.Lifecycle.Tests;

public sealed class StockMateUiHostTests
{
    [Fact]
    public async Task DefaultImGuiStartupDoesNotCreateOrInitializeNativeBackend()
    {
        var harness = new UiHostHarness(UiRenderEngine.ImGui);

        await harness.Host.InitializeAsync(CancellationToken.None);

        Assert.Equal(0, harness.BackendCreateCount);
        Assert.Equal(UiRenderEngine.ImGui, harness.Host.ActiveAttachedEngine);
        Assert.False(harness.Host.IsNativeBackendReady);
        Assert.False(harness.Host.IsNativeFallbackActive);
        Assert.Empty(harness.Notifications);

        harness.Host.DrawImGuiFrame();
        Assert.Equal((false, false), harness.Surface.LastSuppress);

        await harness.Host.DisposeAsync();
        Assert.Equal(1, harness.Surface.DisposeCount);
    }

    [Fact]
    public async Task DefaultNativeStartupInitializesOnceAndSuppressesImGuiOverlays()
    {
        var harness = new UiHostHarness(UiRenderEngine.NativeAddonToolkit, NativeWindowStylePreset.Island);
        var attempt = harness.Backend.EnqueueAttempt();

        var initTask = harness.Host.InitializeAsync(CancellationToken.None);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(harness.Host.IsNativeInitializing);

        attempt.CompleteSuccess();
        await initTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, harness.BackendCreateCount);
        Assert.Equal(1, harness.Backend.InitCallCount);
        Assert.Equal(UiRenderEngine.NativeAddonToolkit, harness.Host.ActiveAttachedEngine);
        Assert.True(harness.Host.IsNativeBackendReady);
        Assert.False(harness.Host.IsNativeInitializing);
        Assert.False(harness.Host.IsNativeFallbackActive);
        Assert.True(harness.Backend.IsActive);
        Assert.Equal(NativeWindowStylePreset.Island, harness.Backend.LastStyle);

        harness.Host.DrawImGuiFrame();
        Assert.Equal((true, true), harness.Surface.LastSuppress);

        await harness.Host.DisposeAsync();
        Assert.Equal(1, harness.Backend.DisposeCount);
        Assert.Equal(1, harness.Surface.DisposeCount);
    }

    [Fact]
    public async Task NativeInitFailureFallsBackToImGuiPreservesPreferenceAndSupportsRetry()
    {
        var harness = new UiHostHarness(UiRenderEngine.NativeAddonToolkit);
        var first = harness.Backend.EnqueueAttempt();
        var initTask = harness.Host.InitializeAsync(CancellationToken.None);
        await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        first.CompleteFailure("关键原生签名未解析");
        await initTask.WaitAsync(TimeSpan.FromSeconds(3));

        // 回退到经典界面，但不覆写玩家保存的原生引擎偏好
        Assert.Equal(UiRenderEngine.NativeAddonToolkit, harness.ConfiguredEngine);
        Assert.Equal(UiRenderEngine.ImGui, harness.Host.ActiveAttachedEngine);
        Assert.True(harness.Host.IsNativeFallbackActive);
        Assert.Equal("关键原生签名未解析", harness.Host.NativeFallbackReason);
        Assert.Single(harness.Notifications);

        harness.Host.DrawImGuiFrame();
        Assert.Equal((false, false), harness.Surface.LastSuppress);

        // 玩家手动重试启用原生界面并成功
        var second = harness.Backend.EnqueueAttempt();
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        second.CompleteSuccess();
        await WaitUntilAsync(() => harness.Host.ActiveAttachedEngine == UiRenderEngine.NativeAddonToolkit && !harness.Host.IsNativeInitializing);

        Assert.Equal(2, harness.Backend.InitCallCount);
        Assert.False(harness.Host.IsNativeFallbackActive);
        Assert.Null(harness.Host.NativeFallbackReason);
        Assert.True(harness.Backend.IsActive);

        await harness.Host.DisposeAsync();
    }

    [Fact]
    public async Task SwitchingBackToImGuiDuringNativeInitCancelsAndBlocksStaleActivation()
    {
        var harness = new UiHostHarness(UiRenderEngine.ImGui);
        var attempt = harness.Backend.EnqueueAttempt(ignoreCancellation: true);

        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 初始化尚未完成时，玩家切回经典界面
        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        Assert.True(attempt.ObservedToken.IsCancellationRequested);
        Assert.Equal(UiRenderEngine.ImGui, harness.Host.ActiveAttachedEngine);
        Assert.False(harness.Host.IsNativeFallbackActive);

        // 模拟旧异步任务忽略取消并晚到返回成功：绝不允许重新激活原生窗口或覆盖最新选择
        attempt.CompleteSuccess();
        await WaitUntilAsync(() => !harness.Host.IsNativeInitializing && harness.Backend.SetActiveHistory.Contains(false));

        Assert.Equal(UiRenderEngine.ImGui, harness.ConfiguredEngine);
        Assert.Equal(UiRenderEngine.ImGui, harness.Host.ActiveAttachedEngine);
        Assert.False(harness.Backend.IsActive);
        Assert.False(harness.Host.IsNativeFallbackActive);
        Assert.Empty(harness.Notifications);

        await harness.Host.DisposeAsync();
    }

    [Fact]
    public async Task StaleInitFailureAfterSwitchingToImGuiDoesNotNotifyOrSetFallback()
    {
        var harness = new UiHostHarness(UiRenderEngine.ImGui);
        var attempt = harness.Backend.EnqueueAttempt(ignoreCancellation: true);

        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        attempt.CompleteException(new InvalidOperationException("底层初始化异常"));

        await WaitUntilAsync(() => !harness.Host.IsNativeInitializing);
        Assert.Equal(UiRenderEngine.ImGui, harness.Host.ActiveAttachedEngine);
        Assert.False(harness.Host.IsNativeFallbackActive);
        Assert.Empty(harness.Notifications);

        await harness.Host.DisposeAsync();
    }

    [Fact]
    public async Task RapidToggleSequenceSerializesBackendInitAndHonorsLastSelection()
    {
        var harness = new UiHostHarness(UiRenderEngine.ImGui);
        var first = harness.Backend.EnqueueAttempt(ignoreCancellation: false);
        var second = harness.Backend.EnqueueAttempt(ignoreCancellation: false);

        // 经典 -> 原生(启动 first) -> 经典(取消 first) -> 原生(排队 second) -> 切风格
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        harness.Host.SwitchNativeStyle(NativeWindowStylePreset.BlueMage);

        // 释放 first 触发取消退出，循环应自动启动 second，绝不并发执行两次底层初始化
        first.ReleaseCancellation();
        await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, harness.Backend.MaxConcurrentInitCalls);

        second.CompleteSuccess();
        await WaitUntilAsync(() => harness.Host.ActiveAttachedEngine == UiRenderEngine.NativeAddonToolkit && !harness.Host.IsNativeInitializing);

        Assert.Equal(2, harness.Backend.InitCallCount);
        Assert.Equal(1, harness.Backend.MaxConcurrentInitCalls);
        Assert.True(harness.Backend.IsActive);
        Assert.Equal(NativeWindowStylePreset.BlueMage, harness.Backend.LastStyle);
        Assert.Empty(harness.Notifications);

        // 已就绪后快速来回切换不再重复调用 TryInitializeAsync
        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        Assert.Equal(2, harness.Backend.InitCallCount);
        Assert.Equal(UiRenderEngine.ImGui, harness.Host.ActiveAttachedEngine);
        Assert.False(harness.Backend.IsActive);

        await harness.Host.DisposeAsync();
    }

    [Fact]
    public async Task MultipleConcurrentNativeInitRequestsDeduplicateToSingleBackendInit()
    {
        var harness = new UiHostHarness(UiRenderEngine.NativeAddonToolkit);
        var attempt = harness.Backend.EnqueueAttempt();

        var loadTask = harness.Host.InitializeAsync(CancellationToken.None);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 初始化期间再触发多次切到原生请求
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);

        attempt.CompleteSuccess();
        await loadTask.WaitAsync(TimeSpan.FromSeconds(3));
        await WaitUntilAsync(() => !harness.Host.IsNativeInitializing);

        Assert.Equal(1, harness.Backend.InitCallCount);
        Assert.Equal(1, harness.Backend.MaxConcurrentInitCalls);
        Assert.Equal(UiRenderEngine.NativeAddonToolkit, harness.Host.ActiveAttachedEngine);
        Assert.True(harness.Backend.IsActive);

        await harness.Host.DisposeAsync();
    }

    [Fact]
    public async Task DisposeDuringInFlightInitCancelsWaitsThenDisposesBackendAndImGuiSurface()
    {
        var harness = new UiHostHarness(UiRenderEngine.NativeAddonToolkit);
        var attempt = harness.Backend.EnqueueAttempt(ignoreCancellation: false);

        var initTask = harness.Host.InitializeAsync(CancellationToken.None);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var disposeTask1 = harness.Host.DisposeAsync().AsTask();
        var disposeTask2 = harness.Host.DisposeAsync().AsTask();

        // 卸载应取消在途初始化，且在初始化退出前尚未调用 backend.DisposeAsync
        Assert.True(attempt.ObservedToken.IsCancellationRequested);
        Assert.Equal(0, harness.Backend.DisposeCount);

        attempt.ReleaseCancellation();
        await Task.WhenAll(disposeTask1, disposeTask2).WaitAsync(TimeSpan.FromSeconds(3));
        await initTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, harness.Backend.DisposeCount);
        Assert.Equal(1, harness.Surface.DisposeCount);
        Assert.False(harness.Backend.IsActive);
        Assert.Empty(harness.Notifications);

        // 卸载后所有交互调用均为空操作，不得重新激活窗口或触发绘制
        var drawsBefore = harness.Surface.DrawCount;
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        harness.Host.SwitchNativeStyle(NativeWindowStylePreset.CosmicExploration);
        harness.Host.DrawImGuiFrame();
        harness.Host.OpenMainWindow();
        Assert.Equal(drawsBefore, harness.Surface.DrawCount);
        Assert.Equal(1, harness.Backend.InitCallCount);
        Assert.False(harness.Backend.IsActive);
    }

    [Fact]
    public async Task BackendDisposeExceptionStillDisposesImGuiSurface()
    {
        var harness = new UiHostHarness(UiRenderEngine.NativeAddonToolkit);
        harness.Backend.ThrowOnDispose = new InvalidOperationException("simulated backend dispose failure");
        var attempt = harness.Backend.EnqueueAttempt();

        var initTask = harness.Host.InitializeAsync(CancellationToken.None);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        attempt.CompleteSuccess();
        await initTask.WaitAsync(TimeSpan.FromSeconds(3));

        await harness.Host.DisposeAsync();

        Assert.Equal(1, harness.Backend.DisposeCount);
        Assert.Equal(1, harness.Surface.DisposeCount);
        Assert.NotEmpty(harness.Warnings);
    }

    [Fact]
    public async Task StaleInitFailureBeforeNewerNativeRequestRetriesCleanlyWithoutSpuriousNotice()
    {
        var harness = new UiHostHarness(UiRenderEngine.ImGui);
        var first = harness.Backend.EnqueueAttempt(ignoreCancellation: true);
        var second = harness.Backend.EnqueueAttempt();

        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
        await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        harness.Host.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);

        // 旧任务未响应取消且返回失败：不应弹出降级提示，应自动进入最新一轮并成功激活
        first.CompleteFailure("旧请求临时失败");
        await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        second.CompleteSuccess();

        await WaitUntilAsync(() => harness.Host.ActiveAttachedEngine == UiRenderEngine.NativeAddonToolkit && !harness.Host.IsNativeInitializing);

        Assert.Equal(2, harness.Backend.InitCallCount);
        Assert.False(harness.Host.IsNativeFallbackActive);
        Assert.True(harness.Backend.IsActive);
        Assert.Empty(harness.Notifications);

        await harness.Host.DisposeAsync();
    }

    [Fact]
    public async Task DrawImGuiFrameRespectsFreeDockModeAndNativeClosingTransition()
    {
        var harness = new UiHostHarness(UiRenderEngine.NativeAddonToolkit);
        harness.DockMode = RecipeNoteDockMode.Free;
        var attempt = harness.Backend.EnqueueAttempt();

        var initTask = harness.Host.InitializeAsync(CancellationToken.None);
        await attempt.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        attempt.CompleteSuccess();
        await initTask.WaitAsync(TimeSpan.FromSeconds(3));

        // 自由拖动模式仅隐藏传唤铃快捷栏的 ImGui，保留制作笔记的 ImGui 浮窗
        harness.Backend.ForceRecipeVisible = false;
        harness.Host.DrawImGuiFrame();
        Assert.Equal((true, false), harness.Surface.LastSuppress);

        // 切回经典界面时若原生窗口仍在关闭过渡帧，继续屏蔽 ImGui 直到原生窗口关闭
        harness.Backend.ForceBellVisibleWhileInactive = true;
        harness.Host.SwitchAttachedEngine(UiRenderEngine.ImGui);
        harness.Host.DrawImGuiFrame();
        Assert.Equal((true, false), harness.Surface.LastSuppress);

        harness.Backend.ForceBellVisibleWhileInactive = false;
        harness.Host.DrawImGuiFrame();
        Assert.Equal((false, false), harness.Surface.LastSuppress);

        await harness.Host.DisposeAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Expected UI host state transition was not reached.");
            }

            await Task.Delay(5);
        }
    }

    private sealed class UiHostHarness
    {
        public UiHostHarness(
            UiRenderEngine initialEngine,
            NativeWindowStylePreset initialStyle = NativeWindowStylePreset.Standard)
        {
            this.ConfiguredEngine = initialEngine;
            this.ConfiguredStyle = initialStyle;
            this.Backend = new ControllableNativeBackend();
            this.Surface = new FakeImGuiSurface();
            this.Host = new StockMateUiHost(
                () => this.ConfiguredEngine,
                e => this.ConfiguredEngine = e,
                () => this.ConfiguredStyle,
                s => this.ConfiguredStyle = s,
                () => this.DockMode,
                () => this.SaveCount++,
                msg => this.Notifications.Add(msg),
                msg => this.Infos.Add(msg),
                msg => this.Warnings.Add(msg),
                (_, _, _) => this.Surface,
                _ =>
                {
                    this.BackendCreateCount++;
                    return this.Backend;
                },
                disposeWaitTimeout: TimeSpan.FromSeconds(2));
        }

        public UiRenderEngine ConfiguredEngine { get; set; }
        public NativeWindowStylePreset ConfiguredStyle { get; set; }
        public RecipeNoteDockMode DockMode { get; set; } = RecipeNoteDockMode.Auto;
        public int SaveCount { get; private set; }
        public int BackendCreateCount { get; private set; }
        public List<string> Notifications { get; } = [];
        public List<string> Infos { get; } = [];
        public List<string> Warnings { get; } = [];
        public ControllableNativeBackend Backend { get; }
        public FakeImGuiSurface Surface { get; }
        public StockMateUiHost Host { get; }
    }

    private sealed class FakeImGuiSurface : IImGuiUiSurface
    {
        public int DrawCount { get; private set; }
        public int DisposeCount { get; private set; }
        public (bool Bell, bool Recipe) LastSuppress { get; private set; }

        public void ToggleMainWindow() { }
        public void OpenMainWindow(NavPage? page = null) { }
        public void OpenItemUsageModal(uint itemId) { }
        public void LocateItemInPlayerBag(uint itemId) { }
        public void OpenOrganizationBagReturn() { }

        public void Draw(bool suppressBellQuickBar, bool suppressRecipeNoteOverlay)
        {
            this.DrawCount++;
            this.LastSuppress = (suppressBellQuickBar, suppressRecipeNoteOverlay);
        }

        public void Dispose() => this.DisposeCount++;
    }

    private sealed class ControlledAttempt(bool ignoreCancellation)
    {
        private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ObservedToken { get; private set; }
        public string? FailureReason { get; private set; }

        public Task<bool> RunAsync(CancellationToken ct)
        {
            this.ObservedToken = ct;
            this.Entered.TrySetResult();
            return this.completion.Task;
        }

        public void CompleteSuccess() => this.completion.TrySetResult(true);

        public void CompleteFailure(string reason)
        {
            this.FailureReason = reason;
            this.completion.TrySetResult(false);
        }

        public void CompleteException(Exception ex) => this.completion.TrySetException(ex);

        public void ReleaseCancellation()
        {
            if (ignoreCancellation)
            {
                this.completion.TrySetResult(false);
            }
            else
            {
                this.completion.TrySetCanceled();
            }
        }
    }

    private sealed class ControllableNativeBackend : INativeUiBackend
    {
        private readonly ConcurrentQueue<ControlledAttempt> attempts = new();
        private int activeInitConcurrency;
        private int maxInitConcurrency;
        private int initCallCount;
        private int disposeCount;

        public bool IsReady { get; private set; }
        public bool ForceBellVisibleWhileInactive { get; set; }
        public bool? ForceRecipeVisible { get; set; }
        public bool IsBellQuickBarVisible => this.ForceBellVisibleWhileInactive || (this.IsReady && this.IsActive);
        public bool IsRecipeNoteVisible => this.ForceRecipeVisible ?? (this.IsReady && this.IsActive);
        public string? FailureReason { get; private set; }
        public bool IsActive { get; private set; }
        public NativeWindowStylePreset LastStyle { get; private set; }
        public Exception? ThrowOnDispose { get; set; }
        public int InitCallCount => Volatile.Read(ref this.initCallCount);
        public int MaxConcurrentInitCalls => Volatile.Read(ref this.maxInitConcurrency);
        public int DisposeCount => Volatile.Read(ref this.disposeCount);
        public List<bool> SetActiveHistory { get; } = [];

        public ControlledAttempt EnqueueAttempt(bool ignoreCancellation = false)
        {
            var attempt = new ControlledAttempt(ignoreCancellation);
            this.attempts.Enqueue(attempt);
            return attempt;
        }

        public async Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref this.initCallCount);
            var concurrent = Interlocked.Increment(ref this.activeInitConcurrency);
            while (true)
            {
                var currentMax = Volatile.Read(ref this.maxInitConcurrency);
                if (concurrent <= currentMax || Interlocked.CompareExchange(ref this.maxInitConcurrency, concurrent, currentMax) == currentMax)
                {
                    break;
                }
            }

            try
            {
                if (!this.attempts.TryDequeue(out var attempt))
                {
                    this.IsReady = true;
                    return true;
                }

                var ok = await attempt.RunAsync(cancellationToken).ConfigureAwait(false);
                if (ok)
                {
                    this.IsReady = true;
                    this.FailureReason = null;
                }
                else
                {
                    this.IsReady = false;
                    this.FailureReason = attempt.FailureReason;
                }

                return ok;
            }
            finally
            {
                Interlocked.Decrement(ref this.activeInitConcurrency);
            }
        }

        public void SetActive(bool active)
        {
            this.IsActive = active;
            lock (this.SetActiveHistory)
            {
                this.SetActiveHistory.Add(active);
            }
        }

        public void ApplyStylePreset(NativeWindowStylePreset preset)
            => this.LastStyle = preset;

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref this.disposeCount);
            this.IsReady = false;
            this.IsActive = false;
            if (this.ThrowOnDispose is not null)
            {
                throw this.ThrowOnDispose;
            }

            return ValueTask.CompletedTask;
        }
    }
}
