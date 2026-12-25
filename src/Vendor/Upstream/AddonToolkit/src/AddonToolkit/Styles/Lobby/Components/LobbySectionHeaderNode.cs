using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅蓝光节标题栏（左侧发光菱形点 + 蓝光描边标题 + 蓝光渐隐横线）。</summary>
public sealed class LobbySectionHeaderNode : FlexLayoutNode
{
    private readonly LobbyIconNode markerNode;
    private readonly NineGridNode  lineNode;

    /// <summary>构造登录大厅蓝光节标题栏。</summary>
    public LobbySectionHeaderNode()
    {
        Orientation = LayoutOrientation.Vertical;
        CrossAlign  = LayoutAlignment.Stretch;
        AutoSize    = LayoutAutoSize.Height;

        using var scope = SuspendLayout();

        var headerRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Center,
            ItemSpacing = 2.0f,
            AutoSize    = LayoutAutoSize.Height
        };

        markerNode = new LobbyIconNode
        {
            Size = new Vector2(24.0f, 24.0f)
        };
        headerRow.AddNode(markerNode);

        TitleNode = new TextNode
        {
            FontType           = FontType.MiedingerMed,
            FontSize           = 14,
            LineSpacing        = 18,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.AutoAdjustNodeSize
        };
        headerRow.AddNode
        (
            TitleNode,
            new LayoutItemOptions
            {
                Width = LayoutLength.Star
            }
        );

        AddNode(headerRow);

        lineNode = new NineGridNode
        {
            NineGrid = LINE_SPEC,
            Height   = 16.0f
        };
        AddNode
        (
            lineNode,
            new LayoutItemOptions
            {
                Margin = new LayoutEdges(0.0f, -6.0f, 0.0f, 0.0f)
            }
        );
    }

    /// <summary>节标题文本节点。</summary>
    public TextNode TitleNode { get; }

    /// <summary>获取或设置节标题文本。</summary>
    public ReadOnlySeString Title
    {
        get => TitleNode.String;
        set
        {
            TitleNode.String = value;
            RecalculateLayout();
        }
    }

    #region 常量

    private static readonly NineGridSpec LINE_SPEC = NineGridSpec.Single
    (
        "ui/uld/CharaSelect.tex",
        new Vector2(388.0f, 88.0f),
        new Vector2(16.0f,  16.0f),
        new Vector4(0.0f, 0.0f, 10.0f, 1.0f)
    );

    #endregion
}
