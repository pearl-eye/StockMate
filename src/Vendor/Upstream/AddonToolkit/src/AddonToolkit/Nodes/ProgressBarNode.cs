using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>通用水平进度条节点，支持随 <see cref="UIStyle" /> 自动切换外框、填充条与文字角色。</summary>
public class ProgressBarNode : LayerLayoutNode
{
    private readonly NineGridNode frameNode;
    private readonly ImageNode    fillNode;
    private          float        progress;
    private          Vector2      fillPadding;

    /// <summary>构造一个通用水平进度条节点。</summary>
    public ProgressBarNode()
    {
        using var scope = SuspendLayout();

        frameNode      = new NineGridNode();
        BackgroundNode = frameNode;

        fillNode = new ImageNode
        {
            WrapMode = WrapMode.Stretch
        };
        fillNode.AttachNode(this);

        LabelNode = new TextNode
        {
            AlignmentType = AlignmentType.Center,
            IsVisible     = false
        };
        AddNode
        (
            LabelNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Center
            }
        );

        Size = new Vector2(240.0f, 20.0f);
        ApplyProgressBarStyle(ResolvedStyle);
        UpdateFillGeometry();
    }

    /// <summary>可选中心文字标签节点。</summary>
    public TextNode LabelNode { get; }

    /// <summary>获取或设置归一化进度值（0.0 到 1.0）。</summary>
    public float Progress
    {
        get => progress;
        set
        {
            var clamped = Math.Clamp(value, 0.0f, 1.0f);
            if (MathF.Abs(progress - clamped) < float.Epsilon)
                return;

            progress = clamped;
            UpdateFillGeometry();
        }
    }

    /// <summary>获取或设置进度条中心叠加文本，为空时自动隐藏。</summary>
    public ReadOnlySeString Text
    {
        get => LabelNode.String;
        set
        {
            LabelNode.String    = value;
            LabelNode.IsVisible = !value.IsEmpty;
            RecalculateLayout();
        }
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateFillGeometry();
    }

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyProgressBarStyle(style);
        UpdateFillGeometry();
    }

    private void ApplyProgressBarStyle(UIStyle style)
    {
        var spec = style.ProgressBar;
        frameNode.NineGrid = spec.Frame;
        fillNode.Texture   = spec.Fill;
        fillPadding        = spec.FillPadding;
        Height             = spec.DefaultHeight;
        LabelNode.Role     = UITextRole.Secondary;
    }

    private void UpdateFillGeometry()
    {
        var innerWidth  = MathF.Max(0.0f, Width  - (fillPadding.X * 2.0f));
        var innerHeight = MathF.Max(0.0f, Height - (fillPadding.Y * 2.0f));

        fillNode.Position = fillPadding;
        fillNode.Size     = new Vector2(innerWidth * progress, innerHeight);
    }
}
