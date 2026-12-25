using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Classes;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles;

/// <summary>定义一套完整的界面风格规格（窗口度量、分层外框、文字角色与全部基础控件皮肤）。风格对象无状态且可跨窗口复用。</summary>
public abstract class UIStyle
{
    /// <summary>该风格下的 UIColor 行号是否随全局界面颜色主题切换；对应原生 ULD 的主题化资源标志。</summary>
    public virtual bool UseThemeColor => true;

    /// <summary>窗口外框内边距、最小尺寸、标题栏与按钮槽位度量。</summary>
    public abstract WindowMetricsSpec WindowMetrics { get; }

    /// <summary>创建窗口底层与顶层装饰外观，由 WindowNode 统一管理生命周期与尺寸联动。</summary>
    public abstract WindowChrome CreateWindowChrome();

    /// <summary>窗口关闭按钮规格。</summary>
    public virtual CloseButtonStyleSpec CloseButton => STANDARD_CLOSE_BUTTON;

    /// <summary>窗口设置按钮切片。</summary>
    public virtual TextureSlice ConfigButton => STANDARD_CONFIG_BUTTON;

    /// <summary>窗口帮助按钮切片。</summary>
    public virtual TextureSlice HelpButton => STANDARD_HELP_BUTTON;

    /// <summary>窗口标题栏辅助图标按钮（设置/帮助）常态叠加亮度（0~255）。</summary>
    public virtual Vector3 HeaderIconButtonAddColor => Vector3.Zero;

    /// <summary>圆形图标（CircleButtons.tex）常态叠加色（-255~255）。</summary>
    public virtual Vector3 CircleIconAddColor => Vector3.Zero;

    /// <summary>复选框皮肤规格。</summary>
    public virtual CheckBoxStyleSpec CheckBox => STANDARD_CHECKBOX;

    /// <summary>单选框与页签皮肤规格。</summary>
    public virtual RadioButtonStyleSpec RadioButton => STANDARD_RADIO_BUTTON;

    /// <summary>下拉框皮肤规格。</summary>
    public virtual DropDownStyleSpec DropDown => STANDARD_DROP_DOWN;

    /// <summary>文本输入框皮肤规格。</summary>
    public virtual TextInputStyleSpec TextInput => STANDARD_TEXT_INPUT;

    /// <summary>数值输入框皮肤规格。</summary>
    public virtual NumericInputStyleSpec NumericInput => STANDARD_NUMERIC_INPUT;

    /// <summary>滚动条皮肤规格。</summary>
    public virtual ScrollBarStyleSpec ScrollBar => STANDARD_SCROLL_BAR;

    /// <summary>列表项悬停与选中皮肤规格。</summary>
    public virtual ListItemStyleSpec ListItem => STANDARD_LIST_ITEM;

    /// <summary>可折叠标题栏皮肤规格。</summary>
    public virtual CollapsingHeaderStyleSpec CollapsingHeader => STANDARD_COLLAPSING_HEADER;

    /// <summary>水平滑动条皮肤规格。</summary>
    public virtual SliderStyleSpec Slider => STANDARD_SLIDER;

    /// <summary>列表分组标题条皮肤规格。</summary>
    public virtual ListGroupHeaderStyleSpec ListGroupHeader => STANDARD_LIST_GROUP_HEADER;

    /// <summary>通用进度条皮肤规格。</summary>
    public virtual ProgressBarStyleSpec ProgressBar => STANDARD_PROGRESS_BAR;

    /// <summary>旋转加载指示器皮肤规格。</summary>
    public virtual LoadingSpinnerStyleSpec LoadingSpinner => STANDARD_LOADING_SPINNER;

    /// <summary>步骤向导条目皮肤规格。</summary>
    public virtual StepProgressStyleSpec StepProgress => STANDARD_STEP_PROGRESS;

    /// <summary>图块网格选择器皮肤规格。</summary>
    public virtual TileSelectorStyleSpec TileSelector => STANDARD_TILE_SELECTOR;

    /// <summary>紧凑调色板网格皮肤规格。</summary>
    public virtual CompactColorGridStyleSpec CompactColorGrid => STANDARD_COMPACT_COLOR_GRID;

