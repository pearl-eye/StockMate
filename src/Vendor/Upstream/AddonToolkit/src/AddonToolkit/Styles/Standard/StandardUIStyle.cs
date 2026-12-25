using System.Numerics;
using AddonToolkit.Styles.Specs;

namespace AddonToolkit.Styles.Standard;

/// <summary>游戏标准界面风格（随全局暗黑、明亮、经典、清蓝主题自动联动）。</summary>
public sealed class StandardUIStyle : UIStyle
{
    public override WindowMetricsSpec WindowMetrics => METRICS;

    public override WindowChrome CreateWindowChrome() => new StandardWindowChrome();

    #region 常量

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(4.0f, 4.0f, 4.0f, 12.0f),
        new Vector2(160.0f, 96.0f),
        38.0f,
        Vector2.Zero,
        36.0f,
        new Vector2(12.0f, 7.0f),
        17.0f,
        new Vector2(5.0f,  6.0f),
        new Vector2(31.0f, 8.0f),
        new Vector2(45.0f, 8.0f),
        33.0f,
        10.0f
    );

    #endregion
}
