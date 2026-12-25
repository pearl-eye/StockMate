using System.Collections.Concurrent;
using System.Diagnostics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Debug;
using AddonToolkit.Interfaces;
using AddonToolkit.MapOverlay;
using AddonToolkit.NativeList;
using AddonToolkit.Overlay;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AddonToolkit;

/// <summary>
///     管理 AddonToolkit 的初始化、原生界面资源及异步卸载。
/// </summary>
public static class AddonToolkitLibrary
{
    internal static ConcurrentDictionary<nint, Type>? AllocatedNodes;

    internal static readonly List<NativeAddonController> AddonControllers = [];

    internal static AddonConfigFile? AddonConfigFile;

    private static IDalamudPluginInterface? PluginInterface;
    private static ICommandManager?         CommandManager;
    private static WindowSystem?            DebugWindowSystem;
    private static DebugWindow?             DebugWindow;

    /// <summary>
    ///     使用插件接口自动注入全部 Dalamud 服务，加载界面配置并在游戏主线程初始化原生界面系统。
    /// </summary>
    /// <param name="pi">当前插件的 <see cref="IDalamudPluginInterface" /> 实例。</param>
    /// <param name="cancellationToken">取消尚未执行的初始化操作。</param>
    public static Task InitAsync
    (
        IDalamudPluginInterface pi,
        CancellationToken       cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(pi);

        var services = new DalamudServices();
        pi.Inject(services);

        var fileStorage = pi.GetService(typeof(IReliableFileStorage)) as IReliableFileStorage ??
                          throw new InvalidOperationException("无法获取 IReliableFileStorage 服务。");
        var environment = new PluginATKEnvironment(pi, fileStorage);

        PluginInterface = pi;
        CommandManager  = pi.GetService(typeof(ICommandManager)) as ICommandManager;

        return InitInternalAsync(services, environment, cancellationToken);
    }

    internal static async Task InitInternalAsync
    (
        DalamudServices   services,
        IATKEnvironment   environment,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        DalamudServices.Initialize(services, environment);

        AllocatedNodes  = environment.GetOrCreateSharedNodeMap();
        AddonConfigFile = await LoadAddonConfigFileAsync().ConfigureAwait(false);

        await services.Framework.Run
        (
            () =>
            {
                AtkEventManager.Initialize();
                AtkCursorManager.Initialize();
                NativeAddon.InitializeCloseCallback();
                NativeListDispatcher.Initialize();
                OverlayHost.Initialize();
                RegisterDebugHelpers();
            },
            cancellationToken
        ).ConfigureAwait(false);

        DLog.Debug($"[AddonToolkit] 为宿主“{environment.HostID}”初始化成功。");
    }

