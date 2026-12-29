using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Presentation;

namespace StockMate.NativeUi;

/// <summary>
/// 隔离 AddonToolkit / Expansion / IFramework 底层调用的最小适配器接口，使原生 UI 生命周期逻辑可脱离真实游戏进程做完整单元测试。
/// </summary>
internal interface INativeUiPlatformAdapter
{
    bool IsFrameworkUnloading { get; }

    Task<IReadOnlyList<string>> InitExpansionAsync(CancellationToken cancellationToken);

    void UninitExpansion();

    Task InitToolkitAsync(CancellationToken cancellationToken);

    Task DisposeToolkitAsync();

    void SubscribeFrameworkUpdate(Action callback);

    void UnsubscribeFrameworkUpdate(Action callback);

    Task RunOnMainThreadAsync(Action action, CancellationToken cancellationToken);
}

/// <summary>
/// 原生 UI 底层生命周期核心状态机（纯 C#）：
/// - 通过互斥锁串行化初始化、失败回滚与最终卸载，防止重复初始化与初始化/卸载并发冲突；
/// - 任何阶段失败或取消时完整回滚已创建的底层状态、窗体与事件订阅，并保持可重试状态；
/// - Framework 停止更新或主线程超时时结束卸载等待，防止游戏退出卡死。
/// </summary>
internal sealed class NativeUiLifecycleCore : IAsyncDisposable
{
    private static readonly TimeSpan DefaultLiveDisposeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DefaultUnloadingDisposeTimeout = TimeSpan.FromMilliseconds(300);

    private readonly INativeUiPlatformAdapter platform;
    private readonly Action<string> logDebug;
    private readonly Action<string> logInfo;
    private readonly Action<string> logWarning;
    private readonly Action<Exception, string> logError;
    private readonly TimeSpan liveDisposeTimeout;
    private readonly TimeSpan unloadingDisposeTimeout;

    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private readonly object trackedLock = new();
    private readonly ConcurrentQueue<Action> deferredActions = new();
    private readonly List<IAsyncDisposable> trackedAddons = [];

    private bool expansionInitialized;
    private bool toolkitInitAttempted;
    private bool toolkitInitialized;
    private Task? pendingToolkitCleanup;
    private bool updateSubscribed;
    private volatile bool isReady;
    private volatile bool isDisposed;
    private Task? disposeTask;

    public NativeUiLifecycleCore(
        INativeUiPlatformAdapter platform,
        Action<string> logDebug,
        Action<string> logInfo,
        Action<string> logWarning,
        Action<Exception, string> logError,
        TimeSpan? liveDisposeTimeout = null,
        TimeSpan? unloadingDisposeTimeout = null)
    {
        this.platform = platform;
        this.logDebug = logDebug;
        this.logInfo = logInfo;
        this.logWarning = logWarning;
        this.logError = logError;
        this.liveDisposeTimeout = liveDisposeTimeout ?? DefaultLiveDisposeTimeout;
        this.unloadingDisposeTimeout = unloadingDisposeTimeout ?? DefaultUnloadingDisposeTimeout;
    }

    public bool IsReady => this.isReady && !this.isDisposed;

    public bool IsDisposed => this.isDisposed;

    public string? FailureReason { get; private set; }

    public int NonCriticalUnresolvedCount { get; private set; }

