using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅行式复选控件（右侧蓝光复选指示灯搭配整行水平翻转蓝光渐变高亮条）。</summary>
public sealed class LobbyOptionRowCheckBoxNode : LayerLayoutNode
{
    private readonly ImageNode highlightNode;
    private readonly ImageNode boxForegroundNode;
    private          bool      isChecked;
    private          bool      isHovered;

    /// <summary>构造一个登录大厅行式复选控件。</summary>
    public LobbyOptionRowCheckBoxNode()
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

        var checkBoxContainer = new LayerLayoutNode
        {
            Size = new Vector2(32.0f, 28.0f)
        };

        var boxBackgroundNode = new ImageNode
        {
            Texture = UNCHECKED_SLICE
        };
        checkBoxContainer.AddNode
        (
            boxBackgroundNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Stretch
            }
        );

        boxForegroundNode = new ImageNode
        {
            Texture   = CHECKED_SLICE,
            IsVisible = false
        };
        checkBoxContainer.AddNode
        (
            boxForegroundNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Stretch,
                VerticalAlign   = LayoutAlignment.Stretch
            }
        );

        contentRow.AddNode(checkBoxContainer);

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

        Size = new Vector2(292.0f, 32.0f);
    }

    /// <summary>行标题文本节点。</summary>
    public TextNode LabelNode { get; }

    /// <summary>获取或设置显示文本。</summary>
    public ReadOnlySeString Label
    {
        get => LabelNode.String;
        set => LabelNode.String = value;
    }

    /// <summary>获取或设置是否处于勾选状态。</summary>
    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == value)
                return;

            isChecked = value;
            SyncVisualState();
        }
    }

    /// <summary>点击切换勾选状态时触发的回调。</summary>
    public Action<bool>? OnClick { get; set; }

    private void HandleClick()
    {
        IsChecked = !isChecked;
        OnClick?.Invoke(isChecked);
    }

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
        boxForegroundNode.IsVisible = isChecked;
        highlightNode.Alpha = isChecked ?
                                  221.0f / 255.0f :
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

    private static readonly TextureSlice UNCHECKED_SLICE = new
    (
        "ui/uld/CharaMake.tex",
        new Vector2(448.0f, 160.0f),
        new Vector2(32.0f,  28.0f)
    );

    private static readonly TextureSlice CHECKED_SLICE = new
    (
        "ui/uld/CharaMake.tex",
        new Vector2(448.0f, 188.0f),
        new Vector2(32.0f,  28.0f)
    );

    #endregion
}
