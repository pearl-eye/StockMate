namespace AddonToolkit.Classes;

/// <summary>
///     网格布局中单个子节点的定位、跨度与项级布局参数。
/// </summary>
public readonly record struct GridItemOptions
{
    /// <summary>
    ///     指定所在列索引；为空时按添加顺序自动分配空闲单元格。
    /// </summary>
    public int? Column { get; init; }

    /// <summary>
    ///     指定所在行索引；为空时按添加顺序自动分配空闲单元格。
    /// </summary>
    public int? Row { get; init; }

    /// <summary>
    ///     跨越的列数，小于等于 1 时视为 1。
    /// </summary>
    public int ColumnSpan { get; init; }

    /// <summary>
    ///     跨越的行数，小于等于 1 时视为 1。
    /// </summary>
    public int RowSpan { get; init; }

    /// <summary>
    ///     单元格内部的尺寸、边距、偏移与对齐参数。
    /// </summary>
    public LayoutItemOptions Item { get; init; }

    /// <summary>
    ///     获取规范化后的跨列数（至少为 1）。
    /// </summary>
    public int EffectiveColumnSpan => Math.Max(1, ColumnSpan);

    /// <summary>
    ///     获取规范化后的跨行数（至少为 1）。
    /// </summary>
    public int EffectiveRowSpan => Math.Max(1, RowSpan);

    /// <summary>
    ///     默认配置（自动填位，单格）。
    /// </summary>
    public static GridItemOptions Default => default;
}
