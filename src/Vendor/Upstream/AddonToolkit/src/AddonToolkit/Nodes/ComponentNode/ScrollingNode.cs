using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Interfaces;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

/// <summary>
///     提供视口裁剪、滚动条排布与内置弹性内容布局的滚动容器节点。
/// </summary>
public unsafe class ScrollingNode : ResNode, ILayoutUpdatable, ILayoutSuspendable
{
    private readonly ResNode       viewportNode;
    private readonly CollisionNode collisionNode;

    private bool isUpdatingLayout;
    private bool pendingLayoutAfterResume;
    private int  suspendDepth;

    /// <summary>
    ///     创建滚动容器节点，默认采用垂直滚动、超出时自动显示滚动条并预留滚动条占位。
    /// </summary>
    public ScrollingNode()
    {
        viewportNode = new ResNode
        {
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Visible    |
                        NodeFlags.Enabled    |
                        NodeFlags.Clip       |
                        NodeFlags.EmitsEvents
        };
        viewportNode.AttachNode(this);

        collisionNode = new CollisionNode
        {
            NodeFlags = NodeFlags.AnchorTop      |
                        NodeFlags.AnchorLeft     |
                        NodeFlags.Visible        |
                        NodeFlags.Enabled        |
                        NodeFlags.HasCollision   |
                        NodeFlags.RespondToMouse |
                        NodeFlags.EmitsEvents
        };
        collisionNode.AttachNode(viewportNode);

        ContentNode = new ScrollingContentNode(this)
        {
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Visible    |
                        NodeFlags.Enabled    |
                        NodeFlags.EmitsEvents,
            Orientation = LayoutOrientation.Vertical,
            CrossAlign  = LayoutAlignment.Stretch,
            AutoSize    = LayoutAutoSize.Height
        };
        ContentNode.AttachNode(viewportNode);

        ScrollBarNode = new ScrollBarNode
        {
            NodeFlags = NodeFlags.AnchorTop      |
                        NodeFlags.AnchorLeft     |
                        NodeFlags.AnchorBottom   |
                        NodeFlags.Visible        |
                        NodeFlags.Enabled        |
                        NodeFlags.RespondToMouse |
                        NodeFlags.EmitsEvents,
            IsAcceptingMouseWheelEvents = true,
            Visibility                  = ScrollBarVisibility.Auto
        };
        ScrollBarNode.AttachNode(this);

        viewportNode.AddLinkedEvent(ScrollBarNode, 5, AtkEventType.MouseWheel);
        collisionNode.AddLinkedEvent(ScrollBarNode, 5, AtkEventType.MouseWheel);
        ContentNode.AddLinkedEvent(ScrollBarNode, 5, AtkEventType.MouseWheel);

        ScrollBarNode.SetContentNodes(ContentNode, collisionNode);
    }

    /// <summary>
    ///     获取内部承载内容的弹性布局节点。
    /// </summary>
    public FlexLayoutNode ContentNode { get; }

    /// <summary>
    ///     获取内部滚动条节点。
    /// </summary>
    public ScrollBarNode ScrollBarNode { get; }

    /// <summary>
    ///     获取当前内容区中的所有子节点只读视图。
    /// </summary>
    public IReadOnlyList<NodeBase> Nodes => ContentNode.Nodes;

    /// <summary>
    ///     通过对象初始化器批量添加初始子节点。
    /// </summary>
    public ICollection<NodeBase> InitialNodes
    {
        set => AddNodes(value);
    }

    /// <summary>
    ///     获取当前内容可视区域尺寸（已扣除滚动条及间距占位）。
    /// </summary>
    public Vector2 ViewportSize => viewportNode.Size;

    /// <summary>
    ///     获取当前内容可视区域宽度（已扣除垂直滚动条及间距占位）。
    /// </summary>
    public float ViewportWidth => viewportNode.Width;

    /// <summary>
    ///     获取当前内容可视区域高度（已扣除水平滚动条及间距占位）。
    /// </summary>
    public float ViewportHeight => viewportNode.Height;

    /// <summary>
    ///     获取内容节点的实际总尺寸。
    /// </summary>
    public Vector2 ContentSize => ContentNode.Size;

    /// <summary>
    ///     获取或设置滚动方向，默认为垂直滚动。
    /// </summary>
    public LayoutOrientation Orientation
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;

