using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Classes;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.CosmicExploration;

/// <summary>宇宙探索（WKS）科幻界面风格，含金属外框、科幻按钮、下拉框、滚动条、分隔线与高对比文字色板。</summary>
public sealed class CosmicExplorationUIStyle : UIStyle
{
    /// <inheritdoc />
    public override bool UseThemeColor => false;

    public override WindowMetricsSpec WindowMetrics => METRICS;

    public override WindowChrome CreateWindowChrome() => new CosmicExplorationWindowChrome();

    public override Vector3 CircleIconAddColor => new(0.0f, -32.0f, 128.0f);

    public override DropDownStyleSpec DropDown => WKS_DROP_DOWN;

    public override ScrollBarStyleSpec ScrollBar => WKS_SCROLL_BAR;

    public override TextStyleSpec GetTextStyle(UITextRole role) =>
        role switch
        {
            UITextRole.Title         => WKS_TITLE_TEXT,
            UITextRole.Subtitle      => WKS_SUBTITLE_TEXT,
            UITextRole.Heading       => WKS_HEADING_TEXT,
            UITextRole.Body          => WKS_BODY_TEXT,
            UITextRole.Secondary     => WKS_SECONDARY_TEXT,
            UITextRole.Accent        => WKS_ACCENT_TEXT,
            UITextRole.Button        => WKS_BUTTON_TEXT,
            UITextRole.PrimaryButton => WKS_PRIMARY_BUTTON_TEXT,
            _                        => base.GetTextStyle(role)
        };

    public override ButtonStyleSpec GetButtonSpec(ButtonStyle style) =>
        style switch
        {
            ButtonStyle.ButtonB   => WKS_BUTTON_B,
            ButtonStyle.IconFrame => base.GetButtonSpec(ButtonStyle.IconFrame),
            ButtonStyle.ListItem  => base.GetButtonSpec(ButtonStyle.ListItem),
            _                     => WKS_BUTTON_A
        };

    public override SeparatorStyleSpec GetSeparatorSpec(SeparatorKind kind) =>
        kind switch
        {
            SeparatorKind.Header   => WKS_SEPARATOR_HEADER,
            SeparatorKind.Solid    => WKS_SEPARATOR_HEADER,
            SeparatorKind.Vertical => base.GetSeparatorSpec(SeparatorKind.Vertical),
            _                      => base.GetSeparatorSpec(kind)
        };

    public override NineGridSpec GetBackgroundSpec(BackgroundType type) =>
        type switch
        {
            BackgroundType.InsetFrame    => WKS_BACKGROUND_INSET,
            BackgroundType.HorizontalBar => WKS_BACKGROUND_HEADER_BAR,
            BackgroundType.GoldFrame     => WKS_BACKGROUND_CARD,
            BackgroundType.SolidPanel    => WKS_BACKGROUND_CARD,
            BackgroundType.SoftPanel     => WKS_BACKGROUND_CARD,
            BackgroundType.FlatPanel     => WKS_BACKGROUND_CARD,
            _                            => base.GetBackgroundSpec(type)
        };

    #region 常量

