using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.OccultCrescent;

/// <summary>新月岛（MKD）界面风格，自定义深蓝星空外框、分隔线与面板，交互控件自动沿用标准皮肤并联动全局主题。</summary>
public sealed class OccultCrescentUIStyle : UIStyle
{
    /// <inheritdoc />
    public override bool UseThemeColor => false;

    public override WindowMetricsSpec WindowMetrics => METRICS;

    public override Vector3 HeaderIconButtonAddColor => new(140.0f);

    public override Vector3 CircleIconAddColor => new(-32.0f, -8.0f, 32.0f);

    public override WindowChrome CreateWindowChrome() => new OccultCrescentWindowChrome();

    public override TextStyleSpec GetTextStyle(UITextRole role) =>
        role switch
        {
            UITextRole.Title     => MKD_TITLE_TEXT,
            UITextRole.Subtitle  => MKD_SUBTITLE_TEXT,
            UITextRole.Heading   => MKD_HEADING_TEXT,
            UITextRole.Body      => MKD_BODY_TEXT,
            UITextRole.Secondary => MKD_SECONDARY_TEXT,
            UITextRole.Accent    => MKD_ACCENT_TEXT,
            _                    => base.GetTextStyle(role)
        };

    public override SeparatorStyleSpec GetSeparatorSpec(SeparatorKind kind) =>
        kind switch
        {
            SeparatorKind.Header or SeparatorKind.Solid => MKD_SEPARATOR,
            _                                           => base.GetSeparatorSpec(kind)
        };

    public override NineGridSpec GetBackgroundSpec(BackgroundType type) =>
        type switch
        {
            BackgroundType.HorizontalBar => MKD_BACKGROUND_HEADER_BAR,
            BackgroundType.GoldFrame     => MKD_BACKGROUND_CARD,
            BackgroundType.SolidPanel    => MKD_BACKGROUND_PANEL,
            BackgroundType.SoftPanel     => MKD_BACKGROUND_PANEL,
            BackgroundType.FlatPanel     => MKD_BACKGROUND_PANEL,
            _                            => base.GetBackgroundSpec(type)
        };

    #region 常量

    private const string WINDOW_TEXTURE = "ui/uld/MKDWindow.tex";

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(12.0f, 8.0f, 12.0f, 16.0f),
        new Vector2(240.0f, 200.0f),
        40.0f,
        Vector2.Zero,
        40.0f,
        new Vector2(16.0f, 10.0f),
        20.0f,
        new Vector2(10.0f, 9.0f),
        new Vector2(42.0f, 15.0f),
        new Vector2(62.0f, 15.0f),
        38.0f,
        6.0f
    );

    private static readonly TextStyleSpec MKD_TITLE_TEXT = new
    (
        FontType.TrumpGothic,
        23,
        24,
        50,
        54,
        TextFlags.Edge | TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec MKD_SUBTITLE_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        50,
        54,
        TextFlags.Edge | TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec MKD_HEADING_TEXT = new
    (
        FontType.Axis,
        14,
        22,
        50,
        54,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec MKD_BODY_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        50,
        54,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec MKD_SECONDARY_TEXT = new
    (
        FontType.Axis,
        12,
        18,
        50,
        54,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec MKD_ACCENT_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        22,
        54,
        TextFlags.Edge
    );

    private static readonly SeparatorStyleSpec MKD_SEPARATOR = SeparatorStyleSpec.FromNineGrid
    (
        NineGridSpec.Single(WINDOW_TEXTURE, new Vector2(61.0f, 55.0f), new Vector2(49.0f, 6.0f), new Vector4(0.0f, 0.0f, 20.0f, 20.0f)),
        6.0f
    );

    private static readonly NineGridSpec MKD_BACKGROUND_PANEL = NineGridSpec.Single
    (
        WINDOW_TEXTURE,
        new Vector2(62.0f, 1.0f),
        new Vector2(46.0f, 52.0f),
        new Vector4(16.0f)
    );

    private static readonly NineGridSpec MKD_BACKGROUND_CARD = NineGridSpec.Single
    (
        WINDOW_TEXTURE,
        new Vector2(1.0f,  0.0f),
        new Vector2(60.0f, 70.0f),
        new Vector4(20.0f)
    );

    private static readonly NineGridSpec MKD_BACKGROUND_HEADER_BAR = NineGridSpec.Single
    (
        WINDOW_TEXTURE,
        new Vector2(110.0f, 0.0f),
        new Vector2(9.0f,   41.0f),
        new Vector4(0.0f, 0.0f, 3.0f, 3.0f)
    );

    #endregion
}
