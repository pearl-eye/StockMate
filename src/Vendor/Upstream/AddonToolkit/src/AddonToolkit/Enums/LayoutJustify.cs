namespace AddonToolkit.Enums;

/// <summary>
///     线性布局中节点沿主轴的分布方式。
/// </summary>
public enum LayoutJustify
{
    /// <summary>
    ///     靠主轴起始边缘依次排列。
    /// </summary>
    Start,

    /// <summary>
    ///     沿主轴整体居中。
    /// </summary>
    Center,

    /// <summary>
    ///     靠主轴末尾边缘依次排列。
    /// </summary>
    End,

    /// <summary>
    ///     两端贴边，剩余空间平均分配在相邻节点之间。
    /// </summary>
    SpaceBetween,

    /// <summary>
    ///     剩余空间平均分配在每个节点两侧。
    /// </summary>
    SpaceAround,

    /// <summary>
    ///     节点之间与首尾边缘保持完全相等的剩余间距。
    /// </summary>
    SpaceEvenly
}
