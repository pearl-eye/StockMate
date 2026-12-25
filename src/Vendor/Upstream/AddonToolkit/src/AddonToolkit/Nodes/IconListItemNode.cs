using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Interfaces;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public class IconListItemNode<T> : ListItemNode<T>, IListItemNode
{
    public IconListItemNode()
    {
        IconNode = new ImageNode
        {
            Size       = new Vector2(ICON_SIZE),
            FitTexture = true
        };
        LabelTextNode = new TextNode
        {
            Height        = LINE_HEIGHT,
            TextFlags     = TextFlags.Ellipsis,
            AlignmentType = AlignmentType.BottomLeft,
            TextColorID   = 8
        };
        SubLabelTextNode = new TextNode
        {
            Height        = LINE_HEIGHT,
            FontSize      = 12,
            TextFlags     = TextFlags.Ellipsis,
            AlignmentType = AlignmentType.TopLeft,
            TextColorID   = 3
        };
        IDTextNode = new TextNode
        {
            FontSize      = 10,
            AlignmentType = AlignmentType.Right,
            TextColorID   = 3
        };

        var labelColumn = new FlexLayoutNode
        {
            Orientation  = LayoutOrientation.Vertical,
            CrossAlign   = LayoutAlignment.Stretch,
            InitialNodes = [LabelTextNode, SubLabelTextNode]
        };

        var layout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Stretch,
            ItemSpacing = CONTENT_SPACING
        };
        layout.AddNode
        (
            IconNode,
            new LayoutItemOptions
            {
                VerticalAlign = LayoutAlignment.Center
            }
        );
        layout.AddNode
        (
            labelColumn,
            new LayoutItemOptions
            {
                Width = LayoutLength.Weight(NAME_RATIO)
            }
        );
        layout.AddNode
        (
            IDTextNode,
            new LayoutItemOptions
            {
                Width = LayoutLength.Weight(ID_RATIO)
            }
        );
        AddNode(layout);
    }

    public static float ItemHeight => ROW_HEIGHT;

    public ImageNode IconNode { get; }

    public TextNode LabelTextNode { get; }

    public TextNode SubLabelTextNode { get; }

    public TextNode IDTextNode { get; }

    protected override void SetNodeData(T itemData)
    {
        if (ReferenceData is Action<IconListItemNode<T>, T> binder)
            binder(this, itemData);
    }

    #region 常量

    private const float ROW_HEIGHT      = 32.0f;
    private const float ICON_SIZE       = 28.0f;
    private const float LINE_HEIGHT     = 16.0f;
    private const float CONTENT_SPACING = 4.0f;
    private const float NAME_RATIO      = 9.0f;
    private const float ID_RATIO        = 1.0f;

    #endregion
}
