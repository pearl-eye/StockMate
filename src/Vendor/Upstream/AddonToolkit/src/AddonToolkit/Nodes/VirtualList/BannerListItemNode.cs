using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Interfaces;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public class BannerListItemNode<T> : ListItemNode<T>, IListItemNode
{
    public BannerListItemNode()
    {
        Image = new ImageNode
        {
            Size       = new Vector2(IMAGE_WIDTH, ROW_HEIGHT),
            FitTexture = true
        };
        Title = new TextNode
        {
            Height        = LINE_HEIGHT,
            AlignmentType = AlignmentType.BottomLeft,
            Role          = UITextRole.Body
        };
        Title.AddTextFlags(TextFlags.Ellipsis);
        Description = new TextNode
        {
            Height        = LINE_HEIGHT,
            AlignmentType = AlignmentType.TopLeft,
            Role          = UITextRole.Secondary
        };
        Description.AddTextFlags(TextFlags.Ellipsis);
        Identifier = new TextNode
        {
            AlignmentType = AlignmentType.Right,
            Role          = UITextRole.Secondary
        };
        Identifier.AddTextFlags(TextFlags.Ellipsis);

        var infoColumn = new FlexLayoutNode
        {
            Orientation  = LayoutOrientation.Vertical,
            CrossAlign   = LayoutAlignment.Stretch,
            InitialNodes = [Title, Description]
        };

        var layout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Stretch,
            ItemSpacing = CONTENT_SPACING
        };
        layout.AddNode(Image);
        layout.AddNode
        (
            infoColumn,
            new LayoutItemOptions
            {
                Width = LayoutLength.Weight(NAME_RATIO)
            }
        );
        layout.AddNode
        (
            Identifier,
            new LayoutItemOptions
            {
                Width = LayoutLength.Weight(ID_RATIO)
            }
        );
        AddNode(layout);
    }

    public static float ItemHeight => ROW_HEIGHT;

    public ImageNode Image { get; }

    public TextNode Title { get; }

    public TextNode Description { get; }

    public TextNode Identifier { get; }

    protected override void SetNodeData(T itemData)
    {
        if (ReferenceData is Action<BannerListItemNode<T>, T> binder)
            binder(this, itemData);
    }

    #region 常量

    private const float ROW_HEIGHT      = 64.0f;
    private const float LINE_HEIGHT     = 32.0f;
    private const float IMAGE_WIDTH     = 112.0f;
    private const float CONTENT_SPACING = 8.0f;
    private const float NAME_RATIO      = 9.0f;
    private const float ID_RATIO        = 1.0f;

    #endregion
}
