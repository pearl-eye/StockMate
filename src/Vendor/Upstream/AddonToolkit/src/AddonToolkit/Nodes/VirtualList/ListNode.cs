using System.Numerics;
using AddonToolkit.Interfaces;
using AddonToolkit.Internal.Parts;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>
///     基于固定项高与节点池复用的虚拟化滚动列表控件。
/// </summary>
public unsafe partial class ListNode<T, TU> : ResNode, ILayoutUpdatable where TU : ListItemNode<T>, IListItemNode, new()
{
    internal override bool HasNavigationPostProcess => true;

    private readonly float    itemHeight;
    private readonly List<TU> nodeList = [];

    private int nodeCount;
    private int scrollPosition;
    private int resolvedNavUp;
    private int resolvedNavDown;

    /// <summary>
    ///     创建虚拟化滚动列表。
    /// </summary>
    public ListNode()
    {
        itemHeight = TU.ItemHeight;

        ScrollBarNode = new ScrollBarNode
        {
            OnValueChanged = OnScrollUpdate,
            ScrollSpeed    = (int)(itemHeight + ItemSpacing)
        };
        ScrollBarNode.AttachNode(this);

        NoResultsTextNodeContainer = new ResNode
        {
            IsVisible = false
        };
        NoResultsTextNodeContainer.AttachNode(this);

        NoResultsTextNode = new TextNode
        {
            AlignmentType = AlignmentType.Center,
            TextID        = NO_RESULTS_TEXT_ID,
            SheetType     = NodeData.SheetType.Addon
        };
        NoResultsTextNode.AttachNode(NoResultsTextNodeContainer);

        AddEvent(AtkEventType.MouseWheel, OnMouseWheel);
        AddNodeFlags(NodeFlags.HasCollision);
    }

    internal ListNavNode? UpwardsNavNode { get; private set; }

    internal ListNavNode? DownwardsNavNode { get; private set; }

    /// <summary>
    ///     内部滚动条节点。
    /// </summary>
    public ScrollBarNode ScrollBarNode { get; }

    /// <summary>
    ///     无结果提示文本容器。
    /// </summary>
    public ResNode NoResultsTextNodeContainer { get; }

    /// <summary>
    ///     无结果提示文本节点。
    /// </summary>
    public TextNode NoResultsTextNode { get; }

    /// <summary>
    ///     列表为空时是否显示占位提示文本。
    /// </summary>
    public bool ShowNoResultsPlaceholder { get; set; } = true;

    /// <summary>
    ///     列表为空时显示的占位提示文本，为 <see langword="null" /> 时使用游戏内置文本。
    /// </summary>
    public ReadOnlySeString? NoResultsString
    {
        get;
        set
        {
            field = value;

            if (value is null)
            {
                NoResultsTextNode.TextID = NO_RESULTS_TEXT_ID;
                return;
            }

            NoResultsTextNode.TextID = 0;
            NoResultsTextNode.String = value.Value;
            NoResultsTextNode.AddTextFlags(TextFlags.MultiLine);
        }
    }

    /// <summary>
    ///     选中列表项时触发的回调。
    /// </summary>
    public Action<T?>? OnItemSelected { get; set; }

    /// <summary>
    ///     列表项交互状态发生变化时执行的回调。
    /// </summary>
    public Action<TU, T>? OnItemStateChanged { get; set; }

    /// <summary>
    ///     所有列表项使用的共享上下文，赋值后立即刷新已有列表项。
    /// </summary>
    public object? NodeReferenceData
    {
        get;
        set
        {
            field = value;

            foreach (var node in nodeList)
            {
                node.ReferenceData = value;
                node.Refresh();
            }
        }
    }

    /// <summary>
    ///     是否允许选择列表项，赋值后立即更新已有列表项交互状态。
    /// </summary>
    public bool EnableSelection
    {
        get;
        set
        {
            field = value;

            foreach (var node in nodeList)
                node.EnableSelection = value && !node.InteractionsDisabled;
        }
    } = true;

    /// <summary>
    ///     当前已选中的数据项集合。
    /// </summary>
    public List<T> SelectedItems { get; private set; } = [];

