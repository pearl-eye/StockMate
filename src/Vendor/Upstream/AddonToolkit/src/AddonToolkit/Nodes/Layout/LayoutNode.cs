using System.Collections;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Interfaces;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

/// <summary>
///     提供子节点管理、项级布局参数、帧级延迟合并、防重入重算与自动联动能力的布局容器基类。
/// </summary>
public abstract class LayoutNode : ResNode, ILayoutNode, IChildLayoutObserver, ILayoutSuspendable
{
    private readonly NodeReadOnlyView nodeView;

    private bool            isUpdatingLayout;
    private bool            isQueuedForLayout;
    private bool            hasDirtyAutoSizeDescendant;
    private bool            layoutDirty;
    private bool            pendingLayoutAfterResume;
    private int             suspendDepth;
    private Vector2         lastLayoutSize;
    private NodeBase?       backgroundNode;
    private BackgroundType? backgroundType;

    /// <summary>
    ///     初始化布局容器基类。
    /// </summary>
    protected LayoutNode() =>
        nodeView = new NodeReadOnlyView(this);

    /// <summary>
    ///     获取当前容器管理的子项数量。
    /// </summary>
    protected abstract int ItemCount { get; }

    /// <inheritdoc />
    public IReadOnlyList<NodeBase> Nodes => nodeView;

