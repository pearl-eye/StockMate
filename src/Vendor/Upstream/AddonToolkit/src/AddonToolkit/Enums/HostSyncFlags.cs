namespace AddonToolkit.Enums;

/// <summary>
///     附着界面需要与宿主界面保持一致的属性。
/// </summary>
[Flags]
public enum HostSyncFlags
{
    /// <summary>
    ///     不同步任何属性。
    /// </summary>
    None = 0,

    /// <summary>
    ///     同步位置。
    /// </summary>
    Position = 1 << 0,

    /// <summary>
    ///     同步缩放。
    /// </summary>
    Scale = 1 << 1,

    /// <summary>
    ///     同步透明度。
    /// </summary>
    Alpha = 1 << 2,

    /// <summary>
    ///     同步深度层级。
    /// </summary>
    DepthLayer = 1 << 3,

    /// <summary>
    ///     同步可见性。
    /// </summary>
    Visibility = 1 << 4,

    /// <summary>
    ///     同步界面标志与显示模式忽略状态。
    /// </summary>
    UIFlags = 1 << 5,

    /// <summary>
    ///     同步全部属性。
    /// </summary>
    All = Position | Scale | Alpha | DepthLayer | Visibility | UIFlags
}
