using System.Numerics;
using AddonToolkit.Styles.Specs;

namespace AddonToolkit.Styles.Beastmaster;

/// <summary>驯兽师商店（XBM Shop）界面风格。</summary>
public sealed class BeastmasterShopUIStyle : BeastmasterUIStyleBase
{
    public override WindowMetricsSpec WindowMetrics => METRICS;

    public override WindowChrome CreateWindowChrome() => new BeastmasterShopWindowChrome();

    #region 常量

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(28.0f, 24.0f, 28.0f, 24.0f),
        new Vector2(280.0f, 240.0f),
        42.0f,
        Vector2.Zero,
        58.0f,
        new Vector2(28.0f, 14.0f),
        24.0f,
        new Vector2(24.0f, 18.0f),
        new Vector2(54.0f, 20.0f),
        new Vector2(74.0f, 20.0f),
        40.0f,
        24.0f
    );

    #endregion
}
