using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅蓝光说明气泡容器（CharaMake.tex 九宫格底板与自动换行说明文本）。</summary>
public sealed class LobbyHelpBubbleNode : LayerLayoutNode
{
    /// <summary>构造登录大厅蓝光说明气泡。</summary>
    public LobbyHelpBubbleNode()
    {
        Padding = new LayoutEdges(16.0f, 12.0f, 16.0f, 12.0f);

        using var scope = SuspendLayout();

        var backgroundNode = new NineGridNode
        {
            NineGrid = BUBBLE_SPEC
        };
        BackgroundNode = backgroundNode;

        TextNode = new TextNode
        {
            FontType           = FontType.Axis,
            FontSize           = 14,
            LineSpacing        = 20,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.MultiLine | TextFlags.WordWrap | TextFlags.AutoAdjustNodeSize
        };
        AddNode
        (
            TextNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Center
            }
        );

        Size = new Vector2(360.0f, 80.0f);
    }

    /// <summary>说明文本节点。</summary>
    public TextNode TextNode { get; }

    /// <summary>获取或设置说明气泡文本内容。</summary>
    public ReadOnlySeString Text
    {
        get => TextNode.String;
        set
        {
            TextNode.String = value;
            RecalculateLayout();
        }
    }

    #region 常量

    private static readonly NineGridSpec BUBBLE_SPEC = NineGridSpec.Single
    (
        "ui/uld/CharaMake.tex",
        new Vector2(320.0f, 160.0f),
        new Vector2(60.0f,  36.0f),
        new Vector4(12.0f, 12.0f, 20.0f, 20.0f)
    );

    #endregion
}
