using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅行式单选控件（右侧蓝光单选灯搭配整行水平翻转蓝光渐变高亮条）。</summary>
public sealed class LobbyOptionRowRadioButtonNode : LayerLayoutNode
{
    private readonly ImageNode highlightNode;
    private readonly ImageNode indicatorNode;
    private          bool      isSelected;
    private          bool      isHovered;

    /// <summary>构造一个登录大厅行式单选控件。</summary>
    public LobbyOptionRowRadioButtonNode()
    {
        Padding = new LayoutEdges(10.0f, 2.0f, 10.0f, 2.0f);

        using var scope = SuspendLayout();

        highlightNode = new ImageNode
        {
            Texture = HIGHLIGHT_BAR_SLICE,
            Alpha   = 0.0f
        };
        BackgroundNode = highlightNode;

        var contentRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Center,
            ItemSpacing = 8.0f
        };

        LabelNode = new TextNode
        {
            FontType           = FontType.Axis,
            FontSize           = 14,
            LineSpacing        = 20,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.Ellipsis
        };
        contentRow.AddNode
        (
            LabelNode,
            new LayoutItemOptions
            {
                Width = LayoutLength.Star
            }
        );

        indicatorNode = new ImageNode
        {
            Texture = UNSELECTED_SLICE,
            Size    = new Vector2(32.0f, 28.0f)
        };
        contentRow.AddNode(indicatorNode);

        AddNode
        (
            contentRow,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Stretch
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

        Size = new Vector2(291.0f, 32.0f);
    }

    /// <summary>行标题文本节点。</summary>
    public TextNode LabelNode { get; }

    /// <summary>获取或设置显示文本。</summary>
    public ReadOnlySeString Label
    {
        get => LabelNode.String;
        set => LabelNode.String = value;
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

    /// <summary>点击该行单选控件时触发的回调。</summary>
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

    private void SyncVisualState()
    {
        indicatorNode.Texture = isSelected ?
                                    SELECTED_SLICE :
                                    UNSELECTED_SLICE;
        highlightNode.Alpha = isSelected ?
                                  204.0f / 255.0f :
                                  isHovered ?
                                      120.0f / 255.0f :
                                      0.0f;
    }

    #region 常量

    private static readonly TextureSlice HIGHLIGHT_BAR_SLICE = new
    (
        "ui/uld/CharaSelect.tex",
        new Vector2(0.0f,   56.0f),
        new Vector2(436.0f, 32.0f),
        flipH: true
    );

    private static readonly TextureSlice UNSELECTED_SLICE = new
    (
        "ui/uld/CharaMake.tex",
        new Vector2(416.0f, 0.0f),
        new Vector2(32.0f,  28.0f)
    );

    private static readonly TextureSlice SELECTED_SLICE = new
    (
        "ui/uld/CharaMake.tex",
        new Vector2(416.0f, 28.0f),
        new Vector2(32.0f,  28.0f)
    );

    #endregion
}