    /// <inheritdoc />
    public LayoutEdges Padding
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    }

    /// <inheritdoc />
    public bool ClipContents
    {
        get => NodeFlags.HasFlag(NodeFlags.Clip);
        set
        {
            if (value)
                AddNodeFlags(NodeFlags.Clip);
            else
                RemoveNodeFlags(NodeFlags.Clip);
        }
    }

    /// <inheritdoc />
    public override float Width
    {
        get
        {
            EnsureLayoutUpToDate(LayoutAutoSize.Width);
            return base.Width;
        }
        set => base.Width = value;
    }

    /// <inheritdoc />
    public override float Height
    {
        get
        {
            EnsureLayoutUpToDate(LayoutAutoSize.Height);
            return base.Height;
        }
        set => base.Height = value;
    }

    /// <inheritdoc />
    public override Vector2 Size
    {
        get
        {
            EnsureLayoutUpToDate(LayoutAutoSize.Both);
            return base.Size;
        }
        set => base.Size = value;
    }

    /// <inheritdoc />
    public LayoutAutoSize AutoSize
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;

            if (isQueuedForLayout &&
                value is not LayoutAutoSize.None)
                NotifyAncestorsDirtyAutoSize();

            RequestLayout();
        }
    }

    /// <inheritdoc />
    public NodeBase? BackgroundNode
    {
        get => backgroundNode;
        set
        {
            backgroundType = null;
            SetBackgroundNode(value);
        }
    }

    /// <inheritdoc />
    public LayoutEdges BackgroundMargin
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestBackgroundUpdate();
        }
    }

    /// <inheritdoc />
    public ICollection<NodeBase> InitialNodes
    {
        set => AddNodes(value);
    }

    /// <inheritdoc />
    public IEnumerable<T> GetNodes<T>() where T : NodeBase =>
        nodeView.OfType<T>();

    /// <inheritdoc />
    public LayoutSuspendScope SuspendLayout()
    {
        BeginSuspend();
        return new LayoutSuspendScope(this);
    }

    /// <inheritdoc />
    public BackgroundType? Background
    {
        get => backgroundType;
        set
        {
            if (backgroundType == value)
                return;

            backgroundType = value;

            if (value is { } type)
                ApplyBackground(ResolvedStyle.GetBackgroundSpec(type));
            else
                SetBackgroundNode(null);
        }
    }

    /// <inheritdoc />
    public NineGridNode SetBackground(BackgroundType type = BackgroundType.GoldFrame)
    {
        backgroundType = type;
        return ApplyBackground(ResolvedStyle.GetBackgroundSpec(type));
    }

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);

        if (backgroundType is { } type)
            ApplyBackground(style.GetBackgroundSpec(type));
    }

    private NineGridNode ApplyBackground(NineGridSpec spec)
    {
        if (backgroundNode is NineGridNode { IsDisposed: false } existing)
        {
            existing.NineGrid = spec;
            RequestBackgroundUpdate();
            return existing;
        }

        var node = new NineGridNode
        {
            NineGrid = spec
        };
        SetBackgroundNode(node);

        return node;
    }

    private void SetBackgroundNode(NodeBase? value)
    {
        if (ReferenceEquals(backgroundNode, value))
            return;

        if (backgroundNode is { IsDisposed: false } oldBackground)
            oldBackground.Dispose();

        backgroundNode = value;

        if (backgroundNode is null)
            return;

        backgroundNode.AttachNode(this, NodePosition.AsFirstChild);
        RequestBackgroundUpdate();
    }

    /// <inheritdoc />
    public NodeBase? DetachBackground()
    {
        var current = backgroundNode;

        if (current is null)
            return null;

        backgroundNode = null;
        backgroundType = null;

        if (!current.IsDisposed)
            current.DetachNode();

        return current;
    }

    /// <inheritdoc />
    public virtual void AddNode(NodeBase? node, LayoutItemOptions options = default)
    {
        if (node is null)
            return;

        InsertNode(ItemCount, node, options);
    }

    /// <inheritdoc />
    public void AddNodes(IEnumerable<NodeBase> nodes)
    {
        using var scope = SuspendLayout();

        foreach (var node in nodes)
            AddNode(node);
    }

    /// <inheritdoc />
    public virtual void InsertNode(int index, NodeBase? node, LayoutItemOptions options = default)
    {
        if (node is null)
            return;

        var clampedIndex = Math.Clamp(index, 0, ItemCount);
        InsertItemAt(clampedIndex, node, options);
        AttachChildNode(clampedIndex, node);
        RequestLayout();
    }

    /// <inheritdoc />
    public void SetItemOptions(NodeBase node, LayoutItemOptions options)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return;

        if (GetItemOptionsAt(index) == options)
            return;

        SetItemOptionsAt(index, options);
        RequestLayout();
    }

    /// <inheritdoc />
    public void UpdateItemOptions(NodeBase node, Func<LayoutItemOptions, LayoutItemOptions> updater)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return;

        var current = GetItemOptionsAt(index);
        var updated = updater(current);

        if (current == updated)
            return;

        SetItemOptionsAt(index, updated);
        RequestLayout();
    }

    /// <inheritdoc />
    public LayoutItemOptions GetItemOptions(NodeBase node)
    {
        var index = IndexOfItem(node);

        return index < 0 ?
                   LayoutItemOptions.Default :
                   GetItemOptionsAt(index);
    }

    /// <inheritdoc />
    public virtual bool DetachChild(NodeBase node)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return false;

        RemoveItemAt(index);

        if (!node.IsDisposed)
            node.DetachNode();

        RequestLayout();
        return true;
    }

    /// <inheritdoc />
    public virtual void RemoveNode(NodeBase node)
    {
        var index = IndexOfItem(node);

        if (index < 0)
            return;

        RemoveItemAt(index);

        if (!node.IsDisposed)
            node.Dispose();

        RequestLayout();
    }

    /// <inheritdoc />
    public void RemoveNodes(IEnumerable<NodeBase> nodes)
    {
        using var scope = SuspendLayout();

        foreach (var node in nodes)
            RemoveNode(node);
    }

    /// <inheritdoc />
    public virtual void Clear()
    {
        if (ItemCount is 0)
            return;

        using var scope = SuspendLayout();

        for (var i = ItemCount - 1; i >= 0; i--)
        {
            var node = GetItemNodeAt(i);
            RemoveItemAt(i);

            if (!node.IsDisposed)
                node.Dispose();
        }

        RequestLayout();
    }

    /// <inheritdoc />
    public virtual void ReorderNodes(Comparison<NodeBase> comparison)
    {
        var count = ItemCount;

        if (count <= 1)
            return;

        var indices = new int[count];

        for (var i = 0; i < count; i++)
            indices[i] = i;

        Array.Sort(indices, (left, right) => comparison(GetItemNodeAt(left), GetItemNodeAt(right)));
        ReorderItems(indices);
        RequestLayout();
    }

    /// <inheritdoc />
    public virtual void MoveNode
    (
        int fromIndex,
        int toIndex
    )
    {
        var count = ItemCount;

        if (fromIndex < 0      ||
            fromIndex >= count ||
            toIndex   < 0      ||
            toIndex   >= count ||
            fromIndex == toIndex)
            return;

        var indices = new int[count];

        for (var i = 0; i < count; i++)
            indices[i] = i;

        if (fromIndex < toIndex)
        {
            for (var i = fromIndex; i < toIndex; i++)
                indices[i] = i + 1;
        }
        else
        {
            for (var i = fromIndex; i > toIndex; i--)
                indices[i] = i - 1;
        }

        indices[toIndex] = fromIndex;
        ReorderItems(indices);
        RequestLayout();
    }

    /// <inheritdoc />
    public void RecalculateLayout()
    {
        if (IsDisposed)
            return;

        isQueuedForLayout = false;

        if (suspendDepth > 0)
        {
            pendingLayoutAfterResume = true;
            return;
        }

        if (isUpdatingLayout)
        {
            layoutDirty = true;
            return;
        }

        isUpdatingLayout = true;

        try
        {
            for (var pass = 0; pass < MAX_LAYOUT_PASSES; pass++)
            {
                layoutDirty = false;
                RecalculateLayoutCore();

                if (!layoutDirty)
                    break;
            }

            UpdateBackgroundBounds();
            NotifyNavigationDirty();
        }
        finally
        {
            layoutDirty      = false;
            isUpdatingLayout = false;
        }
    }

    /// <inheritdoc />
    void IChildLayoutObserver.OnChildLayoutInvalidated(NodeBase child)
    {
        if (IsDisposed ||
            isUpdatingLayout)
            return;

        if (IndexOfItem(child) >= 0)
            RequestLayout();
    }

    void ILayoutSuspendable.ResumeLayout() =>
        EndSuspend();

    internal void BeginSuspend() =>
        suspendDepth++;

    internal void EndSuspend()
    {
        if (suspendDepth <= 0)
            return;

        suspendDepth--;

        if (suspendDepth is 0 &&
            pendingLayoutAfterResume)
        {
            pendingLayoutAfterResume = false;
            RequestLayout();
        }
    }

    internal bool ConsumeQueuedLayout()
    {
        if (!isQueuedForLayout)
            return false;

        isQueuedForLayout = false;
        return true;
    }

    internal int GetTreeDepth()
    {
        var depth   = 0;
        var current = ParentNode;

        while (current is not null)
        {
            depth++;
            current = current.ParentNode;
        }

        return depth;
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        var currentSize = base.Size;

        if (currentSize == lastLayoutSize)
            return;

        lastLayoutSize = currentSize;
        RequestLayout();
    }

    /// <summary>
    ///     请求一次布局重算；处于挂起作用域时仅标记脏状态，已挂载至活跃原生界面时合并至帧级布局调度队列。
    /// </summary>
    protected void RequestLayout()
    {
        if (IsDisposed)
            return;

        if (suspendDepth > 0)
        {
            pendingLayoutAfterResume = true;
            return;
        }

        if (isUpdatingLayout)
        {
            layoutDirty = true;
            return;
        }

        if (ResolveOwnerAddon() is { IsSetup: true, IsAlive: true } ownerAddon)
        {
            if (!isQueuedForLayout)
            {
                isQueuedForLayout = true;
                ownerAddon.EnqueueDirtyLayout(this);

                if (AutoSize is not LayoutAutoSize.None)
                    NotifyAncestorsDirtyAutoSize();
            }

            return;
        }

        RecalculateLayout();
    }

    /// <summary>
    ///     仅更新背景节点的位置与尺寸；处于挂起作用域时延后至恢复布局后执行。
    /// </summary>
    protected void RequestBackgroundUpdate()
    {
        if (suspendDepth > 0)
        {
            pendingLayoutAfterResume = true;
            return;
        }

        UpdateBackgroundBounds();
    }

    /// <summary>
    ///     按容器当前外框与 <see cref="BackgroundMargin" /> 同步背景节点的位置与尺寸。
    /// </summary>
    protected void UpdateBackgroundBounds()
    {
        if (backgroundNode is null)
            return;

        if (backgroundNode.IsDisposed)
        {
            backgroundNode = null;
            return;
        }

        var bgX      = MathF.Round(BackgroundMargin.Left);
        var bgY      = MathF.Round(BackgroundMargin.Top);
        var bgWidth  = MathF.Max(0, base.Width  - BackgroundMargin.HorizontalTotal);
        var bgHeight = MathF.Max(0, base.Height - BackgroundMargin.VerticalTotal);

        ApplyChildBounds(backgroundNode, bgX, bgY, bgWidth, bgHeight, true, true);
    }

    /// <summary>
    ///     在当前布局计算末尾安排补充重算（用于嵌套自适应子容器改变另一轴尺寸后的二次收敛）。
    /// </summary>
    protected void RequestSecondPass() =>
        layoutDirty = true;

    /// <summary>
    ///     判断指定索引的子项是否参与当前布局计算。
    /// </summary>
    protected bool IsParticipatedChild(int index)
    {
        var node = GetItemNodeAt(index);

        if (node.IsDisposed)
            return false;

        var options = GetItemOptionsAt(index);

        if (options.IgnoreLayout)
            return false;

        return node.IsVisible ||
               options.KeepSpaceWhenHidden;
    }

    /// <summary>
    ///     获取节点当前生效的视觉宽度（已计入缩放系数）。
    /// </summary>
    protected static float GetEffectiveWidth(NodeBase node) =>
        node.Width * MathF.Abs(node.ScaleX);

    /// <summary>
    ///     获取节点当前生效的视觉高度（已计入缩放系数）。
    /// </summary>
    protected static float GetEffectiveHeight(NodeBase node) =>
        node.Height * MathF.Abs(node.ScaleY);

    /// <summary>
    ///     将计算得到的视觉位置与尺寸写回子节点，并按需触发子布局重算；返回子布局重算后尺寸是否发生额外变化。
    /// </summary>
    protected static bool ApplyChildBounds
    (
        NodeBase node,
        float    x,
        float    y,
        float    visualWidth,
        float    visualHeight,
        bool     applyWidth,
        bool     applyHeight
    )
    {
        var previousSuppress = node.SuppressParentLayoutNotification;
        node.SuppressParentLayoutNotification = true;

        var extraSizeChanged = false;

        try
        {
            var scaleX = MathF.Abs(node.ScaleX);
            var scaleY = MathF.Abs(node.ScaleY);

            var targetWidth = applyWidth &&
                              scaleX > SCALE_EPSILON ?
                                  MathF.Max(0, visualWidth / scaleX) :
                                  node.Width;
            var targetHeight = applyHeight &&
                               scaleY > SCALE_EPSILON ?
                                   MathF.Max(0, visualHeight / scaleY) :
                                   node.Height;

            var targetWidthUshort  = (ushort)MathF.Round(targetWidth);
            var targetHeightUshort = (ushort)MathF.Round(targetHeight);
            var currentWidth       = (ushort)node.Width;
            var currentHeight      = (ushort)node.Height;

            if (targetWidthUshort  != currentWidth ||
                targetHeightUshort != currentHeight)
            {
                node.Size = new Vector2(targetWidthUshort, targetHeightUshort);

                if (node is ILayoutUpdatable childLayout)
                    childLayout.RecalculateLayout();

                var afterWidth  = (ushort)node.Width;
                var afterHeight = (ushort)node.Height;

                if (afterWidth  != targetWidthUshort ||
                    afterHeight != targetHeightUshort)
                    extraSizeChanged = true;
            }

            var targetPos = new Vector2(x, y);

            if (node.Position != targetPos)
                node.Position = targetPos;
        }
        finally
        {
            node.SuppressParentLayoutNotification = previousSuppress;
        }

        return extraSizeChanged;
    }

    /// <summary>
    ///     按当前 <see cref="AutoSize" /> 策略，根据内容尺寸更新容器自身尺寸。
    /// </summary>
    protected void ApplyAutoSize(float contentWidth, float contentHeight)
    {
        if (AutoSize is LayoutAutoSize.None)
            return;

        var currentWidth  = base.Width;
        var currentHeight = base.Height;
        var targetWidth = AutoSize.HasFlag(LayoutAutoSize.Width) ?
                              MathF.Max(0, contentWidth + Padding.HorizontalTotal) :
                              currentWidth;
        var targetHeight = AutoSize.HasFlag(LayoutAutoSize.Height) ?
                               MathF.Max(0, contentHeight + Padding.VerticalTotal) :
                               currentHeight;

        var newWidth  = (ushort)MathF.Round(targetWidth);
        var newHeight = (ushort)MathF.Round(targetHeight);
        var newSize   = new Vector2(newWidth, newHeight);

        if ((ushort)currentWidth  == newWidth &&
            (ushort)currentHeight == newHeight)
            return;

        lastLayoutSize = newSize;
        base.Size      = newSize;
    }

    /// <summary>
    ///     按对齐方式计算子项在可用区间内的起始坐标。
    /// </summary>
    protected static float AlignOffset
    (
        LayoutAlignment alignment,
        float           availableSize,
        float           itemSize,
        float           marginStart,
        float           marginEnd
    ) =>
        alignment switch
        {
            LayoutAlignment.Center => marginStart   + ((availableSize - marginStart - marginEnd - itemSize) * 0.5f),
            LayoutAlignment.End    => availableSize - marginEnd - itemSize,
            _                      => marginStart
        };

    /// <summary>
    ///     获取指定索引处的子节点。
    /// </summary>
    protected abstract NodeBase GetItemNodeAt(int index);

    /// <summary>
    ///     获取指定索引处的子项布局参数。
    /// </summary>
    protected abstract LayoutItemOptions GetItemOptionsAt(int index);

    /// <summary>
    ///     更新指定索引处的子项布局参数。
    /// </summary>
    protected abstract void SetItemOptionsAt(int index, LayoutItemOptions options);

    /// <summary>
    ///     查找指定子节点在容器中的索引；未找到时返回 -1。
    /// </summary>
    protected abstract int IndexOfItem(NodeBase node);

    /// <summary>
    ///     在指定索引处插入子项条目。
    /// </summary>
    protected abstract void InsertItemAt(int index, NodeBase node, LayoutItemOptions options);

    /// <summary>
    ///     移除指定索引处的子项条目。
    /// </summary>
    protected abstract void RemoveItemAt(int index);

    /// <summary>
    ///     按重排后的旧索引序列重新排列所有子项条目。
    /// </summary>
    protected abstract void ReorderItems(int[] oldIndexOrder);

    /// <summary>
    ///     执行本容器的核心布局计算。
    /// </summary>
    protected abstract void RecalculateLayoutCore();

    /// <summary>
    ///     将新插入的内容子节点挂载至容器的原生节点树；子类可覆写以控制渲染层序。
    /// </summary>
    protected virtual void AttachChildNode(int index, NodeBase node) =>
        node.AttachNode(this);

    /// <inheritdoc />
    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        isQueuedForLayout          = false;
        hasDirtyAutoSizeDescendant = false;
        backgroundNode             = null;
        base.Dispose(disposing, isNativeDestructor);
    }

    private void EnsureLayoutUpToDate(LayoutAutoSize axis)
    {
        if (IsDisposed            ||
            isUpdatingLayout      ||
            suspendDepth      > 0 ||
            (AutoSize & axis) == LayoutAutoSize.None)
            return;

        if (hasDirtyAutoSizeDescendant)
            FlushDirtyAutoSizeDescendants();

        if (isQueuedForLayout)
            RecalculateLayout();
    }

    private void NotifyAncestorsDirtyAutoSize()
    {
        var current = ParentNode;

        while (current is not null)
        {
            if (current is LayoutNode parentLayout)
            {
                if (parentLayout.hasDirtyAutoSizeDescendant)
                    break;

                parentLayout.hasDirtyAutoSizeDescendant = true;
            }

            current = current.ParentNode;
        }
    }

    private void FlushDirtyAutoSizeDescendants()
    {
        hasDirtyAutoSizeDescendant = false;

        var count = ItemCount;

        for (var i = 0; i < count; i++)
        {
            var child = GetItemNodeAt(i);
            if (child is LayoutNode { IsDisposed: false } childLayout)
                childLayout.FlushDirtyAutoSizeSubtree();
        }
    }

    private void FlushDirtyAutoSizeSubtree()
    {
        if (suspendDepth > 0 ||
            isUpdatingLayout)
            return;

        if (hasDirtyAutoSizeDescendant)
            FlushDirtyAutoSizeDescendants();

        if (isQueuedForLayout &&
            AutoSize is not LayoutAutoSize.None)
            RecalculateLayout();
    }

    private sealed class NodeReadOnlyView
    (
        LayoutNode owner
    ) : IReadOnlyList<NodeBase>
    {
        public int Count => owner.ItemCount;

        public NodeBase this[int index] => owner.GetItemNodeAt(index);

        public IEnumerator<NodeBase> GetEnumerator()
        {
            for (var i = 0; i < owner.ItemCount; i++)
                yield return owner.GetItemNodeAt(i);
        }

        IEnumerator IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    #region 常量

    private const int   MAX_LAYOUT_PASSES = 3;
    private const float SCALE_EPSILON     = 0.0001f;

    #endregion
}
