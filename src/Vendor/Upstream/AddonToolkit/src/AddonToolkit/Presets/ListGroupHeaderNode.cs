using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Presets;

/// <summary>列表分组标题条节点，支持随 <see cref="UIStyle" /> 自动切换分组横条外观与文字风格。</summary>
public sealed class ListGroupHeaderNode : LayerLayoutNode
{
    private readonly NineGridNode backgroundNode;

    /// <summary>构造一个列表分组标题条节点。</summary>
    public ListGroupHeaderNode()
    {
        Padding = new LayoutEdges(22.0f, 1.0f, 12.0f, 0.0f);
        backgroundNode = new NineGridNode
        {
            LeftOffset  = 25.0f,
            RightOffset = 20.0f
        };
        backgroundNode.TryLoadULDPart(JOURNAL_ULD, JOURNAL_SEPARATOR_PART_LIST, 0);
        BackgroundNode = backgroundNode;

        Label = new TextNode
        {
            Height             = 21.0f,
            FontSize           = 12,
            LineSpacing        = 0,
            AlignmentType      = AlignmentType.Left,
            UseThemeEmboss     = false,
            TextFlags          = 0,
            TextColorID        = HEADER_COLOR,
            TextOutlineColorID = HEADER_COLOR
        };
        AddNode
        (
            Label,
            new LayoutItemOptions
            {
                VerticalAlign = LayoutAlignment.Start
            }
        );

        Size = new Vector2(288.0f, HEADER_HEIGHT);
        ApplyHeaderStyle(ResolvedStyle);
    }

    /// <summary>标题文本节点。</summary>
    public TextNode Label { get; }

    /// <summary>获取或设置分组标题文本。</summary>
    public ReadOnlySeString String
    {
        get => Label.String;
        set
        {
            Label.String = value;
            RecalculateLayout();
        }
    }

    /// <summary>当前节点生效的界面风格发生变化时更新分组标题条外观。</summary>
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyHeaderStyle(style);
    }

    private void ApplyHeaderStyle(UIStyle style)
    {
        var spec = style.ListGroupHeader;
        backgroundNode.NineGrid = spec.Background;
        Padding                 = spec.Padding;
        Height                  = spec.DefaultHeight;

        if (ReferenceEquals(style, UIStyles.Standard))
        {
            Label.FontSize           = 12;
            Label.LineSpacing        = 0;
            Label.UseThemeEmboss     = false;
            Label.TextFlags          = 0;
            Label.TextColorID        = HEADER_COLOR;
            Label.TextOutlineColorID = HEADER_COLOR;
            return;
        }

        Label.ResetStyleOverrides();
        Label.Role = spec.LabelRole;
    }

    #region 常量

    private const string JOURNAL_ULD                 = "ui/uld/Journal.uld";
    private const uint   JOURNAL_SEPARATOR_PART_LIST = 18;
    private const float  HEADER_HEIGHT               = 24.0f;
    private const uint   HEADER_COLOR                = 7;

    #endregion
}
