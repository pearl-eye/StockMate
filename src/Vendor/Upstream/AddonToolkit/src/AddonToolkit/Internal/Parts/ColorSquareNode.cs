using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Nodes;
using AddonToolkit.Presets;
using Dalamud.Interface;

namespace AddonToolkit.Internal.Parts;

internal sealed class ColorSquareNode : LayerLayoutNode
{
    public ColorSquareNode()
    {
        using var scope = SuspendLayout();

        SelectedColorPreviewBorderNode = new ImageNode
        {
            FillColor = KnownColor.White.Vector()
        };
        AddNode
        (
            SelectedColorPreviewBorderNode,
            new LayoutItemOptions
            {
                Margin = 2.0f
            }
        );

        AlphaLayerPreviewNode = NodePresets.CreateAlphaBackground();
        AddNode
        (
            AlphaLayerPreviewNode,
            new LayoutItemOptions
            {
                Margin = 3.0f
            }
        );

        SelectedColorPreviewNode = new ImageNode
        {
            FillColor = new Vector4(1.0f, 0.0f, 0.0f, 1.0f)
        };
        AddNode
        (
            SelectedColorPreviewNode,
            new LayoutItemOptions
            {
                Margin = 3.0f
            }
        );
    }

    public ImageNode SelectedColorPreviewNode { get; }

    public ImageNode AlphaLayerPreviewNode { get; }

    public ImageNode SelectedColorPreviewBorderNode { get; }

    public override Vector4 Color
    {
        get => SelectedColorPreviewNode.FillColor;
        set => SelectedColorPreviewNode.FillColor = value;
    }

    public override ColorHelpers.HsvaColor ColorHsva
    {
        get => SelectedColorPreviewNode.FillColorHsva;
        set => SelectedColorPreviewNode.FillColorHsva = value;
    }
}
