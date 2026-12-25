using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;

namespace AddonToolkit.Interfaces;

/// <summary>
///     定义现代布局容器的通用能力。
/// </summary>
public interface ILayoutNode : ILayoutUpdatable
{
    /// <summary>
    ///     获取当前布局容器管理的所有子节点只读视图。
    /// </summary>
    IReadOnlyList<NodeBase> Nodes { get; }

    /// <summary>
    ///     获取或设置容器四向内边距。
    /// </summary>
    LayoutEdges Padding { get; set; }

    /// <summary>
    ///     获取或设置是否裁剪超出容器范围的子节点内容。
    /// </summary>
    bool ClipContents { get; set; }

    /// <summary>
    ///     获取或设置容器按内容自动调整自身尺寸的方向。
    /// </summary>
    LayoutAutoSize AutoSize { get; set; }

    /// <summary>
    ///     获取或设置贴合容器外框且位于所有内容子节点之下的背景节点，不受 <see cref="Padding" /> 影响。
    /// </summary>
    NodeBase? BackgroundNode { get; set; }

    /// <summary>
    ///     获取或设置背景节点相对容器外框的四向边距，支持负值向外扩展。
    /// </summary>
    LayoutEdges BackgroundMargin { get; set; }

    /// <summary>
    ///     获取或设置随当前界面风格自动联动的预设背景类型。
    /// </summary>
    BackgroundType? Background { get; set; }

    /// <summary>
    ///     应用预设九宫格背景；若当前背景已是九宫格节点则原地更新，否则新建并绑定。
    /// </summary>
    NineGridNode SetBackground(BackgroundType type = BackgroundType.GoldFrame);

    /// <summary>
    ///     将当前背景节点从容器中分离但不释放，返回被分离的节点。
    /// </summary>
    NodeBase? DetachBackground();

    /// <summary>
    ///     通过对象初始化器批量添加初始子节点。
    /// </summary>
    ICollection<NodeBase> InitialNodes { set; }

    /// <summary>
    ///     按指定类型筛选当前容器中的子节点。
    /// </summary>
    IEnumerable<T> GetNodes<T>() where T : NodeBase;

    /// <summary>
    ///     挂起布局重算直至返回句柄释放，用于批量更新防抖。
    /// </summary>
    LayoutSuspendScope SuspendLayout();

    /// <summary>
    ///     添加一个子节点及其布局参数。
    /// </summary>
    void AddNode(NodeBase? node, LayoutItemOptions options = default);

    /// <summary>
    ///     批量添加多个子节点。
    /// </summary>
    void AddNodes(IEnumerable<NodeBase> nodes);

    /// <summary>
    ///     在指定索引处插入一个子节点及其布局参数。
    /// </summary>
    void InsertNode(int index, NodeBase? node, LayoutItemOptions options = default);

    /// <summary>
    ///     替换指定子节点的布局参数并触发布局更新。
    /// </summary>
    void SetItemOptions(NodeBase node, LayoutItemOptions options);

    /// <summary>
    ///     基于当前配置更新指定子节点的布局参数。
    /// </summary>
    void UpdateItemOptions(NodeBase node, Func<LayoutItemOptions, LayoutItemOptions> updater);

    /// <summary>
    ///     获取指定子节点的布局参数。
    /// </summary>
    LayoutItemOptions GetItemOptions(NodeBase node);

    /// <summary>
    ///     将指定子节点从容器中分离但不释放它，便于迁移至其他容器。
    /// </summary>
    bool DetachChild(NodeBase node);

    /// <summary>
    ///     移除并释放指定子节点。
    /// </summary>
    void RemoveNode(NodeBase node);

    /// <summary>
    ///     批量移除并释放多个子节点。
    /// </summary>
    void RemoveNodes(IEnumerable<NodeBase> nodes);

    /// <summary>
    ///     移除并释放所有子节点。
    /// </summary>
    void Clear();

    /// <summary>
    ///     按比较器对子节点重新排序并重算布局。
    /// </summary>
    void ReorderNodes(Comparison<NodeBase> comparison);

    /// <summary>
    ///     将指定索引处的子节点移动到目标索引位置并重算布局。
    /// </summary>
    void MoveNode(int fromIndex, int toIndex);
}
