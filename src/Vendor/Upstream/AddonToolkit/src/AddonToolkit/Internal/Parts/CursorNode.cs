using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Internal.Parts;

internal sealed class CursorNode : ResNode
{
    public CursorNode()
    {
        CursorImageNode = new ImageNode
        {
            NodeID   = 3,
            Size     = new Vector2(4.0f, 24.0f),
            WrapMode = WrapMode.Tile
        };
        CursorImageNode.TryLoadULDPart(TEXT_INPUT_ULD, TEXT_INPUT_PART_LIST, 3);
        CursorImageNode.AttachNode(this);

        CursorImageNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 8)
                .AddEmptyFrame(1)
                .EndFrameSet()
                .Build()
        );

        Timeline?.PlayAnimation(101);
    }

    public ImageNode CursorImageNode { get; }

    #region 常量

    private const string TEXT_INPUT_ULD       = "ui/uld/ConfigSystem.uld";
    private const uint   TEXT_INPUT_PART_LIST = 15;

    #endregion
}
