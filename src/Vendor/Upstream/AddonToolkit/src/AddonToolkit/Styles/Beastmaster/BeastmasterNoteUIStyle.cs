using System.Numerics;
using AddonToolkit.Styles.Specs;

namespace AddonToolkit.Styles.Beastmaster;

/// <summary>驯兽师图鉴（XBM Note）界面风格。</summary>
public sealed class BeastmasterNoteUIStyle : BeastmasterUIStyleBase
{
    public override WindowMetricsSpec WindowMetrics => METRICS;

    public override WindowChrome CreateWindowChrome() => new BeastmasterNoteWindowChrome();

    #region 常量

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(30.0f, 24.0f, 30.0f, 28.0f),
        new Vector2(300.0f, 272.0f),
        38.0f,
        new Vector2(0.0f, 20.0f),
        58.0f,
        new Vector2(32.0f, 7.0f),
        17.0f,
        new Vector2(26.0f, 30.0f),
        new Vector2(56.0f, 28.0f),
        new Vector2(76.0f, 28.0f),
        33.0f,
        30.0f
    );

    #endregion
}
