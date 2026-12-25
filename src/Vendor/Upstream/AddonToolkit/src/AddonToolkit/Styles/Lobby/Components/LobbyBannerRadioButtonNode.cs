using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅横幅单选按钮（TrumpGothic 34 主标题 + 副标题搭配蓝光渐隐横条）。</summary>
public sealed class LobbyBannerRadioButtonNode : LayerLayoutNode
{
    private readonly ImageNode highlightNode;
    private          bool      isSelected;
    private          bool      isHovered;

    /// <summary>构造一个登录大厅横幅单选按钮。</summary>
    public LobbyBannerRadioButtonNode()
    {
        Padding = new LayoutEdges(12.0f, 8.0f, 12.0f, 8.0f);

        using var scope = SuspendLayout();

        highlightNode = new ImageNode
        {
            Texture = HIGHLIGHT_BAR_SLICE,
            Alpha   = 0.0f
        };
        BackgroundNode = highlightNode;

        var contentColumn = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Vertical,
            CrossAlign  = LayoutAlignment.Stretch,
            ItemSpacing = 2.0f
        };

        TitleNode = new TextNode
        {
            FontType           = FontType.TrumpGothic,
            FontSize           = 34,
            LineSpacing        = 36,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.Ellipsis
        };
        contentColumn.AddNode(TitleNode);

        SubtitleNode = new TextNode
        {
            FontType           = FontType.Axis,
            FontSize           = 12,
            LineSpacing        = 16,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.Ellipsis,
            IsVisible          = false
        };
        contentColumn.AddNode(SubtitleNode);

        AddNode
        (
            contentColumn,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Center
            }
        );

        var hitNode = new CustomComponentNode
        {
            Size         = Vector2.Zero,
            OnSelected   = HandleClick,
            OnHoverStart = HandleHoverStart,
            OnHoverEnd   = HandleHoverEnd
        };
        AddNode
        (
            hitNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Stretch
            }
        );

        Size = new Vector2(360.0f, 68.0f);
    }

    /// <summary>主标题文本节点。</summary>
    public TextNode TitleNode { get; }

    /// <summary>副标题文本节点。</summary>
    public TextNode SubtitleNode { get; }

    /// <summary>获取或设置主标题文本。</summary>
    public ReadOnlySeString Title
    {
        get => TitleNode.String;
        set => TitleNode.String = value;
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

    /// <summary>获取或设置是否处于选中状态。</summary>
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value)
                return;

            isSelected = value;
            SyncVisualState();
        }
    }

    /// <summary>点击横幅单选按钮时触发的回调。</summary>
    public Action? OnClick { get; set; }

    private void HandleClick() =>
        OnClick?.Invoke();

    private void HandleHoverStart()
    {
        isHovered = true;
        SyncVisualState();
    }

    private void HandleHoverEnd()
    {
        isHovered = false;
        SyncVisualState();
    }

    private void SyncVisualState() =>
        highlightNode.Alpha = isSelected ?
                                  204.0f / 255.0f :
                                  isHovered ?
                                      120.0f / 255.0f :
                                      0.0f;

    #region 常量

    private static readonly TextureSlice HIGHLIGHT_BAR_SLICE = new
    (
        "ui/uld/CharaSelect.tex",
        new Vector2(0.0f,   56.0f),
        new Vector2(436.0f, 32.0f),
        flipH: true
    );

    #endregion
}
