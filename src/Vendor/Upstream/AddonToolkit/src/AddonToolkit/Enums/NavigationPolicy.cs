namespace AddonToolkit.Enums;

/// <summary>
///     节点参与所属界面自动手柄导航的策略。
/// </summary>
public enum NavigationPolicy
{
    /// <summary>
    ///     由所属界面的导航求解器自动分配索引并计算方向连线。
    /// </summary>
    Auto,

    /// <summary>
    ///     排除出自动导航，遍历时连同子树一并跳过。
    /// </summary>
    Excluded,

    /// <summary>
    ///     保留外部手动设置的导航索引与方向连线，求解器不覆写其值，分配索引时避让其已占用的索引。
    /// </summary>
    Manual
}
