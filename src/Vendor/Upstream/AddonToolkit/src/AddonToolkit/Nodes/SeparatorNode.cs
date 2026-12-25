using System.Numerics;
using AddonToolkit.Styles;

namespace AddonToolkit.Nodes;

/// <summary>随当前界面风格自动切换纹理与默认厚度的分隔线节点，支持实线、虚线、标题线与垂直线。</summary>
public sealed class SeparatorNode : ResNode
{
    private readonly NineGridNode nineGridNode;
    private readonly ImageNode    tileNode;

    private SeparatorKind kind;
    private bool          isVerticalRotated;

    public SeparatorNode(SeparatorKind kind = SeparatorKind.Solid)
    {
        this.kind = kind;

        nineGridNode = new NineGridNode();
        nineGridNode.AttachNode(this);

        tileNode = new ImageNode
        {
            IsVisible = false
        };
        tileNode.AttachNode(this);

        ApplyStyle(ResolvedStyle, true);
    }

    public SeparatorKind Kind
    {
        get => kind;
        set
        {
            if (kind == value)
                return;

            kind = value;
            ApplyStyle(ResolvedStyle, true);
        }
    }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style, false);
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateVisualBounds();
    }

    private void ApplyStyle(UIStyle style, bool resetThickness)
    {
        var spec = style.GetSeparatorSpec(kind);
        isVerticalRotated = spec.RotateVertical;

        if (spec.NineGrid is { } nineGridSpec)
        {
            nineGridNode.NineGrid  = nineGridSpec;
            nineGridNode.IsVisible = true;
            nineGridNode.RotationDegrees = isVerticalRotated ?
                                               90.0f :
                                               0.0f;
            tileNode.IsVisible = false;
        }
        else if (spec.TileTexture is { } tileSpec)
        {
            tileNode.Texture       = tileSpec;
            tileNode.IsVisible     = true;
            nineGridNode.IsVisible = false;
        }

        if (resetThickness ||
            (kind       == SeparatorKind.Vertical ?
                 Width  <= 0.0f :
                 Height <= 0.0f))
        {
            if (kind == SeparatorKind.Vertical)
            {
                Size = new Vector2
                (
                    spec.DefaultThickness,
                    Height > 0.0f ?
                        Height :
                        DEFAULT_LENGTH
                );
            }
            else
            {
                Size = new Vector2
                (
                    Width > 0.0f ?
                        Width :
                        DEFAULT_LENGTH,
                    spec.DefaultThickness
                );
            }
        }
        else
            UpdateVisualBounds();
    }

    private void UpdateVisualBounds()
    {
        if (nineGridNode.IsVisible)
        {
            if (isVerticalRotated)
            {
                var halfWidth = Width * 0.5f;
                nineGridNode.Origin   = new Vector2(halfWidth, halfWidth);
                nineGridNode.Position = Vector2.Zero;
                nineGridNode.Size     = new Vector2(Height, Width);
            }
            else
            {
                nineGridNode.Origin   = Vector2.Zero;
                nineGridNode.Position = Vector2.Zero;
                nineGridNode.Size     = Size;
            }
        }

        if (tileNode.IsVisible)
        {
            tileNode.Position = Vector2.Zero;
            tileNode.Size     = Size;
        }
    }

    #region 常量

    private const float DEFAULT_LENGTH = 100.0f;

    #endregion
}
