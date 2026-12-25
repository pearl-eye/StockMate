using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Internal.DragReorder;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.Classes;

/// <summary>
///     为游戏原生界面中的 <see cref="AtkComponentList" /> 提供鼠标拖拽排序能力。
/// </summary>
public sealed unsafe class NativeListDragReorderController : IDragReorderHost, IDisposable
{
    private readonly string            addonName;
    private readonly int               addonIndex;
    private readonly uint              listNodeID;
    private readonly DragReorderEngine engine;

    private AtkEventHandle? viewportMouseDownHandle;
    private NineGridNode?   defaultPreviewNode;
    private NodeBase?       customPreviewNode;

    private bool enabled;
    private bool isDisposed;
    private bool hasDisabledItemInteraction;
    private int  pendingDragIndex = -1;
    private int  dragSourceIndex  = -1;
    private int  dragTargetSlot   = -1;

    /// <summary>
    ///     创建原生列表拖拽排序控制器。
    /// </summary>
    /// <param name="addonName">目标原生界面的内部名称。</param>
    /// <param name="listNodeID">目标原生界面中 <see cref="AtkComponentList" /> 对应的节点 ID。</param>
    /// <param name="addonIndex">同名目标原生界面中的索引，从 1 开始。</param>
    public NativeListDragReorderController
    (
        string addonName,
        uint   listNodeID,
        int    addonIndex = 1
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(addonName);

        this.addonName  = addonName;
        this.listNodeID = listNodeID;
        this.addonIndex = addonIndex;
        engine          = new DragReorderEngine(this);
    }

