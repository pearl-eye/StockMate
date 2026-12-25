using System.Numerics;
using AddonToolkit.Styles.Specs;

namespace AddonToolkit.Styles.Lobby;

/// <summary>登录大厅（CharaMake / CharaSelect）常规弹窗界面风格。</summary>
public sealed class LobbyUIStyle : LobbyUIStyleBase
{
    /// <inheritdoc />
    public override WindowMetricsSpec WindowMetrics => METRICS;

    /// <inheritdoc />
    public override WindowChrome CreateWindowChrome() => new LobbyWindowChrome();

    #region 常量

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(16.0f, 14.0f, 16.0f, 16.0f),
        new Vector2(240.0f, 140.0f),
        38.0f,
        new Vector2(12.0f, 8.0f),
        38.0f,
        new Vector2(11.0f, 7.0f),
        12.0f,
        new Vector2(28.0f, 7.0f),
        new Vector2(52.0f, 7.0f),
        new Vector2(76.0f, 7.0f),
        34.0f,
        32.0f
    );

    #endregion
}
