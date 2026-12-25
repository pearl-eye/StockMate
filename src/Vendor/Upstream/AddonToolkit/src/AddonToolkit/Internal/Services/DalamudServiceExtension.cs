using Dalamud.Plugin.Services;

namespace AddonToolkit.Internal.Services;

internal static class DalamudServiceExtension
{
    extension<TService>(TService) where TService : IDalamudService
    {
        internal static TService Instance() => DalamudServices.Require().Get<TService>();
    }
}
