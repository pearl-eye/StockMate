namespace AddonToolkit.Enums;

/// <summary>
///     控制覆盖层节点在游戏原生界面状态变化时的自动隐藏策略。
/// </summary>
[Flags]
public enum OverlayVisibility : byte
{
    /// <summary>
    ///     仅遵循节点自身的可见性状态，不受原生界面隐藏状态影响。
    /// </summary>
    Always = 0,

    /// <summary>
    ///     当游戏隐藏名牌等原生界面（如过场动画、对话或集体动作）时自动隐藏。
    /// </summary>
    HideWithNativeUI = 1 << 0,

    /// <summary>
    ///     当玩家切换隐藏界面模式时自动隐藏。
    /// </summary>
    HideWithUIToggled = 1 << 1,

    /// <summary>
    ///     当界面布局编辑模式开启时自动隐藏。
    /// </summary>
    HideDuringHudEdit = 1 << 2,

    /// <summary>
    ///     当屏幕淡入淡出过渡期间自动隐藏。
    /// </summary>
    HideDuringFade = 1 << 3,

    /// <summary>
    ///     默认策略：随原生界面与隐藏界面模式同步隐藏。
    /// </summary>
    Default = HideWithNativeUI | HideWithUIToggled
}
