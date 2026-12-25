using System.Buffers;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Internal.DragReorder;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public partial class FlexLayoutNode : IDragReorderHost
{
    private readonly Dictionary<NodeBase, DragHandleBinding> dragHandleBindings = [];

    private DragReorderEngine?         dragEngine;
    private FlexDragReorderController? dragReorder;
    private NineGridNode?              defaultDragPreviewNode;
    private NodeBase?                  customDragPreviewNode;

    private NodeBase? pendingDragNode;
    private int       pendingDragIndex = -1;

    private NodeBase? dragSourceNode;
    private int       dragSourceIndex = -1;
    private int       dragTargetIndex = -1;
    private float     dragSourceOriginalAlpha;

    /// <summary>
    ///     获取单轴子节点鼠标拖拽排序控制器（不支持开启 <see cref="Wrap" /> 的多行折行模式）。
    /// </summary>
    public FlexDragReorderController DragReorder
    {
        get
        {
            if (dragReorder is not null)
                return dragReorder;

            dragEngine  = new DragReorderEngine(this);
            dragReorder = new FlexDragReorderController(this, dragEngine, RebindAllDragHandlers);
            return dragReorder;
        }
    }

    NodeBase IDragReorderHost.ContainerNode => this;

    bool IDragReorderHost.PlaySoundEffects => dragReorder is { PlaySoundEffects: true };

    void IDragReorderHost.OnEnabledChanged(bool enabled)
    {
        if (enabled)
            AttachAllDragHandlers();
        else
            DetachAllDragHandlers();
    }

    NodeBase? IDragReorderHost.OnDragStarted()
    {
        var node  = pendingDragNode;
        var index = pendingDragIndex;
        ClearPendingDragState();

        if (node is null ||
            index < 0    ||
            index >= items.Count)
            return null;

        dragSourceNode          = node;
        dragSourceIndex         = index;
        dragTargetIndex         = index;
        dragSourceOriginalAlpha = node.Alpha;

        node.Alpha = dragReorder!.SourceAlpha;

        var preview = ResolveFlexPreviewNode(node);
        dragReorder.OnBegin?.Invoke(node, index);

        return preview;
    }

    DragReorderIndicatorLayout? IDragReorderHost.OnDragMoved(Vector2 mouseScreenPos)
    {
        if (dragSourceIndex < 0 ||
            dragSourceIndex >= items.Count)
        {
            dragEngine?.Cancel();
            return null;
        }

        var localPos      = DragReorderEngine.ScreenToLocalPosition(this, mouseScreenPos);
        var isHorizontal  = Orientation is LayoutOrientation.Horizontal;
        var activeIndices = ArrayPool<int>.Shared.Rent(items.Count);

        try
        {
            var activeCount = CollectActiveIndices(activeIndices);

            if (activeCount <= 1)
            {
                dragTargetIndex = -1;
                return null;
            }

            var fromVisualIndex = -1;

            for (var i = 0; i < activeCount; i++)
                if (activeIndices[i] == dragSourceIndex)
                {
                    fromVisualIndex = i;
                    break;
                }

            if (fromVisualIndex < 0)
            {
                dragTargetIndex = -1;
                return null;
            }

            var cursorMain = isHorizontal ?
                                 localPos.X :
                                 localPos.Y;
            var visualSlot = activeCount;

            for (var i = 0; i < activeCount; i++)
            {
                var child = items[activeIndices[i]].Node;
                var childMid = isHorizontal ?
                                   child.X + (child.Width  * 0.5f) :
                                   child.Y + (child.Height * 0.5f);

                if (cursorMain < childMid)
                {
                    visualSlot = i;
                    break;
                }
            }

            var targetVisualIndex = visualSlot > fromVisualIndex ?
                                        visualSlot - 1 :
                                        visualSlot;
            var targetLogicIndex = activeIndices[targetVisualIndex];
            var canReorder       = dragReorder?.CanReorder;
            var isValid = canReorder is null                  ||
                          targetLogicIndex == dragSourceIndex ||
                          canReorder(dragSourceIndex, targetLogicIndex);

            dragTargetIndex = isValid ?
                                  targetLogicIndex :
                                  -1;

            if (!isValid)
                return null;

            return ComputeFlexIndicatorLayout(activeIndices, activeCount, visualSlot, isHorizontal);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(activeIndices);
        }
    }

    void IDragReorderHost.OnDragCommitted()
    {
        var fromIndex = dragSourceIndex;
        var toIndex   = dragTargetIndex;

        RestoreFlexDragState();

        if (fromIndex < 0            ||
            toIndex   < 0            ||
            fromIndex >= items.Count ||
            toIndex   >= items.Count ||
            fromIndex == toIndex)
            return;

        var canReorder = dragReorder?.CanReorder;

        if (canReorder is not null &&
            !canReorder(fromIndex, toIndex))
            return;

        if (dragReorder is { AutoReorderOnDrop: true })
            MoveNode(fromIndex, toIndex);

        dragReorder?.OnReordered?.Invoke(fromIndex, toIndex);
    }

    void IDragReorderHost.OnDragCancelled()
    {
        var node      = dragSourceNode;
        var fromIndex = dragSourceIndex;

        ClearPendingDragState();
        RestoreFlexDragState();

        if (node is not null &&
            fromIndex >= 0)
            dragReorder?.OnCancel?.Invoke(node, fromIndex);
    }

    void IDragReorderHost.OnClickFallback() =>
        ClearPendingDragState();

    private void CancelDragReorderIfActive() =>
        dragEngine?.Cancel();

    private void RebindAllDragHandlers()
    {
        if (dragReorder is not { Enabled: true })
            return;

        CancelDragReorderIfActive();
        DetachAllDragHandlers();
        AttachAllDragHandlers();
    }

    private void AttachAllDragHandlers()
    {
        foreach (var entry in items)
            AttachDragHandler(entry.Node);
    }

    private void DetachAllDragHandlers()
    {
        foreach (var binding in dragHandleBindings.Values)
            if (!binding.HandleNode.IsDisposed)
                binding.HandleNode.RemoveEvent(AtkEventType.MouseDown, binding.Callback);

        dragHandleBindings.Clear();
    }

    private void AttachDragHandler(NodeBase itemNode)
    {
        if (itemNode.IsDisposed ||
            dragHandleBindings.ContainsKey(itemNode))
            return;

        var handleNode = dragReorder?.DragHandleSelector?.Invoke(itemNode) ?? itemNode;

        if (handleNode.IsDisposed)
            return;

        AtkEventCallback callback = args => OnChildPointerDown(itemNode, args);
        dragHandleBindings[itemNode] = new DragHandleBinding(handleNode, callback);
        handleNode.AddEvent(AtkEventType.MouseDown, callback);
    }

    private void DetachDragHandler(NodeBase itemNode)
    {
        if (!dragHandleBindings.Remove(itemNode, out var binding))
            return;

        if (!binding.HandleNode.IsDisposed)
            binding.HandleNode.RemoveEvent(AtkEventType.MouseDown, binding.Callback);
    }

    private void OnChildPointerDown
    (
        NodeBase     itemNode,
        AtkEventArgs args
    )
    {
        if (dragReorder is not { Enabled: true } ||
            dragEngine is null                   ||
            Wrap                                 ||
            !args.IsLeftClick                    ||
            items.Count <= 1)
            return;

        var index = IndexOfItem(itemNode);

        if (index < 0)
            return;

        if (dragReorder.CanDrag is not null &&
            !dragReorder.CanDrag(itemNode, index))
            return;

        pendingDragNode  = itemNode;
        pendingDragIndex = index;

        if (!dragEngine.BeginPending(itemNode, args.MousePosition))
            ClearPendingDragState();
    }

    private NodeBase ResolveFlexPreviewNode(NodeBase source)
    {
        DisposeCustomPreview();

        var customPreview = dragReorder!.PreviewFactory?.Invoke(source);

        if (customPreview is not null)
        {
            customDragPreviewNode = customPreview;
            customPreview.Alpha   = dragReorder.PreviewAlpha;
            return customPreview;
        }

        if (defaultDragPreviewNode is null ||
            defaultDragPreviewNode.IsDisposed)
        {
            defaultDragPreviewNode = new NineGridNode
            {
                NineGrid  = ResolvedStyle.ListItem.SelectedBackground,
                IsVisible = false
            };
        }

        defaultDragPreviewNode.NineGrid = ResolvedStyle.ListItem.SelectedBackground;
        defaultDragPreviewNode.Size     = source.Size;
        defaultDragPreviewNode.Alpha    = dragReorder.PreviewAlpha;

        return defaultDragPreviewNode;
    }

    private DragReorderIndicatorLayout ComputeFlexIndicatorLayout
    (
        int[] activeIndices,
        int   activeCount,
        int   visualSlot,
        bool  isHorizontal
    )
    {
        var   thickness = dragReorder!.IndicatorThickness;
        float mainPos;

        if (visualSlot <= 0)
        {
            var first = items[activeIndices[0]].Node;
            mainPos = (isHorizontal ?
                           first.X :
                           first.Y) -
                      (thickness * 0.5f);
        }
        else if (visualSlot >= activeCount)
        {
            var last = items[activeIndices[activeCount - 1]].Node;
            mainPos = (isHorizontal ?
                           last.X + last.Width :
                           last.Y + last.Height) -
                      (thickness * 0.5f);
        }
        else
        {
            var prev = items[activeIndices[visualSlot - 1]].Node;
            var next = items[activeIndices[visualSlot]].Node;
            var prevEnd = isHorizontal ?
                              prev.X + prev.Width :
                              prev.Y + prev.Height;
            var nextStart = isHorizontal ?
                                next.X :
                                next.Y;
            mainPos = ((prevEnd + nextStart) * 0.5f) - (thickness * 0.5f);
        }

        if (isHorizontal)
        {
            var crossHeight = MathF.Max(0.0f, Height - Padding.VerticalTotal);
            return new DragReorderIndicatorLayout
            (
                new Vector2(MathF.Max(0.0f, mainPos), Padding.Top),
                new Vector2(thickness,                crossHeight),
                true
            );
        }

        var crossWidth = MathF.Max(0.0f, Width - Padding.HorizontalTotal);
        return new DragReorderIndicatorLayout
        (
            new Vector2(Padding.Left, MathF.Max(0.0f, mainPos)),
            new Vector2(crossWidth,   thickness),
            false
        );
    }

    private void ClearPendingDragState()
    {
        pendingDragNode  = null;
        pendingDragIndex = -1;
    }

    private void RestoreFlexDragState()
    {
        if (dragSourceNode is { IsDisposed: false })
            dragSourceNode.Alpha = dragSourceOriginalAlpha;

        DisposeCustomPreview();

        dragSourceNode  = null;
        dragSourceIndex = -1;
        dragTargetIndex = -1;
    }

    private void DisposeCustomPreview()
    {
        if (customDragPreviewNode is { IsDisposed: false })
            customDragPreviewNode.Dispose();

        customDragPreviewNode = null;
    }

    private void DisposeDragReorder()
    {
        dragEngine?.Dispose();
        dragEngine = null;

        DetachAllDragHandlers();
        ClearPendingDragState();
        DisposeCustomPreview();

        if (defaultDragPreviewNode is { IsDisposed: false })
            defaultDragPreviewNode.Dispose();

        defaultDragPreviewNode = null;
        dragSourceNode         = null;
    }

    private readonly record struct DragHandleBinding
    (
        NodeBase         HandleNode,
        AtkEventCallback Callback
    );
}
