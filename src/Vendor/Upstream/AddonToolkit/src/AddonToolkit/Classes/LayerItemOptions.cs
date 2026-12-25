using AddonToolkit.Interfaces;

namespace AddonToolkit.Classes;

/// <summary>
///     叠放布局中单个子节点的层序、内边距策略、自适应参与方式与项级布局参数。
/// </summary>
public readonly record struct LayerItemOptions
{
    /// <summary>
    ///     逻辑叠放层序，值越大越靠上渲染；相同时按在容器中的顺序排列。
    /// </summary>
    public int ZIndex { get; init; }

    /// <summary>
    ///     为真时以容器完整外框为参照区域，忽略容器的 <see cref="ILayoutNode.Padding" />。
    /// </summary>
    public bool IgnorePadding { get; init; }

    /// <summary>
    ///     为真时不参与容器的 <see cref="ILayoutNode.AutoSize" /> 尺寸测量，并在容器最终尺寸确定后按对齐与尺寸策略贴合。
    /// </summary>
    public bool ExcludeFromAutoSize { get; init; }

    /// <summary>
    ///     节点在层内的尺寸、边距、偏移与对齐参数。
    /// </summary>
    public LayoutItemOptions Item { get; init; }

    /// <summary>
    ///     默认配置（层序 0、遵守内边距、参与自适应测量）。
    /// </summary>
    public static LayerItemOptions Default => default;

    /// <summary>
    ///     贴合容器完整外框的覆盖层预设：忽略内边距、不参与自适应测量并拉伸铺满容器。
    /// </summary>
    public static LayerItemOptions Overlay { get; } = new()
    {
        IgnorePadding       = true,
        ExcludeFromAutoSize = true,
        Item                = LayoutItemOptions.Fill
    };

    /// <summary>
    ///     贴合容器内容区的覆盖层预设：遵守内边距、不参与自适应测量并拉伸铺满内容区。
    /// </summary>
    public static LayerItemOptions ContentOverlay { get; } = new()
    {
        ExcludeFromAutoSize = true,
        Item                = LayoutItemOptions.Fill
    };
}
