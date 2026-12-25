using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Internal.DragReorder;

namespace AddonToolkit.Nodes;

public unsafe partial class ListNode<T, TU> : IDragReorderHost
{
    private DragReorderEngine?        dragEngine;
    private DragReorderController<T>? dragReorder;
    private TU?                       dragPreviewNode;

    private ListItemNode<T>? pendingDragNode;
    private T?               pendingDragItem;
    private int              pendingDragIndex = -1;

    private int dragSourceIndex = -1;
    private int dragTargetSlot  = -1;

    /// <summary>
    ///     获取列表项鼠标拖拽排序控制器，用于启用、配置和监听列表项拖拽排序。
    /// </summary>
    public DragReorderController<T> DragReorder
    {
        get
        {
            if (dragReorder is not null)
                return dragReorder;

            dragEngine  = new DragReorderEngine(this);
            dragReorder = new DragReorderController<T>(this, dragEngine);
            return dragReorder;
        }
    }

    NodeBase IDragReorderHost.ContainerNode => this;

    bool IDragReorderHost.PlaySoundEffects => dragReorder is { PlaySoundEffects: true };

    /// <inheritdoc />
    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (disposing &&
            !isNativeDestructor)
        {
            dragEngine?.Dispose();
            dragEngine = null;

            if (dragPreviewNode is { IsDisposed: false })
                dragPreviewNode.Dispose();

            dragPreviewNode = null;
            ClearPendingDragState();
        }