    /// <summary>
    ///     列表项之间的垂直间距。
    /// </summary>
    public float ItemSpacing
    {
        get;
        set
        {
            if (field.Equals(value))
                return;

            field = value;

            ScrollBarNode.ScrollSpeed = (int)(itemHeight + ItemSpacing);

            if (Height > 0)
                FullRebuild();
        }
    }

    /// <summary>
    ///     更新 <see cref="OptionsList" /> 时是否自动重置滚动位置到顶部。
    /// </summary>
    public bool AutoResetScroll { get; set; } = true;

    /// <summary>
    ///     用于渲染的数据源列表。
    /// </summary>
    public required List<T> OptionsList
    {
        get;
        set
        {
            CancelDragReorderIfActive();
            field = value;

            if (AutoResetScroll)
                scrollPosition = 0;

            var newNodeCount = ComputeNodeCount();

            if (newNodeCount != nodeCount)
                FullRebuild();
            else
            {
                scrollPosition = Math.Clamp(scrollPosition, 0, Math.Max(0, field.Count - nodeCount));
                PopulateNodes();
                RecalculateScroll();
            }
        }
    } = [];

    /// <summary>
    ///     当前池化列表项节点的只读集合。
    /// </summary>
    public IReadOnlyList<TU> OptionNodes => nodeList;

    /// <summary>
    ///     是否允许多选。
    /// </summary>
    public bool AllowMultipleSelection { get; set; }

    /// <summary>
    ///     重置滚动位置至顶部。
    /// </summary>
    public void ResetScroll()
    {
        scrollPosition               = 0;
        ScrollBarNode.ScrollPosition = 0;
        PopulateNodes();
    }

    /// <summary>
    ///     清空当前选中项。
    /// </summary>
    public void ClearSelection()
    {
        SelectedItems.Clear();
        PopulateNodes();
    }

    /// <summary>
    ///     将选中项替换为指定数据项，为 <see langword="null" /> 时清空选中项。
    /// </summary>
    public void SetSelectedItem
    (
        T? item
    )
    {
        SelectedItems.Clear();

        if (item is not null)
            SelectedItems.Add(item);

        foreach (var node in nodeList)
        {
            node.IsSelected = node.HasItemData &&
                              SelectedItems.Any(selectedItem => node.ItemData.AreEqual(selectedItem));
        }
    }

    /// <summary>
    ///     刷新当前可见列表项的展示数据。
    /// </summary>
    public void Update()
    {
        PopulateNodes();

        foreach (var node in nodeList)
        {
            if (node.IsVisible)
                node.Update();
        }
    }

    /// <summary>
    ///     重建池化列表项节点与导航节点。
    /// </summary>
    public void FullRebuild()
    {
        CancelDragReorderIfActive();

        UpwardsNavNode?.Dispose();
        UpwardsNavNode = null;

        DownwardsNavNode?.Dispose();
        DownwardsNavNode = null;

        foreach (var node in nodeList)
            node.Dispose();
        nodeList.Clear();

        scrollPosition = Math.Clamp(scrollPosition, 0, Math.Max(OptionsList.Count - nodeCount, 0));

        UpwardsNavNode = new ListNavNode
        {
            Position        = Vector2.Zero,
            Size            = new Vector2(Width, NAV_SENTINEL_HEIGHT),
            OnUpNavReceived = OnUpNavReceived,
            IsVisible       = false
        };
        UpwardsNavNode.AttachNode(this);

        RebuildNodeList();

        DownwardsNavNode = new ListNavNode
        {
            Position          = new Vector2(0,     Height - NAV_SENTINEL_HEIGHT),
            Size              = new Vector2(Width, NAV_SENTINEL_HEIGHT),
            OnDownNavReceived = OnDownNavReceived,
            IsVisible         = false
        };
        DownwardsNavNode.AttachNode(this);

        PopulateNodes();
        RecalculateScroll();
    }

