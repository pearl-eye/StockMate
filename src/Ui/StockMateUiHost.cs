using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;

namespace StockMate.Ui;

/// <summary>
/// StockMate UI 总编排器：
/// - 主窗口始终使用既有 ImGui 风格；
/// - 传唤铃侧边快捷条与制作笔记附着备料面板优先使用 AddonToolkit 游戏原生 UI；
/// - 原生后端初始化异常或关键 GUI 签名缺失时自动无痛回退 ImGui。
/// </summary>
internal sealed class StockMateUiHost : IStockMateUiHost
{
    private readonly Func<UiRenderEngine> getConfiguredEngine;
    private readonly Action<UiRenderEngine> setConfiguredEngine;
    private readonly Func<NativeWindowStylePreset> getConfiguredStyle;
    private readonly Action<NativeWindowStylePreset> setConfiguredStyle;
    private readonly Func<RecipeNoteDockMode> getRecipeNoteDockMode;
    private readonly Action saveConfiguration;
    private readonly Action<string> notifyUser;
    private readonly Action<string> logInfo;
    private readonly Action<string> logWarning;

    private readonly Dictionary<InventoryScope, InventoryPageModel> inventoryModels;
    private readonly IImGuiUiSurface imguiSurface;
    private readonly INativeUiBackend? nativeBackend;

