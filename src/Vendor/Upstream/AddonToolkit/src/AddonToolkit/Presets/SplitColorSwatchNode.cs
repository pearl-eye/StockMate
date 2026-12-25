using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;

namespace AddonToolkit.Presets;

public sealed class SplitColorSwatchNode : LayerLayoutNode
{
    private readonly ImageNode    leftColorNode;
    private readonly ImageNode    rightColorNode;
    private readonly NineGridNode frameNode;

    public SplitColorSwatchNode()
    {
        using var scope = SuspendLayout();
        Padding = BORDER_INSET;

        leftColorNode  = new ImageNode();
        rightColorNode = new ImageNode();

        var colorRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Stretch
        };
        colorRow.AddNode(leftColorNode,  LayoutItemOptions.FillWidth);
        colorRow.AddNode(rightColorNode, LayoutItemOptions.FillWidth);

        AddNode(colorRow);

        frameNode = new NineGridNode
        {
            Offsets = new Vector4(FRAME_OFFSET)
        };
        frameNode.AddPart(TEXTURE_PATH, new Vector2(45.0f, 53.0f), new Vector2(30.0f, 30.0f));
        AddNode(frameNode, LayerItemOptions.Overlay);
    }

    public Vector4 LeftColor
    {
        get => leftColorNode.FillColor;
        set => leftColorNode.FillColor = value;
    }

    public Vector4 RightColor
    {
        get => rightColorNode.FillColor;
        set => rightColorNode.FillColor = value;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        frameNode.Offsets = new Vector4(MathF.Min(FRAME_OFFSET, MathF.Floor(MathF.Min(Width, Height) * 0.5f)));
    }

    #region 常量

    private const string TEXTURE_PATH = "ui/uld/ListColorChooser.tex";
    private const float  BORDER_INSET = 1.0f;
    private const float  FRAME_OFFSET = 6.0f;

    #endregion
}
