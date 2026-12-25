using System.Numerics;
using AddonToolkit.BaseTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.Internal.DragReorder;

internal sealed unsafe class DragReorderEngine
(
    IDragReorderHost host
) : IDisposable
{
    private static DragReorderEngine? ActiveEngine;

    private AtkEventHandle?           viewportHandle;
    private DragReorderIndicatorNode? indicatorNode;
    private NodeBase?                 overlayParent;
    private NodeBase?                 activePreviewNode;
    private NodeBase?                 sourceNode;

    private bool    isPending;
    private bool    isDisposed;
    private bool    isEdgeScrollSubscribed;
    private Vector2 startMouseScreenPos;
    private float   edgeScrollAccumulator;

    public bool IsActive => isPending || IsDragging;

    public bool IsDragging { get; private set; }

    public Vector2 GrabOffsetScreen { get; private set; }

    public Vector2 LastMouseScreenPos { get; private set; }

    public bool BeginPending
    (
        NodeBase itemNode,
        Vector2  mouseScreenPos
    )
    {
        if (isDisposed                 ||
            IsActive                   ||
            ActiveEngine is not null   ||
            !IsContainerInteractable() ||
            AtkStage.Instance()->DragDropManager.IsDragging)
            return false;

        ActiveEngine          = this;
        sourceNode            = itemNode;
        startMouseScreenPos   = mouseScreenPos;
        LastMouseScreenPos    = mouseScreenPos;
        GrabOffsetScreen      = mouseScreenPos - itemNode.ScreenPosition;
        edgeScrollAccumulator = 0.0f;
        isPending             = true;
        IsDragging            = false;

        viewportHandle = AtkEventManager.Instance().RegisterViewport
        (
            [AtkEventType.MouseMove, AtkEventType.MouseUp, AtkEventType.MouseDown, AtkEventType.InputReceived],
            OnViewportEvent
        );

        return true;
    }

    public void RefreshDragPosition()
    {
        if (!IsDragging)
            return;

        if (!IsSessionStillValid())
        {
            Cancel();
            return;
        }

        UpdateDragVisuals(LastMouseScreenPos);
    }

    public void Cancel()
    {
        if (!IsActive)
            return;

        var wasDragging = IsDragging;

        CleanupSession();

        if (!wasDragging)
            return;

        if (host.PlaySoundEffects)
            UIGlobals.PlaySoundEffect(SOUND_CANCEL);

        host.OnDragCancelled();
    }

    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        Cancel();

        if (indicatorNode is { IsDisposed: false })
            indicatorNode.Dispose();

        indicatorNode     = null;
        overlayParent     = null;
        activePreviewNode = null;
    }

    public static Vector2 GetEffectiveScale(NodeBase node)
    {
        var transform = node.ResNode->Transform;
        var scaleX    = MathF.Sqrt((transform.M11 * transform.M11) + (transform.M12 * transform.M12));
        var scaleY    = MathF.Sqrt((transform.M21 * transform.M21) + (transform.M22 * transform.M22));

        if (scaleX > SCALE_EPSILON &&
            scaleY > SCALE_EPSILON)
            return new Vector2(scaleX, scaleY);

        var addonScale = node.ParentAddon is not null ?
                             node.ParentAddon->Scale :
                             1.0f;

        if (addonScale <= SCALE_EPSILON)
            addonScale = 1.0f;

        return new Vector2(addonScale, addonScale);
    }

    public static Vector2 ScreenToLocalPosition
    (
        NodeBase container,
        Vector2  screenPos
    )
    {
        var scale = GetEffectiveScale(container);
        return (screenPos - container.ScreenPosition) / scale;
    }

    public static void DisableSubtreeInteraction(NodeBase node)
    {
        node.RemoveNodeFlags(NodeFlags.HasCollision, NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.Focusable);
        node.ShowClickableCursor = false;

        foreach (var child in node.ChildNodes)
            DisableSubtreeInteraction(child);
    }

    private static NodeBase ResolveOverlayParent(NodeBase fallbackParent)
    {
        if (fallbackParent.ParentAddon is not null &&
            NativeAddon.TryGetByPointer(fallbackParent.ParentAddon, out var nativeAddon))
            return nativeAddon.RootNode;

        return fallbackParent;
    }

    private static void EnsureTopmostInOverlay
    (
        NodeBase node,
        NodeBase targetParent
    )
    {
        if (node.ParentNode != targetParent)
        {
            node.AttachNode(targetParent);
            return;
        }

        if (targetParent.ChildNodes.Count > 0 &&
            targetParent.ChildNodes[^1]   == node)
            return;

        node.DetachNode();
        node.AttachNode(targetParent);
    }

    private bool IsContainerInteractable()
    {
        var container = host.ContainerNode;

        if (container.IsDisposed ||
            !container.IsVisible)
            return false;

        var addon = container.ParentAddon;
        return addon is null || addon->IsVisible;
    }

    private bool IsSessionStillValid() =>
        sourceNode is { IsDisposed: false } &&
        IsContainerInteractable();

    private void OnViewportEvent(AtkEventArgs args)
    {
        if (!IsActive)
            return;

        if (!IsSessionStillValid())
        {
            Cancel();
            return;
        }

        switch (args.EventType)
        {
            case AtkEventType.MouseMove:
                HandleMouseMove(args);
                break;

            case AtkEventType.MouseUp:
                HandleMouseUp(args);
                break;

            case AtkEventType.MouseDown:
                if (IsDragging &&
                    args.IsRightClick)
                {
                    args.SetHandled();
                    Cancel();
                }

                break;

            case AtkEventType.InputReceived:
                if (IsDragging                 &&
                    args.EventData is not null &&
                    args.EventData->InputData.InputId == CANCEL_INPUT_ID)
                {
                    args.SetHandled();
                    Cancel();
                }

                break;
        }
    }

    private void HandleMouseMove(AtkEventArgs args)
    {
        var mousePos = args.MousePosition;
        LastMouseScreenPos = mousePos;

        if (isPending &&
            !IsDragging)
        {
            if (MathF.Abs(mousePos.X - startMouseScreenPos.X) <= DRAG_THRESHOLD_PX &&
                MathF.Abs(mousePos.Y - startMouseScreenPos.Y) <= DRAG_THRESHOLD_PX)
                return;

            StartDragging();
        }

        if (!IsDragging)
            return;

        UpdateDragVisuals(mousePos);
        UpdateEdgeScrollSubscription(mousePos);
    }

    private void StartDragging()
    {
        isPending  = false;
        IsDragging = true;

        sourceNode?.HideTooltip();
        AtkCursorManager.SetOverride(AtkCursor.CursorType.Grab);

        if (host.PlaySoundEffects)
            UIGlobals.PlaySoundEffect(SOUND_PICKUP);

        var targetOverlay = ResolveOverlayParent(host.ContainerNode);
        overlayParent = targetOverlay;

        if (indicatorNode is null ||
            indicatorNode.IsDisposed)
        {
            indicatorNode = new DragReorderIndicatorNode
            {
                IsVisible = false
            };
        }

        EnsureTopmostInOverlay(indicatorNode, targetOverlay);

        activePreviewNode = host.OnDragStarted();

        if (activePreviewNode is { IsDisposed: false })
        {
            DisableSubtreeInteraction(activePreviewNode);
            EnsureTopmostInOverlay(activePreviewNode, targetOverlay);
            activePreviewNode.IsVisible = true;
        }
    }

    private void UpdateDragVisuals(Vector2 mouseScreenPos)
    {
        if (activePreviewNode is { IsDisposed: false } &&
            overlayParent is { IsDisposed: false })
        {
            var targetScreenPos = mouseScreenPos - GrabOffsetScreen;
            activePreviewNode.Position = ScreenToLocalPosition(overlayParent, targetScreenPos);
        }

        var indicatorLayout = host.OnDragMoved(mouseScreenPos);

        if (!IsDragging)
            return;

        UpdateIndicatorVisual(indicatorLayout);
    }

    private void UpdateIndicatorVisual(DragReorderIndicatorLayout? layout)
    {
        if (indicatorNode is null ||
            indicatorNode.IsDisposed)
            return;

        if (layout is not { } value ||
            overlayParent is null   ||
            overlayParent.IsDisposed)
        {
            indicatorNode.IsVisible = false;
            return;
        }

        var container      = host.ContainerNode;
        var containerScale = GetEffectiveScale(container);
        var overlayScale   = GetEffectiveScale(overlayParent);
        var screenPos      = container.ScreenPosition + (value.LocalPosition * containerScale);
        var localSize      = value.LocalSize * (containerScale               / overlayScale);

        indicatorNode.IsVertical = value.IsVertical;
        indicatorNode.Size       = localSize;
        indicatorNode.Position   = (screenPos - overlayParent.ScreenPosition) / overlayScale;
        indicatorNode.IsVisible  = true;
    }

    private void HandleMouseUp(AtkEventArgs args)
    {
        if (!args.IsLeftClick)
            return;

        if (IsDragging)
        {
            var playSounds = host.PlaySoundEffects;

            CleanupSession();

            if (playSounds)
                UIGlobals.PlaySoundEffect(SOUND_DROP);

            host.OnDragCommitted();
            return;
        }

        CleanupSession();
        host.OnClickFallback();
    }

    private void UpdateEdgeScrollSubscription(Vector2 mousePos)
    {
        var velocity = host.ComputeEdgeScrollVelocity(mousePos);

        if (MathF.Abs(velocity) > SCALE_EPSILON)
            SubscribeEdgeScroll();
        else
            UnsubscribeEdgeScroll();
    }

    private void SubscribeEdgeScroll()
    {
        if (isEdgeScrollSubscribed ||
            IFramework.Instance().IsFrameworkUnloading)
            return;

        edgeScrollAccumulator        =  0.0f;
        isEdgeScrollSubscribed       =  true;
        IFramework.Instance().Update += OnEdgeScrollUpdate;
    }

    private void UnsubscribeEdgeScroll()
    {
        if (!isEdgeScrollSubscribed)
            return;

        isEdgeScrollSubscribed = false;
        edgeScrollAccumulator  = 0.0f;

        if (!IFramework.Instance().IsFrameworkUnloading)
            IFramework.Instance().Update -= OnEdgeScrollUpdate;
    }

    private void OnEdgeScrollUpdate(IFramework framework)
    {
        if (!IsDragging)
        {
            UnsubscribeEdgeScroll();
            return;
        }

        if (!IsSessionStillValid())
        {
            Cancel();
            return;
        }

        var velocity = host.ComputeEdgeScrollVelocity(LastMouseScreenPos);
        var speed    = MathF.Abs(velocity);

        if (speed <= SCALE_EPSILON)
        {
            UnsubscribeEdgeScroll();
            return;
        }

        var interval = EDGE_SCROLL_MAX_INTERVAL_SEC -
                       ((EDGE_SCROLL_MAX_INTERVAL_SEC - EDGE_SCROLL_MIN_INTERVAL_SEC) * Math.Clamp(speed, 0.0f, 1.0f));
        edgeScrollAccumulator += (float)framework.UpdateDelta.TotalSeconds;

        if (edgeScrollAccumulator < interval)
            return;

        edgeScrollAccumulator = 0.0f;
        host.OnEdgeScrollStep
        (
            velocity < 0.0f ?
                -1 :
                1
        );

        if (IsDragging)
            UpdateDragVisuals(LastMouseScreenPos);
    }

    private void CleanupSession()
    {
        var wasDragging = IsDragging;

        isPending  = false;
        IsDragging = false;

        if (ActiveEngine == this)
            ActiveEngine = null;

        UnsubscribeEdgeScroll();

        viewportHandle?.Dispose();
        viewportHandle = null;

        if (wasDragging)
            AtkCursorManager.ResetOverride();

        if (activePreviewNode is { IsDisposed: false })
            activePreviewNode.IsVisible = false;

        if (indicatorNode is { IsDisposed: false })
            indicatorNode.IsVisible = false;

        activePreviewNode = null;
        sourceNode        = null;
    }

    #region 常量

    private const float DRAG_THRESHOLD_PX            = 6.0f;
    private const float SCALE_EPSILON                = 0.0001f;
    private const float EDGE_SCROLL_MAX_INTERVAL_SEC = 0.16f;
    private const float EDGE_SCROLL_MIN_INTERVAL_SEC = 0.055f;
    private const int   CANCEL_INPUT_ID              = 1;
    private const uint  SOUND_PICKUP                 = 1;
    private const uint  SOUND_DROP                   = 2;
    private const uint  SOUND_CANCEL                 = 3;

    #endregion
}
