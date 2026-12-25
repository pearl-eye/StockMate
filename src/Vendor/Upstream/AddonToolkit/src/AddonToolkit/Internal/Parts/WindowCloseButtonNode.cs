using AddonToolkit.Nodes;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ButtonBase = AddonToolkit.Nodes.ButtonBase;

namespace AddonToolkit.Internal.Parts;

/// <summary>窗口关闭按钮实现，支持可选静态装饰底座、独立动效图标与精确碰撞区域。</summary>
internal sealed unsafe class WindowCloseButtonNode : ButtonBase
{
    private readonly ImageNode? decorationNode;
    private readonly ImageNode  glyphNode;

    public WindowCloseButtonNode(CloseButtonStyleSpec spec)
    {
        if (spec.BaseDecoration is { } baseDecoration)
        {
            decorationNode = new ImageNode
            {
                Texture = baseDecoration,
                Size    = baseDecoration.Size
            };
            decorationNode.AttachNode(this);
        }

        glyphNode = new ImageNode
        {
            Position = spec.GlyphPosition,
            Texture  = spec.Glyph,
            Size     = spec.Glyph.Size
        };
        glyphNode.AttachNode(this);

        Size = spec.Size;

        if (spec.CollisionSize is { } collisionSize)
        {
            CollisionNode.RemoveNodeFlags(NodeFlags.Fill);
            CollisionNode.Position = spec.CollisionPosition;
            CollisionNode.Size     = collisionSize;
        }

        LoadTwoPartTimelines(this, glyphNode, spec.GlyphPosition);
        InitializeComponentEvents();
    }
}