    public async Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
    {
        if (this.isDisposed)
        {
            this.FailureReason = "原生生命周期管理器已释放。";
            return false;
        }

        await this.lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (this.pendingToolkitCleanup is { IsCompleted: false })
            {
                this.FailureReason = "原生界面仍在关闭，请稍后重试。";
                return false;
            }

            if (this.pendingToolkitCleanup is not null)
            {
                // 回滚超时后，先收尾旧的全局库，再解析新一轮签名。
                await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
            }

            if (this.isDisposed)
            {
                this.FailureReason = "原生生命周期管理器已释放。";
                return false;
            }

            if (this.isReady)
            {
                return true;
            }

            this.FailureReason = null;
            cancellationToken.ThrowIfCancellationRequested();

            // 1. 解析 FFXIVClientStructs.Expansion 签名并校验关键 GUI 签名健康状态。
            var unresolved = await this.platform.InitExpansionAsync(cancellationToken).ConfigureAwait(false);
            this.expansionInitialized = true;

            var (critical, nonCritical) = NativeSignatureHealth.Classify(unresolved);
            this.NonCriticalUnresolvedCount = nonCritical.Count;
            if (nonCritical.Count > 0)
            {
                this.logDebug(
                    $"[StockMate][NativeUi] FFXIVClientStructs.Expansion 有 {nonCritical.Count} 条非 GUI 签名未解析（不影响 AddonToolkit）。");
            }

            if (critical.Count > 0)
            {
                var sample = string.Join(", ", critical.Count <= 3 ? critical : [critical[0], critical[1], critical[2]]);
                this.FailureReason = $"检测到 {critical.Count} 条关键原生 GUI 签名未解析（{sample}），可能与当前国服客户端版本不匹配。";
                this.logWarning($"[StockMate][NativeUi] {this.FailureReason}");
                await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
                return false;
            }

            // 2. 初始化 AddonToolkit 原生界面库。
            this.toolkitInitAttempted = true;
            await this.platform.InitToolkitAsync(cancellationToken).ConfigureAwait(false);
            this.toolkitInitialized = true;

            // 3. 在主线程挂载延迟执行队列监听。
            await this.platform.RunOnMainThreadAsync(
                () =>
                {
                    if (!this.updateSubscribed && !this.isDisposed)
                    {
                        this.platform.SubscribeFrameworkUpdate(this.OnFrameworkUpdate);
                        this.updateSubscribed = true;
                    }
                },
                cancellationToken).ConfigureAwait(false);

            if (this.isDisposed)
            {
                await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
                return false;
            }

            this.isReady = true;
            this.logInfo(
                $"[StockMate][NativeUi] AddonToolkit 原生渲染底座初始化完成（非关键未解析签名：{this.NonCriticalUnresolvedCount}）。");
            return true;
        }
        catch (OperationCanceledException)
        {
            await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            this.FailureReason = $"AddonToolkit 初始化异常：{ex.Message}";
            this.logError(ex, "[StockMate][NativeUi] AddonToolkit 初始化失败，准备回退经典界面。");
            await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
            return false;
        }
        finally
        {
            this.lifecycleGate.Release();
        }
    }

    public async Task ResetAfterFailureAsync(string? failureReason = null)
    {
        if (this.isDisposed)
        {
            return;
        }

        await this.lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (this.isDisposed)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(failureReason))
            {
                this.FailureReason = failureReason;
            }

            await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            this.lifecycleGate.Release();
        }
    }

    public void TrackAddon(IAsyncDisposable addon)
    {
        var disposeImmediately = false;
        lock (this.trackedLock)
        {
            if (this.isDisposed)
            {
                disposeImmediately = true;
            }
            else if (!this.trackedAddons.Contains(addon))
            {
                this.trackedAddons.Add(addon);
            }
        }

        if (disposeImmediately)
        {
            _ = this.DisposeLeakedAddonAsync(addon);
        }
    }

    // 同时请求关闭各个窗体。只有确认释放完成后才移除，取消等待的窗体仍由卸载流程收尾。
    public Task CloseForRebuildAsync(CancellationToken token, params IAsyncDisposable?[] addons)
        => Task.WhenAll(Array.ConvertAll(addons, addon => this.CloseTrackedAddonAsync(addon, token)));

    private async Task CloseTrackedAddonAsync(IAsyncDisposable? addon, CancellationToken token)
    {
        if (addon is null)
        {
            return;
        }

        try
        {
            await addon.DisposeAsync().AsTask().WaitAsync(token).ConfigureAwait(false);
            lock (this.trackedLock)
            {
                this.trackedAddons.Remove(addon);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            this.logWarning($"[StockMate][NativeUi] 重建风格关闭旧原生窗体时出现异常：{ex.Message}");
            lock (this.trackedLock)
            {
                this.trackedAddons.Remove(addon);
            }
        }
    }

    private async Task DisposeLeakedAddonAsync(IAsyncDisposable addon)
    {
        try
        {
            await addon.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.logWarning($"[StockMate][NativeUi] 释放滞后注册的原生窗体时出现异常：{ex.Message}");
        }
    }

    public void EnqueueDeferred(Action action)
    {
        if (this.isDisposed || !this.isReady)
        {
            return;
        }

        this.deferredActions.Enqueue(action);
    }

    public Task RunOnMainThreadAsync(Action action, CancellationToken cancellationToken = default)
        => this.platform.RunOnMainThreadAsync(action, cancellationToken);

    public ValueTask DisposeAsync()
    {
        lock (this.trackedLock)
        {
            if (this.disposeTask is not null)
            {
                return new ValueTask(this.disposeTask);
            }

            this.isDisposed = true;
            this.isReady = false;
            this.disposeTask = this.DisposeCoreAsync();
            return new ValueTask(this.disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        this.DrainDeferredQueue();
        await this.lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await this.CleanupInitializedResourcesLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            this.lifecycleGate.Release();
        }
    }

    private void OnFrameworkUpdate()
    {
        if (this.isDisposed || !this.isReady)
        {
            return;
        }

        var budget = 16;
        while (budget-- > 0 && !this.isDisposed && this.deferredActions.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                this.logError(ex, "[StockMate][NativeUi] 执行延迟原生 UI 动作时发生异常。");
            }
        }
    }

    private void DrainDeferredQueue()
    {
        while (this.deferredActions.TryDequeue(out _))
        {
        }
    }

    private TimeSpan GetCleanupTimeout()
        => this.platform.IsFrameworkUnloading ? this.unloadingDisposeTimeout : this.liveDisposeTimeout;

    private async Task CleanupInitializedResourcesLockedAsync()
    {
        this.isReady = false;
        this.DrainDeferredQueue();

        // 1. 先注销 Framework.Update 回调；Framework 停止更新或超时时直接兜底注销，避免回调残留。
        if (this.updateSubscribed)
        {
            var unsubscribedOnMain = await this.TryRunMainThreadCleanupAsync(() =>
            {
                if (this.updateSubscribed)
                {
                    this.platform.UnsubscribeFrameworkUpdate(this.OnFrameworkUpdate);
                    this.updateSubscribed = false;
                }
            }).ConfigureAwait(false);

            if (!unsubscribedOnMain && this.updateSubscribed)
            {
                try
                {
                    this.platform.UnsubscribeFrameworkUpdate(this.OnFrameworkUpdate);
                }
                catch (Exception ex)
                {
                    this.logWarning($"[StockMate][NativeUi] 兜底注销延迟队列监听时出现异常：{ex.Message}");
                }
                finally
                {
                    this.updateSubscribed = false;
                }
            }
        }

        // 2. 释放全部已追踪原生窗体，单窗体异常或超时不影响其余窗体与底层库清理。
        IAsyncDisposable[] addonsToDispose;
        lock (this.trackedLock)
        {
            addonsToDispose = this.trackedAddons.ToArray();
            this.trackedAddons.Clear();
        }

        foreach (var addon in addonsToDispose)
        {
            await this.TryAwaitBoundedAsync(
                () => addon.DisposeAsync().AsTask(),
                "释放原生附着窗体").ConfigureAwait(false);
        }

        // 3. 释放 AddonToolkitLibrary（含半途初始化失败的情况）。
        if (this.toolkitInitialized || this.toolkitInitAttempted)
        {
            await this.TryAwaitBoundedAsync(
                () => this.pendingToolkitCleanup ??= this.platform.DisposeToolkitAsync(),
                "释放 AddonToolkitLibrary").ConfigureAwait(false);

            // WaitAsync 超时不会停止底层清理。回滚时保留其依赖，最终卸载时才允许跳过等待。
            if (!this.isDisposed && this.pendingToolkitCleanup is { IsCompleted: false })
            {
                return;
            }

            this.pendingToolkitCleanup = null;
            this.toolkitInitialized = false;
            this.toolkitInitAttempted = false;
        }

        // 4. 释放 FFXIVClientStructs.Expansion 签名解析表。
        if (this.expansionInitialized)
        {
            this.expansionInitialized = false;
            var uninitOnMain = await this.TryRunMainThreadCleanupAsync(this.platform.UninitExpansion).ConfigureAwait(false);
            if (!uninitOnMain)
            {
                try
                {
                    this.platform.UninitExpansion();
                }
                catch (Exception ex)
                {
                    this.logWarning($"[StockMate][NativeUi] 兜底释放 FFXIVClientStructs.Expansion 时出现异常：{ex.Message}");
                }
            }
        }
    }

    private async Task<bool> TryRunMainThreadCleanupAsync(Action action)
    {
        if (this.platform.IsFrameworkUnloading)
        {
            return false;
        }

        var timeout = this.GetCleanupTimeout();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await this.platform.RunOnMainThreadAsync(action, cts.Token).WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception ex)
        {
            this.logWarning($"[StockMate][NativeUi] 主线程清理调度失败：{ex.Message}");
            return false;
        }
    }

    private async Task TryAwaitBoundedAsync(Func<Task> action, string stepLabel)
    {
        var timeout = this.GetCleanupTimeout();
        try
        {
            await action().WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            this.logWarning($"[StockMate][NativeUi] {stepLabel}超时（{timeout.TotalMilliseconds:F0} ms）。");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            this.logWarning($"[StockMate][NativeUi] {stepLabel}时出现异常：{ex.Message}");
        }
    }
}
