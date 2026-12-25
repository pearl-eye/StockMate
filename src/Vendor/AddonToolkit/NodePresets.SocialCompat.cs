using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Presets;

public static partial class NodePresets
{
    public static void ApplySocialIcon(ImageNode node, SocialButtonIcon icon)
    {
        node.TexturePath = "ui/uld/Social.tex";
        node.TextureCoordinates = Vector2.Zero;
        node.TextureSize = new Vector2(24.0f, 24.0f);
        node.WrapMode = WrapMode.Stretch;
        node.ImageNodeFlags &= ~ImageNodeFlags.AutoFit;
    }
}
