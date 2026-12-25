using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.Lobby;

/// <summary>登录大厅（CharaMake / CharaSelect）蓝光界面风格基类，提供天蓝发光文字色板与全套大厅控件皮肤。</summary>
public abstract class LobbyUIStyleBase : UIStyle
{
    /// <inheritdoc />
    public override bool UseThemeColor => false;

    /// <inheritdoc />
    public override CloseButtonStyleSpec CloseButton => LOBBY_CLOSE_BUTTON;

    /// <inheritdoc />
    public override TextureSlice ConfigButton => LOBBY_CONFIG_BUTTON;

    /// <inheritdoc />
    public override TextureSlice HelpButton => LOBBY_HELP_BUTTON;

    /// <inheritdoc />
    public override Vector3 CircleIconAddColor => new(-32.0f, 16.0f, 128.0f);

    /// <inheritdoc />
    public override CheckBoxStyleSpec CheckBox => LOBBY_CHECKBOX;

    /// <inheritdoc />
    public override RadioButtonStyleSpec RadioButton => LOBBY_RADIO_BUTTON;

    /// <inheritdoc />
    public override DropDownStyleSpec DropDown => LOBBY_DROP_DOWN;

    /// <inheritdoc />
    public override ScrollBarStyleSpec ScrollBar => LOBBY_SCROLL_BAR;

    /// <inheritdoc />
    public override ListItemStyleSpec ListItem => LOBBY_LIST_ITEM;

    /// <inheritdoc />
    public override CollapsingHeaderStyleSpec CollapsingHeader => LOBBY_COLLAPSING_HEADER;

    /// <inheritdoc />
    public override SliderStyleSpec Slider => LOBBY_SLIDER;

    /// <inheritdoc />
    public override ListGroupHeaderStyleSpec ListGroupHeader => LOBBY_LIST_GROUP_HEADER;

    /// <inheritdoc />
    public override StepProgressStyleSpec StepProgress => LOBBY_STEP_PROGRESS;

    /// <inheritdoc />
    public override TileSelectorStyleSpec TileSelector => LOBBY_TILE_SELECTOR;

    /// <inheritdoc />
    public override CompactColorGridStyleSpec CompactColorGrid => LOBBY_COMPACT_COLOR_GRID;

    /// <inheritdoc />
    public override TextStyleSpec GetTextStyle(UITextRole role) =>
        role switch
        {
            UITextRole.Title         => LOBBY_TITLE_TEXT,
            UITextRole.Subtitle      => LOBBY_SUBTITLE_TEXT,
            UITextRole.Heading       => LOBBY_HEADING_TEXT,
            UITextRole.Body          => LOBBY_BODY_TEXT,
            UITextRole.Secondary     => LOBBY_SECONDARY_TEXT,
            UITextRole.Accent        => LOBBY_ACCENT_TEXT,
            UITextRole.Button        => LOBBY_BUTTON_TEXT,
            UITextRole.PrimaryButton => LOBBY_PRIMARY_BUTTON_TEXT,
            _                        => base.GetTextStyle(role)
        };

    /// <inheritdoc />
    public override ButtonStyleSpec GetButtonSpec(ButtonStyle style) =>
        style switch
        {
            ButtonStyle.ButtonB   => LOBBY_BUTTON_B,
            ButtonStyle.IconFrame => LOBBY_BUTTON_ICON_FRAME,
            ButtonStyle.ListItem  => LOBBY_BUTTON_LIST_ITEM,
            _                     => LOBBY_BUTTON_A
        };

    /// <inheritdoc />
    public override SeparatorStyleSpec GetSeparatorSpec(SeparatorKind kind) =>
        kind switch
        {
            SeparatorKind.Solid  => LOBBY_SEPARATOR_SOLID,
            SeparatorKind.Header => LOBBY_SEPARATOR_SOLID,
            SeparatorKind.Dashed => LOBBY_SEPARATOR_DASHED,
            _                    => base.GetSeparatorSpec(kind)
        };

    /// <inheritdoc />
    public override NineGridSpec GetBackgroundSpec(BackgroundType type) =>
        type switch
        {
            BackgroundType.GoldFrame     => LOBBY_BACKGROUND_GOLD_FRAME,
            BackgroundType.GoldOutline   => LOBBY_BACKGROUND_GOLD_FRAME,
            BackgroundType.InsetFrame    => LOBBY_BACKGROUND_INSET_FRAME,
            BackgroundType.HorizontalBar => LOBBY_BACKGROUND_HORIZONTAL_BAR,
            BackgroundType.SolidPanel    => LOBBY_BACKGROUND_SOLID_PANEL,
            BackgroundType.SoftPanel     => LOBBY_BACKGROUND_SOLID_PANEL,
            BackgroundType.FlatPanel     => LOBBY_BACKGROUND_SOLID_PANEL,
            BackgroundType.LightFrame    => LOBBY_BACKGROUND_LIGHT_FRAME,
            BackgroundType.SplitPanel    => LOBBY_BACKGROUND_LIGHT_FRAME,
            _                            => base.GetBackgroundSpec(type)
        };

