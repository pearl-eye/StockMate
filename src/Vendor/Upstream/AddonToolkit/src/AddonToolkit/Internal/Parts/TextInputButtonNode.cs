using System.Numerics;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ButtonBase = AddonToolkit.Nodes.ButtonBase;

namespace AddonToolkit.Internal.Parts;

internal sealed unsafe class TextInputButtonNode : ButtonBase
{
    public TextInputButtonNode()
    {
        Component->UldManager.ResourceFlags |= AtkUldManagerResourceFlag.AssetsHaveThemeSupport;

        BackgroundNode = new NineGridNode
        {
            Alpha              = 0.0f,
            Size               = new Vector2(160.0f, 24.0f),
            LeftOffset         = 16.0f,
            RightOffset        = 1.0f,
            NodeFlags          = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.Fill | NodeFlags.EmitsEvents,
            TexturePath        = "ui/uld/ListItemA.tex",
            TextureCoordinates = new Vector2(0.0f,  22.0f),
            TextureSize        = new Vector2(63.0f, 22.0f)
        };
        BackgroundNode.AttachNode(this);

        LabelNode = new TextNode
        {
            Position      = new Vector2(12.0f,  2.0f),
            Size          = new Vector2(140.0f, 18.0f),
            NodeFlags     = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.EmitsEvents,
            AlignmentType = AlignmentType.Left,
            Role          = UITextRole.Input,
            TextFlags     = TextFlags.AutoAdjustNodeSize
        };
        LabelNode.AttachNode(this);

        Data->Nodes[0] = LabelNode.NodeID;
        Data->Nodes[1] = BackgroundNode.NodeID;

        LoadTimeline();
        InitializeComponentEvents();
    }

    public NineGridNode BackgroundNode { get; }

    public TextNode LabelNode { get; }

    private void LoadTimeline()
    {
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 59)
                .AddLabelPair(1,  9,  1)
                .AddLabelPair(10, 19, 2)
                .AddLabelPair(20, 29, 3)
                .AddLabelPair(30, 39, 7)
                .AddLabelPair(40, 49, 6)
                .AddLabelPair(50, 59, 4)
                .EndFrameSet()
                .Build()
        );

        BackgroundNode.AddTimeline
        (
            new TimelineBuilder()
                .AddFrameSetWithFrame(1, 9, 1, alpha: 0)
                .BeginFrameSet(10, 19)
                .AddFrame(10, alpha: 0)
                .AddFrame(13, alpha: 255)
                .EndFrameSet()
                .AddFrameSetWithFrame(20, 29, 20, alpha: 255)
                .AddFrameSetWithFrame(30, 39, 30, alpha: 0)
                .AddFrameSetWithFrame(40, 49, 40, alpha: 255)
                .BeginFrameSet(50, 59)
                .AddFrame(50, alpha: 255)
                .AddFrame(52, alpha: 0)
                .EndFrameSet()
                .Build()
        );

        LabelNode.AddTimeline
        (
            new TimelineBuilder()
                .AddFrameSetWithFrame(1,  29, 1,  alpha: 255, multiplyColor: new Vector3(100.0f))
                .AddFrameSetWithFrame(30, 39, 30, alpha: 153, multiplyColor: new Vector3(80.0f))
                .AddFrameSetWithFrame(40, 59, 40, alpha: 255, multiplyColor: new Vector3(100.0f))
                .Build()
        );
    }
}
