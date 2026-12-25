namespace AddonToolkit.Enums;

/// <summary>
///     布局容器按内容自动调整自身尺寸的方向。
/// </summary>
[Flags]
public enum LayoutAutoSize
{
    /// <summary>
    ///     不自动调整尺寸。
    /// </summary>
    None = 0,

    /// <summary>
    ///     按内容自动调整宽度。
    /// </summary>
    Width = 1 << 0,

    /// <summary>
    ///     按内容自动调整高度。
    /// </summary>
    Height = 1 << 1,

    /// <summary>
    ///     按内容同时自动调整宽度与高度。
    /// </summary>
    Both = Width | Height
}
