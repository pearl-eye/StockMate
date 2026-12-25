using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Classes;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.CosmicExploration;

/// <summary>宇宙探索（WKS）窗口外观（深蓝渐变底板、网格底纹九宫格、四角发光饰件与顶层科幻金属边框）。</summary>
public sealed class CosmicExplorationWindowChrome : WindowChrome
{
    private NineGridNode? outerBaseNode;
    private NineGridNode? innerBaseNode;
    private ImageNode?    watermarkNode;
    private NineGridNode? gridPatternNode;
    private ImageNode?    topRightGlowNode;
    private ImageNode?    bottomLeftGlowNode;
    private ImageNode?    leftEdgeGlowNode;
    private ImageNode?    rightEdgeGlowNode;
    private ImageNode?    headerAccentNode;
    private NineGridNode? overlayFrameNode;
    private NineGridNode? overlayTopBarNode;

    public override void AttachUnderlay(NodeBase window)
    {
        outerBaseNode = new NineGridNode
        {
            Position = new Vector2(17.0f, 22.0f),
            NineGrid = OUTER_BASE_SPEC
        };
        outerBaseNode.AddTimeline(CreateStateTimeline());
        outerBaseNode.AttachNode(window);

        innerBaseNode = new NineGridNode
        {
            Position = new Vector2(17.0f, 22.0f),
            NineGrid = INNER_BASE_SPEC
        };
        innerBaseNode.AddTimeline(CreateStateTimeline());
        innerBaseNode.AttachNode(window);

        watermarkNode = new ImageNode
        {
            TexturePath        = WINDOW_EFF_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(290.0f, 250.0f),
            Size               = new Vector2(290.0f, 250.0f),
            WrapMode           = WrapMode.Stretch,
            Alpha              = 25.0f / 255.0f
        };
        watermarkNode.AddTimeline(CreateAlphaStateTimeline(25, 35, 16));
        watermarkNode.AttachNode(window);

        gridPatternNode = new NineGridNode
        {
            Position = new Vector2(17.0f, 22.0f),
            Alpha    = 51.0f / 255.0f,
            NineGrid = HUD_LINE_GRID_SPEC
        };
        gridPatternNode.AddTimeline(CreateAlphaStateTimeline(51, 70, 32));
        gridPatternNode.AttachNode(window);

        bottomLeftGlowNode = new ImageNode
        {
            Size           = new Vector2(228.0f, 126.0f),
            WrapMode       = WrapMode.Stretch,
            ImageNodeFlags = ImageNodeFlags.FlipH | ImageNodeFlags.FlipV,
            Alpha          = 51.0f / 255.0f
        };
        bottomLeftGlowNode.TryLoadULDPart(WINDOW_ULD, WINDOW_PART_LIST, 4);
        bottomLeftGlowNode.AddTimeline(CreateAlphaStateTimeline(51, 70, 32));
        bottomLeftGlowNode.AttachNode(window);

        topRightGlowNode = new ImageNode
        {
            Size     = new Vector2(228.0f, 126.0f),
            WrapMode = WrapMode.Stretch
        };
        topRightGlowNode.TryLoadULDPart(WINDOW_ULD, WINDOW_PART_LIST, 4);
        topRightGlowNode.AddTimeline(CreateStateTimeline());
        topRightGlowNode.AttachNode(window);

        leftEdgeGlowNode = new ImageNode
        {
            TexturePath        = WINDOW_TEXTURE,
            TextureCoordinates = new Vector2(324.0f, 0.0f),
            TextureSize        = new Vector2(20.0f,  216.0f),
            Size               = new Vector2(20.0f,  216.0f),
            Position           = new Vector2(22.0f,  31.0f),
            WrapMode           = WrapMode.Stretch,
            ImageNodeFlags     = ImageNodeFlags.FlipV
        };
        leftEdgeGlowNode.AddTimeline(CreateStateTimeline());
        leftEdgeGlowNode.AttachNode(window);

        rightEdgeGlowNode = new ImageNode
        {
            TexturePath        = WINDOW_TEXTURE,
            TextureCoordinates = new Vector2(324.0f, 0.0f),
            TextureSize        = new Vector2(20.0f,  216.0f),
            Size               = new Vector2(20.0f,  216.0f),
            WrapMode           = WrapMode.Stretch
        };
        rightEdgeGlowNode.AddTimeline(CreateStateTimeline());
        rightEdgeGlowNode.AttachNode(window);
    }

    public override void AttachOverlay(NodeBase window)
    {
        headerAccentNode = new ImageNode
        {
            TexturePath        = WINDOW_TEXTURE,
            TextureCoordinates = new Vector2(100.0f, 216.0f),
            TextureSize        = new Vector2(39.0f,  16.0f),
            Size               = new Vector2(39.0f,  16.0f),
            WrapMode           = WrapMode.Stretch
        };
        headerAccentNode.AddTimeline(CreateStateTimeline());
        headerAccentNode.AttachNode(window);

        overlayFrameNode = new NineGridNode
        {
            NineGrid = OVERLAY_FRAME_SPEC
        };
        overlayFrameNode.AddTimeline(CreateStateTimeline());
        overlayFrameNode.AttachNode(window);

        overlayTopBarNode = new NineGridNode
        {
            Position = new Vector2(45.0f, 5.0f),
            NineGrid = OVERLAY_TOP_BAR_SPEC
        };
        overlayTopBarNode.AttachNode(window);
    }

    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (outerBaseNode is null      ||
            innerBaseNode is null      ||
            watermarkNode is null      ||
            gridPatternNode is null    ||
            topRightGlowNode is null   ||
            bottomLeftGlowNode is null ||
            leftEdgeGlowNode is null   ||
            rightEdgeGlowNode is null  ||
            headerAccentNode is null   ||
            overlayFrameNode is null   ||
            overlayTopBarNode is null)
            return;