    private const string WINDOW_ULD       = "ui/uld/wksachievement.uld";
    private const uint   WINDOW_PART_LIST = 12;
    private const string MISSION_TEXTURE  = "ui/uld/WKSMission.tex";

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(28.0f, 26.0f, 28.0f, 28.0f),
        new Vector2(300.0f, 240.0f),
        46.0f,
        new Vector2(18.0f, 24.0f),
        70.0f,
        new Vector2(12.0f, 4.0f),
        14.0f,
        new Vector2(24.0f, 28.0f),
        new Vector2(56.0f, 30.0f),
        new Vector2(76.0f, 30.0f),
        29.0f,
        24.0f
    );

    private static readonly TextStyleSpec WKS_TITLE_TEXT = new
    (
        FontType.TrumpGothic,
        23,
        24,
        1,
        null,
        TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec WKS_SUBTITLE_TEXT = new
    (
        FontType.Axis,
        12,
        24,
        2,
        null,
        TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec WKS_HEADING_TEXT = new
    (
        FontType.Axis,
        14,
        22,
        1,
        49,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec WKS_BODY_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        1,
        7
    );

    private static readonly TextStyleSpec WKS_SECONDARY_TEXT = new
    (
        FontType.Axis,
        12,
        18,
        50,
        49,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec WKS_ACCENT_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        32,
        19,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec WKS_BUTTON_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        50,
        48,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec WKS_PRIMARY_BUTTON_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        50,
        28,
        TextFlags.Edge
    );

    private static readonly ButtonStyleSpec WKS_BUTTON_A = new
    (
        NineGridSpec.FromULD(WINDOW_ULD, WINDOW_PART_LIST, 3, new Vector4(0.0f, 0.0f, 20.0f, 20.0f)),
        new Vector2(100.0f, 28.0f),
        new Vector2(16.0f,  4.0f),
        new Vector2(16.0f,  5.0f),
        UITextRole.Button
    );

    private static readonly ButtonStyleSpec WKS_BUTTON_B = new
    (
        NineGridSpec.FromULD(WINDOW_ULD, WINDOW_PART_LIST, 3, new Vector4(0.0f, 0.0f, 20.0f, 20.0f)),
        new Vector2(100.0f, 34.0f),
        new Vector2(16.0f,  5.0f),
        new Vector2(16.0f,  5.0f),
        UITextRole.PrimaryButton
    );

    private static readonly DropDownStyleSpec WKS_DROP_DOWN = new
    (
        NineGridSpec.FromULD(WINDOW_ULD, WINDOW_PART_LIST, 18, new Vector4(0.0f, 0.0f, 16.0f, 16.0f)),
        TextureSlice.FromULD(WINDOW_ULD, WINDOW_PART_LIST, 19),
        NineGridSpec.Single("ui/uld/ListB.tex", Vector2.Zero, new Vector2(32.0f, 32.0f), new Vector4(10.0f, 12.0f, 10.0f, 10.0f)),
        24.0f,
        UITextRole.Button
    );

    private static readonly ScrollBarStyleSpec WKS_SCROLL_BAR = new
    (
        NineGridSpec.Single(MISSION_TEXTURE, new Vector2(212.0f, 0.0f), new Vector2(12.0f, 16.0f), new Vector4(7.0f, 7.0f, 0.0f, 0.0f)),
        12.0f,
        new TextureSlice(MISSION_TEXTURE, new Vector2(224.0f, 0.0f), new Vector2(20.0f, 20.0f)),
        new TextureSlice(MISSION_TEXTURE, new Vector2(224.0f, 0.0f), new Vector2(20.0f, 20.0f), flipV: true)
    );

    private static readonly SeparatorStyleSpec WKS_SEPARATOR_HEADER = SeparatorStyleSpec.FromNineGrid
    (
        NineGridSpec.FromULD(WINDOW_ULD, WINDOW_PART_LIST, 2, new Vector4(0.0f, 0.0f, 45.0f, 45.0f)),
        16.0f
    );

    private static readonly NineGridSpec WKS_BACKGROUND_INSET = NineGridSpec.FromULD
    (
        WINDOW_ULD,
        WINDOW_PART_LIST,
        1,
        new Vector4(16.0f)
    );

    private static readonly NineGridSpec WKS_BACKGROUND_CARD = NineGridSpec.FromULD
    (
        WINDOW_ULD,
        WINDOW_PART_LIST,
        0,
        new Vector4(16.0f)
    );

    private static readonly NineGridSpec WKS_BACKGROUND_HEADER_BAR = NineGridSpec.FromULD
    (
        WINDOW_ULD,
        WINDOW_PART_LIST,
        2,
        new Vector4(0.0f, 0.0f, 45.0f, 45.0f)
    );

    #endregion
}
