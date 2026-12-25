using System.Buffers;
using AddonToolkit.BaseTypes;
using AddonToolkit.Internal.Classes;

namespace AddonToolkit.Nodes;

/// <summary>
///     在同一容器矩形内叠放多个子节点的布局容器，支持逻辑层序、外框/内容区参照分离、自适应两阶段收敛与对齐定位。
/// </summary>
public unsafe class LayerLayoutNode : LayoutNode
{
    private readonly List<LayerItemEntry> items = [];

    /// <inheritdoc />
    protected override int ItemCount => items.Count;

    /// <summary>
    ///     获取或设置子节点的默认水平对齐方式，默认为拉伸填满。
    /// </summary>
    public LayoutAlignment DefaultHorizontalAlign
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    } = LayoutAlignment.Stretch;

    /// <summary>
    ///     获取或设置子节点的默认垂直对齐方式，默认为拉伸填满。
    /// </summary>
    public LayoutAlignment DefaultVerticalAlign
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    } = LayoutAlignment.Stretch;

    /// <summary>
    ///     按叠放参数添加子节点。
    /// </summary>
    public void AddNode(NodeBase? node, LayerItemOptions layerOptions)
    {
        if (node is null)
            return;

        InsertNode(items.Count, node, layerOptions);
    }

    /// <summary>
    ///     在指定索引处按叠放参数插入子节点。
    /// </summary>
    public void InsertNode(int index, NodeBase? node, LayerItemOptions layerOptions)
    {
        if (node is null)
            return;

        var clampedIndex = Math.Clamp(index, 0, items.Count);
        items.Insert(clampedIndex, new LayerItemEntry(node, layerOptions));
        AttachChildNode(clampedIndex, node);
        RequestLayout();
    }

    /// <summary>
    ///     更新指定子节点的叠放与项级参数。
    /// </summary>
    public void SetLayerOptions(NodeBase node, LayerItemOptions layerOptions)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return;

        var current = items[index].Options;

        if (current == layerOptions)
            return;

        var zOrderChanged = current.ZIndex != layerOptions.ZIndex;
        items[index] = items[index] with
        {
            Options = layerOptions
        };

        if (zOrderChanged)
            SyncNativeChildOrder();

        RequestLayout();
    }

    /// <summary>
    ///     基于当前配置更新指定子节点的叠放与项级参数。
    /// </summary>
    public void UpdateLayerOptions(NodeBase node, Func<LayerItemOptions, LayerItemOptions> updater)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return;

        var current = items[index].Options;
        var updated = updater(current);

        if (current == updated)
            return;

        SetLayerOptions(node, updated);
    }

    /// <summary>
    ///     获取指定子节点的叠放参数。
    /// </summary>
    public LayerItemOptions GetLayerOptions(NodeBase node)
    {
        var index = IndexOfItem(node);

        return index < 0 ?
                   LayerItemOptions.Default :
                   items[index].Options;
    }

    /// <summary>
    ///     设置指定子节点的逻辑叠放层序并同步渲染顺序。
    /// </summary>
    public void SetZIndex(NodeBase node, int zIndex)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return;

        var current = items[index].Options;

        if (current.ZIndex == zIndex)
            return;

        items[index] = items[index] with
        {
            Options = current with
            {
                ZIndex = zIndex
            }
        };
        SyncNativeChildOrder();
    }

    /// <summary>
    ///     将指定子节点提升至当前所有内容子节点的最顶层渲染。
    /// </summary>
    public void BringToFront(NodeBase node)
    {
        var index = IndexOfItem(node);

        if (index       < 0 ||
            items.Count <= 1)
            return;

        var maxOtherZ = int.MinValue;

        for (var i = 0; i < items.Count; i++)
        {
            if (i == index)
                continue;

            maxOtherZ = Math.Max(maxOtherZ, items[i].Options.ZIndex);
        }

        var entry   = items[index];
        var targetZ = Math.Max(entry.Options.ZIndex, maxOtherZ);

        if (index                == items.Count - 1 &&
            entry.Options.ZIndex == targetZ)
            return;

        items.RemoveAt(index);
        items.Add
        (
            entry with
            {
                Options = entry.Options with
                {
                    ZIndex = targetZ
                }
            }
        );

        SyncNativeChildOrder();
    }

    /// <summary>
    ///     将指定子节点沉降至当前所有内容子节点的最底层渲染（仍位于背景节点之上）。
    /// </summary>
    public void SendToBack(NodeBase node)
    {
        var index = IndexOfItem(node);

        if (index       < 0 ||
            items.Count <= 1)
            return;

        var minOtherZ = int.MaxValue;

        for (var i = 0; i < items.Count; i++)
        {
            if (i == index)
                continue;

            minOtherZ = Math.Min(minOtherZ, items[i].Options.ZIndex);
        }

        var entry   = items[index];
        var targetZ = Math.Min(entry.Options.ZIndex, minOtherZ);

        if (index is 0 &&
            entry.Options.ZIndex == targetZ)
            return;

        items.RemoveAt(index);
        items.Insert
        (
            0,
            entry with
            {
                Options = entry.Options with
                {
                    ZIndex = targetZ
                }
            }
        );

        SyncNativeChildOrder();
    }

    /// <inheritdoc />
    protected override NodeBase GetItemNodeAt(int index) =>
        items[index].Node;

    /// <inheritdoc />
    protected override LayoutItemOptions GetItemOptionsAt(int index) =>
        items[index].Options.Item;

    /// <inheritdoc />
    protected override void SetItemOptionsAt(int index, LayoutItemOptions options)
    {
        var entry = items[index];
        items[index] = entry with
        {
            Options = entry.Options with
            {
                Item = options
            }
        };
    }

    /// <inheritdoc />
    protected override int IndexOfItem(NodeBase node)
    {
        for (var i = 0; i < items.Count; i++)
            if (ReferenceEquals(items[i].Node, node))
                return i;

        return -1;
    }

    /// <inheritdoc />
    protected override void InsertItemAt(int index, NodeBase node, LayoutItemOptions options) =>
        items.Insert
        (
            index,
            new LayerItemEntry
            (
                node,
                LayerItemOptions.Default with
                {
                    Item = options
                }
            )
        );

    /// <inheritdoc />
    protected override void RemoveItemAt(int index) =>
        items.RemoveAt(index);

    /// <inheritdoc />
    protected override void ReorderItems(int[] oldIndexOrder)
    {
        var reordered = new List<LayerItemEntry>(oldIndexOrder.Length);

        foreach (var oldIndex in oldIndexOrder)
            reordered.Add(items[oldIndex]);

        items.Clear();
        items.AddRange(reordered);

        SyncNativeChildOrder();
    }

    /// <inheritdoc />
    protected override void AttachChildNode(int index, NodeBase node)
    {
        NodeBase? prevNode      = null;
        var       prevIndex     = -1;
        var       hasAfterChild = false;

        for (var i = 0; i < items.Count; i++)
        {
            if (i == index)
                continue;

            var sibling = items[i].Node;

            if (sibling.IsDisposed ||
                sibling.ParentNode != this)
                continue;

            if (CompareRenderOrder(i, index) < 0)
            {
                if (prevIndex                        < 0 ||
                    CompareRenderOrder(i, prevIndex) > 0)
                {
                    prevIndex = i;
                    prevNode  = sibling;
                }
            }
            else
                hasAfterChild = true;
        }

        if (prevNode is not null)
        {
            if (hasAfterChild)
                node.AttachNode(prevNode, NodePosition.AfterTarget);
            else
                node.AttachNode(this);

            return;
        }

        if (BackgroundNode is { IsDisposed: false } background &&
            background.ParentNode == this)
        {
            node.AttachNode(background, NodePosition.AfterTarget);
            return;
        }

        node.AttachNode(this, NodePosition.AsFirstChild);
    }

    /// <inheritdoc />
    protected override void RecalculateLayoutCore()
    {
        var autoWidth  = AutoSize.HasFlag(LayoutAutoSize.Width);
        var autoHeight = AutoSize.HasFlag(LayoutAutoSize.Height);
        var needSecond = false;

        if (autoWidth ||
            autoHeight)
            needSecond |= MeasureAndApplyAutoSize(autoWidth, autoHeight);

        needSecond |= ArrangeChildren(autoWidth, autoHeight);

        if (needSecond)
            RequestSecondPass();
    }

    private bool MeasureAndApplyAutoSize(bool autoWidth, bool autoHeight)
    {
        var contentWidth     = MathF.Max(0, Width  - Padding.HorizontalTotal);
        var contentHeight    = MathF.Max(0, Height - Padding.VerticalTotal);
        var maxContentWidth  = 0f;
        var maxContentHeight = 0f;
        var needSecond       = false;

        for (var i = 0; i < items.Count; i++)
        {
            if (!IsParticipatedChild(i))
                continue;

            var (node, layerOptions) = items[i];

            if (layerOptions.ExcludeFromAutoSize)
                continue;

            var options = layerOptions.Item;
            var hAlign  = options.HorizontalAlign ?? DefaultHorizontalAlign;
            var vAlign  = options.VerticalAlign   ?? DefaultVerticalAlign;

            var availWidth = layerOptions.IgnorePadding ?
                                 Width :
                                 contentWidth;
            var availHeight = layerOptions.IgnorePadding ?
                                  Height :
                                  contentHeight;

            var (targetWidth, applyWidth) = ResolveAxis
            (
                options.Width,
                hAlign,
                availWidth,
                options.Margin.HorizontalTotal,
                GetEffectiveWidth(node),
                !autoWidth,
                !autoWidth,
                options,
                true
            );

            var (targetHeight, applyHeight) = ResolveAxis
            (
                options.Height,
                vAlign,
                availHeight,
                options.Margin.VerticalTotal,
                GetEffectiveHeight(node),
                !autoHeight,
                !autoHeight,
                options,
                false
            );

            if ((applyWidth ||
                 applyHeight) &&
                ApplyChildBounds(node, node.X, node.Y, targetWidth, targetHeight, applyWidth, applyHeight))
                needSecond = true;

            var actualW = GetEffectiveWidth(node)  + options.Margin.HorizontalTotal;
            var actualH = GetEffectiveHeight(node) + options.Margin.VerticalTotal;

            if (layerOptions.IgnorePadding)
            {
                actualW = MathF.Max(0, actualW - Padding.HorizontalTotal);
                actualH = MathF.Max(0, actualH - Padding.VerticalTotal);
            }

            maxContentWidth  = MathF.Max(maxContentWidth,  actualW);
            maxContentHeight = MathF.Max(maxContentHeight, actualH);
        }

        ApplyAutoSize(maxContentWidth, maxContentHeight);
        return needSecond;
    }

    private bool ArrangeChildren(bool autoWidth, bool autoHeight)
    {
        var contentWidth  = MathF.Max(0, Width  - Padding.HorizontalTotal);
        var contentHeight = MathF.Max(0, Height - Padding.VerticalTotal);
        var needSecond    = false;

        for (var i = 0; i < items.Count; i++)
        {
            if (!IsParticipatedChild(i))
                continue;

            var (node, layerOptions) = items[i];
            var options = layerOptions.Item;
            var hAlign  = options.HorizontalAlign ?? DefaultHorizontalAlign;
            var vAlign  = options.VerticalAlign   ?? DefaultVerticalAlign;

            var originX = layerOptions.IgnorePadding ?
                              0f :
                              Padding.Left;
            var originY = layerOptions.IgnorePadding ?
                              0f :
                              Padding.Top;
            var availWidth = layerOptions.IgnorePadding ?
                                 Width :
                                 contentWidth;
            var availHeight = layerOptions.IgnorePadding ?
                                  Height :
                                  contentHeight;

            var allowStretchW = !autoWidth ||
                                layerOptions.ExcludeFromAutoSize;
            var allowStretchH = !autoHeight ||
                                layerOptions.ExcludeFromAutoSize;

            var (targetWidth, applyWidth) = ResolveAxis
            (
                options.Width,
                hAlign,
                availWidth,
                options.Margin.HorizontalTotal,
                GetEffectiveWidth(node),
                true,
                allowStretchW,
                options,
                true
            );

            var (targetHeight, applyHeight) = ResolveAxis
            (
                options.Height,
                vAlign,
                availHeight,
                options.Margin.VerticalTotal,
                GetEffectiveHeight(node),
                true,
                allowStretchH,
                options,
                false
            );

            var xOffset = AlignOffset(hAlign, availWidth,  targetWidth,  options.Margin.Left, options.Margin.Right);
            var yOffset = AlignOffset(vAlign, availHeight, targetHeight, options.Margin.Top,  options.Margin.Bottom);

            var finalX = MathF.Round(originX + xOffset) + options.Offset.X;
            var finalY = MathF.Round(originY + yOffset) + options.Offset.Y;

            if (ApplyChildBounds(node, finalX, finalY, targetWidth, targetHeight, applyWidth, applyHeight))
                needSecond = true;
        }

        return needSecond;
    }

    private int CompareRenderOrder(int leftIndex, int rightIndex)
    {
        var zCompare = items[leftIndex].Options.ZIndex.CompareTo(items[rightIndex].Options.ZIndex);

        return zCompare is not 0 ?
                   zCompare :
                   leftIndex.CompareTo(rightIndex);
    }

    private void SyncNativeChildOrder()
    {
        if (IsDisposed      ||
            ResNode is null ||
            items.Count <= 1)
            return;

        var activeIndices = ArrayPool<int>.Shared.Rent(items.Count);

        try
        {
            var activeCount = 0;

            for (var i = 0; i < items.Count; i++)
            {
                var node = items[i].Node;

                if (!node.IsDisposed        &&
                    node.ParentNode == this &&
                    node.ResNode is not null)
                    activeIndices[activeCount++] = i;
            }

            if (activeCount <= 1)
                return;

            Array.Sort(activeIndices, 0, activeCount, Comparer<int>.Create(CompareRenderOrder));

            if (IsNativeChildOrderMatching(activeIndices, activeCount))
                return;

            var backgroundPtr = BackgroundNode is { IsDisposed: false } bg &&
                                bg.ParentNode == this ?
                                    bg.ResNode :
                                    null;
            var expectedPrev = backgroundPtr;
            var relinked     = false;

            for (var i = 0; i < activeCount; i++)
            {
                var nodePtr = items[activeIndices[i]].Node.ResNode;
                var currentAtSlot = expectedPrev is null ?
                                        ResNode->ChildNode :
                                        expectedPrev->PrevSiblingNode;

                if (currentAtSlot != nodePtr)
                {
                    NodeLinker.DetachNode(nodePtr);
                    nodePtr->ParentNode      = null;
                    nodePtr->NextSiblingNode = null;
                    nodePtr->PrevSiblingNode = null;

                    if (expectedPrev is null)
                        NodeLinker.AttachNode(nodePtr, ResNode, NodePosition.AsFirstChild);
                    else
                        NodeLinker.AttachNode(nodePtr, expectedPrev, NodePosition.AfterTarget);

                    relinked = true;
                }

                expectedPrev = nodePtr;
            }

            if (!relinked)
                return;

            if (ParentAddon is not null)
            {
                if (NativeAddon.TryGetByPointer(ParentAddon, out var ownerAddon))
                    ownerAddon.MarkNativeNodeListsDirty();
                else
                {
                    ParentAddon->UldManager.UpdateDrawNodeList();
                    ParentAddon->UpdateCollisionNodeList(false);
                }
            }
            else if (ParentULDManager is not null)
                ParentULDManager->UpdateDrawNodeList();

            NotifyNavigationDirty();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(activeIndices);
        }
    }

    private bool IsNativeChildOrderMatching(int[] desiredIndices, int desiredCount)
    {
        if (ResNode is null)
            return true;

        var backgroundPtr = BackgroundNode is { IsDisposed: false } bg ?
                                bg.ResNode :
                                null;
        var current = ResNode->ChildNode;
        var matched = 0;

        while (current is not null)
        {
            if (current != backgroundPtr)
            {
                if (matched                                     >= desiredCount ||
                    items[desiredIndices[matched]].Node.ResNode != current)
                    return false;

                matched++;
            }

            current = current->PrevSiblingNode;
        }

        return matched == desiredCount;
    }

    private static (float Size, bool Apply) ResolveAxis
    (
        LayoutLength      length,
        LayoutAlignment   alignment,
        float             available,
        float             marginTotal,
        float             naturalSize,
        bool              allowRelativeSize,
        bool              allowStretch,
        LayoutItemOptions options,
        bool              isWidth
    )
    {
        var (raw, apply) = length switch
        {
            { IsFixed: true }                          => (length.Value, true),
            { IsPercent: true } when allowRelativeSize => (available * length.Value, true),
            _ when (allowRelativeSize &&
                    length.IsWeight) ||
                   (allowStretch &&
                    alignment is LayoutAlignment.Stretch) => (MathF.Max(0, available - marginTotal), true),
            _ => (naturalSize, false)
        };

        var clamped = isWidth ?
                          options.ClampWidth(raw) :
                          options.ClampHeight(raw);

        if (!apply &&
            !clamped.Equals(naturalSize))
            apply = true;

        return (clamped, apply);
    }

    private readonly record struct LayerItemEntry
    (
        NodeBase         Node,
        LayerItemOptions Options
    );
}
