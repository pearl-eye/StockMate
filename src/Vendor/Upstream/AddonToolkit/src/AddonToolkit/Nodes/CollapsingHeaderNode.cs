using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Interfaces;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>
///     包含可折叠标题栏与垂直内容区的复合容器控件。
/// </summary>
public class CollapsingHeaderNode : ResNode, ILayoutUpdatable
{
    private readonly FlexLayoutNode contentLayout;
    private readonly FlexLayoutNode rootLayout;

    /// <summary>
    ///     创建可折叠标题容器。
    /// </summary>
    public CollapsingHeaderNode()
    {
        HeaderNode = new ToggleableHeaderNode
        {
            OnCollapse   = HandleCollapse,
            OnUncollapse = HandleUncollapse
        };

        contentLayout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Vertical,
            AutoSize    = LayoutAutoSize.Height
        };

        rootLayout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Vertical,
            CrossAlign  = LayoutAlignment.Stretch,
            AutoSize    = LayoutAutoSize.Height
        };

        rootLayout.AddNode(HeaderNode);
        rootLayout.AddNode(contentLayout);
        rootLayout.OnSizeUpdated = SyncSizeFromRoot;
        rootLayout.AttachNode(this);

        Height = HeaderNode.Height;
    }

    /// <summary>
    ///     获取内容区中的子节点只读集合。
    /// </summary>
    public IReadOnlyList<NodeBase> Nodes => contentLayout.Nodes;

    /// <summary>
    ///     获取标题栏节点，可用于设置图标、附加文本或自定义布局属性。
    /// </summary>
    public ToggleableHeaderNode HeaderNode { get; }

    /// <summary>
    ///     获取或设置是否处于折叠状态。
    /// </summary>
    public bool IsCollapsed
    {
        get => HeaderNode.IsCollapsed;
        set => HeaderNode.SetCollapsed(value, false);
    }

    /// <summary>
    ///     获取或设置是否拉伸内容区子节点宽度以贴合容器宽度。
    /// </summary>
    public bool FitWidth
    {
        get => contentLayout.CrossAlign is LayoutAlignment.Stretch;
        set => contentLayout.CrossAlign = value ?
                                              LayoutAlignment.Stretch :
                                              LayoutAlignment.Start;
    }

    /// <summary>
    ///     获取或设置内容区相邻节点之间的垂直间距。
    /// </summary>
    public float ItemSpacing
    {
        get => contentLayout.ItemSpacing;
        set => contentLayout.ItemSpacing = value;
    }

    /// <summary>
    ///     获取或设置内容区内边距。
    /// </summary>
    public LayoutEdges ContentPadding
    {
        get => contentLayout.Padding;
        set => contentLayout.Padding = value;
    }

    /// <summary>
    ///     获取或设置标题栏显示文本。
    /// </summary>
    public ReadOnlySeString String
    {
        get => HeaderNode.String;
        set => HeaderNode.String = value;
    }

    /// <summary>
    ///     通过对象初始化器批量添加内容区节点。
    /// </summary>
    public ICollection<NodeBase> InitialNodes
    {
        set => contentLayout.AddNodes(value);
    }

    /// <summary>
    ///     收缩标题栏。
    /// </summary>
    /// <param name="playSoundEffect">是否播放折叠音效。</param>
    public void Collapse(bool playSoundEffect = true) =>
        HeaderNode.Collapse(playSoundEffect);

    /// <summary>
    ///     展开标题栏。
    /// </summary>
    /// <param name="playSoundEffect">是否播放展开音效。</param>
    public void Uncollapse(bool playSoundEffect = true) =>
        HeaderNode.Uncollapse(playSoundEffect);

    /// <summary>
    ///     切换折叠状态。
    /// </summary>
    /// <param name="playSoundEffect">是否播放切换音效。</param>
    public void Toggle(bool playSoundEffect = true) =>
        HeaderNode.Toggle(playSoundEffect);

    /// <summary>
    ///     设置折叠状态，并同步内容区可见性。
    /// </summary>
    /// <param name="isCollapsed">目标折叠状态。</param>
    /// <param name="playSoundEffect">是否播放切换音效。</param>
    public void SetCollapsed(bool isCollapsed, bool playSoundEffect = true) =>
        HeaderNode.SetCollapsed(isCollapsed, playSoundEffect);

    /// <summary>
    ///     静默同步折叠状态，不播放音效也不触发任何回调。
    /// </summary>
    /// <param name="isCollapsed">目标折叠状态。</param>
    public void SetCollapsedSilently(bool isCollapsed) =>
        HeaderNode.SetCollapsedSilently(isCollapsed);

    /// <summary>
    ///     折叠时执行的回调。
    /// </summary>
    public Action? OnCollapse { get; set; }

    /// <summary>
    ///     展开时执行的回调。
    /// </summary>
    public Action? OnUncollapse { get; set; }

    /// <summary>
    ///     折叠或展开切换后执行的回调，参数指示内容区是否可见。
    /// </summary>
    public Action<bool>? OnToggle { get; set; }

    /// <summary>
    ///     按指定类型筛选内容区中的子节点。
    /// </summary>
    public IEnumerable<T> GetNodes<T>() where T : NodeBase =>
        contentLayout.GetNodes<T>();

    /// <summary>
    ///     向内容区添加子节点。
    /// </summary>
    public void AddNode(NodeBase? node, LayoutItemOptions options = default) =>
        contentLayout.AddNode(node, options);

    /// <summary>
    ///     向内容区批量添加子节点。
    /// </summary>
    public void AddNodes(IEnumerable<NodeBase> nodes) =>
        contentLayout.AddNodes(nodes);

    /// <summary>
    ///     向内容区添加空白占位节点。
    /// </summary>
    public ResNode AddSpacer(float size = 0) =>
        contentLayout.AddSpacer(size);

    /// <summary>
    ///     移除并释放内容区中的指定子节点。
    /// </summary>
    public void RemoveNode(NodeBase node) =>
        contentLayout.RemoveNode(node);

    /// <summary>
    ///     清空并释放内容区中的所有子节点。
    /// </summary>
    public void Clear() =>
        contentLayout.Clear();

    /// <inheritdoc />
    public void RecalculateLayout()
    {
        rootLayout.Width = Width;
        rootLayout.RecalculateLayout();
        SyncSizeFromRoot();
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        if (!rootLayout.Width.Equals(Width))
            rootLayout.Width = Width;
    }

    private void SyncSizeFromRoot()
    {
        var targetHeight = MathF.Max(HeaderNode.Height, rootLayout.Height);

        if (!Height.Equals(targetHeight))
            Height = targetHeight;
    }

    private void HandleCollapse()
    {
        contentLayout.IsVisible = false;
        RecalculateLayout();

        OnCollapse?.Invoke();
        OnToggle?.Invoke(false);
    }

    private void HandleUncollapse()
    {
        contentLayout.IsVisible = true;
        RecalculateLayout();

        OnUncollapse?.Invoke();
        OnToggle?.Invoke(true);
    }
}