    /// <summary>
    ///     获取或设置是否启用原生列表的鼠标拖拽排序。
    /// </summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (isDisposed ||
                enabled == value)
                return;

            enabled = value;

            if (value)
                SubscribeViewportMouseDown();
            else
            {
                UnsubscribeViewportMouseDown();
                engine.Cancel();
                ClearPendingDragState();
            }
        }
    }

    /// <summary>
    ///     获取或设置拖拽过程中是否临时禁用原生列表项的悬停与点击交互，结束时自动恢复。
    /// </summary>
    public bool DisableItemInteractionWhileDragging { get; set; } = true;

    /// <summary>
    ///     获取或设置拖拽拾取、放下与取消时是否播放游戏原生音效。
    /// </summary>
    public bool PlaySoundEffects { get; set; } = true;

    /// <summary>
    ///     获取或设置拖拽悬浮预览的透明度（0.0 到 1.0）。
    /// </summary>
    public float PreviewAlpha { get; set; } = DEFAULT_PREVIEW_ALPHA;

    /// <summary>
    ///     获取或设置插入位置指示线的像素粗细。
    /// </summary>
    public float IndicatorThickness { get; set; } = DEFAULT_INDICATOR_THICKNESS;

    /// <summary>
    ///     判断指定列表项索引是否允许发起拖拽排序；未设置时默认全部允许。
    /// </summary>
    public Func<int, bool>? CanDrag { get; set; }

    /// <summary>
    ///     判断指定源索引是否允许移动到目标索引；未设置时默认全部允许。
    /// </summary>
    public Func<int, int, bool>? CanReorder { get; set; }

    /// <summary>
    ///     可选的自定义拖拽悬浮预览节点工厂，参数为被拖拽项的列表索引。
    /// </summary>
    public Func<int, NodeBase?>? PreviewFactory { get; set; }

    /// <summary>
    ///     开始拖拽排序时触发的回调，参数为源列表索引。
    /// </summary>
    public Action<int>? OnBegin { get; set; }

    /// <summary>
    ///     拖拽排序释放完成时触发的回调，参数依次为源列表索引与目标列表索引。
    /// </summary>
    public Action<int, int>? OnReordered { get; set; }

    /// <summary>
    ///     拖拽排序被取消时触发的回调，参数为源列表索引。
    /// </summary>
    public Action<int>? OnCancel { get; set; }

    /// <summary>
    ///     获取当前是否正在进行拖拽排序。
    /// </summary>
    public bool IsDragging => engine.IsDragging;

    /// <summary>
    ///     主动取消当前正在进行的拖拽排序。
    /// </summary>
    public void Cancel() =>
        engine.Cancel();

    /// <summary>
    ///     在目标原生界面即将销毁或隐藏前安全分离指示线与预览节点，避免原生界面析构时重复释放。
    /// </summary>
    public void Detach()
    {
        engine.DetachOverlayNodes();
        ClearPendingDragState();
        DisposeCustomPreview();
        DetachDefaultPreview();
        RestoreItemInteraction();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        enabled    = false;

        UnsubscribeViewportMouseDown();
        Detach();

        engine.Dispose();

        if (defaultPreviewNode is { IsDisposed: false })
            defaultPreviewNode.Dispose();

        defaultPreviewNode = null;
    }

    DragReorderSurface IDragReorderHost.ResolveContainer()
    {
        if (!TryResolveList(out var addon, out var list) ||
            list->OwnerNode is null)
            return DragReorderSurface.Empty;

        return DragReorderSurface.FromNative(addon, (AtkResNode*)list->OwnerNode);
    }

    bool IDragReorderHost.IsSourceValid()
    {
        if (!TryResolveList(out _, out var list))
            return false;

        var activeIndex = dragSourceIndex >= 0 ?
                              dragSourceIndex :
                              pendingDragIndex;

        return activeIndex >= 0 &&
               activeIndex < list->ListLength;
    }

    void IDragReorderHost.HideSourceTooltip()
    {
        var addon = ResolveAddon();
        if (addon is null)
            return;

        var stage = AtkStage.Instance();
        if (stage is not null)
            stage->TooltipManager.HideTooltip(addon->Id);
    }

    NodeBase? IDragReorderHost.OnDragStarted()
    {
        var sourceIndex = pendingDragIndex;
        ClearPendingDragState();

        if (!TryResolveList(out _, out var list) ||
            sourceIndex < 0                      ||
            sourceIndex >= list->ListLength)
            return null;

        dragSourceIndex = sourceIndex;
        dragTargetSlot  = sourceIndex;

        DisableItemInteraction(list);

        var preview = ResolvePreviewNode(list, sourceIndex);
        OnBegin?.Invoke(sourceIndex);

        return preview;
    }

    DragReorderIndicatorLayout? IDragReorderHost.OnDragMoved(Vector2 mouseScreenPos)
    {
        if (!TryResolveList(out var addon, out var list) ||
            list->OwnerNode is null                      ||
            dragSourceIndex < 0                          ||
            dragSourceIndex >= list->ListLength)
        {
            engine.Cancel();
            return null;
        }

        var stride = GetRowStride(list);
        if (stride <= 0.0f)
            return null;

        var container   = DragReorderSurface.FromNative(addon, (AtkResNode*)list->OwnerNode);
        var localPos    = DragReorderEngine.ScreenToLocalPosition(container, mouseScreenPos);
        var scrollPx    = GetScrollPositionPixels(list, stride);
        var contentY    = localPos.Y + scrollPx;
        var insertSlot  = Math.Clamp((int)MathF.Floor((contentY + (stride * 0.5f)) / stride), 0, list->ListLength);
        var targetIndex = ResolveTargetIndex(dragSourceIndex, insertSlot);
        var isValid = CanReorder is null             ||
                      targetIndex == dragSourceIndex ||
                      CanReorder(dragSourceIndex, targetIndex);

        dragTargetSlot = isValid ?
                             insertSlot :
                             -1;

        if (!isValid)
            return null;

        var listHeight = list->ListHeight > 0 ?
                             (float)list->ListHeight :
                             list->OwnerNode->GetHeight();
        var indicatorY = (insertSlot * stride) - scrollPx - (IndicatorThickness * 0.5f);

        if (indicatorY < -IndicatorThickness ||
            indicatorY > listHeight)
            return null;

        var indicatorWidth = GetItemWidth(list);

        return new DragReorderIndicatorLayout
        (
            new Vector2(0.0f,           MathF.Max(0.0f, indicatorY)),
            new Vector2(indicatorWidth, IndicatorThickness),
            false
        );
    }

    void IDragReorderHost.OnDragCommitted()
    {
        var fromIndex  = dragSourceIndex;
        var insertSlot = dragTargetSlot;

        ResetActiveDragState();

        if (!TryResolveList(out _, out var list) ||
            fromIndex  < 0                       ||
            fromIndex  >= list->ListLength       ||
            insertSlot < 0)
            return;

        var toIndex = ResolveTargetIndex(fromIndex, insertSlot);

        if (toIndex == fromIndex ||
            toIndex < 0          ||
            toIndex >= list->ListLength)
            return;

        if (CanReorder is not null &&
            !CanReorder(fromIndex, toIndex))
            return;

        OnReordered?.Invoke(fromIndex, toIndex);
    }

    void IDragReorderHost.OnDragCancelled()
    {
        var fromIndex = dragSourceIndex;

        ClearPendingDragState();
        ResetActiveDragState();

        if (fromIndex >= 0)
            OnCancel?.Invoke(fromIndex);
    }

    void IDragReorderHost.OnClickFallback() =>
        ClearPendingDragState();

    float IDragReorderHost.ComputeEdgeScrollVelocity(Vector2 mouseScreenPos)
    {
        if (!TryResolveList(out var addon, out var list) ||
            list->OwnerNode is null)
            return 0.0f;

        var scrollBar = list->ScrollBarComponent;
        if (scrollBar is null ||
            scrollBar->ScrollMaxPosition <= 0)
            return 0.0f;

        var listHeight = list->ListHeight > 0 ?
                             (float)list->ListHeight :
                             list->OwnerNode->GetHeight();
        var listWidth = list->ListWidth > 0 ?
                            (float)list->ListWidth :
                            list->OwnerNode->GetWidth();

        if (listHeight <= 0.0f)
            return 0.0f;

        var container = DragReorderSurface.FromNative(addon, (AtkResNode*)list->OwnerNode);
        var localPos  = DragReorderEngine.ScreenToLocalPosition(container, mouseScreenPos);

        if (localPos.X < -EDGE_SCROLL_HORIZONTAL_MARGIN ||
            localPos.X > listWidth + EDGE_SCROLL_HORIZONTAL_MARGIN)
            return 0.0f;

        if (localPos.Y                < EDGE_SCROLL_ZONE_HEIGHT &&
            scrollBar->ScrollPosition > 0)
        {
            var ratio = 1.0f - Math.Clamp(localPos.Y / EDGE_SCROLL_ZONE_HEIGHT, 0.0f, 1.0f);
            return -Math.Clamp(ratio, MIN_EDGE_SCROLL_VELOCITY, 1.0f);
        }

        if (localPos.Y                > listHeight - EDGE_SCROLL_ZONE_HEIGHT &&
            scrollBar->ScrollPosition < scrollBar->ScrollMaxPosition)
        {
            var ratio = 1.0f - Math.Clamp((listHeight - localPos.Y) / EDGE_SCROLL_ZONE_HEIGHT, 0.0f, 1.0f);
            return Math.Clamp(ratio, MIN_EDGE_SCROLL_VELOCITY, 1.0f);
        }

        return 0.0f;
    }

    void IDragReorderHost.OnEdgeScrollStep(int delta)
    {
        if (!TryResolveList(out _, out var list))
            return;

        var scrollBar = list->ScrollBarComponent;
        if (scrollBar is null ||
            scrollBar->ScrollMaxPosition <= 0)
            return;

        var stride = (int)MathF.Round(GetRowStride(list));
        var step = stride > 0 ?
                       stride :
                       DEFAULT_SCROLL_STEP_PX;
        var nextPos = Math.Clamp(scrollBar->ScrollPosition + (delta * step), 0, scrollBar->ScrollMaxPosition);

        if (nextPos == scrollBar->ScrollPosition)
            return;

        scrollBar->SetScrollPosition(nextPos);
        list->UpdateListItems();
    }

    private void SubscribeViewportMouseDown()
    {
        if (viewportMouseDownHandle is not null)
            return;

        viewportMouseDownHandle = AtkEventManager.Instance().RegisterViewport
        (
            AtkEventType.MouseDown,
            OnViewportMouseDown
        );
    }

    private void UnsubscribeViewportMouseDown()
    {
        viewportMouseDownHandle?.Dispose();
        viewportMouseDownHandle = null;
    }

    private void OnViewportMouseDown(AtkEventArgs args)
    {
        if (!enabled          ||
            isDisposed        ||
            !args.IsLeftClick ||
            engine.IsActive)
            return;

        if (!TryResolveList(out var addon, out var list) ||
            !addon->IsVisible                            ||
            list->IsScrollBarBeingDragged()              ||
            list->ListLength <= 1)
            return;

        var hoveredIndex = list->HoveredItemIndex;
        if (hoveredIndex < 0 ||
            hoveredIndex >= list->ListLength)
            return;

        if (CanDrag is not null &&
            !CanDrag(hoveredIndex))
            return;

        var renderer = list->GetItemRenderer(hoveredIndex);
        if (renderer is null ||
            renderer->OwnerNode is null)
            return;

        pendingDragIndex = hoveredIndex;

        if (!engine.BeginPending(((AtkResNode*)renderer->OwnerNode)->ScreenPosition, args.MousePosition))
            ClearPendingDragState();
    }

    private NodeBase ResolvePreviewNode
    (
        AtkComponentList* list,
        int               sourceIndex
    )
    {
        DisposeCustomPreview();

        var custom = PreviewFactory?.Invoke(sourceIndex);

        if (custom is not null)
        {
            customPreviewNode = custom;
            custom.Alpha      = PreviewAlpha;
            return custom;
        }

        if (defaultPreviewNode is null ||
            defaultPreviewNode.IsDisposed)
        {
            defaultPreviewNode = new NineGridNode
            {
                NineGrid  = UIStyles.Standard.ListItem.SelectedBackground,
                IsVisible = false
            };
        }

        var itemWidth  = GetItemWidth(list);
        var itemHeight = GetRowStride(list);

        defaultPreviewNode.NineGrid = UIStyles.Standard.ListItem.SelectedBackground;
        defaultPreviewNode.Size     = new Vector2(itemWidth, itemHeight);
        defaultPreviewNode.Alpha    = PreviewAlpha;

        return defaultPreviewNode;
    }

    private AtkUnitBase* ResolveAddon()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return unitManager is not null ?
                   unitManager->GetAddonByName(addonName, addonIndex) :
                   null;
    }

    private bool TryResolveList
    (
        out AtkUnitBase*      addon,
        out AtkComponentList* list
    )
    {
        addon = ResolveAddon();
        list  = null;

        if (addon is null ||
            !addon->IsReady)
            return false;

        var node = addon->GetNodeById(listNodeID);
        if (node is null)
            return false;

        list = node->GetAsAtkComponentList();
        return list is not null;
    }

    private void ClearPendingDragState() =>
        pendingDragIndex = -1;

    private void ResetActiveDragState()
    {
        RestoreItemInteraction();
        DisposeCustomPreview();
        DetachDefaultPreview();

        dragSourceIndex = -1;
        dragTargetSlot  = -1;
    }

    private void DisableItemInteraction(AtkComponentList* list)
    {
        if (!DisableItemInteractionWhileDragging ||
            !list->IsItemInteractionEnabled)
            return;

        list->IsItemInteractionEnabled = false;
        hasDisabledItemInteraction     = true;
    }

    private void RestoreItemInteraction()
    {
        if (!hasDisabledItemInteraction)
            return;

        hasDisabledItemInteraction = false;

        if (TryResolveList(out _, out var list))
            list->IsItemInteractionEnabled = true;
    }

    private void DisposeCustomPreview()
    {
        if (customPreviewNode is { IsDisposed: false })
            customPreviewNode.Dispose();

        customPreviewNode = null;
    }

    private void DetachDefaultPreview()
    {
        if (defaultPreviewNode is { IsDisposed: false })
        {
            defaultPreviewNode.IsVisible = false;
            if (defaultPreviewNode.ParentAddon is not null ||
                defaultPreviewNode.ParentNode is not null)
                defaultPreviewNode.DetachNode();
        }
    }

    private static float GetItemWidth(AtkComponentList* list)
    {
        if (list->ItemWidth > 0)
            return list->ItemWidth;

        if (list->ListWidth > 0)
            return list->ListWidth;

        return list->OwnerNode is not null ?
                   list->OwnerNode->GetWidth() :
                   0.0f;
    }

    private static float GetRowStride(AtkComponentList* list)
    {
        if (list->ItemHeight > 0)
            return list->ItemHeight;

        return list->RowStepY > 0 ?
                   list->RowStepY :
                   0.0f;
    }

    private static float GetScrollPositionPixels
    (
        AtkComponentList* list,
        float             stride
    )
    {
        if (list->ScrollBarComponent is not null)
            return list->ScrollBarComponent->ScrollPosition;

        return (list->FirstVisibleItemIndex * stride) + list->ScrollOffset;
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

    private const float DEFAULT_PREVIEW_ALPHA         = 0.85f;
    private const float DEFAULT_INDICATOR_THICKNESS   = 4.0f;
    private const float EDGE_SCROLL_ZONE_HEIGHT       = 24.0f;
    private const float EDGE_SCROLL_HORIZONTAL_MARGIN = 48.0f;
    private const float MIN_EDGE_SCROLL_VELOCITY      = 0.25f;
    private const int   DEFAULT_SCROLL_STEP_PX        = 28;

    #endregion
}
