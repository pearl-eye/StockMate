using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using AddonToolkit.Classes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Styles.Beastmaster;

/// <summary>驯兽师商店（XBM Shop）窗口外观（底层九独立贴图内板 + 顶层叠加外框与状态时间轴）。</summary>
public sealed class BeastmasterShopWindowChrome : WindowChrome
{
    private NineGridNode? background;
    private NineGridNode? overlayFrame;

    public override void AttachUnderlay(NodeBase window)
    {
        background = new NineGridNode
        {
            Position = new Vector2(16.0f, 6.0f),
            NineGrid = BACKGROUND_SPEC
        };
        background.AddTimeline(CreateStateTimeline());
        background.AttachNode(window);
    }

    public override void AttachOverlay(NodeBase window)
    {
        overlayFrame = new NineGridNode
        {
            NineGrid = OVERLAY_FRAME_SPEC
        };
        overlayFrame.AddTimeline(CreateStateTimeline());
        overlayFrame.AttachNode(window);
    }

    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (background is null ||
            overlayFrame is null)
            return;

        var innerTarget = Vector2.Max(Vector2.Zero, new Vector2(windowSize.X - 32.0f, windowSize.Y - 14.0f));
        var innerWidth  = MathF.Max(innerTarget.X, MIN_INNER_WIDTH);
        var innerHeight = MathF.Max(innerTarget.Y, MIN_INNER_HEIGHT);
        background.Size   = new Vector2(innerWidth, innerHeight);
        background.ScaleX = innerTarget.X / innerWidth;
        background.ScaleY = innerTarget.Y / innerHeight;

        overlayFrame.Size = windowSize;
    }

    private static Timeline CreateStateTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private const float MIN_INNER_WIDTH  = 248.0f;
    private const float MIN_INNER_HEIGHT = 222.0f;

    private static readonly NineGridSpec BACKGROUND_SPEC = NineGridSpec.MultiPart
    (
        [
            new("ui/uld/XBMShopWindowTL.tex", Vector2.Zero, new Vector2(124.0f, 113.0f)),
            new("ui/uld/XBMShopWindowTM.tex", Vector2.Zero, new Vector2(40.0f,  113.0f)),
            new("ui/uld/XBMShopWindowTR.tex", Vector2.Zero, new Vector2(124.0f, 113.0f)),
            new("ui/uld/XBMShopWindowML.tex", new Vector2(0.0f,                 1.0f), new Vector2(124.0f, 38.0f)),
            new("ui/uld/XBMShopWindowMM.tex", new Vector2(1.0f,                 1.0f), new Vector2(38.0f,  38.0f)),
            new("ui/uld/XBMShopWindowMR.tex", new Vector2(0.0f,                 1.0f), new Vector2(124.0f, 38.0f)),
            new("ui/uld/XBMShopWindowBL.tex", new Vector2(0.0f,                 1.0f), new Vector2(124.0f, 109.0f)),
            new("ui/uld/XBMShopWindowBM.tex", new Vector2(0.0f,                 1.0f), new Vector2(40.0f,  109.0f)),
            new("ui/uld/XBMShopWindowBR.tex", new Vector2(0.0f,                 1.0f), new Vector2(124.0f, 109.0f))
        ],
        new Vector4(28.0f)
    );

    private static readonly NineGridSpec OVERLAY_FRAME_SPEC = NineGridSpec.Single
    (
        "ui/uld/XBMShop.tex",
        Vector2.Zero,
        new Vector2(150.0f, 120.0f),
        new Vector4(60.0f, 58.0f, 74.0f, 74.0f)
    );

    #endregion
}
