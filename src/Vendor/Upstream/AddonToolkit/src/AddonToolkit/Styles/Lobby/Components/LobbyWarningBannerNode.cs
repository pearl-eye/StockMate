using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅警示横幅（居中发光警示图标与多行蓝光提示文本）。</summary>
public sealed class LobbyWarningBannerNode : FlexLayoutNode
{
    /// <summary>构造登录大厅警示横幅。</summary>
    public LobbyWarningBannerNode()
    {
        Orientation = LayoutOrientation.Vertical;
        CrossAlign  = LayoutAlignment.Center;
        ItemSpacing = 6.0f;
        AutoSize    = LayoutAutoSize.Height;

        using var scope = SuspendLayout();

        IconNode = new LobbyIconNode(LobbyIcon.Warning)
        {
            Size = new Vector2(46.0f, 46.0f)
        };
        AddNode(IconNode);

        MessageNode = new TextNode
        {
            Width              = 400.0f,
            FontType           = FontType.Axis,
            FontSize           = 16,
            LineSpacing        = 22,
            AlignmentType      = AlignmentType.Center,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.MultiLine | TextFlags.WordWrap | TextFlags.AutoAdjustNodeSize
        };
        AddNode(MessageNode);
    }

    /// <summary>警示图标节点。</summary>
    public LobbyIconNode IconNode { get; }

    /// <summary>警示消息文本节点。</summary>
    public TextNode MessageNode { get; }

    /// <summary>获取或设置警示提示文本。</summary>
    public ReadOnlySeString Message
    {
        get => MessageNode.String;
        set
        {
            MessageNode.String = value;
            RecalculateLayout();
        }
    }
}
