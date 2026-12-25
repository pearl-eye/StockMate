using System.Numerics;
using AddonToolkit.Nodes;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.MapOverlay;

internal static unsafe class AreaMapOverlayHost
{
    private static readonly List<MapOverlayLayer> ActiveLayers = [];

    private static ResNode?         ClippingContainerNode;
    private static AreaMapFlagNode? FlagNode;
    private static AtkEventHandle?  ViewportEventHandle;

    private static bool IsLifecycleRegistered;
    private static bool LayerOrderDirty;
    private static bool PendingCollisionSync;
    private static bool ShowingInteractCursor;
    private static bool HasLastState;

    private static MapViewportTransform LastTransform;
    private static bool                 LastShowMapMarkers;
    private static bool                 LastShowMapText;
    private static bool                 LastControlPressed;
    private static bool                 LastShowFlag;

    internal static void RegisterLayer
    (
        MapOverlayLayer layer
    )
    {
        if (ActiveLayers.Contains(layer))
            return;

        ActiveLayers.Add(layer);
        SortLayers();
        LayerOrderDirty = true;

        if (!IsLifecycleRegistered)
        {
            IsLifecycleRegistered = true;

            var lifecycle = IAddonLifecycle.Instance();
            lifecycle.RegisterListener(AddonEvent.PostSetup,   ADDON_NAME, OnAreaMapLifecycle);
            lifecycle.RegisterListener(AddonEvent.PreUpdate,   ADDON_NAME, OnAreaMapLifecycle);
            lifecycle.RegisterListener(AddonEvent.PreFinalize, ADDON_NAME, OnAreaMapLifecycle);

            var addon = RaptureAtkUnitManager.Instance()->GetAddonByName(ADDON_NAME);

            if (addon is not null && addon->IsReady)
                OnAttach((AddonAreaMap*)addon);
        }
        else if (ClippingContainerNode is not null)
        {
            EnsureLayerContainer(layer);
            RebuildContainerOrder();
        }
    }

    internal static void UnregisterLayer
    (
        MapOverlayLayer layer
    )
    {
        if (!ActiveLayers.Remove(layer))
            return;

        layer.DetachAllFromHost();

        if (layer.ContainerNode is not null)
        {
            layer.ContainerNode.Dispose();
            layer.ContainerNode = null;
        }

        PendingCollisionSync = true;

        if (ActiveLayers.Count is not 0)
            return;

        DetachFromCurrentAreaMap();
        UnregisterLifecycle();
    }

    internal static void NotifyLayerOrderChanged()
    {
        if (ActiveLayers.Count <= 1)
            return;

        SortLayers();
        LayerOrderDirty = true;
    }

    internal static void NotifyFlagPreferenceChanged() =>
        HasLastState = false;

    internal static void MarkCollisionSyncNeeded() =>
        PendingCollisionSync = true;

    internal static void Dispose()
    {
        foreach (var layer in ActiveLayers.ToArray())
        {
            layer.DetachAllFromHost();

            if (layer.ContainerNode is not null)
            {
                layer.ContainerNode.Dispose();
                layer.ContainerNode = null;
            }
        }

        ActiveLayers.Clear();
        DetachFromCurrentAreaMap();
        UnregisterLifecycle();
    }

    private static void UnregisterLifecycle()
    {
        if (!IsLifecycleRegistered)
            return;

        IsLifecycleRegistered = false;
        IAddonLifecycle.Instance().UnregisterListener(OnAreaMapLifecycle);
    }

    private static void DetachFromCurrentAreaMap()
    {
        var addon = RaptureAtkUnitManager.Instance()->GetAddonByName(ADDON_NAME);
        OnDetach
        (
            addon is not null ?
                (AddonAreaMap*)addon :
                null
        );
    }