        var innerSize = Vector2.Max(Vector2.Zero, new Vector2(windowSize.X - 34.0f, windowSize.Y - 42.0f));
        outerBaseNode.Size   = innerSize;
        innerBaseNode.Size   = innerSize;
        gridPatternNode.Size = innerSize;

        watermarkNode.Position      = new Vector2(MathF.Max(20.0f, windowSize.X - watermarkNode.Width    - 5.0f), 41.0f);
        topRightGlowNode.Position   = new Vector2(MathF.Max(22.0f, windowSize.X - topRightGlowNode.Width - 22.0f), 27.0f);
        bottomLeftGlowNode.Position = new Vector2(22.0f, MathF.Max(27.0f, windowSize.Y - bottomLeftGlowNode.Height - 25.0f));

        var edgeHeight = MathF.Min(216.0f, MathF.Max(40.0f, innerSize.Y - 24.0f));
        leftEdgeGlowNode.Height    = edgeHeight;
        rightEdgeGlowNode.Height   = edgeHeight;
        rightEdgeGlowNode.Position = new Vector2(MathF.Max(22.0f, windowSize.X - 43.0f), MathF.Max(31.0f, windowSize.Y - edgeHeight - 22.0f));

        headerAccentNode.IsVisible = showHeader;
        headerAccentNode.Position  = new Vector2(MathF.Max(40.0f, windowSize.X - 94.0f), 34.0f);

        overlayFrameNode.Size  = windowSize;
        overlayTopBarNode.Size = new Vector2(MathF.Max(0.0f, windowSize.X - 90.0f), 14.0f);
    }

    private static Timeline CreateStateTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(60.0f))
            .Build();

    private static Timeline CreateAlphaStateTimeline(byte unfocused, byte focused, byte disabled) =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1, 9, 1, alpha: unfocused, multiplyColor: new Vector3(100.0f))
            .BeginFrameSet(10, 19)
            .AddFrame(10, alpha: unfocused, multiplyColor: new Vector3(100.0f))
            .AddFrame(12, alpha: focused,   multiplyColor: new Vector3(100.0f))
            .EndFrameSet()
            .AddFrameSetWithFrame(20, 29, 20, alpha: disabled, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private const string WINDOW_TEXTURE       = "ui/uld/WKSWindow.tex";
    private const string WINDOW_ULD           = "ui/uld/wksachievement.uld";
    private const uint   WINDOW_PART_LIST     = 12;
    private const string WINDOW_EFF_TEXTURE   = "ui/uld/WKSWindowEff2.tex";
    private const string WINDOW_FRAME_TEXTURE = "ui/uld/WKSWindowFrame.tex";
    private const string WINDOW_BAR_TEXTURE   = "ui/uld/WKSWindowFrame2.tex";

    private static readonly NineGridSpec OUTER_BASE_SPEC = NineGridSpec.FromULD
    (
        WINDOW_ULD,
        WINDOW_PART_LIST,
        0,
        new Vector4(16.0f)
    );

    private static readonly NineGridSpec INNER_BASE_SPEC = NineGridSpec.FromULD
    (
        WINDOW_ULD,
        WINDOW_PART_LIST,
        1,
        new Vector4(16.0f)
    );

    private static readonly NineGridSpec HUD_LINE_GRID_SPEC = NineGridSpec.FourTextureGrid
    (
        "ui/uld/WKSHudLine_Corner.tex",
        "ui/uld/WKSHudLine_BgH.tex",
        "ui/uld/WKSHudLine_BgV.tex",
        "ui/uld/WKSHudLine_BgHV.tex",
        new Vector2(32.0f, 32.0f),
        new Vector2(32.0f, 32.0f),
        new Vector2(32.0f, 32.0f),
        new Vector2(32.0f, 32.0f),
        new Vector2(32.0f, 32.0f),
        Vector4.Zero
    );

    private static readonly NineGridSpec OVERLAY_FRAME_SPEC = NineGridSpec.Single
    (
        WINDOW_FRAME_TEXTURE,
        Vector2.Zero,
        new Vector2(178.0f, 192.0f),
        new Vector4(120.0f, 78.0f, 80.0f, 80.0f)
    );

    private static readonly NineGridSpec OVERLAY_TOP_BAR_SPEC = NineGridSpec.Single
    (
        WINDOW_BAR_TEXTURE,
        Vector2.Zero,
        new Vector2(16.0f, 14.0f),
        Vector4.Zero,
        1
    );

    #endregion
}