    /// <summary>
    ///     释放调试入口、控制器、原生界面和节点，并归还共享数据。
    /// </summary>
    public static async Task DisposeAsync()
    {
        if (!DalamudServices.IsInitialized)
            return;

        var framework   = DalamudServices.Require().Framework;
        var environment = DalamudServices.RequireEnvironment();

        await framework.Run
        (() =>
            {
                UnregisterDebugHelpers();
                NativeAddon.DisposeCloseCallback();
                NativeListDispatcher.Dispose();
                AreaMapOverlayHost.Dispose();
                AtkCursorManager.Dispose();
            }
        ).ConfigureAwait(false);

        var controllers = await framework.Run(() => AddonControllers.ToArray()).ConfigureAwait(false);
        await DisposeObjectsAsync(framework, controllers, static controller => controller.Dispose()).ConfigureAwait(false);

        await OverlayHost.DisposeAsync().ConfigureAwait(false);

        await framework.Run
        (() =>
            {
                NodeBase.DrainDeferredDisposalsNow();
                AtkEventManager.DrainDeferredFreesNow();
                NodeBase.WarnLeakedNodes();
                NativeAddon.WarnLeakedAddons();
            }
        ).ConfigureAwait(false);

        try
        {
            var addons = await framework.Run(() => NativeAddon.CreatedAddons.ToArray()).ConfigureAwait(false);

            await Task.WhenAll
            (
                addons.Select(static addon => addon.DisposeAsync().AsTask())
            ).ConfigureAwait(false);

            await DisposeObjectsAsync(framework, addons, static addon => addon.RestoreVirtualTable()).ConfigureAwait(false);
            await framework.Run(NativeAddon.CreatedAddons.Clear).ConfigureAwait(false);

            var nodes = await framework.Run(() => NodeBase.CreatedNodes.ToArray()).ConfigureAwait(false);
            await DisposeObjectsAsync(framework, nodes, DisposeDetachedNode).ConfigureAwait(false);
        }
        finally
        {
            var configFile = AddonConfigFile;
            if (configFile is not null)
                await configFile.FlushSaveAsync().ConfigureAwait(false);

            var nodes = await framework.Run(() => NodeBase.CreatedNodes.ToArray()).ConfigureAwait(false);
            await DisposeObjectsAsync(framework, nodes, static node => node.RestoreNodeVirtualTable()).ConfigureAwait(false);
            await framework.Run
            (() =>
                {
                    NodeBase.DrainDeferredDisposalsNow();
                    AtkEventManager.Dispose();
                    AtkEventManager.DrainDeferredFreesNow();
                    NodeBase.ReleaseSharedVirtualTables();
                    ComponentNode.ReleaseSharedVirtualTables();
                    NativeAddon.ReleaseSharedVirtualTables();
                    CustomEventInterface.ReleaseSharedVirtualTable();
                    ULDPartResolver.ClearCache();
                    FileExistsCache.Clear();
                    ThemeTexturePaths.Clear();
                    environment.RelinquishSharedNodeMap();
                    AllocatedNodes  = null;
                    AddonConfigFile = null;
                    PluginInterface = null;
                    CommandManager  = null;
                    DalamudServices.Clear();
                }
            ).ConfigureAwait(false);
        }
    }

    internal static string GetAssetPath
    (
        string assetName
    ) =>
        Path.Combine(DalamudServices.RequireEnvironment().AssetDirectory, assetName);

    private static async Task<AddonConfigFile> LoadAddonConfigFileAsync()
    {
        var configFile = await AddonConfigFile.LoadAsync();
        await configFile.TryMigrateOldConfigs();

        return configFile;
    }

    [Conditional("DEBUG")]
    private static void RegisterDebugHelpers()
    {
        if (PluginInterface is null || CommandManager is null)
            return;

        var hostID = DalamudServices.RequireEnvironment().HostID;

        CommandManager.AddHandler
        (
            $"/atkdebug_{hostID}",
            new CommandInfo(CommandHandler)
            {
                HelpMessage = "开启或关闭 AddonToolkit 调试界面。"
            }
        );

        DebugWindow       = new DebugWindow();
        DebugWindowSystem = new WindowSystem($"AddonToolkit_{hostID}");
        DebugWindowSystem.AddWindow(DebugWindow);
        PluginInterface.UiBuilder.Draw += DrawDebugWindow;
    }

    private static void UnregisterDebugHelpers()
    {
        if (DebugWindow is null)
            return;

        var hostID = DalamudServices.RequireEnvironment().HostID;
        CommandManager?.RemoveHandler($"/atkdebug_{hostID}");

        if (PluginInterface is not null)
            PluginInterface.UiBuilder.Draw -= DrawDebugWindow;

        DebugWindowSystem?.RemoveAllWindows();
        DebugWindowSystem = null;
        DebugWindow       = null;
    }

    private static void DrawDebugWindow() =>
        DebugWindowSystem?.Draw();

    private static void CommandHandler
    (
        string command,
        string arguments
    )
    {
        if (command != $"/atkdebug_{DalamudServices.RequireEnvironment().HostID}") return;

        DebugWindow?.IsOpen = !DebugWindow.IsOpen;
    }

    private static Task DisposeObjectsAsync<T>
    (
        IFramework       framework,
        IReadOnlyList<T> objects,
        Action<T>        dispose
    ) =>
        objects.Count is 0 ?
            Task.CompletedTask :
            framework.Run
            (() =>
                {
                    foreach (var item in objects)
                    {
                        try
                        {
                            dispose(item);
                        }
                        catch (Exception ex)
                        {
                            DLog.Error(ex);
                        }
                    }
                }
            );

    private static unsafe void DisposeDetachedNode
    (
        NodeBase node
    )
    {
        if (node.ResNode is null                 ||
            node.ResNode->ParentNode is not null ||
            node.IsAddonRootNode)
            return;

        node.Dispose();
    }
}
