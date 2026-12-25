namespace AddonToolkit.Enums;

/// <summary>
///     滚动条的显示策略。
/// </summary>
public enum ScrollBarVisibility
{
    /// <summary>
    ///     内容超出可视区域时自动显示，否则隐藏。
    /// </summary>
    Auto,

    /// <summary>
    ///     始终显示滚动条。
    /// </summary>
    Always,

    /// <summary>
    ///     始终隐藏滚动条，仅保留滚轮与代码滚动。
    /// </summary>
    Hidden
}
