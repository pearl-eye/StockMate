using AddonToolkit.Styles;
using StockMate.Presentation;

namespace StockMate.NativeUi;

internal static class NativeStyleResolver
{
    public static readonly NativeWindowStylePreset[] AllPresets = NativeStyleCatalog.AllPresets;

    public static UIStyle Resolve(NativeWindowStylePreset preset) => preset switch
    {
        NativeWindowStylePreset.Island => UIStyles.Island,
        NativeWindowStylePreset.OccultCrescent => UIStyles.OccultCrescent,
        NativeWindowStylePreset.BlueMage => UIStyles.BlueMage,
        NativeWindowStylePreset.CosmicExploration => UIStyles.CosmicExploration,
        NativeWindowStylePreset.Lobby => UIStyles.Lobby,
        _ => UIStyles.Standard,
    };

    public static string GetDisplayLabel(NativeWindowStylePreset preset) => NativeStyleCatalog.GetDisplayLabel(preset);

    public static string GetShortLabel(NativeWindowStylePreset preset) => NativeStyleCatalog.GetShortLabel(preset);
}
