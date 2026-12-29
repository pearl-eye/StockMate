using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;

namespace StockMate.Ui;

/// <summary>
/// StockMate 界面宿主调度器：
/// - 主窗口使用 ImGui 绘制；
/// - 传唤铃快捷栏与制作笔记备料面板按配置切换 AddonToolkit 原生界面或 ImGui；
/// - 通过单飞串行初始化、版本号校验与取消令牌保障快速切换和插件卸载时始终以最后一次选择为准；
/// - 原生后端初始化异常或关键 GUI 签名缺失时自动回退到 ImGui，且不覆盖玩家保存的渲染偏好。
/// </summary>
internal sealed class StockMateUiHost : IStockMateUiHost
{
    private static readonly TimeSpan DefaultDisposeWaitTimeout = TimeSpan.FromSeconds(4);

    private readonly Func<UiRenderEngine> getConfiguredEngine;
    private readonly Action<UiRenderEngine> setConfiguredEngine;
    private readonly Func<NativeWindowStylePreset> getConfiguredStyle;
    private readonly Action<NativeWindowStylePreset> setConfiguredStyle;
    private readonly Func<RecipeNoteDockMode> getRecipeNoteDockMode;
    private readonly Action saveConfiguration;
    private readonly Action<string> notifyUser;
    private readonly Action<string> logInfo;
    private readonly Action<string> logWarning;
    private readonly Func<IStockMateUiHost, INativeUiBackend?>? createNativeBackend;
    private readonly TimeSpan disposeWaitTimeout;

    private readonly object stateLock = new();
    private readonly object backendControlLock = new();
    private readonly Dictionary<InventoryScope, InventoryPageModel> inventoryModels;
    private readonly IImGuiUiSurface imguiSurface;

    private INativeUiBackend? nativeBackend;
    private bool nativeBackendAttempted;
    private UiRenderEngine desiredEngine;
    private UiRenderEngine activeAttachedEngine = UiRenderEngine.ImGui;
    private bool nativeFallbackActive;
    private string? nativeFallbackReason;
    private bool isNativeInitializing;
    private long transitionVersion;
    private bool notifyNextFailure;
    private CancellationToken activeInitExternalToken;
    private CancellationTokenSource? activeInitCts;
    private Task? activationLoopTask;
    private bool isDisposing;
    private Task? disposeTask;

    public StockMateUiHost(
        Func<UiRenderEngine> getConfiguredEngine,
        Action<UiRenderEngine> setConfiguredEngine,
        Func<NativeWindowStylePreset> getConfiguredStyle,
        Action<NativeWindowStylePreset> setConfiguredStyle,
        Func<RecipeNoteDockMode> getRecipeNoteDockMode,
        Action saveConfiguration,
        Action<string> notifyUser,
        Action<string> logInfo,
        Action<string> logWarning,
        Func<Func<InventoryScope, InventoryPageModel>, Action, Action, IImGuiUiSurface> createImGuiSurface,
        Func<IStockMateUiHost, INativeUiBackend?>? createNativeBackend = null,
        TimeSpan? disposeWaitTimeout = null)
    {
        this.getConfiguredEngine = getConfiguredEngine;
        this.setConfiguredEngine = setConfiguredEngine;
        this.getConfiguredStyle = getConfiguredStyle;
        this.setConfiguredStyle = setConfiguredStyle;
        this.getRecipeNoteDockMode = getRecipeNoteDockMode;
        this.saveConfiguration = saveConfiguration;
        this.notifyUser = notifyUser;
        this.logInfo = logInfo;
        this.logWarning = logWarning;
        this.createNativeBackend = createNativeBackend;
        this.disposeWaitTimeout = disposeWaitTimeout ?? DefaultDisposeWaitTimeout;
        this.desiredEngine = getConfiguredEngine();

        this.inventoryModels = new Dictionary<InventoryScope, InventoryPageModel>
        {
            [InventoryScope.Retainer] = new(InventoryScope.Retainer),
            [InventoryScope.PlayerBag] = new(InventoryScope.PlayerBag),
            [InventoryScope.SaddleBag] = new(InventoryScope.SaddleBag),
            [InventoryScope.PremiumSaddleBag] = new(InventoryScope.PremiumSaddleBag),
        };

        this.imguiSurface = createImGuiSurface(this.GetInventoryModel, () => this.OpenMainWindow(), this.OpenOrganizationBagReturn);
    }