    private UiRenderEngine activeAttachedEngine = UiRenderEngine.ImGui;
    private bool nativeFallbackActive;
    private string? nativeFallbackReason;
    private bool isDisposed;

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
        Func<IStockMateUiHost, INativeUiBackend?>? createNativeBackend = null)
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

        this.inventoryModels = new Dictionary<InventoryScope, InventoryPageModel>
        {
            [InventoryScope.Retainer] = new(InventoryScope.Retainer),
            [InventoryScope.PlayerBag] = new(InventoryScope.PlayerBag),
            [InventoryScope.SaddleBag] = new(InventoryScope.SaddleBag),
            [InventoryScope.PremiumSaddleBag] = new(InventoryScope.PremiumSaddleBag),
        };

        this.imguiSurface = createImGuiSurface(this.GetInventoryModel, () => this.OpenMainWindow(), this.OpenOrganizationBagReturn);
        this.nativeBackend = createNativeBackend?.Invoke(this);
    }

    public UiRenderEngine ConfiguredAttachedEngine => this.getConfiguredEngine();

    public UiRenderEngine ActiveAttachedEngine => this.activeAttachedEngine;

    public bool IsNativeBackendReady => this.nativeBackend?.IsReady == true;

    public bool IsNativeFallbackActive => this.nativeFallbackActive;

    public string? NativeFallbackReason => this.nativeFallbackReason;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (this.isDisposed)
        {
            return;
        }

        if (this.ConfiguredAttachedEngine != UiRenderEngine.NativeAddonToolkit)
        {
            this.activeAttachedEngine = UiRenderEngine.ImGui;
            this.nativeFallbackActive = false;
            this.nativeFallbackReason = null;
            return;
        }

        await this.TryActivateNativeAsync(cancellationToken, notifyOnFallback: true).ConfigureAwait(false);
    }

    public InventoryPageModel GetInventoryModel(InventoryScope scope)
        => this.inventoryModels.TryGetValue(scope, out var model)
            ? model
            : this.inventoryModels[InventoryScope.Retainer];

    public void ToggleMainWindow() => this.imguiSurface.ToggleMainWindow();

    public void OpenMainWindow(NavPage? page = null) => this.imguiSurface.OpenMainWindow(page);

    public void OpenItemUsageModal(uint itemId) => this.imguiSurface.OpenItemUsageModal(itemId);

    public void LocateItemInPlayerBag(uint itemId) => this.imguiSurface.LocateItemInPlayerBag(itemId);

    public void OpenOrganizationBagReturn() => this.imguiSurface.OpenOrganizationBagReturn();

    public void SwitchAttachedEngine(UiRenderEngine engine)
    {
        if (this.isDisposed)
        {
            return;
        }

        this.setConfiguredEngine(engine);
        this.saveConfiguration();

        if (engine == UiRenderEngine.ImGui)
        {
            this.activeAttachedEngine = UiRenderEngine.ImGui;
            this.nativeFallbackActive = false;
            this.nativeFallbackReason = null;
            this.nativeBackend?.SetActive(false);
            return;
        }

        if (this.IsNativeBackendReady)
        {
            this.activeAttachedEngine = UiRenderEngine.NativeAddonToolkit;
            this.nativeFallbackActive = false;
            this.nativeFallbackReason = null;
            this.nativeBackend!.ApplyStylePreset(this.getConfiguredStyle());
            this.nativeBackend.SetActive(true);
            return;
        }

        _ = this.TryActivateNativeAsync(CancellationToken.None, notifyOnFallback: true);
    }

    public void SwitchNativeStyle(NativeWindowStylePreset style)
    {
        if (this.isDisposed)
        {
            return;
        }

        this.setConfiguredStyle(style);
        this.saveConfiguration();
        if (this.IsNativeBackendReady)
        {
            this.nativeBackend!.ApplyStylePreset(style);
        }
    }

    public void DrawImGuiFrame()
    {
        if (this.isDisposed)
        {
            return;
        }

        // 严格单端互斥：
        // 1) 配置为原生附着且尚未触发回退时（含启动异步加载/切风格重建期间），绝不闪现 StockMate 的 ImGui 附着栏；
        // 2) 切回 ImGui 时，若原生窗体仍在关闭过渡帧，持续抑制 ImGui 直到原生窗彻底隐藏，确保绝不同屏出现。
        var nativeDesiredAndHealthy = this.ConfiguredAttachedEngine == UiRenderEngine.NativeAddonToolkit && !this.nativeFallbackActive;
        var suppressImGuiBellBar = nativeDesiredAndHealthy || (this.nativeBackend?.IsBellQuickBarVisible == true);
        var suppressImGuiRecipeNote = (nativeDesiredAndHealthy && this.getRecipeNoteDockMode() != RecipeNoteDockMode.Free)
            || (this.nativeBackend?.IsRecipeNoteVisible == true);
        this.imguiSurface.Draw(suppressImGuiBellBar, suppressImGuiRecipeNote);
    }

    public async ValueTask DisposeAsync()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.isDisposed = true;
        this.activeAttachedEngine = UiRenderEngine.ImGui;

        if (this.nativeBackend is not null)
        {
            try
            {
                await this.nativeBackend.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logWarning($"[StockMate] 释放原生附着 UI 后端时出现异常：{ex.Message}");
            }
        }

        this.imguiSurface.Dispose();
    }

    private async Task<bool> TryActivateNativeAsync(CancellationToken cancellationToken, bool notifyOnFallback)
    {
        if (this.nativeBackend is null)
        {
            this.FallbackToImGui("当前构建未启用 AddonToolkit 原生附着 UI 后端。", notifyOnFallback);
            return false;
        }

        try
        {
            var ok = await this.nativeBackend.TryInitializeAsync(cancellationToken).ConfigureAwait(false);
            if (this.isDisposed)
            {
                return false;
            }

            if (ok && this.nativeBackend.IsReady)
            {
                this.activeAttachedEngine = UiRenderEngine.NativeAddonToolkit;
                this.nativeFallbackActive = false;
                this.nativeFallbackReason = null;
                this.nativeBackend.ApplyStylePreset(this.getConfiguredStyle());
                this.nativeBackend.SetActive(true);
                this.logInfo("[StockMate] 游戏附着侧边原生 UI（传唤铃 + 制作笔记）已就绪。");
                return true;
            }

            var reason = this.nativeBackend.FailureReason ?? "原生附着 UI 初始化未就绪。";
            this.FallbackToImGui(reason, notifyOnFallback);
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            this.FallbackToImGui($"原生附着 UI 初始化异常：{ex.Message}", notifyOnFallback);
            return false;
        }
    }

    private void FallbackToImGui(string reason, bool notifyUserNow)
    {
        this.activeAttachedEngine = UiRenderEngine.ImGui;
        this.nativeFallbackActive = true;
        this.nativeFallbackReason = reason;
        try
        {
            this.nativeBackend?.SetActive(false);
        }
        catch
        {
            // 降级阶段忽略原生关闭异常，确保 ImGui 通道不受影响。
        }

        this.logWarning($"[StockMate] 游戏附着原生 UI 已自动降级回 ImGui：{reason}");
        if (notifyUserNow)
        {
            this.notifyUser("传唤铃快捷栏和制作笔记备料面板当前使用经典界面。");
        }
    }
}