    /// <summary>按文字语义用途获取字体、字号、行距、配色与文字标记。</summary>
    public virtual TextStyleSpec GetTextStyle(UITextRole role) =>
        role switch
        {
            UITextRole.Title         => STANDARD_TITLE_TEXT,
            UITextRole.Subtitle      => STANDARD_SUBTITLE_TEXT,
            UITextRole.Heading       => STANDARD_HEADING_TEXT,
            UITextRole.Secondary     => STANDARD_SECONDARY_TEXT,
            UITextRole.Accent        => STANDARD_ACCENT_TEXT,
            UITextRole.Button        => STANDARD_BUTTON_TEXT,
            UITextRole.PrimaryButton => STANDARD_PRIMARY_BUTTON_TEXT,
            UITextRole.Input         => STANDARD_INPUT_TEXT,
            UITextRole.Placeholder   => STANDARD_PLACEHOLDER_TEXT,
            _                        => STANDARD_BODY_TEXT
        };

    /// <summary>按按钮变体获取对应皮肤规格。</summary>
    public virtual ButtonStyleSpec GetButtonSpec(ButtonStyle style) =>
        style switch
        {
            ButtonStyle.ButtonB   => STANDARD_BUTTON_B,
            ButtonStyle.IconFrame => STANDARD_BUTTON_ICON_FRAME,
            ButtonStyle.ListItem  => STANDARD_BUTTON_LIST_ITEM,
            _                     => STANDARD_BUTTON_A
        };

    /// <summary>按分隔线类型获取对应皮肤规格。</summary>
    public virtual SeparatorStyleSpec GetSeparatorSpec(SeparatorKind kind) =>
        kind switch
        {
            SeparatorKind.Dashed   => STANDARD_SEPARATOR_DASHED,
            SeparatorKind.Vertical => STANDARD_SEPARATOR_VERTICAL,
            _                      => STANDARD_SEPARATOR_SOLID
        };

    /// <summary>按预设背景类型获取对应九宫格规格，未覆写的类型统一使用背景部件纹理（BgParts.tex）。</summary>
    public virtual NineGridSpec GetBackgroundSpec(BackgroundType type)
    {
        var region = GetBackgroundRegion(type);

        return NineGridSpec.Single
        (
            BG_PARTS_TEXTURE,
            new Vector2(region.X, region.Y),
            new Vector2(region.Z, region.W),
            new Vector4(MathF.Min(region.Z, region.W) * 0.25f)
        );
    }

    #region 常量

    private const string CONFIG_ULD                   = "ui/uld/ConfigSystem.uld";
    private const string CONFIG_CHARACTER_ULD         = "ui/uld/ConfigCharacter.uld";
    private const string JOURNAL_ULD                  = "ui/uld/Journal.uld";
    private const string BG_PARTS_TEXTURE             = "ui/uld/BgParts.tex";
    private const string BUTTON_B_TEXTURE             = "ui/uld/ButtonB.tex";
    private const string LIST_ITEM_B_TEXTURE          = "ui/uld/ListItemB.tex";
    private const string DASHED_LINE_TEXTURE          = "ui/uld/Lines.tex";
    private const string SLIDER_FILL_TEXTURE          = "ui/uld/SliderGaugeHorizontalA.tex";
    private const string TITLE_PROGRESS_GAUGE_TEXTURE = "ui/uld/Title_ProgressGauge.tex";
    private const string TITLE_PROGRESS_ICON_TEXTURE  = "ui/uld/Title_ProgressIcon.tex";

    private static readonly TextStyleSpec STANDARD_TITLE_TEXT = new
    (
        FontType.Axis,
        14,
        14,
        2,
        7,
        TextFlags.AutoAdjustNodeSize
    );

    private static readonly TextStyleSpec STANDARD_SUBTITLE_TEXT = new
    (
        FontType.Axis,
        12,
        12,
        3,
        6
    );

    private static readonly TextStyleSpec STANDARD_HEADING_TEXT = new
    (
        FontType.Axis,
        14,
        24,
        2,
        7,
        UseThemeEmboss: true
    );

