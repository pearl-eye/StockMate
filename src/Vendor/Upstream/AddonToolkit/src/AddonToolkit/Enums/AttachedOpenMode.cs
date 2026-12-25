namespace AddonToolkit.Enums;

/// <summary>
///     附着界面的开启时机。
/// </summary>
public enum AttachedOpenMode
{
    /// <summary>
    ///     宿主可见且满足开启条件时自动开启，条件不满足时自动关闭。
    /// </summary>
    Auto,

    /// <summary>
    ///     仅由调用方通过开启或关闭方法控制。
    /// </summary>
    Manual
}
