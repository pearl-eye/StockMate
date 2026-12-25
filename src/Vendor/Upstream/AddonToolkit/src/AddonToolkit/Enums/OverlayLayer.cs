using AddonToolkit.Overlay;

namespace AddonToolkit.Enums;

/// <summary>
///     指定 <see cref="OverlayNode" /> 挂载的目标覆盖层深度层级。
/// </summary>
public enum OverlayLayer
{
    /// <summary>
    ///     位于游戏世界之上、绝大多数界面之下的最底层覆盖层。
    /// </summary>
    Background,

    /// <summary>
    ///     位于名牌层级之上、常规界面之下的覆盖层。
    /// </summary>
    BehindUserInterface,

    /// <summary>
    ///     位于绝大多数常规窗口之上、部分系统弹窗与战斗文字之下的覆盖层。
    /// </summary>
    AboveUserInterface,

    /// <summary>
    ///     位于最顶层的覆盖层，请谨慎使用。
    /// </summary>
    Foreground
}

/// <summary>
///     提供 <see cref="OverlayLayer" /> 与原生深度层级之间的换算扩展。
/// </summary>
public static class OverlayLayerExtensions
{
    extension
    (
        OverlayLayer layer
    )
    {
        /// <summary>
        ///     获取该覆盖层对应的 1 起始深度层级编号。
        /// </summary>
        public int DepthLayer => layer switch
        {
            OverlayLayer.Background          => 1,
            OverlayLayer.BehindUserInterface => 3,
            OverlayLayer.AboveUserInterface  => 7,
            OverlayLayer.Foreground          => 13,
            _                                => 1
        };
    }

    /// <summary>
    ///     将 0 起始的原生深度层级转换为对应的 <see cref="OverlayLayer" />。
    /// </summary>
    /// <param name="layer">原生 <c>AtkUnitBase.DepthLayer</c>（0 起始）。</param>
    public static OverlayLayer GetOverlayLayer
    (
        this uint layer
    ) => (layer + 1) switch
    {
        1  => OverlayLayer.Background,
        3  => OverlayLayer.BehindUserInterface,
        7  => OverlayLayer.AboveUserInterface,
        13 => OverlayLayer.Foreground,
        _  => throw new ArgumentOutOfRangeException(nameof(layer), layer, $"未知的覆盖层深度层级：{layer}")
    };
}