        base.Dispose(disposing, isNativeDestructor);
    }

    NodeBase? IDragReorderHost.OnDragStarted()
    {
        var sourceNode = pendingDragNode;
        var item       = pendingDragItem;
        var dataIndex  = pendingDragIndex;
        ClearPendingDragState();

        if (sourceNode is null ||
            item is null       ||
            dataIndex < 0      ||
            dataIndex >= OptionsList.Count)
            return null;

        dragSourceIndex = dataIndex;
        dragTargetSlot  = dataIndex;

        if (dragPreviewNode is null ||
            dragPreviewNode.IsDisposed)
        {
            dragPreviewNode = new TU
            {
                EnableSelection = false,
                EnableHighlight = false,
                IsVisible       = false
            };
        }

        dragPreviewNode.ReferenceData = NodeReferenceData;
        dragPreviewNode.Size          = sourceNode.Size;
        dragPreviewNode.ItemData      = item;
        dragPreviewNode.Refresh();
        dragPreviewNode.IsSelected = false;
        dragPreviewNode.IsHovered  = false;
        dragPreviewNode.Alpha      = dragReorder!.PreviewAlpha;

        PopulateNodes();
        dragReorder.OnBegin?.Invoke(item, dataIndex);

        return dragPreviewNode;
    }

    DragReorderIndicatorLayout? IDragReorderHost.OnDragMoved(Vector2 mouseScreenPos)
    {
        if (dragSourceIndex < 0 ||
            dragSourceIndex >= OptionsList.Count)
        {
            dragEngine?.Cancel();
            return null;
        }

        var localPos = DragReorderEngine.ScreenToLocalPosition(this, mouseScreenPos);
        var stride   = itemHeight + ItemSpacing;
        var rawSlot = stride > 0.0f ?
                          (int)MathF.Floor((localPos.Y + (itemHeight * 0.5f)) / stride) :
                          0;
        var insertSlot = Math.Clamp(scrollPosition + rawSlot, 0, OptionsList.Count);
        var targetIdx  = ResolveTargetIndex(dragSourceIndex, insertSlot);
        var canReorder = dragReorder?.CanReorder;
        var isValid = canReorder is null           ||
                      targetIdx == dragSourceIndex ||
                      canReorder(dragSourceIndex, targetIdx);

        dragTargetSlot = isValid ?
                             insertSlot :
                             -1;

        var visibleRelativeSlot = insertSlot - scrollPosition;

        if (!isValid                ||
            visibleRelativeSlot < 0 ||
            visibleRelativeSlot > nodeList.Count)
            return null;

        var thickness = dragReorder!.IndicatorThickness;
        var y = visibleRelativeSlot is 0 ?
                    0.0f :
                    (visibleRelativeSlot * stride) - (ItemSpacing * 0.5f) - (thickness * 0.5f);

        return new DragReorderIndicatorLayout
        (
            new Vector2(0.0f,               MathF.Max(0.0f, y)),
            new Vector2(ComputeItemWidth(), thickness),
            false
        );
    }

    void IDragReorderHost.OnDragCommitted()
    {
        var fromIndex  = dragSourceIndex;
        var insertSlot = dragTargetSlot;

        dragSourceIndex = -1;
        dragTargetSlot  = -1;

        if (fromIndex  < 0                  ||
            fromIndex  >= OptionsList.Count ||
            insertSlot < 0)
        {
            PopulateNodes();
            return;
        }

        var toIndex    = ResolveTargetIndex(fromIndex, insertSlot);
        var canReorder = dragReorder?.CanReorder;

        if (toIndex == fromIndex ||
            (canReorder is not null && !canReorder(fromIndex, toIndex)))
        {
            PopulateNodes();
            return;
        }

        if (dragReorder is { AutoReorderOnDrop: true })
        {
            var movedItem = OptionsList[fromIndex];
            OptionsList.RemoveAt(fromIndex);
            OptionsList.Insert(toIndex, movedItem);
        }

        PopulateNodes();
        dragReorder?.OnReordered?.Invoke(fromIndex, toIndex);
    }

    void IDragReorderHost.OnDragCancelled()
    {
        var fromIndex = dragSourceIndex;

        ClearPendingDragState();
        dragSourceIndex = -1;
        dragTargetSlot  = -1;

        PopulateNodes();

        if (fromIndex >= 0 &&
            fromIndex < OptionsList.Count)
            dragReorder?.OnCancel?.Invoke(OptionsList[fromIndex], fromIndex);
    }

    void IDragReorderHost.OnClickFallback()
    {
        var itemNode  = pendingDragNode;
        var dataIndex = pendingDragIndex;
        ClearPendingDragState();

        if (itemNode is null    ||
            itemNode.IsDisposed ||
            dataIndex < 0       ||
            dataIndex >= OptionsList.Count)
            return;

        itemNode.TriggerSelectionClick();
    }

    float IDragReorderHost.ComputeEdgeScrollVelocity(Vector2 mouseScreenPos)
    {
        if (OptionsList.Count <= nodeCount ||
            Height            <= 0.0f)
            return 0.0f;

        var localPos = DragReorderEngine.ScreenToLocalPosition(this, mouseScreenPos);

        if (localPos.X < -EDGE_SCROLL_HORIZONTAL_MARGIN ||
            localPos.X > Width + EDGE_SCROLL_HORIZONTAL_MARGIN)
            return 0.0f;

        if (localPos.Y     < EDGE_SCROLL_ZONE_HEIGHT &&
            scrollPosition > 0)
        {
            var ratio = 1.0f - Math.Clamp(localPos.Y / EDGE_SCROLL_ZONE_HEIGHT, 0.0f, 1.0f);
            return -Math.Clamp(ratio, MIN_EDGE_SCROLL_VELOCITY, 1.0f);
        }

        var maxScroll = Math.Max(0, OptionsList.Count - nodeCount);

        if (localPos.Y     > Height - EDGE_SCROLL_ZONE_HEIGHT &&
            scrollPosition < maxScroll)
        {
            var ratio = 1.0f - Math.Clamp((Height - localPos.Y) / EDGE_SCROLL_ZONE_HEIGHT, 0.0f, 1.0f);
            return Math.Clamp(ratio, MIN_EDGE_SCROLL_VELOCITY, 1.0f);
        }

        return 0.0f;
    }

    void IDragReorderHost.OnEdgeScrollStep(int delta)
    {
        var maxScroll = Math.Max(0, OptionsList.Count - nodeCount);
        var next      = Math.Clamp(scrollPosition     + delta, 0, maxScroll);

        if (next == scrollPosition)
            return;

        scrollPosition               = next;
        ScrollBarNode.ScrollPosition = (int)(scrollPosition * (itemHeight + ItemSpacing));
        PopulateNodes();
    }

    private void CancelDragReorderIfActive() =>
        dragEngine?.Cancel();

    private bool IsDraggingSourceVisible(int dataIndex) =>
        dragEngine is { IsDragging: true } &&
        dragSourceIndex == dataIndex;

    private bool OnListItemPointerDown
    (
        ListItemNode<T> itemNode,
        AtkEventArgs    args
    )
    {
        if (dragReorder is not { Enabled: true } ||
            dragEngine is null                   ||
            OptionsList.Count <= 1)
            return false;

        var slotIndex = nodeList.IndexOf((TU)itemNode);

        if (slotIndex < 0)
            return false;

        var dataIndex = scrollPosition + slotIndex;

        if (dataIndex < 0 ||
            dataIndex >= OptionsList.Count)
            return false;

        var item = OptionsList[dataIndex];

        if (dragReorder.CanDrag is not null &&
            !dragReorder.CanDrag(item, dataIndex))
            return false;

        pendingDragNode  = itemNode;
        pendingDragItem  = item;
        pendingDragIndex = dataIndex;

        if (dragEngine.BeginPending(itemNode, args.MousePosition))
            return true;

        ClearPendingDragState();
        return false;
    }

    private void ClearPendingDragState()
    {
        pendingDragNode  = null;
        pendingDragItem  = default;
        pendingDragIndex = -1;
    }

    private static int ResolveTargetIndex
    (
        int fromIndex,
        int insertSlot
    ) =>
        insertSlot > fromIndex ?
            insertSlot - 1 :
            insertSlot;

    #region 常量

    private const float EDGE_SCROLL_ZONE_HEIGHT       = 24.0f;
    private const float EDGE_SCROLL_HORIZONTAL_MARGIN = 48.0f;
    private const float MIN_EDGE_SCROLL_VELOCITY      = 0.25f;

    #endregion
}
