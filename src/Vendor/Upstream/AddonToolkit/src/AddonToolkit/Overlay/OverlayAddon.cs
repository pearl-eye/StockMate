using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using Dalamud.Plugin;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Overlay;

internal sealed unsafe class OverlayAddon : NativeAddon
{
    internal OverlayLayer Layer { get; }

    internal bool IsOverlayReady { get; private set; }

    protected override bool UsesWindowConfiguration => false;

    protected override bool CloseOnHide => false;

    private OverlayAddon
    (
        OverlayLayer layer
    )
    {
        Layer           = layer;
        DepthLayer      = layer.DepthLayer;
        IsOverlayAddon  = true;
        HasWindowNode   = false;
        DisableClose    = true;
        RespectCloseAll = false;
    }

    internal static OverlayAddon Create
    (
        OverlayLayer layer
    )
    {
        var addonName = BuildAddonName(layer);

        return new OverlayAddon(layer)
        {
            Title        = addonName,
            InternalName = addonName
        };
    }

    protected override void OnSetupComplete
    (
        AtkUnitBase* addon
    )
    {
        IsOverlayReady = true;
        OverlayHost.OnAddonReady(this);
    }

    protected override void OnUpdate
    (
        AtkUnitBase* addon
    )
    {
        if (!IsOverlayReady)
            return;

        OverlayHost.OnLayerUpdate(Layer);
    }

    protected override void OnScreenSizeChange
    (
        AtkUnitBase* addon,
        int          width,
        int          height
    )
    {
        if (!IsOverlayReady)
            return;

        OverlayHost.OnLayerScaleChanged(Layer);
    }

    protected override void OnGlobalUIScaleChange
    (
        AtkUnitBase* addon
    )
    {
        if (!IsOverlayReady)
            return;

        OverlayHost.OnLayerScaleChanged(Layer);
    }

    protected override void OnFinalize
    (
        AtkUnitBase* addon
    )
    {
        IsOverlayReady = false;
        OverlayHost.OnAddonFinalizing(this);
    }

    internal override void OnInternalDispose() => IsOverlayReady = false;

    private static string BuildAddonName
    (
        OverlayLayer layer
    )
    {
        var pluginName = DalamudServices.RequireEnvironment().HostID;
        var hash       = ComputeFnv1a32(pluginName);
        var suffix = layer switch
        {
            OverlayLayer.Background          => "Back",
            OverlayLayer.BehindUserInterface => "Middle",
            OverlayLayer.AboveUserInterface  => "Higher",
            OverlayLayer.Foreground          => "Front",
            _                                => "Back"
        };

        return $"{ADDON_NAME_PREFIX}_{hash:X8}_{suffix}";
    }

    private static uint ComputeFnv1a32
    (
        string value
    )
    {
        var hash = FNV1A_OFFSET_BASIS;

        foreach (var ch in value)
        {
            hash ^= ch;
            hash *= FNV1A_PRIME;
        }

        return hash;
    }

    #region 常量

    private const string ADDON_NAME_PREFIX  = "ATKOv";
    private const uint   FNV1A_OFFSET_BASIS = 2166136261u;
    private const uint   FNV1A_PRIME        = 16777619u;

    #endregion
}
