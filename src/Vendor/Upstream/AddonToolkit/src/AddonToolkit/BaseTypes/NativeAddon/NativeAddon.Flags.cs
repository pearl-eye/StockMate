using ExpandedAtkUnitBase = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitBase;

namespace AddonToolkit.BaseTypes;

public unsafe partial class NativeAddon
{
    /// <summary>
    ///     Disables the close button. Use with caution.
    /// </summary>
    public bool DisableClose
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->ShouldFireCallbackAndHideOrClose = value;
        }
    }

    /// <summary>
    ///     Disables closing animation. (But doesn't actually...)
    /// </summary>
    public bool DisableCloseTransition
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->DisableHideTransition = value;
        }
    }

    /// <summary>
    ///     Gets or sets whether right-clicking the header should show a context menu, for scaling or resetting this addon.
    /// </summary>
    public bool EnableContextMenu
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->EnableTitleBarContextMenu = value;
        }
    } = true;

    /// <summary>
    ///     Gets or sets whether this window should be able to be dragged off-screen.
    /// </summary>
    public bool DisableClamping
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->Flags1A3.UpdateFlag((byte)(1 << 5), value);
        }
    } = true;

    /// <summary>
    ///     Gets or sets whether the context menu for this addon should allow changing the scale.
    /// </summary>
    public bool DisableScaleContextOption
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->DisableUserScaling = value;
        }
    }

    /// <summary>
    ///     Gets or sets whether this addon should close when esc is pressed with no windows focused.
    /// </summary>
    public bool RespectCloseAll { get; set; } = true;

    /// <summary>
    ///     Gets or sets whether this addon should ignore AtkUnitBase.GlobalScale.
    /// </summary>
    public bool IgnoreGlobalScale { get; set; } = false;

    /// <summary>
    ///     获取或设置是否启用原生裁剪碰撞检测。
    /// </summary>
    public bool EnableCollisionClipping
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->EnableCollisionClipping = value;
        }
    } = true;

    /// <summary>
    ///     获取或初始化是否禁用窗口碰撞、聚焦和手柄导航，使鼠标输入穿透窗口。
    /// </summary>
    public bool DisableInteraction { get; init; }

    /// <summary>
    ///     获取或设置是否在切换区域读条时禁止关闭窗口，改为隐藏并在加载完成后恢复显示。
    /// </summary>
    public bool DisableCloseOnLoadScreen
    {
        get;
        set
        {
            field = value;

            if (InternalAddon is not null)
                InternalAddon->DisableCloseOnLoadScreen = value;
        }
    }

    private void UpdateFlags()
    {

        // Disable Native AddonConfig
        InternalAddon->DisableAddonConfig               = true;
        InternalAddon->DisableCloseOnLoadScreen         = DisableCloseOnLoadScreen;
        InternalAddon->ShouldFireCallbackAndHideOrClose = DisableClose;
        InternalAddon->DisableHideTransition            = DisableCloseTransition;
        InternalAddon->EnableTitleBarContextMenu        = EnableContextMenu;
        InternalAddon->DisableUserScaling               = DisableScaleContextOption;
        InternalAddon->EnableCollisionClipping          = EnableCollisionClipping;

        InternalAddon->Flags1A3.UpdateFlag((byte)(1 << 5), DisableClamping);

        if (IsOverlayAddon)
        {
            var expandAddon = (ExpandedAtkUnitBase*)InternalAddon;

            OpenWindowSoundEffectID                    = 0;
            InternalAddon->ShowSoundEffectId           = 0;
            InternalAddon->DisableFocusability         = true;
            InternalAddon->DisableFocusOnShow          = true;
            InternalAddon->DisableHideTransition       = true;
            InternalAddon->DisableShowHideSoundEffects = true;
            InternalAddon->DisableUserScaling          = true;
            InternalAddon->DisableUnfocusedCloseOnEsc  = true;
            InternalAddon->IgnoreUIDisplayMode         = true;
            expandAddon->IgnoreGlobalUIScale           = true;
            expandAddon->IgnoreSystemHideOrClose       = true;

            InternalAddon->Flags1A2.SetFlag((byte)0x2);
            InternalAddon->Flags1A3.SetFlag((byte)0x40);
        }

        if (DisableInteraction)
        {
            InternalAddon->DisableFocusability       = true;
            InternalAddon->DisableFocusOnShow        = true;
            InternalAddon->EnableTitleBarContextMenu = false;
            InternalAddon->Flags1A2.SetFlag((byte)0x2);

            var expandAddon = (ExpandedAtkUnitBase*)InternalAddon;

            expandAddon->DisableWindowCollisionNodeInteraction = true;
        }
    }
}
