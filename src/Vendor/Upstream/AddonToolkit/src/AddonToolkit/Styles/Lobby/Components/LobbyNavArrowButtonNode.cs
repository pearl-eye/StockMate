using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅大型蓝光左右翻页箭头按钮。</summary>
public sealed class LobbyNavArrowButtonNode : LayerLayoutNode
{
    private readonly LobbyIconNode iconNode;
    private          bool          isNext;

    /// <summary>构造一个登录大厅大型蓝光翻页箭头按钮。</summary>
    public LobbyNavArrowButtonNode(bool isNext = false)
    {
        this.isNext = isNext;

        using var scope = SuspendLayout();

        iconNode = new LobbyIconNode
        (
            isNext ?
                LobbyIcon.RightArrowLarge :
                LobbyIcon.LeftArrowLarge
        )
        {
            Size = new Vector2(56.0f, 56.0f)
        };
        AddNode
        (
            iconNode,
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

        Size = new Vector2(56.0f, 56.0f);
    }

    /// <summary>获取或设置是否为右翻页（下一页）方向。</summary>
    public bool IsNext
    {
        get => isNext;
        set
        {
            if (isNext == value)
                return;

            isNext = value;
            iconNode.Icon = value ?
                                LobbyIcon.RightArrowLarge :
                                LobbyIcon.LeftArrowLarge;
        }
    }

    /// <summary>点击翻页箭头按钮时触发的回调。</summary>
    public Action? OnClick { get; set; }

    private void HandleClick() =>
        OnClick?.Invoke();

    private void HandleHoverStart() =>
        iconNode.AddColor = new Vector3(36.0f / 255.0f);

    private void HandleHoverEnd() =>
        iconNode.AddColor = Vector3.Zero;
}