    private static readonly TextStyleSpec STANDARD_BODY_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        8,
        7,
        UseThemeEmboss: true
    );

    private static readonly TextStyleSpec STANDARD_SECONDARY_TEXT = new
    (
        FontType.Axis,
        12,
        18,
        3,
        7,
        UseThemeEmboss: true
    );

    private static readonly TextStyleSpec STANDARD_ACCENT_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        2,
        7,
        UseThemeEmboss: true
    );

    private static readonly TextStyleSpec STANDARD_BUTTON_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        50,
        7
    );

    private static readonly TextStyleSpec STANDARD_PRIMARY_BUTTON_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        50,
        54,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec STANDARD_INPUT_TEXT = new
    (
        FontType.Axis,
        12,
        14,
        1,
        7
    );

    private static readonly TextStyleSpec STANDARD_PLACEHOLDER_TEXT = new
    (
        FontType.Axis,
        12,
        14,
        3,
        7
    );

    private static readonly CloseButtonStyleSpec STANDARD_CLOSE_BUTTON = new
    (
        new Vector2(28.0f, 28.0f),
        TextureSlice.FromULD(CONFIG_ULD, 3, 0),
        Vector2.Zero
    );

    private static readonly TextureSlice STANDARD_CONFIG_BUTTON = TextureSlice.FromULD(CONFIG_ULD, 3, 2);

    private static readonly TextureSlice STANDARD_HELP_BUTTON = TextureSlice.FromULD(CONFIG_ULD, 3, 1);

    private static readonly ButtonStyleSpec STANDARD_BUTTON_A = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 9, 0, new Vector4(0.0f, 0.0f, 16.0f, 16.0f)),
        new Vector2(100.0f, 28.0f),
        new Vector2(16.0f,  4.0f),
        new Vector2(16.0f,  3.0f),
        UITextRole.Button
    );

    private static readonly ButtonStyleSpec STANDARD_BUTTON_B = new
    (
        NineGridSpec.Single(BUTTON_B_TEXTURE, Vector2.Zero, new Vector2(80.0f, 36.0f), new Vector4(0.0f, 0.0f, 20.0f, 20.0f)),
        new Vector2(100.0f, 36.0f),
        new Vector2(16.0f,  6.0f),
        new Vector2(16.0f,  6.0f),
        UITextRole.PrimaryButton
    );

    private static readonly ButtonStyleSpec STANDARD_BUTTON_ICON_FRAME = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 19, 8, new Vector4(8.0f)),
        new Vector2(40.0f, 40.0f),
        new Vector2(8.0f,  8.0f),
        new Vector2(8.0f,  8.0f),
        UITextRole.Button
    );

    private static readonly ButtonStyleSpec STANDARD_BUTTON_LIST_ITEM = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 10, 1, new Vector4(0.0f, 0.0f, 16.0f, 1.0f)),
        new Vector2(160.0f, 22.0f),
        new Vector2(10.0f,  1.0f),
        new Vector2(10.0f,  1.0f),
        UITextRole.Body
    );

    private static readonly CheckBoxStyleSpec STANDARD_CHECKBOX = new
    (
        TextureSlice.FromULD(CONFIG_ULD, 16, 0),
        TextureSlice.FromULD(CONFIG_ULD, 17, 0),
        16.0f,
        UITextRole.Body
    );

    private static readonly RadioButtonStyleSpec STANDARD_RADIO_BUTTON = new
    (
        TextureSlice.FromULD(CONFIG_ULD, 13, 0, WrapMode.Tile),
        TextureSlice.FromULD(CONFIG_ULD, 13, 1, WrapMode.Tile),
        NineGridSpec.FromULD(CONFIG_CHARACTER_ULD, 9, 0, new Vector4(0.0f, 0.0f, 16.0f, 16.0f)),
        NineGridSpec.FromULD(CONFIG_CHARACTER_ULD, 9, 1, new Vector4(0.0f, 0.0f, 16.0f, 16.0f)),
        new Vector2(88.0f, 26.0f),
        UITextRole.Body,
        UITextRole.Button
    );

    private static readonly DropDownStyleSpec STANDARD_DROP_DOWN = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 11, 0, new Vector4(0.0f, 0.0f, 16.0f, 16.0f)),
        TextureSlice.FromULD(CONFIG_ULD, 11, 1),
        NineGridSpec.FromULD(CONFIG_ULD, 12, 0, new Vector4(10.0f, 12.0f, 10.0f, 10.0f)),
        23.0f,
        UITextRole.Button
    );

    private static readonly TextInputStyleSpec STANDARD_TEXT_INPUT = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 15, 1, new Vector4(10.0f)),
        NineGridSpec.FromULD(CONFIG_ULD, 15, 0, new Vector4(10.0f)),
        TextureSlice.FromULD(CONFIG_ULD, 15, 3),
        NineGridSpec.FromULD(CONFIG_ULD, 15, 2, new Vector4(8.0f, 8.0f, 9.0f, 9.0f), 4),
        UITextRole.Input,
        UITextRole.Placeholder,
        67
    );

    private static readonly NumericInputStyleSpec STANDARD_NUMERIC_INPUT = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 14, 2, new Vector4(10.0f)),
        NineGridSpec.FromULD(CONFIG_ULD, 15, 0, new Vector4(10.0f)),
        TextureSlice.FromULD(CONFIG_ULD, 15, 3),
        TextureSlice.FromULD(CONFIG_ULD, 14, 1),
        TextureSlice.FromULD(CONFIG_ULD, 14, 0),
        UITextRole.Input,
        67
    );

    private static readonly ScrollBarStyleSpec STANDARD_SCROLL_BAR = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 6, 0, new Vector4(4.0f, 4.0f, 0.0f, 0.0f)),
        8.0f
    );

    private static readonly ListItemStyleSpec STANDARD_LIST_ITEM = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 10, 1, new Vector4(6.0f, 6.0f, 16.0f, 1.0f)),
        NineGridSpec.FromULD(CONFIG_ULD, 10, 0, new Vector4(6.0f, 6.0f, 16.0f, 1.0f)),
        22.0f,
        UITextRole.Body
    );

    private static readonly CollapsingHeaderStyleSpec STANDARD_COLLAPSING_HEADER = new
    (
        NineGridSpec.Single(LIST_ITEM_B_TEXTURE, new Vector2(0.0f, 24.0f), new Vector2(48.0f, 28.0f), new Vector4(10.0f, 12.0f, 12.0f, 12.0f)),
        new TextureSlice(LIST_ITEM_B_TEXTURE, new Vector2(24.0f,   0.0f), new Vector2(24.0f,  24.0f)),
        new TextureSlice(LIST_ITEM_B_TEXTURE, Vector2.Zero,               new Vector2(24.0f,  24.0f)),
        28.0f,
        UITextRole.Button
    );

    private static readonly SeparatorStyleSpec STANDARD_SEPARATOR_SOLID = SeparatorStyleSpec.FromNineGrid
    (
        NineGridSpec.FromULD(CONFIG_ULD, 5, 0, new Vector4(0.0f, 0.0f, 12.0f, 12.0f)),
        4.0f
    );

    private static readonly SeparatorStyleSpec STANDARD_SEPARATOR_DASHED = SeparatorStyleSpec.FromTile
    (
        new TextureSlice(DASHED_LINE_TEXTURE, new Vector2(0.0f, 7.0f), new Vector2(24.0f, 8.0f), WrapMode.Tile),
        8.0f
    );

    private static readonly SeparatorStyleSpec STANDARD_SEPARATOR_VERTICAL = SeparatorStyleSpec.FromNineGrid
    (
        NineGridSpec.FromULD(CONFIG_ULD, 5, 0, new Vector4(0.0f, 0.0f, 12.0f, 12.0f)),
        4.0f,
        true
    );

    private static readonly SliderStyleSpec STANDARD_SLIDER = new
    (
        NineGridSpec.FromULD(CONFIG_ULD, 18, 1, new Vector4(0.0f,                                                      0.0f, 8.0f, 8.0f)),
        NineGridSpec.Single(SLIDER_FILL_TEXTURE, new Vector2(16.0f, 8.0f), new Vector2(40.0f, 7.0f), new Vector4(0.0f, 0.0f, 8.0f, 8.0f)),
        TextureSlice.FromULD(CONFIG_ULD, 18, 0),
        new Vector2(16.0f, 16.0f),
        7.0f,
        4.0f
    );

    private static readonly ListGroupHeaderStyleSpec STANDARD_LIST_GROUP_HEADER = new
    (
        NineGridSpec.FromULD(JOURNAL_ULD, 18, 0, new Vector4(0.0f, 0.0f, 25.0f, 20.0f)),
        24.0f,
        new LayoutEdges(22.0f, 1.0f, 12.0f, 0.0f),
        UITextRole.Body
    );

    private static readonly ProgressBarStyleSpec STANDARD_PROGRESS_BAR = new
    (
        NineGridSpec.Single(TITLE_PROGRESS_GAUGE_TEXTURE, Vector2.Zero, new Vector2(18.0f, 18.0f), new Vector4(0.0f, 0.0f, 8.0f, 8.0f)),
        new TextureSlice(BG_PARTS_TEXTURE, new Vector2(77.0f,                              37.0f), new Vector2(64.0f, 12.0f)),
        20.0f,
        new Vector2(7.0f, 7.0f)
    );

    private static readonly LoadingSpinnerStyleSpec STANDARD_LOADING_SPINNER = new
    (
        TITLE_PROGRESS_ICON_TEXTURE,
        new Vector2(32.0f, 32.0f),
        8
    );

    private static readonly StepProgressStyleSpec STANDARD_STEP_PROGRESS = new
    (
        TextureSlice.FromULD(CONFIG_ULD, 13, 1),
        NineGridSpec.FromULD(CONFIG_ULD, 10, 0, new Vector4(6.0f, 6.0f, 16.0f, 1.0f)),
        28.0f,
        new Vector2(16.0f, 16.0f),
        UITextRole.Secondary,
        UITextRole.Accent
    );

    private static readonly TileSelectorStyleSpec STANDARD_TILE_SELECTOR = new
    (
        TextureSlice.FromULD(CONFIG_ULD, 19, 8),
        TextureSlice.FromULD(CONFIG_ULD, 19, 2),
        new Vector2(64.0f, 64.0f),
        6.0f
    );

    private static readonly CompactColorGridStyleSpec STANDARD_COMPACT_COLOR_GRID = new
    (
        new TextureSlice(BG_PARTS_TEXTURE, new Vector2(1.0f,  1.0f), new Vector2(32.0f, 32.0f)),
        new TextureSlice(BG_PARTS_TEXTURE, new Vector2(69.0f, 1.0f), new Vector2(36.0f, 36.0f)),
        new Vector2(20.0f, 16.0f),
        2.0f
    );

    #endregion

    // 这个是因为各个 .uld 定义的普遍不全，都会漏一两个，所以直接定义 UV。
    private static Vector4 GetBackgroundRegion
    (
        BackgroundType type
    ) =>
        type switch
        {
            BackgroundType.GoldFrame       => new Vector4(1.0f,   1.0f,  32.0f, 32.0f),
            BackgroundType.InsetFrame      => new Vector4(33.0f,  1.0f,  36.0f, 36.0f),
            BackgroundType.GoldOutline     => new Vector4(69.0f,  1.0f,  36.0f, 36.0f),
            BackgroundType.SplitPanel      => new Vector4(105.0f, 1.0f,  36.0f, 36.0f),
            BackgroundType.LightFrame      => new Vector4(141.0f, 1.0f,  36.0f, 36.0f),
            BackgroundType.SolidPanel      => new Vector4(1.0f,   33.0f, 32.0f, 32.0f),
            BackgroundType.SoftPanel       => new Vector4(33.0f,  37.0f, 28.0f, 28.0f),
            BackgroundType.SoftDot         => new Vector4(61.0f,  37.0f, 16.0f, 16.0f),
            BackgroundType.HorizontalBar   => new Vector4(77.0f,  37.0f, 64.0f, 12.0f),
            BackgroundType.LightDot        => new Vector4(141.0f, 37.0f, 16.0f, 16.0f),
            BackgroundType.CenterPanel     => new Vector4(85.0f,  49.0f, 32.0f, 32.0f),
            BackgroundType.CenterSoftPanel => new Vector4(117.0f, 49.0f, 24.0f, 24.0f),
            BackgroundType.FlatPanel       => new Vector4(1.0f,   65.0f, 32.0f, 32.0f),
            BackgroundType.SplitFlatPanel  => new Vector4(33.0f,  65.0f, 32.0f, 32.0f),
            _                              => new Vector4(65.0f,  65.0f, 20.0f, 32.0f)
        };
}