    #region 常量

    private const string WINDOW_E_TEXTURE     = "ui/uld/WindowE.tex";
    private const string BUTTON_E_TEXTURE     = "ui/uld/ButtonE.tex";
    private const string CHARA_MAKE_TEXTURE   = "ui/uld/CharaMake.tex";
    private const string CHARA_SELECT_TEXTURE = "ui/uld/CharaSelect.tex";
    private const string SCROLL_BAR_C_TEXTURE = "ui/uld/ScrollBarC.tex";
    private const string SLIDER_C_TEXTURE     = "ui/uld/SliderGaugeHorizontalC.tex";
    private const string LIST_ITEM_TEXTURE    = "ui/uld/CharaSelect_ListItem.tex";
    private const string SEPARATOR_TEXTURE    = "ui/uld/CharaSelect_Separator.tex";
    private const string BG_LINE_TEXTURE      = "ui/uld/CharaMakeBgLine.tex";
    private const string LIST_ITEM_B_TEXTURE  = "ui/uld/ListItemB.tex";

    private static readonly TextStyleSpec LOBBY_TITLE_TEXT = new
    (
        FontType.TrumpGothic,
        23,
        24,
        1,
        37,
        TextFlags.Glare | TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec LOBBY_SUBTITLE_TEXT = new
    (
        FontType.MiedingerMed,
        12,
        18,
        1,
        37,
        TextFlags.Edge | TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec LOBBY_HEADING_TEXT = new
    (
        FontType.MiedingerMed,
        14,
        20,
        1,
        37,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec LOBBY_BODY_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        1,
        37,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec LOBBY_SECONDARY_TEXT = new
    (
        FontType.Axis,
        12,
        18,
        35,
        7
    );

    private static readonly TextStyleSpec LOBBY_ACCENT_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        1,
        23,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec LOBBY_BUTTON_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        1,
        37,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec LOBBY_PRIMARY_BUTTON_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        1,
        37,
        TextFlags.Edge
    );

    private static readonly CloseButtonStyleSpec LOBBY_CLOSE_BUTTON = new
    (
        new Vector2(24.0f, 24.0f),
        new TextureSlice(WINDOW_E_TEXTURE, new Vector2(28.0f, 0.0f), new Vector2(24.0f, 24.0f)),
        Vector2.Zero
    );

    private static readonly TextureSlice LOBBY_CONFIG_BUTTON = new
    (
        WINDOW_E_TEXTURE,
        new Vector2(76.0f, 0.0f),
        new Vector2(24.0f, 24.0f)
    );

    private static readonly TextureSlice LOBBY_HELP_BUTTON = new
    (
        WINDOW_E_TEXTURE,
        new Vector2(52.0f, 0.0f),
        new Vector2(24.0f, 24.0f)
    );

    private static readonly ButtonStyleSpec LOBBY_BUTTON_A = new
    (
        NineGridSpec.Single(BUTTON_E_TEXTURE, Vector2.Zero, new Vector2(112.0f, 40.0f), new Vector4(0.0f, 0.0f, 20.0f, 20.0f)),
        new Vector2(112.0f, 32.0f),
        new Vector2(20.0f,  4.0f),
        new Vector2(20.0f,  4.0f),
        UITextRole.Button,
        NineGridSpec.Single(BUTTON_E_TEXTURE, new Vector2(0.0f, 40.0f), new Vector2(112.0f, 40.0f), new Vector4(0.0f, 0.0f, 20.0f, 20.0f))
    );

    private static readonly ButtonStyleSpec LOBBY_BUTTON_B = new
    (
        NineGridSpec.Single(BUTTON_E_TEXTURE, Vector2.Zero, new Vector2(112.0f, 40.0f), new Vector4(0.0f, 0.0f, 20.0f, 20.0f)),
        new Vector2(120.0f, 40.0f),
        new Vector2(20.0f,  6.0f),
        new Vector2(20.0f,  6.0f),
        UITextRole.PrimaryButton,
        NineGridSpec.Single(BUTTON_E_TEXTURE, new Vector2(0.0f, 40.0f), new Vector2(112.0f, 40.0f), new Vector4(0.0f, 0.0f, 20.0f, 20.0f))
    );

    private static readonly ButtonStyleSpec LOBBY_BUTTON_ICON_FRAME = new
    (
        NineGridSpec.Single(CHARA_MAKE_TEXTURE, new Vector2(0.0f, 160.0f), new Vector2(112.0f, 112.0f), new Vector4(16.0f)),
        new Vector2(48.0f, 48.0f),
        new Vector2(8.0f,  8.0f),
        new Vector2(8.0f,  8.0f),
        UITextRole.Button
    );

    private static readonly ButtonStyleSpec LOBBY_BUTTON_LIST_ITEM = new
    (
        NineGridSpec.Single(CHARA_SELECT_TEXTURE, new Vector2(0.0f, 56.0f), new Vector2(436.0f, 32.0f), new Vector4(0.0f, 0.0f, 24.0f, 24.0f)),
        new Vector2(200.0f, 32.0f),
        new Vector2(16.0f,  4.0f),
        new Vector2(16.0f,  4.0f),
        UITextRole.Body
    );

    private static readonly CheckBoxStyleSpec LOBBY_CHECKBOX = new
    (
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(452.0f, 162.0f), new Vector2(24.0f, 24.0f)),
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(452.0f, 190.0f), new Vector2(24.0f, 24.0f)),
        24.0f,
        UITextRole.Body
    );

