using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Styles.Lobby;

/// <summary>登录大厅无边框侧栏/浮层外观（CharaMakeBg 暗蓝渐隐底板与上下细光带）。</summary>
public sealed class LobbyOverlayWindowChrome : WindowChrome
{
    private ImageNode? backgroundNode;
    private ImageNode? topLineNode;
    private ImageNode? bottomLineNode;

    /// <inheritdoc />
    public override void AttachUnderlay(NodeBase parent)
    {
        backgroundNode = new ImageNode
        {
            TexturePath        = BG_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(400.0f, 224.0f),
            WrapMode           = WrapMode.Stretch
        };
        backgroundNode.AddTimeline(CreateStateTimeline());
        backgroundNode.AttachNode(parent);

        topLineNode = new ImageNode
        {
            TexturePath        = BG_LINE_TEXTURE,
            TextureCoordinates = new Vector2(1.0f,   0.0f),
            TextureSize        = new Vector2(198.0f, 4.0f),
            WrapMode           = WrapMode.Stretch
        };
        topLineNode.AddTimeline(CreateStateTimeline());
        topLineNode.AttachNode(parent);

        bottomLineNode = new ImageNode
        {
            TexturePath        = BG_LINE_TEXTURE,
            TextureCoordinates = new Vector2(1.0f,   0.0f),
            TextureSize        = new Vector2(198.0f, 4.0f),
            WrapMode           = WrapMode.Stretch
        };
        bottomLineNode.AddTimeline(CreateStateTimeline());
        bottomLineNode.AttachNode(parent);
    }

    /// <inheritdoc />
    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (backgroundNode is null ||
            topLineNode is null    ||
            bottomLineNode is null)
            return;

        backgroundNode.Size = windowSize;

        topLineNode.Position = Vector2.Zero;
        topLineNode.Size = windowSize with
        {
            Y = 4.0f
        };

        bottomLineNode.Position = new Vector2(0.0f, MathF.Max(0.0f, windowSize.Y - 4.0f));
        bottomLineNode.Size = windowSize with
        {
            Y = 4.0f
        };
    }

    private static Timeline CreateStateTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private const string BG_TEXTURE      = "ui/uld/CharaMakeBg.tex";
    private const string BG_LINE_TEXTURE = "ui/uld/CharaMakeBgLine.tex";

    #endregion
}
