using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.BlueMage;

/// <summary>青魔法书（Aoz）界面风格，提供蓝边典籍外框、圆形饰框关闭按钮与典籍面板，其余交互控件沿用标准皮肤。</summary>
public sealed class BlueMageUIStyle : UIStyle
{
    /// <inheritdoc />
    public override bool UseThemeColor => false;

    public override WindowMetricsSpec WindowMetrics => METRICS;

    public override WindowChrome CreateWindowChrome() => new BlueMageWindowChrome();

    public override CloseButtonStyleSpec CloseButton => AOZ_CLOSE_BUTTON;

    public override TextStyleSpec GetTextStyle(UITextRole role) =>
        role switch
        {
            UITextRole.Title    => AOZ_TITLE_TEXT,
            UITextRole.Subtitle => AOZ_SUBTITLE_TEXT,
            _                   => base.GetTextStyle(role)
        };

    public override NineGridSpec GetBackgroundSpec(BackgroundType type) =>
        type switch
        {
            BackgroundType.InsetFrame    => AOZ_BACKGROUND_INSET,
            BackgroundType.HorizontalBar => AOZ_BACKGROUND_HEADER_BAR,
            BackgroundType.LightFrame    => AOZ_BACKGROUND_HIGHLIGHT,
            BackgroundType.GoldOutline   => AOZ_BACKGROUND_HIGHLIGHT,
            BackgroundType.GoldFrame     => AOZ_BACKGROUND_CARD,
            BackgroundType.SolidPanel    => AOZ_BACKGROUND_CARD,
            BackgroundType.SoftPanel     => AOZ_BACKGROUND_CARD,
            BackgroundType.FlatPanel     => AOZ_BACKGROUND_CARD,
            _                            => base.GetBackgroundSpec(type)
        };

    #region 常量

    private const string NOTEBOOK_ULD          = "ui/uld/AozNoteBook.uld";
    private const uint   NOTEBOOK_PART_LIST    = 7;
    private const string WINDOW_BUTTON_TEXTURE = "ui/uld/WindowA_Button.tex";

    private static readonly WindowMetricsSpec METRICS = new
    (
        new Vector4(36.0f, 28.0f, 36.0f, 28.0f),
        new Vector2(280.0f, 220.0f),
        36.0f,
        new Vector2(0.0f, 16.0f),
        52.0f,
        new Vector2(44.0f, 8.0f),
        16.0f,
        new Vector2(24.0f, 14.0f),
        new Vector2(68.0f, 20.0f),
        new Vector2(88.0f, 20.0f),
        34.0f,
        36.0f
    );

    private static readonly TextStyleSpec AOZ_TITLE_TEXT = new
    (
        FontType.TrumpGothic,
        23,
        24,
        2,
        7,
        TextFlags.Ellipsis,
        true
    );

    private static readonly TextStyleSpec AOZ_SUBTITLE_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        8,
        7,
        TextFlags.Ellipsis,
        true
    );

    private static readonly CloseButtonStyleSpec AOZ_CLOSE_BUTTON = new
    (
        new Vector2(40.0f, 40.0f),
        new TextureSlice(WINDOW_BUTTON_TEXTURE, Vector2.Zero, new Vector2(28.0f, 28.0f)),
        new Vector2(6.0f, 5.0f),
        TextureSlice.FromULD(NOTEBOOK_ULD, 10, 0),
        new Vector2(6.0f,  5.0f),
        new Vector2(28.0f, 28.0f)
    );

    private static readonly NineGridSpec AOZ_BACKGROUND_CARD = NineGridSpec.FromULD
    (
        NOTEBOOK_ULD,
        NOTEBOOK_PART_LIST,
        0,
        new Vector4(9.0f)
    );

    private static readonly NineGridSpec AOZ_BACKGROUND_INSET = NineGridSpec.FromULD
    (
        NOTEBOOK_ULD,
        NOTEBOOK_PART_LIST,
        1,
        new Vector4(14.0f)
    );

    private static readonly NineGridSpec AOZ_BACKGROUND_HIGHLIGHT = NineGridSpec.FromULD
    (
        NOTEBOOK_ULD,
        NOTEBOOK_PART_LIST,
        6,
        new Vector4(18.0f)
    );

    private static readonly NineGridSpec AOZ_BACKGROUND_HEADER_BAR = NineGridSpec.FromULD
    (
        NOTEBOOK_ULD,
        NOTEBOOK_PART_LIST,
        8,
        new Vector4(6.0f)
    );

    #endregion
}
