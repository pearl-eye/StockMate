using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Classes;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.OccultCrescent;

/// <summary>新月岛（MKD）窗口外观（深色星纹壁纸、裁剪月亮与星纹装饰、标题底条、顶层外框及焦点时间轴）。</summary>
public sealed class OccultCrescentWindowChrome : WindowChrome
{
    private NineGridNode? backingNode;
    private ImageNode?    wallpaperNode;
    private NineGridNode? headerBarNode;
    private ResNode?      decorationClipNode;
    private ImageNode?    moonNode;
    private ImageNode?    topRightPatternNode;
    private ImageNode?    leftTopPatternNode;
    private ImageNode?    centerPatternNode;
    private ImageNode?    leftBottomPatternNode;
    private NineGridNode? borderOverlayNode;

    public override bool IsFocused => (borderOverlayNode?.AddColor.X ?? 0.0f) > 0.0f;

    public override void AttachUnderlay(NodeBase window)
    {
        backingNode = new NineGridNode
        {
            Position = new Vector2(6.0f, 4.0f),
            Alpha    = 0.5f,
            NineGrid = BACKING_SPEC
        };
        backingNode.AddTimeline(CreateFocusAlphaTimeline(127, 200));
        backingNode.AttachNode(window);

        wallpaperNode = new ImageNode
        {
            TexturePath        = WALLPAPER_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(1280.0f, 720.0f),
            WrapMode           = WrapMode.Stretch,
            Position           = new Vector2(6.0f, 4.0f),
            Alpha              = 0.5f
        };
        wallpaperNode.AddTimeline(CreateFocusAlphaTimeline(127, 229));
        wallpaperNode.AttachNode(window);

        headerBarNode = new NineGridNode
        {
            Position = new Vector2(6.0f, 5.0f),
            NineGrid = HEADER_BAR_SPEC
        };
        headerBarNode.AttachNode(window);

        decorationClipNode = new ResNode
        {
            Position = new Vector2(6.0f, 4.0f),
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Visible    |
                        NodeFlags.Enabled    |
                        NodeFlags.Clip       |
                        NodeFlags.EmitsEvents
        };
        decorationClipNode.AddTimeline(CreateDecorationTimeline());
        decorationClipNode.AttachNode(window);

        moonNode = new ImageNode
        {
            TexturePath        = WALL_MOON_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(340.0f, 340.0f),
            Size               = new Vector2(340.0f, 340.0f),
            Origin             = new Vector2(170.0f, 170.0f),
            WrapMode           = WrapMode.Stretch
        };
        moonNode.AttachNode(decorationClipNode);

        leftBottomPatternNode = new ImageNode
        {
            TexturePath        = WINDOW_PATTERN_TEXTURE,
            TextureCoordinates = new Vector2(0.0f,   174.0f),
            TextureSize        = new Vector2(140.0f, 146.0f),
            Size               = new Vector2(140.0f, 146.0f),
            WrapMode           = WrapMode.Stretch,
            Alpha              = 63.0f / 255.0f
        };
        leftBottomPatternNode.AttachNode(decorationClipNode);

        centerPatternNode = new ImageNode
        {
            TexturePath        = WINDOW_PATTERN_TEXTURE,
            TextureCoordinates = new Vector2(319.0f, 140.0f),
            TextureSize        = new Vector2(128.0f, 82.0f),
            Size               = new Vector2(128.0f, 82.0f),
            Position           = new Vector2(72.0f,  98.0f),
            WrapMode           = WrapMode.Stretch,
            Alpha              = 63.0f / 255.0f
        };
        centerPatternNode.AttachNode(decorationClipNode);

        leftTopPatternNode = new ImageNode
        {
            TexturePath        = WINDOW_PATTERN_TEXTURE,
            TextureCoordinates = new Vector2(234.0f, 140.0f),
            TextureSize        = new Vector2(84.0f,  62.0f),
            Size               = new Vector2(84.0f,  62.0f),
            Position           = new Vector2(8.0f,   40.0f),
            WrapMode           = WrapMode.Stretch,
            Alpha              = 63.0f / 255.0f
        };
        leftTopPatternNode.AttachNode(decorationClipNode);

        topRightPatternNode = new ImageNode
        {
            TexturePath        = WINDOW_PATTERN_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(236.0f, 170.0f),
            Size               = new Vector2(236.0f, 170.0f),
            WrapMode           = WrapMode.Stretch,
            Alpha              = 63.0f / 255.0f
        };
        topRightPatternNode.AttachNode(decorationClipNode);
    }

