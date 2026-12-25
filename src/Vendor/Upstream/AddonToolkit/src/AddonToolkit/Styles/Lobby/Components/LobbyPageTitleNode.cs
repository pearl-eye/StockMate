using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅大标题组件（TrumpGothic 34 蓝光大标题与可选副标题）。</summary>
public sealed class LobbyPageTitleNode : FlexLayoutNode
{
    /// <summary>构造登录大厅大标题组件。</summary>
    public LobbyPageTitleNode()
    {
        Orientation = LayoutOrientation.Vertical;
        CrossAlign  = LayoutAlignment.Start;
        ItemSpacing = 2.0f;
        AutoSize    = LayoutAutoSize.Height;

        using var scope = SuspendLayout();

        TitleNode = new TextNode
        {
            FontType           = FontType.TrumpGothic,
            FontSize           = 34,
            LineSpacing        = 36,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.AutoAdjustNodeSize
        };
        AddNode(TitleNode);

        SubtitleNode = new TextNode
        {
            FontType           = FontType.MiedingerMed,
            FontSize           = 14,
            LineSpacing        = 18,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.AutoAdjustNodeSize,
            IsVisible          = false
        };
        AddNode(SubtitleNode);
    }

    /// <summary>主标题文本节点。</summary>
    public TextNode TitleNode { get; }

    /// <summary>副标题文本节点。</summary>
    public TextNode SubtitleNode { get; }

    /// <summary>获取或设置主标题文本。</summary>
    public ReadOnlySeString Title
    {
        get => TitleNode.String;
        set
        {
            TitleNode.String = value;
            RecalculateLayout();
        }
    }

    /// <summary>获取或设置副标题文本，为空时自动隐藏副标题节点。</summary>
    public ReadOnlySeString Subtitle
    {
        get => SubtitleNode.String;
        set
        {
            SubtitleNode.String    = value;
            SubtitleNode.IsVisible = !value.IsEmpty;
            RecalculateLayout();
        }
    }
}
