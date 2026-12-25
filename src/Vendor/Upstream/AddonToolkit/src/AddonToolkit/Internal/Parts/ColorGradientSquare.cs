using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Nodes;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Parts;

internal sealed class ColorGradientSquare : LayerLayoutNode
{
    public ColorGradientSquare()
    {
        using var scope = SuspendLayout();

        WhiteGradientNode = new ImageNode
        {
            TexturePath = AddonToolkitLibrary.GetAssetPath("HorizontalGradient_WhiteToAlpha.webp"),
            FitTexture  = true
        };
        AddNode(WhiteGradientNode);

        ColorGradientNode = new ImageNode
        {
            TexturePath    = AddonToolkitLibrary.GetAssetPath("HorizontalGradient_WhiteToAlpha.webp"),
            FitTexture     = true,
            ImageNodeFlags = ImageNodeFlags.FlipH
        };
        AddNode(ColorGradientNode);

        BlackGradientNode = new ImageNode
        {
            TexturePath = AddonToolkitLibrary.GetAssetPath("VerticalGradient_AlphaToBlack.webp"),
            FitTexture  = true
        };
        AddNode(BlackGradientNode);

        ColorDotNode = new ImageNode
        {
            TexturePath = AddonToolkitLibrary.GetAssetPath("color_select_dot.webp"),
            FitTexture  = true,
            Size        = new Vector2(16.0f, 16.0f),
            Origin      = new Vector2(8.0f,  8.0f)
        };
        AddNode
        (
            ColorDotNode,
            new LayoutItemOptions
            {
                IgnoreLayout = true
            }
        );
    }

    public ImageNode WhiteGradientNode { get; }

    public ImageNode ColorGradientNode { get; }

    public ImageNode BlackGradientNode { get; }

    public ImageNode ColorDotNode { get; }

    public override ColorHelpers.HsvaColor MultiplyColorHsva
    {
        get => ColorGradientNode.MultiplyColorHsva;
        set => ColorGradientNode.MultiplyColorHsva = value;
    }

    public Vector2 ColorDotPosition
    {
        get => ColorDotNode.Position + ColorDotNode.Origin;
        set => ColorDotNode.Position = value - ColorDotNode.Origin;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        Origin                = Size * 0.5f;
        ColorDotNode.Position = new Vector2(Width, 0.0f) - ColorDotNode.Origin;
    }
}
