using System.Numerics;
using AddonToolkit.Styles.Specs;

namespace AddonToolkit.Styles.Lobby;

/// <summary>登录大厅无边框渐隐侧栏/浮层界面风格。</summary>
public sealed class LobbyOverlayUIStyle : LobbyUIStyleBase
{
    /// <inheritdoc />
    public override WindowMetricsSpec WindowMetrics => METRICS;

    /// <inheritdoc />
    public override WindowChrome CreateWindowChrome() => new LobbyOverlayWindowChrome();

    #region 常量

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(12.0f, 10.0f, 12.0f, 12.0f),
        new Vector2(200.0f, 120.0f),
        34.0f,
        new Vector2(10.0f, 6.0f),
        34.0f,
        new Vector2(10.0f, 6.0f),
        10.0f,
        new Vector2(26.0f, 6.0f),
        new Vector2(50.0f, 6.0f),
        new Vector2(74.0f, 6.0f),
        30.0f,
        24.0f
    );

    #endregion
}
