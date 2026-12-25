using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;

namespace AddonToolkit.Presets;

/// <summary>随当前界面风格自动着色的圆形图标节点（使用 CircleButtons.tex 材质，非按钮交互控件）。</summary>
public sealed class CircleIconNode : ImageNode
{
    private CircleButtonIcon icon;

    /// <summary>创建圆形图标节点并应用默认或指定的图标与界面风格着色。</summary>
    public CircleIconNode(CircleButtonIcon icon = CircleButtonIcon.ExclamationMark)
    {
        this.icon = icon;
        NodePresets.ApplyCircleIcon(this, icon);
        Size = TextureSize;
        ApplyStyle(ResolvedStyle);
    }

    /// <summary>当前显示的圆形图标类型。</summary>
    public CircleButtonIcon Icon
    {
        get => icon;
        set
        {
            if (icon == value)
                return;

            var previousTextureSize = TextureSize;
            icon = value;
            NodePresets.ApplyCircleIcon(this, value);
            if (Size == previousTextureSize)
                Size = TextureSize;
            ApplyStyle(ResolvedStyle);
        }
    }

    /// <summary>节点期望尺寸，默认与当前图标切片尺寸一致。</summary>
    public override Vector2 PreferredSize =>
        TextureSize != Vector2.Zero ?
            TextureSize :
            new Vector2(28.0f, 28.0f);

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style);
    }

    private void ApplyStyle(UIStyle style) =>
        AddColor = style.CircleIconAddColor / 255.0f;
}
