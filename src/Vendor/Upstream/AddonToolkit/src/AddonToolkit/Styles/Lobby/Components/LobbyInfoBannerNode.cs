using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅顶部信息横幅（CharaSelect 蓝光横幅底板与居中提示文本）。</summary>
public sealed class LobbyInfoBannerNode : LayerLayoutNode
{
    /// <summary>构造一个登录大厅顶部信息横幅。</summary>
    public LobbyInfoBannerNode()
    {
        Padding = new LayoutEdges(24.0f, 8.0f, 24.0f, 8.0f);

        using var scope = SuspendLayout();

        var backgroundNode = new NineGridNode
        {
            NineGrid = BANNER_SPEC
        };
        BackgroundNode = backgroundNode;

        LabelNode = new TextNode
        {
            AlignmentType      = AlignmentType.Center,
            FontType           = FontType.Axis,
            FontSize           = 14,
            LineSpacing        = 20,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.AutoAdjustNodeSize
        };
        AddNode
        (
            LabelNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Center,
                VerticalAlign   = LayoutAlignment.Center
            }
        );

        Size = new Vector2(464.0f, 55.0f);
    }

    /// <summary>横幅文字节点。</summary>
    public TextNode LabelNode { get; }

    /// <summary>获取或设置横幅显示文本。</summary>
    public ReadOnlySeString Text
    {
        get => LabelNode.String;
        set
        {
            LabelNode.String = value;
            RecalculateLayout();
        }
    }

    #region 常量

    private static readonly NineGridSpec BANNER_SPEC = NineGridSpec.Single
    (
        "ui/uld/CharaSelect.tex",
        new Vector2(0.0f,   1.0f),
        new Vector2(464.0f, 55.0f),
        new Vector4(12.0f, 12.0f, 24.0f, 24.0f)
    );

    #endregion
}