    private static void OnAreaMapLifecycle
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        switch (type)
        {
            case AddonEvent.PostSetup:
                OnAttach((AddonAreaMap*)args.Addon.Address);
                break;

            case AddonEvent.PreUpdate when args.Addon.IsReady:
                OnUpdate((AddonAreaMap*)args.Addon.Address);
                break;

            case AddonEvent.PreFinalize:
                OnDetach((AddonAreaMap*)args.Addon.Address);
                break;
        }
    }

    private static void OnAttach
    (
        AddonAreaMap* addon
    )
    {
        if (addon is null || ClippingContainerNode is not null)
            return;

        var mapComponent = addon->ComponentMap;
        if (mapComponent is null || mapComponent->OwnerNode is null)
            return;

        ClippingContainerNode = new ResNode
        {
            NodeFlags = NodeFlags.Clip | NodeFlags.Visible
        };
        ClippingContainerNode.AttachNode(&mapComponent->OwnerNode->AtkResNode, NodePosition.AfterTarget);

        ViewportEventHandle = AtkEventManager.Instance().RegisterViewport
        (
            [AtkEventType.MouseMove, AtkEventType.MouseDown],
            OnViewportEvent,
            ClippingContainerNode
        );

        foreach (var layer in ActiveLayers)
            EnsureLayerContainer(layer);

        FlagNode = new AreaMapFlagNode();
        FlagNode.AttachNode(ClippingContainerNode);

        HasLastState         = false;
        LayerOrderDirty      = false;
        PendingCollisionSync = true;
    }

    private static void OnUpdate
    (
        AddonAreaMap* addon
    )
    {
        if (addon is null || ClippingContainerNode is null)
            return;

        var agentMap = AgentMap.Instance();
        if (agentMap is null)
            return;

        ref var areaMap      = ref addon->AreaMap;
        var     mapComponent = areaMap.ComponentMap;
        if (mapComponent is null || mapComponent->OwnerNode is null)
            return;

        var ownerResNode = &mapComponent->OwnerNode->AtkResNode;
        ClippingContainerNode.Position = new Vector2(ownerResNode->X,     ownerResNode->Y);
        ClippingContainerNode.Size     = new Vector2(ownerResNode->Width, ownerResNode->Height);

        var baseMapOrigin = mapComponent->BaseMapImage is not null ?
                                new Vector2(mapComponent->BaseMapImage->X, mapComponent->BaseMapImage->Y) :
                                Vector2.Zero;

        var transform = new MapViewportTransform
        (
            agentMap->SelectedMapId,
            agentMap->SelectedTerritoryId,
            agentMap->SelectedMapSizeFactorFloat,
            new Vector2(agentMap->SelectedOffsetX, agentMap->SelectedOffsetY),
            new Vector2(areaMap.MapOffsetX,        areaMap.MapOffsetY),
            mapComponent->MapScale,
            new Vector2(mapComponent->MapWidth, mapComponent->MapHeight),
            baseMapOrigin
        );

        var showMapMarkers   = addon->ShowMapMarkersCheckbox is null || addon->ShowMapMarkersCheckbox->IsChecked;
        var showMapText      = addon->ShowMapTextCheckbox is null    || addon->ShowMapTextCheckbox->IsChecked;
        var isControlPressed = agentMap->IsControlKeyPressed;
        var showFlag         = ShouldShowFlagOnTop();

        var viewportChanged = !HasLastState                          ||
                              transform        != LastTransform      ||
                              showMapMarkers   != LastShowMapMarkers ||
                              showMapText      != LastShowMapText    ||
                              isControlPressed != LastControlPressed ||
                              showFlag         != LastShowFlag;

        HasLastState       = true;
        LastTransform      = transform;
        LastShowMapMarkers = showMapMarkers;
        LastShowMapText    = showMapText;
        LastControlPressed = isControlPressed;
        LastShowFlag       = showFlag;

        if (LayerOrderDirty)
        {
            RebuildContainerOrder();
            LayerOrderDirty = false;
        }

        var collisionDirty = PendingCollisionSync;
        PendingCollisionSync = false;

        foreach (var layer in ActiveLayers)
        {
            if (layer.ContainerNode is null)
                EnsureLayerContainer(layer);

            collisionDirty |= layer.SyncActiveNodesForMap(transform.MapID);

            var forceRelayout = viewportChanged || layer.IsLayoutDirty;
            layer.IsLayoutDirty = false;

            foreach (var node in layer.ActiveNodes)
            {
                if (forceRelayout || node.NeedsPerFrameUpdate)
                {
                    collisionDirty |= node.UpdateOnMap
                    (
                        in transform,
                        showMapMarkers,
                        showMapText,
                        isControlPressed,
                        layer.VisibilityMode,
                        layer.IsVisible,
                        forceRelayout
                    );
                }

                if (node.TooltipShowing)
                    node.UpdateTooltipFollowMouse();
            }
        }

        FlagNode?.UpdateOnMap
        (
            in transform,
            showMapMarkers,
            showMapText,
            isControlPressed,
            MapOverlayVisibilityMode.Always,
            showFlag,
            viewportChanged
        );

        if (collisionDirty)
            addon->UpdateCollisionNodeList(false);
    }

    private static void OnDetach
    (
        AddonAreaMap* addon
    )
    {
        ResetCursorOverride();

        ViewportEventHandle?.Dispose();
        ViewportEventHandle = null;

        foreach (var layer in ActiveLayers)
        {
            layer.DetachAllFromHost();

            if (layer.ContainerNode is not null)
            {
                layer.ContainerNode.Dispose();
                layer.ContainerNode = null;
            }
        }

        FlagNode?.Dispose();
        FlagNode = null;

        ClippingContainerNode?.Dispose();
        ClippingContainerNode = null;

        HasLastState         = false;
        LayerOrderDirty      = false;
        PendingCollisionSync = false;

        if (addon is not null)
            addon->UpdateCollisionNodeList(false);
    }

    private static void EnsureLayerContainer
    (
        MapOverlayLayer layer
    )
    {
        if (ClippingContainerNode is null || layer.ContainerNode is not null)
            return;

        var container = new ResNode();

        if (FlagNode is not null)
            container.AttachNode(FlagNode, NodePosition.BeforeTarget);
        else
            container.AttachNode(ClippingContainerNode);

        layer.ContainerNode = container;
    }

    private static void RebuildContainerOrder()
    {
        if (ClippingContainerNode is null)
            return;

        foreach (var layer in ActiveLayers)
            layer.ContainerNode?.DetachNode();

        FlagNode?.DetachNode();

        foreach (var layer in ActiveLayers)
        {
            layer.ContainerNode ??= new ResNode();
            layer.ContainerNode.AttachNode(ClippingContainerNode);
        }

        FlagNode?.AttachNode(ClippingContainerNode);
        PendingCollisionSync = true;
    }

    private static bool ShouldShowFlagOnTop()
    {
        foreach (var layer in ActiveLayers)
        {
            if (layer is { IsVisible: true, ShowFlagOnTop: true })
                return true;
        }

        return false;
    }

    private static void SortLayers() =>
        ActiveLayers.Sort(static (a, b) => a.ZOrder.CompareTo(b.ZOrder));

    private static void OnViewportEvent
    (
        AtkEventArgs args
    )
    {
        switch (args.EventType)
        {
            case AtkEventType.MouseMove:
                ProcessMouseMove(args.EventData);
                break;

            case AtkEventType.MouseDown:
                ProcessMouseDown(args.EventData);
                break;
        }
    }

    private static void ProcessMouseMove
    (
        AtkEventData* atkEventData
    )
    {
        if (ClippingContainerNode is null)
        {
            ResetCursorOverride();
            return;
        }

        var mapAddon = RaptureAtkUnitManager.Instance()->GetAddonByName(ADDON_NAME);

        if (mapAddon is null                                                               ||
            RaptureAtkModule.Instance()->AtkCollisionManager.IntersectingAddon != mapAddon ||
            mapAddon->NumBlockingAddons is not 0                                           ||
            !ClippingContainerNode.CheckCollision(atkEventData))
        {
            ResetCursorOverride();
            return;
        }

        var anyClickable = false;

        for (var layerIndex = ActiveLayers.Count - 1; layerIndex >= 0 && !anyClickable; layerIndex--)
        {
            var layer = ActiveLayers[layerIndex];
            if (!layer.IsVisible)
                continue;

            var activeNodes = layer.ActiveNodes;

            for (var i = activeNodes.Count - 1; i >= 0; i--)
            {
                var node = activeNodes[i];

                if (!node.HasClickAction || !node.IsActuallyVisible || !node.CheckCollision(atkEventData))
                    continue;

                anyClickable = true;
                break;
            }
        }

        if (anyClickable)
        {
            if (!ShowingInteractCursor)
            {
                AtkCursor.Instance()->SetOverride(AtkCursor.CursorType.Clickable);
                ShowingInteractCursor = true;
            }
        }
        else
        {
            ResetCursorOverride();
        }
    }

    private static void ProcessMouseDown
    (
        AtkEventData* atkEventData
    )
    {
        var buttonID = atkEventData->MouseData.ButtonId;
        if (buttonID is not (0 or 1))
            return;

        if (ClippingContainerNode is null || !HasLastState)
            return;

        var mapAddon = RaptureAtkUnitManager.Instance()->GetAddonByName(ADDON_NAME);

        if (mapAddon is null                     ||
            mapAddon->NumBlockingAddons is not 0 ||
            !ClippingContainerNode.CheckCollision(atkEventData))
            return;

        var isRightClick = buttonID is 1;

        for (var layerIndex = ActiveLayers.Count - 1; layerIndex >= 0; layerIndex--)
        {
            var layer = ActiveLayers[layerIndex];
            if (!layer.IsVisible)
                continue;

            var activeNodes = layer.ActiveNodes;

            for (var i = activeNodes.Count - 1; i >= 0; i--)
            {
                var node = activeNodes[i];

                if (node.IsActuallyVisible && node.CheckCollision(atkEventData))
                    return;
            }
        }

        if (!TryBuildMapClickEventArgs(atkEventData, isRightClick, out var eventArgs))
            return;

        for (var layerIndex = ActiveLayers.Count - 1; layerIndex >= 0; layerIndex--)
        {
            var layer = ActiveLayers[layerIndex];
            if (!layer.IsVisible)
                continue;

            if (isRightClick)
                layer.OnMapRightClick?.Invoke(eventArgs);
            else
                layer.OnMapClick?.Invoke(eventArgs);
        }
    }

    private static bool TryBuildMapClickEventArgs
    (
        AtkEventData*         atkEventData,
        bool                  isRightClick,
        out MapClickEventArgs eventArgs
    )
    {
        eventArgs = default;

        if (ClippingContainerNode is null || LastTransform.MapScale <= 0f || LastTransform.SizeFactor <= 0f)
            return false;

        var containerResNode = ClippingContainerNode.ResNode;
        if (containerResNode is null)
            return false;

        var cumulativeScale = Vector2.One;

        for (var current = containerResNode; current is not null; current = current->ParentNode)
            cumulativeScale *= new Vector2(current->ScaleX, current->ScaleY);

        if (cumulativeScale.X is 0f || cumulativeScale.Y is 0f)
            return false;

        var mouseScreen     = new Vector2(atkEventData->MouseData.PosX, atkEventData->MouseData.PosY);
        var viewportLocal   = (mouseScreen - new Vector2(containerResNode->ScreenX, containerResNode->ScreenY)) / cumulativeScale;
        var centeredTexture = LastTransform.ViewportToCenteredTexture(viewportLocal);
        var worldPosition   = (centeredTexture / LastTransform.SizeFactor) - LastTransform.MapOffset;
        var texturePosition = centeredTexture                              + new Vector2(TEXTURE_CENTER);
        var mapCoordinates  = MapViewportTransform.CenteredTextureToMapCoordinates(centeredTexture, LastTransform.SizeFactor);

        var agentMap = AgentMap.Instance();
        var isCtrl   = agentMap is not null && agentMap->IsControlKeyPressed;

        eventArgs = new MapClickEventArgs
        (
            LastTransform.MapID,
            LastTransform.TerritoryID,
            worldPosition,
            texturePosition,
            mapCoordinates,
            isRightClick,
            isCtrl
        );
        return true;
    }

    private static void ResetCursorOverride()
    {
        if (!ShowingInteractCursor)
            return;

        AtkCursor.Instance()->ResetOverride();
        ShowingInteractCursor = false;
    }

    private sealed class AreaMapFlagNode : MapMarkerNode
    {
        public AreaMapFlagNode()
        {
            IconID         = DEFAULT_FLAG_ICON_ID;
            AllowAnyMap    = true;
            Size           = new Vector2(FLAG_MARKER_SIZE, FLAG_MARKER_SIZE);
            VisibilityMode = MapOverlayVisibilityMode.FollowMapMarkers;
        }

        protected override bool RequiresPerFrameUpdate => true;

        protected override void OnMapUpdate
        (
            in MapViewportTransform viewport
        )
        {
            var agentMap = AgentMap.Instance();

            if (agentMap is null || agentMap->FlagMarkerCount is 0)
            {
                IsVisible = false;
                return;
            }

            ref var flagMarker = ref agentMap->FlagMapMarkers[0];

            if (flagMarker.TerritoryId != viewport.TerritoryID)
            {
                IsVisible = false;
                return;
            }

            if (IconID != flagMarker.MapMarker.IconId && flagMarker.MapMarker.IconId is not 0)
                IconID = flagMarker.MapMarker.IconId;

            WorldPosition = new Vector2(flagMarker.XFloat, flagMarker.YFloat);
            IsVisible     = true;
        }
    }

    #region 常量

    private const string ADDON_NAME           = "AreaMap";
    private const float  TEXTURE_CENTER       = 1024f;
    private const uint   DEFAULT_FLAG_ICON_ID = 60561;
    private const float  FLAG_MARKER_SIZE     = 32f;

    #endregion
}
