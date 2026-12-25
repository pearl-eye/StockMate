using System.Numerics;
using AddonToolkit.Nodes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Action = System.Action;

namespace AddonToolkit.MapOverlay;

/// <summary>
///     大地图覆盖节点的抽象基类，负责世界坐标投影、可见性联动、交互事件及跟随鼠标的悬浮提示。
/// </summary>
public abstract unsafe class MapOverlayNode : ResNode
{
    private Action?          onClick;
    private Action?          onRightClick;
    private Action<bool>?    onHoverChanged;
    private ReadOnlySeString textTooltip;

    private uint    mapID;
    private bool    allowAnyMap;
    private Vector2 worldPosition;
    private Vector2 pixelOffset;
    private Vector2 anchor        = new(0.5f, 0.5f);
    private float   baseScale     = 1f;
    private bool    isUserVisible = true;

    private MapMarkerScaleMode       scaleMode      = MapMarkerScaleMode.FixedScreenSize;
    private MapOverlayVisibilityMode visibilityMode = MapOverlayVisibilityMode.Always;

    private Vector2 cachedCenteredTexture;
    private bool    hasValidMapRow;
    private bool    isProjectionDirty = true;
    private bool    isLayoutDirty     = true;
    private bool    interactionRegistered;

    internal MapOverlayLayer? OwnerLayer { get; set; }

    /// <summary>
    ///     获取或设置该节点绑定的地图 ID；当 <see cref="AllowAnyMap" /> 为 <see langword="false" /> 时仅在该地图上显示。
    /// </summary>
    public uint MapID
    {
        get => mapID;
        set
        {
            if (mapID == value)
                return;

            var previousMapID = mapID;
            mapID             = value;
            isProjectionDirty = true;
            isLayoutDirty     = true;
            OwnerLayer?.NotifyNodeMapBindingChanged(this, previousMapID, allowAnyMap);
        }
    }

    /// <summary>
    ///     获取或设置该节点是否允许在任意地图上显示。
    /// </summary>
    public bool AllowAnyMap
    {
        get => allowAnyMap;
        set
        {
            if (allowAnyMap == value)
                return;

            var previousAllowAnyMap = allowAnyMap;
            allowAnyMap       = value;
            isProjectionDirty = true;
            isLayoutDirty     = true;
            OwnerLayer?.NotifyNodeMapBindingChanged(this, mapID, previousAllowAnyMap);
        }
    }

