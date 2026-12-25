using System.Numerics;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.DragReorder;

internal sealed class DragReorderIndicatorNode : ResNode
{
    private readonly NineGridNode lineNode;

    private bool isVertical;
    private bool isRotatedVertical;

    public DragReorderIndicatorNode()
    {
        lineNode = new NineGridNode();
        lineNode.AttachNode(this);

        RemoveNodeFlags(NodeFlags.HasCollision, NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.Focusable);
        lineNode.RemoveNodeFlags(NodeFlags.HasCollision, NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.Focusable);

        IsVisible = false;
        ApplyStyle(ResolvedStyle);
    }

    public bool IsVertical
    {
        get => isVertical;
        set
        {
            if (isVertical == value)
                return;

            isVertical = value;
            ApplyStyle(ResolvedStyle);
        }
    }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style);
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateLineBounds();
    }

    private void ApplyStyle(UIStyle style)
    {
        var spec = style.GetSeparatorSpec
        (
            isVertical ?
                SeparatorKind.Vertical :
                SeparatorKind.Solid
        );

        if (spec.NineGrid is { } nineGridSpec)
        {
            isRotatedVertical = isVertical && spec.RotateVertical;
            lineNode.NineGrid = nineGridSpec;
            lineNode.RotationDegrees = isRotatedVertical ?
                                           90.0f :
                                           0.0f;
        }
        else
        {
            isRotatedVertical        = false;
            lineNode.NineGrid        = style.ListItem.SelectedBackground;
            lineNode.RotationDegrees = 0.0f;
        }

        lineNode.ColorID = style.GetTextStyle(UITextRole.Accent).TextColorID;
        UpdateLineBounds();
    }

    private void UpdateLineBounds()
    {
        if (isRotatedVertical)
        {
            var halfWidth = Width * 0.5f;
            lineNode.Origin   = new Vector2(halfWidth, halfWidth);
            lineNode.Position = Vector2.Zero;
            lineNode.Size     = new Vector2(Height, Width);
            return;
        }

        lineNode.Origin   = Vector2.Zero;
        lineNode.Position = Vector2.Zero;
        lineNode.Size     = Size;
    }
}
