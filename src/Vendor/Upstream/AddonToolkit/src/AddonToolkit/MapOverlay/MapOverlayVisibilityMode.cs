namespace AddonToolkit.MapOverlay;

/// <summary>
///     地图覆盖层或覆盖节点联动大地图原生显示开关的可见性策略。
/// </summary>
[Flags]
public enum MapOverlayVisibilityMode
{
    /// <summary>
    ///     仅受图层与节点自身的 <see cref="MapOverlayNode.IsVisible" /> 控制。
    /// </summary>
    Always = 0,

    /// <summary>
    ///     跟随大地图“显示地图标记”复选框的勾选状态。
    /// </summary>
    FollowMapMarkers = 1 << 0,

    /// <summary>
    ///     跟随大地图“显示地图文字”复选框的勾选状态。
    /// </summary>
    FollowMapText = 1 << 1,

    /// <summary>
    ///     按住 Ctrl 键时自动隐藏。
    /// </summary>
    HideOnControlKey = 1 << 2
}