    /// <summary>
    ///     获取或设置该节点在游戏世界 XZ 平面上的坐标。
    /// </summary>
    public Vector2 WorldPosition
    {
        get => worldPosition;
        set
        {
            if (worldPosition == value)
                return;

            worldPosition     = value;
            isProjectionDirty = true;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置该节点在地图视口内的额外像素偏移。
    /// </summary>
    public Vector2 PixelOffset
    {
        get => pixelOffset;
        set
        {
            if (pixelOffset == value)
                return;

            pixelOffset = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置该节点的归一化锚点（<c>(0.5, 0.5)</c> 表示节点中心对齐目标坐标）。
    /// </summary>
    public Vector2 Anchor
    {
        get => anchor;
        set
        {
            if (anchor == value)
                return;

            anchor = value;
            Origin = Size * anchor;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置该节点随地图缩放的行为模式。
    /// </summary>
    public MapMarkerScaleMode ScaleMode
    {
        get => scaleMode;
        set
        {
            if (scaleMode == value)
                return;

            scaleMode = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置该节点的基础缩放倍率，默认为 <c>1.0</c>。
    /// </summary>
    public float BaseScale
    {
        get => baseScale;
        set
        {
            if (baseScale.Equals(value))
                return;

            baseScale = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置该节点在同一图层内的渲染排序权重，数值越大越靠上。
    /// </summary>
    public int ZOrder
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            OwnerLayer?.NotifyNodeOrderChanged();
        }
    }

    /// <summary>
    ///     获取或设置该节点与大地图原生显示开关的联动可见性策略。
    /// </summary>
    public MapOverlayVisibilityMode VisibilityMode
    {
        get => visibilityMode;
        set
        {
            if (visibilityMode == value)
                return;

            visibilityMode = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置该节点的用户可见状态。
    /// </summary>
    public override bool IsVisible
    {
        get => isUserVisible;
        set
        {
            if (isUserVisible == value)
                return;

            isUserVisible = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取该节点当前是否实际可见。
    /// </summary>
    public bool IsActuallyVisible =>
        ResNode is not null && ResNode->IsActuallyVisible;

    /// <summary>
    ///     获取鼠标当前是否悬停在该节点上。
    /// </summary>
    public bool IsHovered { get; private set; }

    /// <summary>
    ///     获取该节点的悬浮提示当前是否正在显示。
    /// </summary>
    public bool TooltipShowing { get; private set; }

    /// <summary>
    ///     获取该节点当前是否具备交互能力（含悬浮提示、点击或悬停回调）。
    /// </summary>
    public bool IsInteractive =>
        !textTooltip.IsEmpty || onClick is not null || onRightClick is not null || onHoverChanged is not null;

    /// <summary>
    ///     获取该节点当前是否绑定了鼠标左键或右键点击回调。
    /// </summary>
    public bool HasClickAction =>
        onClick is not null || onRightClick is not null;

    /// <summary>
    ///     获取或设置鼠标左键点击该节点时触发的回调。
    /// </summary>
    public Action? OnClick
    {
        get => onClick;
        set
        {
            onClick = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置鼠标右键点击该节点时触发的回调。
    /// </summary>
    public Action? OnRightClick
    {
        get => onRightClick;
        set
        {
            onRightClick = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置鼠标悬停状态变化时触发的回调。
    /// </summary>
    public Action<bool>? OnHoverChanged
    {
        get => onHoverChanged;
        set
        {
            onHoverChanged = value;
            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     获取或设置鼠标悬停在该节点上时显示的跟随鼠标悬浮提示文本。
    /// </summary>
    public override ReadOnlySeString TextTooltip
    {
        get => textTooltip;
        set
        {
            textTooltip = value;

            if (textTooltip.IsEmpty && TooltipShowing)
            {
                HideTooltip();
                TooltipShowing = false;
            }

            MarkLayoutDirty();
        }
    }

    /// <summary>
    ///     指示该节点是否需要在每帧地图更新时都执行 <see cref="OnMapUpdate" />。
    /// </summary>
    protected virtual bool RequiresPerFrameUpdate => false;

    internal bool NeedsPerFrameUpdate => RequiresPerFrameUpdate;

    internal bool UpdateOnMap
    (
        in MapViewportTransform  viewport,
        bool                     showMapMarkers,
        bool                     showMapText,
        bool                     isControlPressed,
        MapOverlayVisibilityMode layerVisibilityMode,
        bool                     layerVisible,
        bool                     forceRelayout
    )
    {
        if (ResNode is null || IsDisposed)
            return false;

        if (RequiresPerFrameUpdate)
            OnMapUpdate(in viewport);

        var effectiveMode = visibilityMode | layerVisibilityMode;
        var visible       = isUserVisible && layerVisible && (allowAnyMap || mapID == viewport.MapID);

        if (visible && effectiveMode.HasFlag(MapOverlayVisibilityMode.FollowMapMarkers) && !showMapMarkers)
            visible = false;

        if (visible && effectiveMode.HasFlag(MapOverlayVisibilityMode.FollowMapText) && !showMapText)
            visible = false;

        if (visible && effectiveMode.HasFlag(MapOverlayVisibilityMode.HideOnControlKey) && isControlPressed)
            visible = false;

        var centeredTexture = Vector2.Zero;

        if (visible)
        {
            if (allowAnyMap && mapID is 0)
            {
                centeredTexture = MapViewportTransform.WorldToCenteredTexture(worldPosition, viewport.SizeFactor, viewport.MapOffset);
            }
            else
            {
                EnsureProjectionCache();

                if (hasValidMapRow)
                    centeredTexture = cachedCenteredTexture;
                else
                    visible = false;
            }
        }

        base.IsVisible = visible;

        if (!visible)
        {
            ClearHoverAndTooltip();
        }
        else if (forceRelayout || isLayoutDirty || RequiresPerFrameUpdate)
        {
            var finalScale = scaleMode is MapMarkerScaleMode.ScaleWithMap ?
                                 baseScale * viewport.MapScale :
                                 baseScale;

            Scale = new Vector2(finalScale, finalScale);

            var currentOrigin = Size * anchor;
            Origin = currentOrigin;

            var viewportPos = viewport.CenteredTextureToViewport(centeredTexture) + pixelOffset;
            Position      = viewportPos - currentOrigin;
            isLayoutDirty = false;
        }

        return SyncInteractivity(visible);
    }

    internal void UpdateTooltipFollowMouse()
    {
        if (ParentAddon is null || !TooltipShowing || !IsActuallyVisible)
            return;

        ShowTooltipFollowingMouse();
    }

    internal void ClearHoverAndTooltip()
    {
        if (TooltipShowing)
        {
            HideTooltip();
            TooltipShowing = false;
        }

        if (IsHovered)
        {
            IsHovered = false;
            onHoverChanged?.Invoke(false);
        }
    }

    internal void MarkLayoutDirty()
    {
        isLayoutDirty = true;
        OwnerLayer?.MarkLayoutDirty();
    }

    /// <summary>
    ///     当 <see cref="RequiresPerFrameUpdate" /> 为 <see langword="true" /> 时，每帧在计算地图投影前调用。
    /// </summary>
    /// <param name="viewport">当前大地图视口投影参数。</param>
    protected virtual void OnMapUpdate
    (
        in MapViewportTransform viewport
    )
    {
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        Origin = Size * anchor;
        MarkLayoutDirty();
    }

    /// <inheritdoc />
    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (disposing)
            ClearHoverAndTooltip();

        base.Dispose(disposing, isNativeDestructor);
    }

    private void EnsureProjectionCache()
    {
        if (!isProjectionDirty)
            return;

        isProjectionDirty = false;

        if (!IDataManager.Instance().GetExcelSheet<Map>().TryGetRow(mapID, out var mapRow))
        {
            hasValidMapRow        = false;
            cachedCenteredTexture = Vector2.Zero;
            return;
        }

        hasValidMapRow = true;
        cachedCenteredTexture = MapViewportTransform.WorldToCenteredTexture
        (
            worldPosition,
            mapRow.SizeFactor / 100f,
            new Vector2(mapRow.OffsetX, mapRow.OffsetY)
        );
    }

    private bool SyncInteractivity
    (
        bool effectiveVisible
    )
    {
        if (ResNode is null)
            return false;

        var interactive = IsInteractive;

        switch (interactive, interactionRegistered)
        {
            case (true, false):
                RegisterInteractionEvents();
                break;

            case (false, true):
                UnregisterInteractionEvents();
                break;
        }

        var hasCollisionState   = (ResNode->NodeFlags & INTERACTIVE_NODE_FLAGS) == INTERACTIVE_NODE_FLAGS;
        var needsCollisionState = interactive && effectiveVisible;

        if (hasCollisionState == needsCollisionState)
            return false;

        if (needsCollisionState)
            AddNodeFlags(INTERACTIVE_NODE_FLAGS);
        else
            RemoveNodeFlags(INTERACTIVE_NODE_FLAGS);

        return true;
    }

    private void RegisterInteractionEvents()
    {
        AddEvent(AtkEventType.MouseOver, OnMouseOverEvent);
        AddEvent(AtkEventType.MouseMove, OnMouseMoveEvent);
        AddEvent(AtkEventType.MouseOut,  OnMouseOutEvent);
        AddEvent(AtkEventType.MouseDown, OnMouseDownEvent);
        interactionRegistered = true;
    }

    private void UnregisterInteractionEvents()
    {
        RemoveEvent(AtkEventType.MouseOver, OnMouseOverEvent);
        RemoveEvent(AtkEventType.MouseMove, OnMouseMoveEvent);
        RemoveEvent(AtkEventType.MouseOut,  OnMouseOutEvent);
        RemoveEvent(AtkEventType.MouseDown, OnMouseDownEvent);
        interactionRegistered = false;
    }

    private void OnMouseOverEvent
    (
        AtkEventArgs args
    )
    {
        if (ParentAddon is null)
            return;

        if (!IsHovered)
        {
            IsHovered = true;
            onHoverChanged?.Invoke(true);
        }

        if (!textTooltip.IsEmpty)
        {
            ShowTooltipFollowingMouse();
            TooltipShowing = true;
        }

        args.SetHandled(true);
    }

    private static void OnMouseMoveEvent
    (
        AtkEventArgs args
    ) =>
        args.SetHandled(true);

    private void OnMouseOutEvent
    (
        AtkEventArgs args
    )
    {
        if (ParentAddon is null)
            return;

        ClearHoverAndTooltip();
    }

    private void OnMouseDownEvent
    (
        AtkEventArgs args
    )
    {
        switch (args.EventData->MouseData.ButtonId)
        {
            case 0:
                onClick?.Invoke();
                break;

            case 1:
                onRightClick?.Invoke();
                break;
        }

        args.SetHandled(true);
    }

    private void ShowTooltipFollowingMouse()
    {
        if (ParentAddon is null || textTooltip.IsEmpty)
            return;

        using var utf8 = new Utf8String(textTooltip.Data.Span);

        var tooltipArgs = new AtkTooltipManager.AtkTooltipArgs
        {
            TextArgs =
            {
                AtkArrayType = 0,
                Text         = utf8.StringPtr
            }
        };

        AtkStage.Instance()->TooltipManager.ShowTooltip(AtkTooltipType.Text, ParentAddon->Id, null, &tooltipArgs, null, true);
    }

    #region 常量

    private const NodeFlags INTERACTIVE_NODE_FLAGS = NodeFlags.HasCollision | NodeFlags.RespondToMouse | NodeFlags.EmitsEvents;

    #endregion
}
