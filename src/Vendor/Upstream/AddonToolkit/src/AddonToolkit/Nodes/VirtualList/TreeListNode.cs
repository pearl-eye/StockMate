using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Interfaces;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>
///     支持任意层级可折叠分组与节点池复用的虚拟化树形列表控件。
/// </summary>
public unsafe class TreeListNode<T, TU> : ResNode, ILayoutUpdatable where TU : ListItemNode<T>, IListItemNode, new()
{
    private readonly List<ToggleableHeaderNode> headerNodes         = [];
    private readonly List<ReadOnlySeString>     headerCollapsePaths = [];
    private readonly HashSet<ReadOnlySeString>  collapsedEntries    = [];
    private readonly List<TreeRow>              visibleRows         = [];
    private readonly List<TU>                   entryNodes          = [];
    private readonly float                      itemHeight;

    private float totalOffscreenHeight;
    private int   scrollPosition;

    /// <summary>
    ///     创建虚拟化树形列表。
    /// </summary>
    public TreeListNode()
    {
        itemHeight = TU.ItemHeight;

        ScrollBarNode = new ScrollBarNode
        {
            OnValueChanged = OnScrollUpdate,
            ScrollSpeed    = (int)itemHeight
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

        AddNodeFlags(NodeFlags.HasCollision);
        AddEvent(AtkEventType.MouseWheel, OnMouseWheel);
    }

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
    ///     点击条目时执行的回调（不会因点击分组标题触发）。
    /// </summary>
    public Action<T?>? OnItemSelected { get; set; }

    /// <summary>
    ///     当前选中的条目数据。
    /// </summary>
    public T? SelectedItem { get; set; }

    /// <summary>
    ///     更新 <see cref="Sections" /> 时是否自动重置滚动位置至顶部。
    /// </summary>
    public bool AutoResetScroll { get; set; } = true;

    /// <summary>
    ///     用于渲染的树形分组数据源。
    /// </summary>
    public List<TreeListSection<T>> Sections
    {
        get;
        set
        {
            field = value;
            OnDataChanged();
        }
    } = [];

    /// <summary>
    ///     池化条目节点的只读集合。
    /// </summary>
    public IReadOnlyList<TU> EntryNodes => entryNodes;

    /// <summary>
    ///     列表行之间的垂直间距。
    /// </summary>
    public float ItemSpacing
    {
        get;
        set
        {
            if (field.Equals(value))
                return;

            field = value;
            RebuildVisibleRows();

            if (Height > 0)
            {
                RebuildNodes();
                PopulateNodes();
            }
        }
    }

    /// <summary>
    ///     列表为空时显示的自定义提示文本。
    /// </summary>
    public ReadOnlySeString? NoResultsString
    {
        get;
        set
        {
            field = value;

            if (value is { } text)
            {
                NoResultsTextNode.TextID = 0;
                NoResultsTextNode.String = text;
            }
            else
                NoResultsTextNode.TextID = NO_RESULTS_TEXT_ID;
        }
    }

    /// <summary>
    ///     以单层分组字典快捷填充树形列表。
    /// </summary>
    public void SetFlatOptions(IDictionary<ReadOnlySeString, List<T>> options)
    {
        var sections = new List<TreeListSection<T>>(options.Count);

        foreach (var (header, entries) in options)
        {
            sections.Add
            (
                new TreeListSection<T>
                {
                    Header  = header,
                    Entries = entries
                }
            );
        }

        Sections = sections;
    }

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
    ///     刷新当前可见条目的展示数据。
    /// </summary>
    public void Update()
    {
        PopulateNodes();

        foreach (var node in entryNodes)
        {
            if (node.IsVisible)
                node.Update();
        }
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

        RebuildNodes();
        PopulateNodes();
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        RecalculateLayout();
    }

    private void OnDataChanged()
    {
        RebuildVisibleRows();
        RebuildNodes();

        if (AutoResetScroll)
            ResetScroll();
        else
            PopulateNodes();
    }

    private void RebuildVisibleRows()
    {
        visibleRows.Clear();
        totalOffscreenHeight = itemHeight + ItemSpacing;

        foreach (var section in Sections)
            AppendSectionRows(section, default);
    }

    private void AppendSectionRows
    (
        TreeListSection<T> section,
        ReadOnlySeString   parentPath
    )
    {
        var path = parentPath.IsEmpty ?
                       section.Header :
                       $"{parentPath}/{section.Header}";

        var groupRow = TreeRow.ForGroup(section.Header, path);
        visibleRows.Add(groupRow);
        totalOffscreenHeight += HEADER_HEIGHT + ItemSpacing;

        if (collapsedEntries.Contains(path))
            return;

        foreach (var entry in section.Entries)
        {
            visibleRows.Add(TreeRow.ForEntry(entry));
            totalOffscreenHeight += itemHeight + ItemSpacing;
        }

        foreach (var child in section.Children)
            AppendSectionRows(child, path);
    }

    private void OnScrollUpdate(int newPosition)
    {
        var remainingPosition = (float)newPosition;
        var nextScroll        = 0;

        for (var index = 0; index < visibleRows.Count; index++)
        {
            remainingPosition -= RowHeight(visibleRows[index]) + ItemSpacing;

            if (remainingPosition <= 0)
            {
                nextScroll = index;
                break;
            }

            nextScroll = index + 1;
        }

        scrollPosition = Math.Clamp(nextScroll, 0, Math.Max(0, visibleRows.Count - 1));
        PopulateNodes();
    }

    private void OnMouseWheel(AtkEventArgs args)
    {
        if (!ScrollBarNode.IsEnabled)
        {
            args.SetHandled();
            return;
        }

        var numValidOptions = visibleRows.Count;
        var maxScroll       = Math.Max(0, numValidOptions - Math.Min(headerNodes.Count, entryNodes.Count));

        scrollPosition += args.IsScrollUp ?
                              -1 :
                              1;
        scrollPosition = Math.Clamp(scrollPosition, 0, maxScroll);

        if (numValidOptions > 0)
            ScrollBarNode.ScrollPosition = (float)scrollPosition / numValidOptions * totalOffscreenHeight;

        PopulateNodes();
        args.SetHandled();
    }

    private void RebuildNodes()
    {
        var rowWidth        = MathF.Max(0, ScrollBarNode.Bounds.Left - SCROLL_BAR_WIDTH);
        var headerNodeCount = (int)(Height / (HEADER_HEIGHT + ItemSpacing));

        if (headerNodeCount != headerNodes.Count)
        {
            foreach (var node in headerNodes)
                node.Dispose();
            headerNodes.Clear();
            headerCollapsePaths.Clear();

            for (var i = 0; i < headerNodeCount; i++)
            {
                var headerNode = new ToggleableHeaderNode
                {
                    Size      = new Vector2(rowWidth, HEADER_HEIGHT),
                    Position  = new Vector2(0,        -32),
                    IsVisible = false
                };

                headerCollapsePaths.Add(default);
                var capturedIndex = headerNodes.Count;

                headerNode.OnToggle = isVisible =>
                {
                    var path = headerCollapsePaths[capturedIndex];

                    if (path.IsEmpty)
                        return;

                    if (isVisible)
                        collapsedEntries.Remove(path);
                    else
                        collapsedEntries.Add(path);

                    RebuildVisibleRows();
                    PopulateNodes();
                };

                headerNode.AttachNode(this);
                headerNodes.Add(headerNode);
            }
        }
        else
        {
            foreach (var node in headerNodes)
                node.Width = rowWidth;
        }

        var entryNodeCount = (int)(Height / (itemHeight + ItemSpacing));

        if (entryNodeCount != entryNodes.Count)
        {
            foreach (var node in entryNodes)
                node.Dispose();
            entryNodes.Clear();

            for (var i = 0; i < entryNodeCount; i++)
            {
                var node = new TU
                {
                    Size = new Vector2(rowWidth, itemHeight),
                    OnClick = clickedNode =>
                    {
                        foreach (var entry in entryNodes)
                            entry.IsSelected = false;

                        clickedNode.IsSelected = true;

                        SelectedItem = ((TU)clickedNode).ItemData;
                        OnItemSelected?.Invoke(SelectedItem);
                    },
                    IsVisible = false
                };

                node.AttachNode(this);
                entryNodes.Add(node);
            }
        }
        else
        {
            foreach (var node in entryNodes)
                node.Width = rowWidth;
        }
    }

    private void PopulateNodes()
    {
        var showNoResults = Sections.Count is 0;
        NoResultsTextNodeContainer.IsVisible = showNoResults;
        NoResultsTextNode.IsVisible          = showNoResults;

        var visibilityChanged = false;
        var headerIndex       = 0;
        var entryIndex        = 0;
        var position          = 0f;
        var startIndex        = Math.Clamp(scrollPosition, 0, visibleRows.Count);

        for (var rowIndex = startIndex; rowIndex < visibleRows.Count; rowIndex++)
        {
            var row       = visibleRows[rowIndex];
            var rowHeight = RowHeight(row);

            if (position + rowHeight + ItemSpacing > Height)
                break;

            if (row.IsGroup)
            {
                if (headerIndex >= headerNodes.Count)
                    break;

                var headerNode = headerNodes[headerIndex];
                headerCollapsePaths[headerIndex] = row.Path;
                headerIndex++;

                if (!headerNode.IsVisible)
                    visibilityChanged = true;

                headerNode.String    = row.Header;
                headerNode.IsVisible = true;
                headerNode.SetCollapsedSilently(collapsedEntries.Contains(row.Path));
                headerNode.Y = position;
            }
            else
            {
                if (entryIndex >= entryNodes.Count)
                    break;

                var entryNode = entryNodes[entryIndex];
                entryIndex++;

                if (!entryNode.IsVisible)
                    visibilityChanged = true;

                entryNode.ItemData   = row.Entry;
                entryNode.IsVisible  = true;
                entryNode.IsSelected = entryNode.ItemData.AreEqual(SelectedItem);
                entryNode.Y          = position;
            }

            position += rowHeight + ItemSpacing;
        }

        for (var i = headerIndex; i < headerNodes.Count; i++)
        {
            var node = headerNodes[i];
            if (node.IsVisible)
                visibilityChanged = true;

            node.IsVisible = false;
        }

        for (var i = entryIndex; i < entryNodes.Count; i++)
        {
            var node = entryNodes[i];
            if (node.IsVisible)
                visibilityChanged = true;

            node.IsVisible = false;
        }

        ScrollBarNode.UpdateScrollParams((int)ScrollBarNode.Height, (int)totalOffscreenHeight);

        if (visibilityChanged &&
            ParentAddon is not null)
        {
            if (NativeAddon.TryGetByPointer(ParentAddon, out var ownerAddon))
                ownerAddon.MarkNativeNodeListsDirty(false);
            else
                ParentAddon->UpdateCollisionNodeList(false);
        }
    }

    private float RowHeight(TreeRow row) =>
        row.IsGroup ?
            HEADER_HEIGHT :
            itemHeight;

    private readonly record struct TreeRow
    (
        bool             IsGroup,
        ReadOnlySeString Header,
        ReadOnlySeString Path,
        T?               Entry
    )
    {
        public static TreeRow ForGroup(ReadOnlySeString header, ReadOnlySeString path) =>
            new(true, header, path, default);

        public static TreeRow ForEntry(T entry) =>
            new(false, default, default, entry);
    }

    #region 常量

    private const uint  NO_RESULTS_TEXT_ID = 5494;
    private const float SCROLL_BAR_WIDTH   = 8;
    private const float HEADER_HEIGHT      = 28;

    #endregion
}
