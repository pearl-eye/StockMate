using AddonToolkit.Interfaces;
using Dalamud.IoC;
using Dalamud.Plugin.Services;

namespace AddonToolkit.Internal.Services;

internal sealed class DalamudServices
{
    internal static DalamudServices? Current     { get; private set; }
    internal static IATKEnvironment? Environment { get; private set; }

    internal static bool IsInitialized => 
        Current is not null && Environment is not null;

    [PluginService]
    internal IFramework Framework { get; private set; } = null!;

    [PluginService]
    internal IAddonLifecycle AddonLifecycle { get; private set; } = null!;

    [PluginService]
    internal IGameInteropProvider GameInterop { get; private set; } = null!;

    [PluginService]
    internal IDataManager DataManager { get; private set; } = null!;

    [PluginService]
    internal ITextureProvider TextureProvider { get; private set; } = null!;

    [PluginService]
    internal ISeStringEvaluator SeStringEvaluator { get; private set; } = null!;

    [PluginService]
    internal IPluginLog Log { get; private set; } = null!;

    internal static void Initialize
    (
        DalamudServices services,
        IATKEnvironment environment
    )
    {
        Current     = services;
        Environment = environment;
    }

    internal static void Clear()
    {
        Current     = null;
        Environment = null;
    }

    internal TService Get<TService>() where TService : IDalamudService =>
        typeof(TService) switch
        {
            var type when type == typeof(IFramework)           => (TService)Framework,
            var type when type == typeof(IAddonLifecycle)      => (TService)AddonLifecycle,
            var type when type == typeof(IGameInteropProvider) => (TService)GameInterop,
            var type when type == typeof(IDataManager)         => (TService)DataManager,
            var type when type == typeof(ITextureProvider)     => (TService)TextureProvider,
            var type when type == typeof(ISeStringEvaluator)   => (TService)SeStringEvaluator,
            var type when type == typeof(IPluginLog)           => (TService)Log,
            _                                                  => throw new NotSupportedException($"AddonToolkit 未注入服务 {typeof(TService).Name}。")
        };

    internal static DalamudServices Require() =>
        Current ?? throw new InvalidOperationException("AddonToolkit 尚未初始化。");

    internal static IATKEnvironment RequireEnvironment() =>
        Environment ?? throw new InvalidOperationException("AddonToolkit 尚未初始化。");
}
