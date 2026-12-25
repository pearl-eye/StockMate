namespace AddonToolkit.Enums;

/// <summary>
///     布局尺寸的度量单位。
/// </summary>
public enum LayoutLengthUnit
{
    /// <summary>
    ///     沿用节点自身当前尺寸或由内容决定。
    /// </summary>
    Auto = 0,

    /// <summary>
    ///     固定像素值。
    /// </summary>
    Fixed = 1,

    /// <summary>
    ///     按权重比例分配剩余可用空间。
    /// </summary>
    Weight = 2,

    /// <summary>
    ///     按父容器可用区域的比例计算尺寸。
    /// </summary>
    Percent = 3
}
