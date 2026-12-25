namespace AddonToolkit.Enums;

/// <summary>
///     手柄导航到达界面边缘时的回绕方式。
/// </summary>
[Flags]
public enum NavigationWrapMode
{
    /// <summary>
    ///     到达边缘时停住。
    /// </summary>
    None = 0,

    /// <summary>
    ///     水平方向到达边缘时回绕到同行对端。
    /// </summary>
    Horizontal = 1 << 0,

    /// <summary>
    ///     垂直方向到达边缘时回绕到同列对端。
    /// </summary>
    Vertical = 1 << 1,

    /// <summary>
    ///     水平与垂直方向均回绕。
    /// </summary>
    Both = Horizontal | Vertical
}
