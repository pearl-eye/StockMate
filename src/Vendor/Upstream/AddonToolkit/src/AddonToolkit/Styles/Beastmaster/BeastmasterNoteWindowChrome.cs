using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Classes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Styles.Beastmaster;

/// <summary>驯兽师图鉴（XBM Note）窗口外观（九张独立纹理九宫格、左侧书签饰件与状态时间轴）。</summary>
public sealed class BeastmasterNoteWindowChrome : WindowChrome
{
    private NineGridNode? background;
    private ImageNode?    bookmarkDecoration;

    /// <summary>控制左侧书签饰件是否显示。</summary>
    public bool ShowBookmark
    {
        get => bookmarkDecoration?.IsVisible ?? false;
        set => bookmarkDecoration?.IsVisible = value;
    }

    public override void AttachUnderlay(NodeBase window)
    {
        background = new NineGridNode
        {
            NineGrid = BACKGROUND_SPEC
        };
        background.AddTimeline(CreateStateTimeline());
        background.AttachNode(window);

        bookmarkDecoration = new ImageNode
        {
            TexturePath        = NOTE_PARTS_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(80.0f, 78.0f),
            Size               = new Vector2(80.0f, 76.0f),
            WrapMode           = WrapMode.Stretch
        };
        bookmarkDecoration.AddTimeline(CreateStateTimeline());
        bookmarkDecoration.AttachNode(window);
    }

    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (background is null ||
            bookmarkDecoration is null)
            return;

        var backgroundWidth  = MathF.Max(windowSize.X, MIN_NINE_GRID_WIDTH);
        var backgroundHeight = MathF.Max(windowSize.Y, MIN_NINE_GRID_HEIGHT);
        background.Size             = new Vector2(backgroundWidth, backgroundHeight);
        background.ScaleX           = windowSize.X / backgroundWidth;
        background.ScaleY           = windowSize.Y / backgroundHeight;
        bookmarkDecoration.Position = new Vector2(-16.0f, MathF.Max(40.0f, (windowSize.Y - bookmarkDecoration.Height) * 0.5f));
    }

    private static Timeline CreateStateTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private const float  MIN_NINE_GRID_WIDTH  = 290.0f;
    private const float  MIN_NINE_GRID_HEIGHT = 272.0f;
    private const string NOTE_PARTS_TEXTURE   = "ui/uld/XBMNoteParts.tex";

    private static readonly NineGridSpec BACKGROUND_SPEC = NineGridSpec.MultiPart
    (
        [
            new("ui/uld/XBMNoteWindowTL.tex", Vector2.Zero, new Vector2(144.0f, 136.0f)),
            new("ui/uld/XBMNoteWindowTM.tex", Vector2.Zero, new Vector2(40.0f,  136.0f)),
            new("ui/uld/XBMNoteWindowTR.tex", Vector2.Zero, new Vector2(145.0f, 136.0f)),
            new("ui/uld/XBMNoteWindowML.tex", new Vector2(0.0f,                 1.0f), new Vector2(144.0f, 38.0f)),
            new("ui/uld/XBMNoteWindowMM.tex", new Vector2(1.0f,                 1.0f), new Vector2(38.0f,  38.0f)),
            new("ui/uld/XBMNoteWindowMR.tex", new Vector2(0.0f,                 1.0f), new Vector2(145.0f, 38.0f)),
            new("ui/uld/XBMNoteWindowBL.tex", Vector2.Zero, new Vector2(144.0f, 135.0f)),
            new("ui/uld/XBMNoteWindowBM.tex", Vector2.Zero, new Vector2(40.0f,  135.0f)),
            new("ui/uld/XBMNoteWindowBR.tex", Vector2.Zero, new Vector2(145.0f, 135.0f))
        ],
        Vector4.Zero
    );

    #endregion
}
