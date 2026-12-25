namespace AddonToolkit.Classes;

/// <summary>
///     描述左、上、右、下四个方向的边距，允许正值与负值。
/// </summary>
public readonly record struct LayoutEdges
(
    float Left,
    float Top,
    float Right,
    float Bottom
)
{
    /// <summary>
    ///     四向均为零的边距。
    /// </summary>
    public static LayoutEdges Zero => default;

    /// <summary>
    ///     左右边距之和。
    /// </summary>
    public float HorizontalTotal => Left + Right;

    /// <summary>
    ///     上下边距之和。
    /// </summary>
    public float VerticalTotal => Top + Bottom;

    /// <summary>
    ///     构造四向相同的边距。
    /// </summary>
    public static LayoutEdges All(float value) =>
        new(value, value, value, value);

    /// <summary>
    ///     构造水平与垂直对称的边距。
    /// </summary>
    public static LayoutEdges Symmetric(float horizontal, float vertical) =>
        new(horizontal, vertical, horizontal, vertical);

    /// <summary>
    ///     仅设置水平方向边距。
    /// </summary>
    public static LayoutEdges Horizontal(float left, float right = 0) =>
        new(left, 0, right, 0);

    /// <summary>
    ///     仅设置垂直方向边距。
    /// </summary>
    public static LayoutEdges Vertical(float top, float bottom = 0) =>
        new(0, top, 0, bottom);

    /// <summary>
    ///     仅设置左侧边距。
    /// </summary>
    public static LayoutEdges FromLeft(float left) =>
        new(left, 0, 0, 0);

    /// <summary>
    ///     仅设置顶部边距。
    /// </summary>
    public static LayoutEdges FromTop(float top) =>
        new(0, top, 0, 0);

    /// <summary>
    ///     仅设置右侧边距。
    /// </summary>
    public static LayoutEdges FromRight(float right) =>
        new(0, 0, right, 0);

    /// <summary>
    ///     仅设置底部边距。
    /// </summary>
    public static LayoutEdges FromBottom(float bottom) =>
        new(0, 0, 0, bottom);

    /// <summary>
    ///     将单个数值隐式转换为四向等距边距。
    /// </summary>
    public static implicit operator LayoutEdges(float value) =>
        All(value);
}