    public override void AttachOverlay(NodeBase window)
    {
        borderOverlayNode = new NineGridNode
        {
            NineGrid = BORDER_OVERLAY_SPEC
        };
        borderOverlayNode.AddTimeline(CreateBorderTimeline());
        borderOverlayNode.AttachNode(window);
    }

    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (backingNode is null           ||
            wallpaperNode is null         ||
            headerBarNode is null         ||
            decorationClipNode is null    ||
            moonNode is null              ||
            topRightPatternNode is null   ||
            leftBottomPatternNode is null ||
            borderOverlayNode is null)
            return;

        var innerSize = Vector2.Max(Vector2.Zero, new Vector2(windowSize.X - 12.0f, windowSize.Y - 16.0f));
        backingNode.Size        = innerSize;
        wallpaperNode.Size      = innerSize;
        decorationClipNode.Size = innerSize;
        headerBarNode.IsVisible = showHeader;
        headerBarNode.Size = innerSize with
        {
            Y = 36.0f
        };
        moonNode.Position              = new Vector2(innerSize.X - 148.0f, MathF.Max(120.0f, innerSize.Y - 274.0f));
        topRightPatternNode.Position   = new Vector2(MathF.Max(0.0f,                         innerSize.X - 108.0f), -24.0f);
        leftBottomPatternNode.Position = new Vector2(0.0f,                                                          MathF.Max(120.0f, innerSize.Y - 154.0f));
        borderOverlayNode.Size         = windowSize;
    }

    private static Timeline CreateFocusAlphaTimeline(byte unfocusedAlpha, byte focusedAlpha) =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1, 9, 1, alpha: unfocusedAlpha, multiplyColor: new Vector3(100.0f))
            .BeginFrameSet(10, 19)
            .AddFrame(10, alpha: unfocusedAlpha, multiplyColor: new Vector3(100.0f))
            .AddFrame(12, alpha: focusedAlpha,   multiplyColor: new Vector3(100.0f))
            .EndFrameSet()
            .AddFrameSetWithFrame(20, 29, 20, alpha: unfocusedAlpha, multiplyColor: new Vector3(60.0f))
            .Build();

    private static Timeline CreateDecorationTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1, 9, 1, alpha: 160, multiplyColor: new Vector3(100.0f))
            .BeginFrameSet(10, 19)
            .AddFrame(10, alpha: 160, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(13, alpha: 255, addColor: new Vector3(64.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(19, alpha: 255, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .EndFrameSet()
            .AddFrameSetWithFrame(20, 29, 20, alpha: 160, multiplyColor: new Vector3(60.0f))
            .Build();

    private static Timeline CreateBorderTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1, 9, 1, alpha: 230, addColor: new Vector3(-20.0f), multiplyColor: new Vector3(100.0f))
            .BeginFrameSet(10, 19)
            .AddFrame(10, alpha: 230, addColor: new Vector3(-20.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(12, alpha: 255, addColor: new Vector3(24.0f),  multiplyColor: new Vector3(100.0f))
            .EndFrameSet()
            .AddFrameSetWithFrame(20, 29, 20, alpha: 200, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private const string WINDOW_TEXTURE         = "ui/uld/MKDWindow.tex";
    private const string WALLPAPER_TEXTURE      = "ui/uld/MKDWallPaper.tex";
    private const string WALL_MOON_TEXTURE      = "ui/uld/MKDWallMoon.tex";
    private const string WINDOW_PATTERN_TEXTURE = "ui/uld/MKDWindowPattern.tex";

    private static readonly NineGridSpec BACKING_SPEC = NineGridSpec.Single
    (
        WINDOW_TEXTURE,
        new Vector2(62.0f, 1.0f),
        new Vector2(46.0f, 52.0f),
        new Vector4(20.0f, 20.0f, 16.0f, 16.0f)
    );

    private static readonly NineGridSpec HEADER_BAR_SPEC = NineGridSpec.Single
    (
        WINDOW_TEXTURE,
        new Vector2(110.0f, 0.0f),
        new Vector2(9.0f,   41.0f),
        new Vector4(0.0f, 0.0f, 3.0f, 3.0f)
    );

    private static readonly NineGridSpec BORDER_OVERLAY_SPEC = NineGridSpec.Single
    (
        WINDOW_TEXTURE,
        new Vector2(1.0f,  0.0f),
        new Vector2(60.0f, 70.0f),
        new Vector4(24.0f)
    );

    #endregion
}
