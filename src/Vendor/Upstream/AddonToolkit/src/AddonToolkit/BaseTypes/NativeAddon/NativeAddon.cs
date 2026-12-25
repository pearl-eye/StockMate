using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Enums;
using AddonToolkit.Internal.Navigation;
using AddonToolkit.Nodes;

namespace AddonToolkit.BaseTypes;

/// <summary>
///     Implementation of a custom native addon (AtkUnitBase).
/// </summary>
public unsafe partial class NativeAddon
{
    private PinnedGCHandle<NativeAddon>? disposeHandle;

    /// <summary>
    ///     Pointer to the contained addon. This is also accessible via <see cref="op_Implicit" />
    /// </summary>
    protected internal AtkUnitBase* InternalAddon { get; private set; }

    private bool navigationDirty;

    /// <summary>
    ///     获取或设置是否由界面自动重建手柄导航图。
    /// </summary>
    public bool AutoNavigation
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;

            if (value)
                MarkNavigationDirty();
        }
    } = true;

    /// <summary>
    ///     获取或设置手柄导航到达边缘时的回绕方式。
    /// </summary>
    public NavigationWrapMode NavigationWrapMode
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            MarkNavigationDirty();
        }
    } = NavigationWrapMode.None;

    internal void MarkNavigationDirty() =>
        navigationDirty = true;

    /// <summary>
    ///     立即重建当前界面的手柄导航图。
    /// </summary>
    public void RebuildNavigation()
    {
        navigationDirty = false;
        ControllerNavigationSolver.Rebuild(this);
    }

    internal bool ConsumeNavigationDirty()
    {
        if (!navigationDirty)
            return false;

        navigationDirty = false;
        return true;
    }

    /// <summary>
    ///     Gets the window node for this addon, or null when <see cref="HasWindowNode" /> is false or the addon is an overlay.
    /// </summary>
    protected internal WindowNode? WindowNode { get; private set; }

    /// <summary>
    ///     Root node for this NativeAddon.
    /// </summary>
    public ResNode RootNode { get; private set; } = null!;

    /// <summary>
    ///     Triggers a window update via AtkUnitBase.SetSize(...), to have the game recalculate NodeFlags.Anchor{Direction}.
    /// </summary>
    protected void UpdateAnchoringLayout()
        => SetWindowSize(Size);

    /// <summary>
    ///     Converts this instance to a AtkUnitBase for seamless game interop.
    /// </summary>
    public static implicit operator AtkUnitBase*
    (
        NativeAddon addon
    ) => addon.InternalAddon;

    protected internal void AllocateAddon
    (
        uint      atkValueCount = 0,
        AtkValue* atkValues     = null
    )
    {
        if (InternalAddon is not null)
        {
            DLog.Warning("界面分配过内存了，不能重复分配。");
            return;
        }

        var currentAddonCount = RaptureAtkUnitManager.Instance()->AllLoadedUnitsList.Count;

        if (currentAddonCount >= 200)
        {
            DLog.Warning
                ($"当前界面数量接近上限（{currentAddonCount}/250），请确保未将自定义界面用作覆盖层。");
        }

        if (currentAddonCount >= 225)
        {
            DLog.Error($"当前 Addon 数量过多（{currentAddonCount}/250），放弃了界面创建。");
            return;
        }

        if (InternalName.Length is 0)
            throw new NullReferenceException("InternalName is empty, this is not allowed.");

        DLog.Verbose($"[{InternalName}] 为原生界面分配内存。");

        InternalAddon = IMemorySpace.GetUISpace()->CreateChecked<AtkUnitBase>();
        isFinalized   = false;

        RegisterVirtualTable();

        RootNode = new ResNode
        {
            NodeID          = 1,
            NodeFlags       = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.Fill,
            IsAddonRootNode = true,
            Style           = Style,
            OwnerAddon      = this
        };

        if (!IsOverlayAddon &&
            HasWindowNode)
            WindowNode = new WindowNode(Style, ShowWindowHeader)
            {
                NodeID = 2
            };

        InternalAddon->NameString = InternalName;

        InternalAddon->ShowSoundEffectId = (short)OpenWindowSoundEffectID;

        UpdateFlags();

        disposeHandle = new PinnedGCHandle<NativeAddon>(this);

        var       localRef   = InternalAddon;
        using var nameString = new Utf8String(InternalName);

        AtkStage.Instance()->RaptureAtkUnitManager->InitializeAddon(&localRef, nameString.StringPtr, atkValueCount, atkValues);

        if (localRef is null)
        {
            Dispose();
            throw new Exception("Failed to initialize addon!");
        }

        ApplyParentRelations();
    }

    private void SetInitialState()
    {
        WindowNode?.SetTitle(Title.ToString(), Subtitle?.ToString() ?? string.Empty);

        InternalAddon->ShowSoundEffectId = (short)OpenWindowSoundEffectID;

        if (!UsesWindowConfiguration)
        {
            SetWindowSize(Size);
            return;
        }

        var addonConfig = LoadAddonConfig();

        if (addonConfig.Position != Vector2.Zero && RememberClosePosition)
        {
            var clampedPosition = GetScreenClampedPosition(addonConfig.Position);
            InternalAddon->SetPosition((short)clampedPosition.X, (short)clampedPosition.Y);
        }
        else
        {
            var screenSize      = new Vector2(AtkStage.Instance()->ScreenSize.Width, AtkStage.Instance()->ScreenSize.Height);
            var defaultPosition = (screenSize / 2.0f) - (Size / 2.0f);
            InternalAddon->SetPosition((short)defaultPosition.X, (short)defaultPosition.Y);
        }

        if (addonConfig.Scale is not 1.0f)
        {
            var newScale = Math.Clamp(addonConfig.Scale, 0.25f, 6.0f);

            InternalAddon->SetScale(newScale, true);
        }

        SetWindowSize(Size);

        if (LastClosePosition != Vector2.Zero && RememberClosePosition)
        {
            var clampedPosition = GetScreenClampedPosition(LastClosePosition);
            InternalAddon->SetPosition((short)clampedPosition.X, (short)clampedPosition.Y);
        }
    }
}
