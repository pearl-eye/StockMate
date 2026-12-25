using System;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Presentation;

namespace StockMate.Ui;

/// <summary>
/// Plugin 与 UI 渲染层之间的唯一端口边界：
/// - 主窗口始终使用 StockMate 既有 ImGui 风格；
/// - 附着在游戏原生窗口旁的侧边 UI（传唤铃快捷条 + 制作笔记备料面板）支持 AddonToolkit 原生渲染，异常时自动回退 ImGui。
/// </summary>
internal interface IStockMateUiHost : IAsyncDisposable
{
    UiRenderEngine ConfiguredAttachedEngine { get; }

    UiRenderEngine ActiveAttachedEngine { get; }

    bool IsNativeBackendReady { get; }

    bool IsNativeFallbackActive { get; }

    string? NativeFallbackReason { get; }

    Task InitializeAsync(CancellationToken cancellationToken);

    InventoryPageModel GetInventoryModel(InventoryScope scope);

    void ToggleMainWindow();

    void OpenMainWindow(NavPage? page = null);

    void OpenItemUsageModal(uint itemId);

    void LocateItemInPlayerBag(uint itemId);

    void OpenOrganizationBagReturn();

    void SwitchAttachedEngine(UiRenderEngine engine);

    void SwitchNativeStyle(NativeWindowStylePreset style);

    void DrawImGuiFrame();
}