            var isHorizontal = value is LayoutOrientation.Horizontal;
            ScrollBarNode.ScrollPosition = 0;
            ContentNode.Position         = Vector2.Zero;
            ContentNode.Orientation      = value;
            ContentNode.AutoSize = isHorizontal ?
                                       LayoutAutoSize.Width :
                                       LayoutAutoSize.Height;
            ScrollBarNode.IsHorizontalMode = isHorizontal;
            ScrollBarNode.SetContentNodes(ContentNode, collisionNode);

            RequestLayout();
        }
    } = LayoutOrientation.Vertical;

    /// <summary>
    ///     获取或设置滚动条的显示策略，默认为超出时自动显示。
    /// </summary>
    public ScrollBarVisibility ScrollBarVisibility
    {
        get => ScrollBarNode.Visibility;
        set
        {
            if (ScrollBarNode.Visibility == value)
                return;

            ScrollBarNode.Visibility = value;
            RequestLayout();
        }
    }

    /// <summary>
    ///     获取或设置在自动隐藏滚动条模式下是否始终预留滚动条空间，默认为 true 以保持内容区宽度稳定。
    /// </summary>
    public bool ReserveScrollBarSpace
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    } = true;

    /// <summary>
    ///     获取或设置可视区域与滚动条之间的间距，默认为 4 像素。
    /// </summary>
    public float ScrollBarSpacing
    {
        get;
        set
        {
            var clamped = MathF.Max(0f, value);

            if (field.Equals(clamped))
                return;

            field = clamped;
            RequestLayout();
        }
    } = DEFAULT_SCROLL_BAR_SPACING;

    /// <summary>
    ///     获取或设置内容区的四向内边距。
    /// </summary>
    public LayoutEdges Padding
    {
        get => ContentNode.Padding;
        set => ContentNode.Padding = value;
    }

    /// <summary>
    ///     获取或设置内容区相邻子节点之间的间距。
    /// </summary>
    public float ItemSpacing
    {
        get => ContentNode.ItemSpacing;
        set => ContentNode.ItemSpacing = value;
    }

    /// <summary>
    ///     获取或设置内容区子节点沿交叉轴的默认对齐方式，默认为拉伸填满视口。
    /// </summary>
    public LayoutAlignment CrossAlign
    {
        get => ContentNode.CrossAlign;
        set => ContentNode.CrossAlign = value;
    }

    /// <summary>
    ///     获取或设置单次滚轮滚动的像素步长。
    /// </summary>
    public int ScrollSpeed
    {
        get => ScrollBarNode.ScrollSpeed;
        set => ScrollBarNode.ScrollSpeed = value;
    }

    /// <summary>
    ///     获取或设置当前滚动位置，写入时自动夹紧至有效范围。
    /// </summary>
    public float ScrollPosition
    {
        get => ScrollBarNode.ScrollPosition;
        set => ScrollBarNode.ScrollPosition = value;
    }

    /// <summary>
    ///     获取当前最大可滚动位置。
    /// </summary>
    public int ScrollMaxPosition => ScrollBarNode.ScrollMaxPosition;

    /// <summary>
    ///     获取当前内容是否超出可视区域并可滚动。
    /// </summary>
    public bool CanScroll => ScrollBarNode.ScrollMaxPosition > 0;

    /// <summary>
    ///     获取当前滚动条是否可见。
    /// </summary>
    public bool IsScrollBarVisible => ScrollBarNode.IsVisible;

    /// <summary>
    ///     获取或设置滚动位置变更时触发的回调。
    /// </summary>
    public Action<int>? OnScrollChanged
    {
        get => ScrollBarNode.OnValueChanged;
        set => ScrollBarNode.OnValueChanged = value;
    }

    /// <summary>
    ///     挂起内容布局与滚动参数重算直至返回句柄释放，用于批量更新防抖。
    /// </summary>
    public LayoutSuspendScope SuspendLayout()
    {
        suspendDepth++;
        pendingLayoutAfterResume = true;
        ContentNode.BeginSuspend();
        return new LayoutSuspendScope(this);
    }

    /// <summary>
    ///     按指定类型筛选内容区中的子节点。
    /// </summary>
    public IEnumerable<T> GetNodes<T>() where T : NodeBase =>
        ContentNode.GetNodes<T>();

    /// <summary>
    ///     向内容区末尾添加子节点。
    /// </summary>
    public void AddNode(NodeBase? node, LayoutItemOptions options = default) =>
        ContentNode.AddNode(node, options);

    /// <summary>
    ///     向内容区批量添加子节点。
    /// </summary>
    public void AddNodes(IEnumerable<NodeBase> nodes)
    {
        using var scope = SuspendLayout();
        ContentNode.AddNodes(nodes);
    }

    /// <summary>
    ///     在指定索引处插入子节点。
    /// </summary>
    public void InsertNode(int index, NodeBase? node, LayoutItemOptions options = default) =>
        ContentNode.InsertNode(index, node, options);

    /// <summary>
    ///     替换指定子节点的布局参数。
    /// </summary>
    public void SetItemOptions(NodeBase node, LayoutItemOptions options) =>
        ContentNode.SetItemOptions(node, options);

    /// <summary>
    ///     基于当前配置更新指定子节点的布局参数。
    /// </summary>
    public void UpdateItemOptions(NodeBase node, Func<LayoutItemOptions, LayoutItemOptions> updater) =>
        ContentNode.UpdateItemOptions(node, updater);

    /// <summary>
    ///     获取指定子节点的布局参数。
    /// </summary>
    public LayoutItemOptions GetItemOptions(NodeBase node) =>
        ContentNode.GetItemOptions(node);

    /// <summary>
    ///     向内容区添加固定尺寸的空白占位节点。
    /// </summary>
    public ResNode AddSpacer(float size = 0) =>
        ContentNode.AddSpacer(size);

    /// <summary>
    ///     将指定子节点从内容区分离但不释放。
    /// </summary>
    public bool DetachChild(NodeBase node) =>
        ContentNode.DetachChild(node);

    /// <summary>
    ///     移除并释放指定子节点。
    /// </summary>
    public void RemoveNode(NodeBase node) =>
        ContentNode.RemoveNode(node);

    /// <summary>
    ///     批量移除并释放多个子节点。
    /// </summary>
    public void RemoveNodes(IEnumerable<NodeBase> nodes)
    {
        using var scope = SuspendLayout();
        ContentNode.RemoveNodes(nodes);
    }

    /// <summary>
    ///     清空并释放内容区中的所有子节点，并重置滚动位置。
    /// </summary>
    public void Clear()
    {
        using var scope = SuspendLayout();
        ScrollBarNode.ScrollPosition = 0;
        ContentNode.Clear();
    }

    /// <summary>
    ///     按比较器对内容区子节点重新排序。
    /// </summary>
    public void ReorderNodes(Comparison<NodeBase> comparison) =>
        ContentNode.ReorderNodes(comparison);

    /// <summary>
    ///     滚动至起始位置。
    /// </summary>
    public void ScrollToStart() =>
        ScrollPosition = 0;

    /// <summary>
    ///     滚动至末尾位置。
    /// </summary>
    public void ScrollToEnd() =>
        ScrollPosition = ScrollMaxPosition;

    /// <summary>
    ///     按相对像素偏移量调整当前滚动位置。
    /// </summary>
    public void ScrollBy(float delta) =>
        ScrollPosition += delta;

    /// <summary>
    ///     将指定子节点滚动至可视区域内。
    /// </summary>
    public void ScrollToNode(NodeBase node)
    {
        if (IsDisposed ||
            node.IsDisposed)
            return;

        var isHorizontal = Orientation is LayoutOrientation.Horizontal;
        var nodeStart    = 0f;
        var current      = node;

        while (current is not null &&
               current != ContentNode)
        {
            nodeStart += isHorizontal ?
                             current.X :
                             current.Y;
            current = current.ParentNode;
        }

        if (current != ContentNode)
            return;

        var nodeSpan = isHorizontal ?
                           node.Width :
                           node.Height;
        var nodeEnd = nodeStart + nodeSpan;
        var viewportSpan = isHorizontal ?
                               ViewportWidth :
                               ViewportHeight;
        var scrollPosition = ScrollPosition;

        if (nodeStart < scrollPosition)
            ScrollPosition = nodeStart;
        else if (nodeEnd > scrollPosition + viewportSpan)
            ScrollPosition = nodeEnd - viewportSpan;
    }

    /// <inheritdoc />
    public void RecalculateLayout() =>
        RecalculateLayoutInternal(true);

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        RequestLayout();
    }

    private void RequestLayout()
    {
        if (suspendDepth > 0)
        {
            pendingLayoutAfterResume = true;
            return;
        }

        RecalculateLayoutInternal(true);
    }

    private void HandleContentSizeUpdated()
    {
        if (isUpdatingLayout ||
            IsDisposed)
            return;

        if (suspendDepth > 0)
        {
            pendingLayoutAfterResume = true;
            return;
        }

        RecalculateLayoutInternal(false);
    }

    private void RecalculateLayoutInternal(bool forceContentLayout)
    {
        if (IsDisposed ||
            isUpdatingLayout)
            return;

        isUpdatingLayout = true;

        try
        {
            var isHorizontal = Orientation is LayoutOrientation.Horizontal;

            ApplyScrollBarBounds(isHorizontal);

            var alwaysReserveBar = ScrollBarVisibility is ScrollBarVisibility.Always ||
                                   (ScrollBarVisibility is ScrollBarVisibility.Auto &&
                                    ReserveScrollBarSpace);

            var initialViewport = ComputeViewportSize(isHorizontal, alwaysReserveBar);
            ApplyViewportAndContentLayout(initialViewport, isHorizontal, forceContentLayout);

            ScrollBarNode.UpdateScrollParams();

            if (ScrollBarVisibility is ScrollBarVisibility.Auto &&
                !ReserveScrollBarSpace                          &&
                ScrollBarNode.IsVisible)
            {
                var shrunkViewport = ComputeViewportSize(isHorizontal, true);
                ApplyViewportAndContentLayout(shrunkViewport, isHorizontal, true);
                ScrollBarNode.UpdateScrollParams();
            }
        }
        finally
        {
            isUpdatingLayout = false;
        }
    }

    private void ApplyScrollBarBounds(bool isHorizontal)
    {
        var barSize = isHorizontal ?
                          new Vector2(Width,                SCROLL_BAR_THICKNESS) :
                          new Vector2(SCROLL_BAR_THICKNESS, Height);
        var barPosition = isHorizontal ?
                              new Vector2(0f, MathF.Max(0f, Height - SCROLL_BAR_THICKNESS)) :
                              new Vector2(MathF.Max(0f,     Width  - SCROLL_BAR_THICKNESS), 0f);

        if (ScrollBarNode.Size != barSize)
            ScrollBarNode.Size = barSize;

        if (ScrollBarNode.Position != barPosition)
            ScrollBarNode.Position = barPosition;
    }

    private Vector2 ComputeViewportSize(bool isHorizontal, bool reserveBar)
    {
        var gutter = reserveBar ?
                         SCROLL_BAR_THICKNESS + ScrollBarSpacing :
                         0f;

        return isHorizontal ?
                   new Vector2(Width, MathF.Max(0f, Height - gutter)) :
                   new Vector2(MathF.Max(0f,        Width  - gutter), Height);
    }

    private void ApplyViewportAndContentLayout
    (
        Vector2 viewportSize,
        bool    isHorizontal,
        bool    forceContentLayout
    )
    {
        if (viewportNode.Size != viewportSize)
            viewportNode.Size = viewportSize;

        if (collisionNode.Size != viewportSize)
            collisionNode.Size = viewportSize;

        var contentCrossChanged = false;

        if (isHorizontal)
        {
            if (!ContentNode.Height.Equals(viewportSize.Y))
            {
                ContentNode.Height  = viewportSize.Y;
                contentCrossChanged = true;
            }
        }
        else if (!ContentNode.Width.Equals(viewportSize.X))
        {
            ContentNode.Width   = viewportSize.X;
            contentCrossChanged = true;
        }

        if (forceContentLayout ||
            contentCrossChanged)
            ContentNode.RecalculateLayout();
    }

    void ILayoutSuspendable.ResumeLayout()
    {
        ContentNode.EndSuspend();

        if (suspendDepth <= 0)
            return;

        suspendDepth--;

        if (suspendDepth is 0 &&
            pendingLayoutAfterResume)
        {
            pendingLayoutAfterResume = false;
            RecalculateLayoutInternal(false);
        }
    }

    private sealed class ScrollingContentNode
    (
        ScrollingNode owner
    ) : FlexLayoutNode
    {
        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            owner.HandleContentSizeUpdated();
        }
    }

    #region 常量

    private const float SCROLL_BAR_THICKNESS       = 8f;
    private const float DEFAULT_SCROLL_BAR_SPACING = 4f;

    #endregion
}