    /// <inheritdoc />
    public void RecalculateLayout()
    {
        ScrollBarNode.Size     = new Vector2(SCROLL_BAR_WIDTH,         Height);
        ScrollBarNode.Position = new Vector2(Width - SCROLL_BAR_WIDTH, 0);

        NoResultsTextNodeContainer.Size     = new Vector2(Width - SCROLL_BAR_WIDTH, Height);
        NoResultsTextNodeContainer.Position = Vector2.Zero;

        NoResultsTextNode.Size     = NoResultsTextNodeContainer.Size;
        NoResultsTextNode.Position = Vector2.Zero;

        var newNodeCount = ComputeNodeCount();

        if (newNodeCount != nodeCount)
            FullRebuild();

        var itemWidth = ComputeItemWidth();

        foreach (var node in nodeList)
            node.Width = itemWidth;

        UpwardsNavNode?.Width   = Width;
        DownwardsNavNode?.Width = Width;

        RecalculateScroll();
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        RecalculateLayout();
    }

    private void RebuildNodeList()
    {
        nodeCount = ComputeNodeCount();

        if (nodeCount < 1)
            return;

        var itemWidth = ComputeItemWidth();

        for (var index = 0; index < nodeCount; index++)
        {
            var node = new TU
            {
                ReferenceData   = NodeReferenceData,
                EnableSelection = EnableSelection,
                Size            = new Vector2(itemWidth, itemHeight),
                Position        = new Vector2(0,         index * (itemHeight + ItemSpacing)),
                OnClick = clickedNode =>
                {
                    SelectItem(((TU)clickedNode).ItemData);
                    OnItemSelected?.Invoke(((TU)clickedNode).ItemData);
                },
                IsVisible = false
            };

            node.OnStateChanged = () =>
            {
                if (node is { HasItemData: true, ItemData: { } data })
                    OnItemStateChanged?.Invoke(node, data);
            };

            node.OnDragPointerDown = OnListItemPointerDown;
            node.AttachNode(this);
            nodeList.Add(node);
        }
    }

    private int ComputeNodeCount()
        => Height <= 0 ?
               0 :
               (int)((Height + ItemSpacing) / (itemHeight + ItemSpacing));

    private float ComputeItemWidth()
        => OptionsList.Count > nodeCount ?
               MathF.Max(0, Width - SCROLL_BAR_WIDTH - SCROLL_BAR_GAP) :
               MathF.Max(0, Width);

    private void PopulateNodes()
    {
        var showNoResults = OptionsList.Count is 0 &&
                            ShowNoResultsPlaceholder;
        NoResultsTextNodeContainer.IsVisible = showNoResults;
        NoResultsTextNode.IsVisible          = showNoResults;

        var canScroll = nodeList.Count    > 0 &&
                        OptionsList.Count > nodeList.Count;

        UpwardsNavNode?.IsVisible   = canScroll;
        DownwardsNavNode?.IsVisible = canScroll;

        var visibilityChanged = false;

        for (var nodeIndex = 0; nodeIndex < nodeList.Count; nodeIndex++)
        {
            var node      = nodeList[nodeIndex];
            var dataIndex = scrollPosition + nodeIndex;
            visibilityChanged |= node.IsVisible != (dataIndex < OptionsList.Count);

            if (dataIndex < OptionsList.Count)
            {
                var item = OptionsList[dataIndex];
                node.ItemData            = item;
                node.IsVisible           = true;
                node.ShowClickableCursor = EnableSelection && !node.InteractionsDisabled;
                node.IsSelected          = SelectedItems.Any(selectedItem => node.ItemData.AreEqual(selectedItem));
                node.Alpha = IsDraggingSourceVisible(dataIndex) ?
                                 dragReorder!.SourceAlpha :
                                 1.0f;
            }
            else
            {
                node.ClearData();
                node.IsSelected          = false;
                node.ShowClickableCursor = false;
                node.Alpha               = 1.0f;
            }
        }

        if (visibilityChanged &&
            ParentAddon is not null)
            ParentAddon->UpdateCollisionNodeList(false);
    }

    private void SelectItem(T? item)
    {
        if (item is null)
            return;

        if (!AllowMultipleSelection)
            SelectedItems.Clear();

        if (!SelectedItems.Remove(item))
            SelectedItems.Add(item);

        foreach (var node in nodeList)
        {
            node.IsSelected = node.HasItemData &&
                              SelectedItems.Any(selectedItem => node.ItemData.AreEqual(selectedItem));
        }
    }