    private static readonly RadioButtonStyleSpec LOBBY_RADIO_BUTTON = new
    (
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(416.0f,    0.0f),  new Vector2(32.0f,   28.0f)),
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(416.0f,    28.0f), new Vector2(32.0f,   28.0f)),
        NineGridSpec.Single(CHARA_MAKE_TEXTURE, new Vector2(320.0f, 196.0f), new Vector2(48.0f,  36.0f), new Vector4(16.0f, 16.0f, 20.0f, 20.0f)),
        NineGridSpec.Single(CHARA_MAKE_TEXTURE, new Vector2(320.0f, 232.0f), new Vector2(116.0f, 36.0f), new Vector4(0.0f,  0.0f,  40.0f, 40.0f)),
        new Vector2(108.0f, 32.0f),
        UITextRole.Body,
        UITextRole.Button,
        new Vector2(24.0f, 21.0f)
    );

    private static readonly DropDownStyleSpec LOBBY_DROP_DOWN = new
    (
        NineGridSpec.Single(CHARA_MAKE_TEXTURE, new Vector2(320.0f, 112.0f), new Vector2(60.0f,  48.0f), new Vector4(22.0f, 22.0f, 28.0f, 28.0f)),
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(412.0f,    196.0f), new Vector2(32.0f,  36.0f)),
        NineGridSpec.Single(CHARA_MAKE_TEXTURE, new Vector2(0.0f,   274.0f), new Vector2(400.0f, 12.0f), new Vector4(2.0f, 2.0f, 40.0f, 40.0f)),
        32.0f,
        UITextRole.Button
    );

    private static readonly ScrollBarStyleSpec LOBBY_SCROLL_BAR = new
    (
        NineGridSpec.Single(SCROLL_BAR_C_TEXTURE, new Vector2(36.0f, 0.0f), new Vector2(20.0f, 28.0f), new Vector4(12.0f, 12.0f, 0.0f, 0.0f)),
        20.0f,
        new TextureSlice(SCROLL_BAR_C_TEXTURE, Vector2.Zero, new Vector2(36.0f, 28.0f)),
        new TextureSlice(SCROLL_BAR_C_TEXTURE, Vector2.Zero, new Vector2(36.0f, 28.0f), flipV: true)
    );

    private static readonly ListItemStyleSpec LOBBY_LIST_ITEM = new
    (
        NineGridSpec.Single(LIST_ITEM_TEXTURE, new Vector2(0.0f, 22.0f), new Vector2(64.0f, 22.0f), new Vector4(0.0f, 0.0f, 16.0f, 1.0f)),
        NineGridSpec.Single(LIST_ITEM_TEXTURE, Vector2.Zero,             new Vector2(64.0f, 22.0f), new Vector4(0.0f, 0.0f, 16.0f, 1.0f)),
        22.0f,
        UITextRole.Body
    );

    private static readonly CollapsingHeaderStyleSpec LOBBY_COLLAPSING_HEADER = new
    (
        NineGridSpec.Single(SEPARATOR_TEXTURE, Vector2.Zero, new Vector2(128.0f, 24.0f), new Vector4(0.0f, 0.0f, 25.0f, 20.0f)),
        new TextureSlice(LIST_ITEM_B_TEXTURE, new Vector2(24.0f,                 0.0f), new Vector2(24.0f, 24.0f)),
        new TextureSlice(LIST_ITEM_B_TEXTURE, Vector2.Zero,                             new Vector2(24.0f, 24.0f)),
        26.0f,
        UITextRole.Heading
    );

    private static readonly SliderStyleSpec LOBBY_SLIDER = new
    (
        NineGridSpec.Single(SLIDER_C_TEXTURE, Vector2.Zero, new Vector2(24.0f, 32.0f), new Vector4(14.0f,                            14.0f, 0.0f, 0.0f)),
        NineGridSpec.Single(SLIDER_C_TEXTURE, new Vector2(24.0f,               0.0f),  new Vector2(24.0f, 32.0f), new Vector4(14.0f, 14.0f, 0.0f, 0.0f)),
        new TextureSlice(SLIDER_C_TEXTURE, new Vector2(48.0f,                  0.0f), new Vector2(24.0f,  24.0f)),
        new Vector2(24.0f, 24.0f),
        16.0f,
        0.0f
    );

    private static readonly ListGroupHeaderStyleSpec LOBBY_LIST_GROUP_HEADER = new
    (
        NineGridSpec.Single(SEPARATOR_TEXTURE, Vector2.Zero, new Vector2(128.0f, 24.0f), new Vector4(0.0f, 0.0f, 25.0f, 20.0f)),
        24.0f,
        new LayoutEdges(22.0f, 1.0f, 12.0f, 0.0f),
        UITextRole.Heading
    );

    private static readonly StepProgressStyleSpec LOBBY_STEP_PROGRESS = new
    (
        new TextureSlice(CHARA_SELECT_TEXTURE, new Vector2(364.0f,  88.0f), new Vector2(24.0f,  24.0f)),
        NineGridSpec.Single(CHARA_SELECT_TEXTURE, new Vector2(0.0f, 56.0f), new Vector2(436.0f, 32.0f), new Vector4(0.0f, 0.0f, 24.0f, 24.0f)),
        32.0f,
        new Vector2(24.0f, 24.0f),
        UITextRole.Secondary,
        UITextRole.Heading
    );

    private static readonly TileSelectorStyleSpec LOBBY_TILE_SELECTOR = new
    (
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(0.0f,   160.0f), new Vector2(112.0f, 112.0f)),
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(112.0f, 160.0f), new Vector2(112.0f, 112.0f)),
        new Vector2(72.0f, 72.0f),
        6.0f
    );

    private static readonly CompactColorGridStyleSpec LOBBY_COMPACT_COLOR_GRID = new
    (
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(408.0f, 180.0f), new Vector2(20.0f, 16.0f)),
        new TextureSlice(CHARA_MAKE_TEXTURE, new Vector2(428.0f, 180.0f), new Vector2(20.0f, 16.0f)),
        new Vector2(20.0f, 16.0f),
        2.0f
    );

    private static readonly SeparatorStyleSpec LOBBY_SEPARATOR_SOLID = SeparatorStyleSpec.FromNineGrid
    (
        NineGridSpec.Single(CHARA_SELECT_TEXTURE, new Vector2(388.0f, 88.0f), new Vector2(16.0f, 16.0f), new Vector4(0.0f, 0.0f, 10.0f, 1.0f)),
        16.0f
    );

    private static readonly SeparatorStyleSpec LOBBY_SEPARATOR_DASHED = SeparatorStyleSpec.FromTile
    (
        new TextureSlice(BG_LINE_TEXTURE, new Vector2(1.0f, 0.0f), new Vector2(198.0f, 4.0f)),
        4.0f
    );

    private static readonly NineGridSpec LOBBY_BACKGROUND_GOLD_FRAME = NineGridSpec.Single
    (
        CHARA_MAKE_TEXTURE,
        new Vector2(320.0f, 112.0f),
        new Vector2(60.0f,  48.0f),
        new Vector4(22.0f, 22.0f, 28.0f, 28.0f)
    );

    private static readonly NineGridSpec LOBBY_BACKGROUND_INSET_FRAME = NineGridSpec.Single
    (
        CHARA_MAKE_TEXTURE,
        new Vector2(376.0f, 0.0f),
        new Vector2(24.0f,  24.0f),
        new Vector4(8.0f)
    );

    private static readonly NineGridSpec LOBBY_BACKGROUND_HORIZONTAL_BAR = NineGridSpec.Single
    (
        CHARA_SELECT_TEXTURE,
        new Vector2(0.0f,   1.0f),
        new Vector2(464.0f, 55.0f),
        new Vector4(12.0f, 12.0f, 24.0f, 24.0f)
    );

    private static readonly NineGridSpec LOBBY_BACKGROUND_SOLID_PANEL = NineGridSpec.Single
    (
        CHARA_MAKE_TEXTURE,
        new Vector2(320.0f, 160.0f),
        new Vector2(60.0f,  36.0f),
        new Vector4(12.0f, 12.0f, 20.0f, 20.0f)
    );

    private static readonly NineGridSpec LOBBY_BACKGROUND_LIGHT_FRAME = NineGridSpec.Single
    (
        CHARA_MAKE_TEXTURE,
        new Vector2(320.0f, 196.0f),
        new Vector2(48.0f,  36.0f),
        new Vector4(16.0f, 16.0f, 20.0f, 20.0f)
    );

    #endregion
}
