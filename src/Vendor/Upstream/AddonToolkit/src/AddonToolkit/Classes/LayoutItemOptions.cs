using System.Numerics;
using AddonToolkit.Enums;

namespace AddonToolkit.Classes;

/// <summary>
///     布局容器内单个子节点的排布参数。
/// </summary>
public readonly record struct LayoutItemOptions
{
    /// <summary>
    ///     节点在水平方向的尺寸策略。
    /// </summary>
    public LayoutLength Width { get; init; }

    /// <summary>
    ///     节点在垂直方向的尺寸策略。
    /// </summary>
    public LayoutLength Height { get; init; }

    /// <summary>
    ///     节点四向占用型外边距，支持正值与负值。
    /// </summary>
    public LayoutEdges Margin { get; init; }

    /// <summary>
    ///     节点最终坐标的纯视觉偏移，不影响尺寸与占位。
    /// </summary>
    public Vector2 Offset { get; init; }

    /// <summary>
    ///     覆盖容器默认水平对齐方式。
    /// </summary>
    public LayoutAlignment? HorizontalAlign { get; init; }

    /// <summary>
    ///     覆盖容器默认垂直对齐方式。
    /// </summary>
    public LayoutAlignment? VerticalAlign { get; init; }

    /// <summary>
    ///     最小宽度限制。
    /// </summary>
    public float MinWidth { get; init; }

    /// <summary>
    ///     最大宽度限制；为空表示不限制。
    /// </summary>
    public float? MaxWidth { get; init; }

    /// <summary>
    ///     最小高度限制。
    /// </summary>
    public float MinHeight { get; init; }

    /// <summary>
    ///     最大高度限制；为空表示不限制。
    /// </summary>
    public float? MaxHeight { get; init; }

    /// <summary>
    ///     为真时节点仍由容器管理生命周期，但跳过自动布局排布。
    /// </summary>
    public bool IgnoreLayout { get; init; }

    /// <summary>
    ///     为真时节点不可见仍保留布局占位，防止周围元素跳动。
    /// </summary>
    public bool KeepSpaceWhenHidden { get; init; }

    /// <summary>
    ///     默认配置。
    /// </summary>
    public static LayoutItemOptions Default => default;

    /// <summary>
    ///     同时以权重 1 填充宽高方向。
    /// </summary>
    public static LayoutItemOptions Fill { get; } = new()
    {
        Width  = LayoutLength.Star,
        Height = LayoutLength.Star
    };

    /// <summary>
    ///     以权重 1 填充宽度方向。
    /// </summary>
    public static LayoutItemOptions FillWidth { get; } = new()
    {
        Width = LayoutLength.Star
    };

    /// <summary>
    ///     以权重 1 填充高度方向。
    /// </summary>
    public static LayoutItemOptions FillHeight { get; } = new()
    {
        Height = LayoutLength.Star
    };

    /// <summary>
    ///     使用最小与最大宽度约束钳制给定宽度。
    /// </summary>
    public float ClampWidth(float width)
    {
        var result = MathF.Max(MinWidth, width);

        if (MaxWidth is { } maxWidth)
            result = MathF.Min(result, MathF.Max(MinWidth, maxWidth));

        return MathF.Max(0, result);
    }

    /// <summary>
    ///     使用最小与最大高度约束钳制给定高度。
    /// </summary>
    public float ClampHeight(float height)
    {
        var result = MathF.Max(MinHeight, height);

        if (MaxHeight is { } maxHeight)
            result = MathF.Min(result, MathF.Max(MinHeight, maxHeight));

        return MathF.Max(0, result);
    }
}
