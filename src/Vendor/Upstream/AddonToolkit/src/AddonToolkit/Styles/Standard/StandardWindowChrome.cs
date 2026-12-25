using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Classes;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.Standard;

/// <summary>标准游戏窗口外观（WindowA 底板、渐变底图与聚焦金边）。</summary>
public sealed class StandardWindowChrome : WindowChrome
{
    private NineGridNode? backgroundTexture;
    private NineGridNode? borderTexture;
    private ImageNode?    backgroundImage;

    public override bool IsFocused => borderTexture?.IsVisible ?? false;

    public override void AttachUnderlay(NodeBase window)
    {
        backgroundTexture = new NineGridNode
        {
            NodeID = 11,
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Visible    |
                        NodeFlags.Enabled    |
                        NodeFlags.Fill       |
                        NodeFlags.EmitsEvents,
            NineGrid = NORMAL_BACKGROUND_SPEC
        };
        backgroundTexture.AddTimeline
        (
            new TimelineBuilder()
                .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
                .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
                .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(50.0f))
                .Build()
        );
        backgroundTexture.AttachNode(window);

        borderTexture = new NineGridNode
        {
            NodeID = 10,
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Enabled    |
                        NodeFlags.Fill       |
                        NodeFlags.EmitsEvents,
            NineGrid = SELECTED_BORDER_SPEC
        };
        borderTexture.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(10, 19)
                .AddFrame(10, alpha: 0)
                .AddFrame(12, alpha: 255)
                .EndFrameSet()
                .Build()
        );
        borderTexture.AttachNode(window);

        backgroundImage = new ImageNode
        {
            NodeID   = 9,
            WrapMode = WrapMode.Stretch,
            NodeFlags = NodeFlags.AnchorTop    |
                        NodeFlags.AnchorLeft   |
                        NodeFlags.AnchorRight  |
                        NodeFlags.AnchorBottom |
                        NodeFlags.Visible      |
                        NodeFlags.Enabled      |
                        NodeFlags.EmitsEvents,
            TexturePath        = GRADATION_TEXTURE,
            TextureCoordinates = new Vector2(6.0f,  2.0f),
            TextureSize        = new Vector2(24.0f, 24.0f),
            Position           = new Vector2(4.0f,  4.0f)
        };
        backgroundImage.AttachNode(window);
    }

    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (backgroundTexture is null ||
            borderTexture is null     ||
            backgroundImage is null)
            return;

        var backgroundHeight = MathF.Max(windowSize.Y, MIN_NINE_GRID_HEIGHT);
        backgroundTexture.Size = windowSize with
        {
            Y = backgroundHeight
        };
        backgroundTexture.ScaleY = windowSize.Y / backgroundHeight;
        borderTexture.Size = windowSize with
        {
            Y = backgroundHeight
        };
        borderTexture.ScaleY     = windowSize.Y / backgroundHeight;
        backgroundImage.Position = new Vector2(4.0f, 4.0f);
        backgroundImage.Size     = Vector2.Max(Vector2.Zero, new Vector2(windowSize.X - 8.0f, windowSize.Y - 16.0f));
    }

    public override void SetFocused(bool focused) =>
        borderTexture?.IsVisible = focused;

    #region 常量

    private const float  MIN_NINE_GRID_HEIGHT = 96.0f;
    private const string GRADATION_TEXTURE    = "ui/uld/WindowA_Gradation.tex";

    private static readonly NineGridSpec NORMAL_BACKGROUND_SPEC = NineGridSpec.FourTextureGrid
    (
        "ui/uld/WindowA_BgNormal_Corner.tex",
        "ui/uld/WindowA_BgNormal_H.tex",
        "ui/uld/WindowA_BgNormal_V.tex",
        "ui/uld/WindowA_BgNormal_HV.tex",
        new Vector2(16.0f, 64.0f),
        new Vector2(16.0f, 32.0f),
        new Vector2(32.0f, 64.0f),
        new Vector2(16.0f, 32.0f),
        new Vector2(32.0f, 32.0f),
        new Vector4(64.0f, 32.0f, 32.0f, 32.0f),
        19
    );

    private static readonly NineGridSpec SELECTED_BORDER_SPEC = NineGridSpec.FourTextureGrid
    (
        "ui/uld/WindowA_BgSelected_Corner.tex",
        "ui/uld/WindowA_BgSelected_H.tex",
        "ui/uld/WindowA_BgSelected_V.tex",
        "ui/uld/WindowA_BgSelected_HV.tex",
        new Vector2(16.0f, 64.0f),
        new Vector2(16.0f, 32.0f),
        new Vector2(32.0f, 64.0f),
        new Vector2(16.0f, 32.0f),
        new Vector2(32.0f, 32.0f),
        new Vector4(64.0f, 32.0f, 32.0f, 32.0f),
        7
    );

    #endregion
}