    private void RecalculateScroll()
    {
        if (OptionsList.Count <= nodeCount)
        {
            ScrollBarNode.ScrollPosition = 0;
            ScrollBarNode.IsEnabled      = false;
        }

        var itemWidth = ComputeItemWidth();

        foreach (var node in nodeList)
            node.Width = itemWidth;

        var barLength = nodeList.Count is 0 ?
                            0 :
                            (int)((nodeList.Count * itemHeight) + ((nodeList.Count - 1) * ItemSpacing));
        var totalHeight = OptionsList.Count is 0 ?
                              0 :
                              (int)((OptionsList.Count * itemHeight) + ((OptionsList.Count - 1) * ItemSpacing));
        ScrollBarNode.UpdateScrollParams(barLength, totalHeight);
        ScrollBarNode.ScrollPosition = (int)(scrollPosition * (itemHeight + ItemSpacing));
    }

    private void OnScrollUpdate(int newPosition)
    {
        scrollPosition = Math.Clamp
        (
            (int)MathF.Round(newPosition / (itemHeight + ItemSpacing)),
            0,
            Math.Max(0, OptionsList.Count - nodeCount)
        );
        PopulateNodes();
    }

    private void OnMouseWheel(AtkEventArgs args)
    {
        scrollPosition += args.IsScrollUp ?
                              -1 :
                              1;
        scrollPosition = Math.Clamp(scrollPosition, 0, Math.Max(0, OptionsList.Count - nodeCount));

        ScrollBarNode.ScrollPosition = (int)(scrollPosition * (itemHeight + ItemSpacing));
        PopulateNodes();

        if (dragEngine is { IsDragging: true })
            dragEngine.RefreshDragPosition();

        args.SetHandled();
    }

    private void OnUpNavReceived()
    {
        if (scrollPosition <= 0)
            return;

        UpwardsNavNode?.NavUp = 0;
        scrollPosition--;
        ScrollBarNode.ScrollPosition = (int)(scrollPosition * (itemHeight + ItemSpacing));
        PopulateNodes();

        if (!AllowMultipleSelection &&
            nodeList.Count > 0)
        {
            var node = nodeList[0];
            node.OnClick?.Invoke(node);
        }

        if (scrollPosition is 0)
            UpwardsNavNode?.NavUp = resolvedNavUp;

        if (scrollPosition < OptionsList.Count - nodeList.Count)
            DownwardsNavNode?.NavDown = 0;
    }

    private void OnDownNavReceived()
    {
        if (scrollPosition >= OptionsList.Count - nodeList.Count)
            return;

        DownwardsNavNode?.NavDown = 0;
        scrollPosition++;
        ScrollBarNode.ScrollPosition = (int)(scrollPosition * (itemHeight + ItemSpacing));
        PopulateNodes();

        if (!AllowMultipleSelection &&
            nodeList.Count > 0)
        {
            var node = nodeList[^1];
            node.OnClick?.Invoke(node);
        }

        if (scrollPosition >= OptionsList.Count - nodeList.Count)
            DownwardsNavNode?.NavDown = resolvedNavDown;

        if (scrollPosition > 0)
            UpwardsNavNode?.NavUp = 0;
    }

    internal override void OnNavigationRebuilt()
    {
        resolvedNavUp   = UpwardsNavNode?.NavUp     ?? 0;
        resolvedNavDown = DownwardsNavNode?.NavDown ?? 0;

        if (scrollPosition > 0)
            UpwardsNavNode?.NavUp = 0;

        if (scrollPosition < OptionsList.Count - nodeList.Count)
            DownwardsNavNode?.NavDown = 0;
    }

    #region 常量

    private const uint  NO_RESULTS_TEXT_ID  = 5494;
    private const float SCROLL_BAR_WIDTH    = 8;
    private const float SCROLL_BAR_GAP      = 4;
    private const float NAV_SENTINEL_HEIGHT = 4;

    #endregion
}
