using System.Numerics;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Parts;

internal sealed class TextInputSelectionListNode : ResNode
{
    public TextInputSelectionListNode()
    {
        BackgroundNode = new NineGridNode
        {
            NodeID          = 15,
            Size            = new Vector2(186.0f, 208.0f),
            TopOffset       = 8.0f,
            BottomOffset    = 8.0f,
            LeftOffset      = 9.0f,
            RightOffset     = 9.0f,
            PartsRenderType = 4,
            NodeFlags       = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.Fill | NodeFlags.EmitsEvents
        };
        BackgroundNode.TryLoadULDPart(TEXT_INPUT_ULD, TEXT_INPUT_PART_LIST, 2);
        BackgroundNode.AttachNode(this);

        LabelNode = new TextNode
        {
            NodeID        = 14,
            Position      = new Vector2(13.0f,  182.0f),
            Size          = new Vector2(160.0f, 21.0f),
            NodeFlags     = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.EmitsEvents,
            AlignmentType = (AlignmentType)21,
            Role          = UITextRole.Secondary,
            FontType      = FontType.MiedingerMed
        };
        LabelNode.AttachNode(this);

        for (var index = 0; index < 9; index++)
        {
            Buttons[index] = new TextInputButtonNode
            {
                NodeID   = (uint)(13 - index),
                Position = new Vector2(13.0f,  164.0f - (20.0f * index)),
                Size     = new Vector2(160.0f, 24.0f)
            };
            Buttons[index].AttachNode(this);
        }
    }

    public NineGridNode BackgroundNode { get; }

    public TextInputButtonNode[] Buttons { get; } = new TextInputButtonNode[9];

    public TextNode LabelNode { get; }

    #region 常量

    private const string TEXT_INPUT_ULD       = "ui/uld/ConfigSystem.uld";
    private const uint   TEXT_INPUT_PART_LIST = 15;

    #endregion
}
