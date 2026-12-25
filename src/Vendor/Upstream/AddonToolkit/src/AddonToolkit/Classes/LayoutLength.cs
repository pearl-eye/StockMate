using AddonToolkit.Enums;

namespace AddonToolkit.Classes;

/// <summary>
///     描述布局中的长度规格，支持自动、固定像素、权重与百分比。
/// </summary>
public readonly record struct LayoutLength
(
    LayoutLengthUnit Unit,
    float            Value
)
{
    /// <summary>
    ///     自动尺寸，沿用节点自身当前尺寸或由内容决定。
    /// </summary>
    public static LayoutLength Auto => default;

    /// <summary>
    ///     权重为 1 的弹性尺寸。
    /// </summary>
    public static LayoutLength Star => Weight(1);

    /// <summary>
    ///     是否为自动尺寸。
    /// </summary>
    public bool IsAuto => Unit is LayoutLengthUnit.Auto;

    /// <summary>
    ///     是否为固定像素尺寸。
    /// </summary>
    public bool IsFixed => Unit is LayoutLengthUnit.Fixed;

    /// <summary>
    ///     是否为权重尺寸。
    /// </summary>
    public bool IsWeight => Unit is LayoutLengthUnit.Weight;

    /// <summary>
    ///     是否为百分比尺寸。
    /// </summary>
    public bool IsPercent => Unit is LayoutLengthUnit.Percent;

    /// <summary>
    ///     创建固定像素长度。
    /// </summary>
    public static LayoutLength Fixed(float pixels) =>
        new(LayoutLengthUnit.Fixed, MathF.Max(0, pixels));

    /// <summary>
    ///     创建按权重分配剩余空间的长度。
    /// </summary>
    public static LayoutLength Weight(float weight) =>
        new
        (
            LayoutLengthUnit.Weight,
            float.IsFinite(weight) ?
                MathF.Max(0, weight) :
                0
        );

    /// <summary>
    ///     创建按父容器可用区域比例计算的长度，例如 0.5 表示 50%。
    /// </summary>
    public static LayoutLength Percent(float ratio) =>
        new
        (
            LayoutLengthUnit.Percent,
            float.IsFinite(ratio) ?
                MathF.Max(0, ratio) :
                0
        );

    /// <summary>
    ///     将浮点数隐式转换为固定像素长度。
    /// </summary>
    public static implicit operator LayoutLength(float pixels) =>
        Fixed(pixels);

    /// <summary>
    ///     将整数隐式转换为固定像素长度。
    /// </summary>
    public static implicit operator LayoutLength(int pixels) =>
        Fixed(pixels);
}
