using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Enums;
using AddonToolkit.Internal.Enums;
using AddonToolkit.Nodes;

namespace AddonToolkit.Internal.Nodes;

internal class ResizeButtonNode : CustomComponentNode
{
    private readonly LayerLayoutNode layout;

    public readonly ImageNode SelectedImageNode;
    public readonly ImageNode UnselectedImageNode;

    public ResizeButtonNode
    (
        ResizeDirection direction
    )
    {
        NavigationPolicy = NavigationPolicy.Excluded;

        UnselectedImageNode = new ImageNode
        {
            TexturePath        = "ui/uld/ChatLog.tex",
            TextureCoordinates = new Vector2(32.0f, 34.0f),
            TextureSize        = new Vector2(18.0f, 18.0f),
            Size               = new Vector2(16.0f, 16.0f),
            Origin             = new Vector2(8.0f,  8.0f),
            NodeFlags          = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.EmitsEvents,
            WrapMode           = WrapMode.Tile,
            ImageNodeFlags = direction is ResizeDirection.BottomRight ?
                                 ImageNodeFlags.FlipV :
                                 ImageNodeFlags.FlipH | ImageNodeFlags.FlipV
        };

        SelectedImageNode = new ImageNode
        {
            TexturePath        = "ui/uld/ChatLog.tex",
            TextureCoordinates = new Vector2(4.0f,  34.0f),
            TextureSize        = new Vector2(18.0f, 18.0f),
            Size               = new Vector2(16.0f, 16.0f),
            Origin             = new Vector2(8.0f,  8.0f),
            NodeFlags          = NodeFlags.Enabled | NodeFlags.EmitsEvents,
            WrapMode           = WrapMode.Tile,
            ImageNodeFlags = direction is ResizeDirection.BottomRight ?
                                 ImageNodeFlags.FlipV :
                                 ImageNodeFlags.FlipH | ImageNodeFlags.FlipV
        };

        layout = new LayerLayoutNode
        {
            Padding      = 2.0f,
            InitialNodes = [UnselectedImageNode, SelectedImageNode]
        };
        layout.AttachNode(this);
    }

    public bool IsHovered
    {
        get;
        set
        {
            field                         = value;
            UnselectedImageNode.IsVisible = !value;
            SelectedImageNode.IsVisible   = value;
        }
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        layout.Size = Size;
    }
}
