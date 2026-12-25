using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Styles.Lobby;

/// <summary>登录大厅常规弹窗外观（WindowE 蓝光外框与标题栏蓝光分隔线）。</summary>
public sealed class LobbyWindowChrome : WindowChrome
{
    private NineGridNode? backgroundNode;
    private NineGridNode? headerSeparatorNode;

    /// <inheritdoc />
    public override void AttachUnderlay(NodeBase parent)
    {
        backgroundNode = new NineGridNode
        {
            NineGrid = WINDOW_E_SPEC
        };
        backgroundNode.AddTimeline(CreateStateTimeline());
        backgroundNode.AttachNode(parent);
    }

    /// <inheritdoc />
    public override void AttachOverlay(NodeBase parent)
    {
        headerSeparatorNode = new NineGridNode
        {
            NineGrid = HEADER_SEPARATOR_SPEC
        };
        headerSeparatorNode.AddTimeline(CreateStateTimeline());
        headerSeparatorNode.AttachNode(parent);
    }

    /// <inheritdoc />
    public override void UpdateLayout(Vector2 windowSize, bool showHeader)
    {
        if (backgroundNode is null ||
            headerSeparatorNode is null)
            return;

        backgroundNode.Size = windowSize;

        headerSeparatorNode.IsVisible = showHeader;
        headerSeparatorNode.Position  = new Vector2(16.0f,                                 34.0f);
        headerSeparatorNode.Size      = new Vector2(MathF.Max(0.0f, windowSize.X - 32.0f), 16.0f);
    }

    private static Timeline CreateStateTimeline() =>
        new TimelineBuilder()
            .AddFrameSetWithFrame(1,  9,  1,  multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(10, 19, 10, multiplyColor: new Vector3(100.0f))
            .AddFrameSetWithFrame(20, 29, 20, multiplyColor: new Vector3(60.0f))
            .Build();

    #region 常量

    private static readonly NineGridSpec WINDOW_E_SPEC = NineGridSpec.Single
    (
        "ui/uld/WindowE.tex",
        Vector2.Zero,
        new Vector2(28.0f, 28.0f),
        new Vector4(12.0f)
    );

    private static readonly NineGridSpec HEADER_SEPARATOR_SPEC = NineGridSpec.Single
    (
        "ui/uld/CharaSelect.tex",
        new Vector2(388.0f, 88.0f),
        new Vector2(16.0f,  16.0f),
        new Vector4(0.0f, 0.0f, 10.0f, 1.0f)
    );

    #endregion
}
