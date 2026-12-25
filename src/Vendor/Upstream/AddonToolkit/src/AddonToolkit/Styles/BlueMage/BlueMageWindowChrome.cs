using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Classes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Styles.BlueMage;

/// <summary>青魔法书（Aoz）窗口外观（蓝边羊皮纸四贴图九宫格、书页底纹水印与状态时间轴）。</summary>
public sealed class BlueMageWindowChrome : WindowChrome
{
    private NineGridNode? background;
    private ImageNode?    watermark;

    /// <summary>控制魔法书底纹水印是否显示。</summary>
    public bool ShowWatermark
    {
        get => watermark?.IsVisible ?? false;
        set => watermark?.IsVisible = value;
    }

    public override void AttachUnderlay(NodeBase window)
    {
        background = new NineGridNode
        {
            NineGrid = BACKGROUND_SPEC
        };
        background.AddTimeline(CreateStateTimeline());
        background.AttachNode(window);

        watermark = new ImageNode
        {
            Size     = new Vector2(288.0f, 256.0f),
            WrapMode = WrapMode.Stretch,
            Alpha    = 38.0f / 255.0f
        };
        watermark.TryLoadULDPart(NOTEBOOK_ULD, NOTEBOOK_PART_LIST, 0);
        watermark.AddTimeline(CreateWatermarkTimeline());
        watermark.AttachNode(window);
    }

    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (background is null ||
            watermark is null)
            return;

        var backgroundHeight = MathF.Max(windowSize.Y, MIN_NINE_GRID_HEIGHT);
        background.Size = windowSize with
        {
            Y = backgroundHeight
        };
        background.ScaleY = windowSize.Y / backgroundHeight;
        watermark.Position = new Vector2
        (
            MathF.Max(28.0f, (windowSize.X - watermark.Width)  * 0.5f),
            MathF.Max(48.0f, (windowSize.Y - watermark.Height) * 0.5f)
        );
    }

    private static Timeline CreateStateTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(60.0f))
            .Build();

    private static Timeline CreateWatermarkTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  alpha: 38, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, alpha: 48, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, alpha: 24, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private const float  MIN_NINE_GRID_HEIGHT = 200.0f;
    private const string NOTEBOOK_ULD         = "ui/uld/AozNoteBook.uld";
    private const uint   NOTEBOOK_PART_LIST   = 9;

    private static readonly NineGridSpec BACKGROUND_SPEC = NineGridSpec.FourTextureGrid
    (
        "ui/uld/AozNoteBookBg_Corner.tex",
        "ui/uld/AozNoteBookBg_H.tex",
        "ui/uld/AozNoteBookBg_V.tex",
        "ui/uld/AozNoteBookBg_HV.tex",
        new Vector2(100.0f, 100.0f),
        new Vector2(100.0f, 100.0f),
        new Vector2(12.0f,  100.0f),
        new Vector2(100.0f, 12.0f),
        new Vector2(12.0f,  12.0f),
        Vector4.Zero
    );

    #endregion
}
