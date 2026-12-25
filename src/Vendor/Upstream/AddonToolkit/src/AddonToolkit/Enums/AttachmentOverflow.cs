namespace AddonToolkit.Enums;

/// <summary>
///     附着界面越出屏幕时的处理策略。
/// </summary>
[Flags]
public enum AttachmentOverflow
{
    /// <summary>
    ///     不做处理，允许越出屏幕。
    /// </summary>
    None = 0,

    /// <summary>
    ///     越出时翻转到相反方向。
    /// </summary>
    Flip = 1 << 0,

    /// <summary>
    ///     越出时钳制到屏幕范围内。
    /// </summary>
    Clamp = 1 << 1,

    /// <summary>
    ///     先尝试翻转，仍越界时再进行钳制。
    /// </summary>
    FlipAndClamp = Flip | Clamp
}
