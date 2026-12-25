using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅圆点单选按钮（中心蓝光圆点搭配外圈选中光环）。</summary>
public sealed class LobbyDotRadioButtonNode : LayerLayoutNode
{
    private readonly ImageNode dotNode;
    private readonly ImageNode ringNode;
    private          bool      isSelected;
    private          bool      isHovered;

    /// <summary>构造一个登录大厅圆点单选按钮。</summary>
    public LobbyDotRadioButtonNode()
    {
        using var scope = SuspendLayout();

        ringNode = new ImageNode
        {
            Texture   = RING_SLICE,
            Size      = new Vector2(44.0f, 44.0f),
            IsVisible = false
        };
        AddNode
        (
            ringNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Center,
                VerticalAlign   = LayoutAlignment.Center
            }
        );

        dotNode = new ImageNode
        {
            Texture = DOT_SLICE,
            Size    = new Vector2(32.0f, 32.0f),
            Alpha   = 0.65f
        };
        AddNode
        (
            dotNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Center,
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

        Size = new Vector2(44.0f, 44.0f);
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

    /// <summary>点击圆点单选按钮时触发的回调。</summary>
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
        ringNode.IsVisible = isSelected;
        dotNode.Alpha = isSelected || isHovered ?
                            1.0f :
                            0.65f;
        dotNode.AddColor = isHovered && !isSelected ?
                               new Vector3(32.0f / 255.0f) :
                               Vector3.Zero;
    }

    #region 常量

    private static readonly TextureSlice DOT_SLICE = new
    (
        "ui/uld/CharaMake.tex",
        new Vector2(448.0f, 0.0f),
        new Vector2(32.0f,  32.0f)
    );

    private static readonly TextureSlice RING_SLICE = new
    (
        "ui/uld/CharaMake.tex",
        new Vector2(436.0f, 232.0f),
        new Vector2(44.0f,  44.0f)
    );

    #endregion
}
