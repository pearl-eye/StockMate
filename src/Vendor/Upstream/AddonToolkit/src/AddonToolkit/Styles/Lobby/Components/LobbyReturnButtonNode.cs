using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅圆形发光返回按钮（CharaSelect 返回图标与蓝光标签）。</summary>
public sealed class LobbyReturnButtonNode : LayerLayoutNode
{
    private readonly LobbyIconNode       iconNode;
    private readonly CustomComponentNode hitNode;

    /// <summary>构造登录大厅圆形发光返回按钮。</summary>
    public LobbyReturnButtonNode()
    {
        using var scope = SuspendLayout();

        var contentRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Center,
            ItemSpacing = 6.0f,
            AutoSize    = LayoutAutoSize.Both
        };

        iconNode = new LobbyIconNode(LobbyIcon.Return)
        {
            Size = new Vector2(48.0f, 48.0f)
        };
        contentRow.AddNode(iconNode);

        LabelNode = new TextNode
        {
            FontType           = FontType.Axis,
            FontSize           = 14,
            LineSpacing        = 18,
            TextColorID        = 1,
            TextOutlineColorID = 37,
            TextFlags          = TextFlags.Edge | TextFlags.AutoAdjustNodeSize
        };
        contentRow.AddNode(LabelNode);

        AddNode(contentRow);

        hitNode = new CustomComponentNode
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

        Size = new Vector2(120.0f, 48.0f);
    }

    /// <summary>返回按钮文字节点。</summary>
    public TextNode LabelNode { get; }

    /// <summary>点击返回按钮时触发的回调。</summary>
    public Action? OnClick { get; set; }

    /// <summary>获取或设置返回按钮显示文本。</summary>
    public ReadOnlySeString Label
    {
        get => LabelNode.String;
        set
        {
            LabelNode.String = value;
            RecalculateLayout();
        }
    }

    private void HandleClick() =>
        OnClick?.Invoke();

    private void HandleHoverStart()
    {
        var highlight = new Vector3(36.0f / 255.0f);
        iconNode.AddColor  = highlight;
        LabelNode.AddColor = highlight;
    }

    private void HandleHoverEnd()
    {
        iconNode.AddColor  = Vector3.Zero;
        LabelNode.AddColor = Vector3.Zero;
    }
}