    public UiRenderEngine ConfiguredAttachedEngine => this.getConfiguredEngine();

    public UiRenderEngine ActiveAttachedEngine
    {
        get
        {
            lock (this.stateLock)
            {
                return this.activeAttachedEngine;
            }
        }
    }

    public bool IsNativeBackendReady
    {
        get
        {
            INativeUiBackend? backend;
            lock (this.stateLock)
            {
                if (this.isDisposing)
                {
                    return false;
                }

                backend = this.nativeBackend;
            }

            return backend?.IsReady == true;
        }
    }

    public bool IsNativeInitializing
    {
        get
        {
            lock (this.stateLock)
            {
                return this.isNativeInitializing && !this.isDisposing;
            }
        }
    }

    public bool IsNativeFallbackActive
    {
        get
        {
            lock (this.stateLock)
            {
                return this.nativeFallbackActive;
            }
        }
    }

    public string? NativeFallbackReason
    {
        get
        {
            lock (this.stateLock)
            {
                return this.nativeFallbackReason;
            }
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Task? waitTask;
        CancellationTokenRegistration externalCancelReg = default;
        lock (this.stateLock)
        {
            if (this.isDisposing)
            {
                return;
            }

            var configured = this.getConfiguredEngine();
            this.desiredEngine = configured;
            if (configured != UiRenderEngine.NativeAddonToolkit)
            {
                this.activeAttachedEngine = UiRenderEngine.ImGui;
                this.nativeFallbackActive = false;
                this.nativeFallbackReason = null;
                return;
            }

            this.transitionVersion++;
            this.nativeFallbackActive = false;
            this.nativeFallbackReason = null;
            this.notifyNextFailure = true;
            this.activeInitExternalToken = cancellationToken;
            this.CreateOrReuseInitCancellationLocked();
            waitTask = this.EnsureActivationLoopRunningLocked();
        }

        try
        {
            if (cancellationToken.CanBeCanceled)
            {
                externalCancelReg = cancellationToken.Register(
                    static state => ((StockMateUiHost)state!).CancelActiveInit(),
                    this);
            }

            await waitTask.ConfigureAwait(false);
        }
        finally
        {
            externalCancelReg.Dispose();
            lock (this.stateLock)
            {
                this.activeInitExternalToken = CancellationToken.None;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public InventoryPageModel GetInventoryModel(InventoryScope scope)
        => this.inventoryModels.TryGetValue(scope, out var model)
            ? model
            : this.inventoryModels[InventoryScope.Retainer];

    public void ToggleMainWindow()
    {
        if (!this.isDisposing)
        {
            this.imguiSurface.ToggleMainWindow();
        }
    }

    public void OpenMainWindow(NavPage? page = null)
    {
        if (!this.isDisposing)
        {
            this.imguiSurface.OpenMainWindow(page);
        }
    }

    public void OpenItemUsageModal(uint itemId)
    {
        if (!this.isDisposing)
        {
            this.imguiSurface.OpenItemUsageModal(itemId);
        }
    }

    public void LocateItemInPlayerBag(uint itemId)
    {
        if (!this.isDisposing)
        {
            this.imguiSurface.LocateItemInPlayerBag(itemId);
        }
    }

    public void OpenOrganizationBagReturn()
    {
        if (!this.isDisposing)
        {
            this.imguiSurface.OpenOrganizationBagReturn();
        }
    }

    public void SwitchAttachedEngine(UiRenderEngine engine)
    {
        INativeUiBackend? backendToDeactivate = null;
        INativeUiBackend? backendToActivate = null;
        CancellationTokenSource? ctsToCancel = null;
        NativeWindowStylePreset styleToApply = default;

        lock (this.stateLock)
        {
            if (this.isDisposing)
            {
                return;
            }

            this.transitionVersion++;
            this.desiredEngine = engine;
            this.nativeFallbackActive = false;
            this.nativeFallbackReason = null;

            if (engine == UiRenderEngine.ImGui)
            {
                this.activeAttachedEngine = UiRenderEngine.ImGui;
                this.isNativeInitializing = false;
                ctsToCancel = this.activeInitCts;
                this.activeInitCts = null;
                backendToDeactivate = this.nativeBackend;
            }
            else
            {
                var backend = this.GetOrCreateNativeBackendLocked();
                if (backend is not null && backend.IsReady && this.activationLoopTask is null or { IsCompleted: true })
                {
                    this.activeAttachedEngine = UiRenderEngine.NativeAddonToolkit;
                    this.isNativeInitializing = false;
                    backendToActivate = backend;
                    styleToApply = this.getConfiguredStyle();
                }
                else
                {
                    this.notifyNextFailure = true;
                    this.CreateOrReuseInitCancellationLocked();
                    _ = this.EnsureActivationLoopRunningLocked();
                }
            }
        }

        this.setConfiguredEngine(engine);
        this.saveConfiguration();

        CancelSafe(ctsToCancel);

        if (backendToDeactivate is not null || backendToActivate is not null)
        {
            lock (this.backendControlLock)
            {
                bool shouldActivate;
                INativeUiBackend? currentBackend;
                lock (this.stateLock)
                {
                    shouldActivate = !this.isDisposing
                        && this.desiredEngine == UiRenderEngine.NativeAddonToolkit
                        && this.activeAttachedEngine == UiRenderEngine.NativeAddonToolkit;
                    currentBackend = this.nativeBackend;
                    styleToApply = this.getConfiguredStyle();
                }

                if (shouldActivate && currentBackend is not null && currentBackend.IsReady)
                {
                    currentBackend.ApplyStylePreset(styleToApply);
                    currentBackend.SetActive(true);
                }
                else if (currentBackend is not null)
                {
                    TrySetActiveSafe(currentBackend, false);
                }
            }
        }
    }

    public void SwitchNativeStyle(NativeWindowStylePreset style)
    {
        INativeUiBackend? backend;
        lock (this.stateLock)
        {
            if (this.isDisposing)
            {
                return;
            }

            backend = this.nativeBackend;
        }

        this.setConfiguredStyle(style);
        this.saveConfiguration();
        if (backend is not null)
        {
            lock (this.backendControlLock)
            {
                if (!this.isDisposing)
                {
                    backend.ApplyStylePreset(style);
                }
            }
        }
    }

    public void DrawImGuiFrame()
    {
        UiRenderEngine desired;
        bool fallback;
        INativeUiBackend? backend;
        lock (this.stateLock)
        {
            if (this.isDisposing)
            {
                return;
            }

            desired = this.desiredEngine;
            fallback = this.nativeFallbackActive;
            backend = this.nativeBackend;
        }

        // 保持单端显示互斥：
        // 1) 当前期望原生模式且未回退时（含异步初始化与风格重建期间），隐藏 ImGui 传唤铃快捷栏与非自由拖动模式的制作笔记面板；
        // 2) 切换回经典界面时，若原生窗体仍在关闭过渡帧，持续隐藏 ImGui 直到原生窗体完全关闭。
        var nativeDesiredAndHealthy = desired == UiRenderEngine.NativeAddonToolkit && !fallback;
        var suppressImGuiBellBar = nativeDesiredAndHealthy || (backend?.IsBellQuickBarVisible == true);
        var suppressImGuiRecipeNote = (nativeDesiredAndHealthy && this.getRecipeNoteDockMode() != RecipeNoteDockMode.Free)
            || (backend?.IsRecipeNoteVisible == true);
        this.imguiSurface.Draw(suppressImGuiBellBar, suppressImGuiRecipeNote);
    }

    public ValueTask DisposeAsync()
    {
        lock (this.stateLock)
        {
            if (this.disposeTask is not null)
            {
                return new ValueTask(this.disposeTask);
            }

            this.isDisposing = true;
            this.transitionVersion++;
            this.desiredEngine = UiRenderEngine.ImGui;
            this.activeAttachedEngine = UiRenderEngine.ImGui;
            this.isNativeInitializing = false;
            var ctsToCancel = this.activeInitCts;
            this.activeInitCts = null;
            var inFlight = this.activationLoopTask;
            var backend = this.nativeBackend;
            this.disposeTask = this.DisposeCoreAsync(ctsToCancel, inFlight, backend);
            return new ValueTask(this.disposeTask);
        }
    }

    private async Task DisposeCoreAsync(
        CancellationTokenSource? ctsToCancel,
        Task? inFlightActivation,
        INativeUiBackend? backend)
    {
        CancelSafe(ctsToCancel);

        if (inFlightActivation is { IsCompleted: false })
        {
            try
            {
                await inFlightActivation.WaitAsync(this.disposeWaitTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                this.logWarning("[StockMate] 等待原生附着 UI 初始化取消超时，继续执行后端资源释放。");
            }
            catch (Exception)
            {
            }
        }

        if (backend is not null)
        {
            try
            {
                await backend.DisposeAsync().AsTask().WaitAsync(this.disposeWaitTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                this.logWarning("[StockMate] 释放原生附着 UI 后端超时，已跳过等待以继续卸载。");
            }
            catch (Exception ex)
            {
                this.logWarning($"[StockMate] 释放原生附着 UI 后端时出现异常：{ex.Message}");
            }
        }

        try
        {
            this.imguiSurface.Dispose();
        }
        catch (Exception ex)
        {
            this.logWarning($"[StockMate] 释放经典界面宿主时出现异常：{ex.Message}");
        }
    }

    private INativeUiBackend? GetOrCreateNativeBackendLocked()
    {
        if (!this.nativeBackendAttempted)
        {
            this.nativeBackendAttempted = true;
            this.nativeBackend = this.createNativeBackend?.Invoke(this);
        }

        return this.nativeBackend;
    }

    private CancellationTokenSource CreateOrReuseInitCancellationLocked()
    {
        if (this.activeInitCts is { IsCancellationRequested: false } existing)
        {
            if (this.activeInitExternalToken.IsCancellationRequested)
            {
                CancelSafe(existing);
            }

            return existing;
        }

        var next = new CancellationTokenSource();
        if (this.activeInitExternalToken.IsCancellationRequested)
        {
            CancelSafe(next);
        }

        this.activeInitCts = next;
        return next;
    }

    private void CancelActiveInit()
    {
        CancellationTokenSource? cts;
        lock (this.stateLock)
        {
            cts = this.activeInitCts;
        }

        CancelSafe(cts);
    }

    private Task EnsureActivationLoopRunningLocked()
    {
        if (this.activationLoopTask is { IsCompleted: false } existing)
        {
            return existing;
        }

        this.isNativeInitializing = true;
        var task = Task.Run(this.RunNativeActivationLoopAsync);
        this.activationLoopTask = task;
        return task;
    }

    /// <summary>
    /// 单飞串行激活循环：任意时刻至多存在一次底层 TryInitializeAsync 调用，
    /// 每次完成时按最新 transitionVersion 与 desiredEngine 重新判定，彻底消除乱序覆盖与过期提示。
    /// </summary>
    private async Task RunNativeActivationLoopAsync()
    {
        while (true)
        {
            long version;
            INativeUiBackend? backend;
            CancellationTokenSource? ownedCts = null;
            bool notifyOnFailure;

            lock (this.stateLock)
            {
                if (this.isDisposing || this.desiredEngine != UiRenderEngine.NativeAddonToolkit)
                {
                    this.isNativeInitializing = false;
                    this.activationLoopTask = null;
                    return;
                }

                version = this.transitionVersion;
                backend = this.GetOrCreateNativeBackendLocked();
                notifyOnFailure = this.notifyNextFailure;
                this.notifyNextFailure = false;
                ownedCts = this.CreateOrReuseInitCancellationLocked();
            }

            if (backend is null)
            {
                this.ReleaseOwnedCts(ownedCts);
                this.CompleteFallbackIfCurrent(version, "当前构建未启用 AddonToolkit 原生附着 UI 后端。", notifyOnFailure);
                if (this.ShouldExitActivationLoop(version))
                {
                    return;
                }

                continue;
            }

            if (backend.IsReady)
            {
                this.ReleaseOwnedCts(ownedCts);
                this.CommitNativeReady(backend, logReady: false);
                return;
            }

            bool ok;
            string? failureReason = null;
            bool cancelled = false;
            try
            {
                ok = await backend.TryInitializeAsync(ownedCts.Token).ConfigureAwait(false);
                if (!ok)
                {
                    failureReason = backend.FailureReason ?? "原生附着 UI 初始化未就绪。";
                }
            }
            catch (OperationCanceledException)
            {
                ok = false;
                cancelled = true;
            }
            catch (Exception ex)
            {
                ok = false;
                failureReason = $"原生附着 UI 初始化异常：{ex.Message}";
            }
            finally
            {
                this.ReleaseOwnedCts(ownedCts);
            }

            if (ok && backend.IsReady)
            {
                this.CommitNativeReady(backend, logReady: true);
                return;
            }

            if (cancelled)
            {
                // 玩家切回经典界面或插件卸载引发的取消不进入错误降级；若随后再次选择原生，则继续下一轮初始化。
                if (this.ShouldExitActivationLoop(version))
                {
                    return;
                }

                continue;
            }

            this.CompleteFallbackIfCurrent(version, failureReason ?? "原生附着 UI 初始化未就绪。", notifyOnFailure);
            if (this.ShouldExitActivationLoop(version))
            {
                return;
            }
        }
    }

    private bool ShouldExitActivationLoop(long handledVersion)
    {
        lock (this.stateLock)
        {
            if (this.isDisposing
                || this.desiredEngine != UiRenderEngine.NativeAddonToolkit
                || this.transitionVersion == handledVersion)
            {
                this.isNativeInitializing = false;
                this.activationLoopTask = null;
                return true;
            }

            return false;
        }
    }

    private void CommitNativeReady(INativeUiBackend backend, bool logReady)
    {
        var activated = false;
        lock (this.backendControlLock)
        {
            bool shouldActivate;
            NativeWindowStylePreset styleToApply = default;

            lock (this.stateLock)
            {
                if (this.isDisposing || this.desiredEngine != UiRenderEngine.NativeAddonToolkit)
                {
                    shouldActivate = false;
                    this.isNativeInitializing = false;
                    this.activationLoopTask = null;
                }
                else
                {
                    shouldActivate = true;
                    this.activeAttachedEngine = UiRenderEngine.NativeAddonToolkit;
                    this.nativeFallbackActive = false;
                    this.nativeFallbackReason = null;
                    this.isNativeInitializing = false;
                    this.activationLoopTask = null;
                    styleToApply = this.getConfiguredStyle();
                }
            }

            if (shouldActivate)
            {
                backend.ApplyStylePreset(styleToApply);
                backend.SetActive(true);
                activated = true;
            }
            else
            {
                TrySetActiveSafe(backend, false);
            }
        }

        if (activated && logReady)
        {
            this.logInfo("[StockMate] 游戏附着侧边原生 UI（传唤铃 + 制作笔记）已就绪。");
        }
    }

    private void CompleteFallbackIfCurrent(long expectedVersion, string reason, bool notifyUserNow)
    {
        INativeUiBackend? backendToDeactivate;
        lock (this.stateLock)
        {
            if (this.isDisposing
                || this.desiredEngine != UiRenderEngine.NativeAddonToolkit
                || this.transitionVersion != expectedVersion)
            {
                return;
            }

            this.activeAttachedEngine = UiRenderEngine.ImGui;
            this.nativeFallbackActive = true;
            this.nativeFallbackReason = reason;
            backendToDeactivate = this.nativeBackend;
        }

        if (backendToDeactivate is not null)
        {
            lock (this.backendControlLock)
            {
                TrySetActiveSafe(backendToDeactivate, false);
            }
        }

        this.logWarning($"[StockMate] 游戏附着原生 UI 已自动降级回经典界面：{reason}");
        if (notifyUserNow)
        {
            this.notifyUser("传唤铃快捷栏和制作笔记备料面板当前使用经典界面。");
        }
    }

    private void ReleaseOwnedCts(CancellationTokenSource cts)
    {
        lock (this.stateLock)
        {
            if (ReferenceEquals(this.activeInitCts, cts))
            {
                this.activeInitCts = null;
            }
        }

        DisposeSafe(cts);
    }

    private static void TrySetActiveSafe(INativeUiBackend backend, bool active)
    {
        try
        {
            backend.SetActive(active);
        }
        catch
        {
            // 降级或取消阶段忽略原生开关异常，确保经典界面通道不受影响。
        }
    }

    private static void CancelSafe(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void DisposeSafe(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
