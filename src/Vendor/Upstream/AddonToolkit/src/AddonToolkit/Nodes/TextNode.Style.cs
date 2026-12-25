using System.Numerics;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public unsafe partial class TextNode
{
    private UITextRole        role = UITextRole.Body;
    private TextStyleOverride explicitOverrides;
    private bool              isApplyingRoleStyle;

    /// <summary>文字的语义用途，默认为正文；变更或所属界面风格变更时自动刷新未手动覆写的文字样式。</summary>
    public UITextRole Role
    {
        get => role;
        set
        {
            if (role == value)
                return;

            role = value;
            ApplyRoleStyle(ResolvedStyle);
        }
    }

    /// <summary>清除全部手动覆写标记，并按当前风格与语义角色重新应用文字样式。</summary>
    public void ResetStyleOverrides()
    {
        explicitOverrides = TextStyleOverride.None;
        ApplyRoleStyle(ResolvedStyle);
    }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyRoleStyle(style);

        if ((explicitOverrides & (TextStyleOverride.TextColor | TextStyleOverride.OutlineColor | TextStyleOverride.Emboss)) != 0 ||
            BackgroundColorID is not null)
            RefreshThemeColors(style.UseThemeColor);
    }

    internal void ApplyRoleStyle(UIStyle style)
    {
        if (IsDisposed ||
            Node == null)
            return;

        var spec = style.GetTextStyle(role);
        isApplyingRoleStyle = true;

        try
        {
            if ((explicitOverrides & TextStyleOverride.FontType) == 0 &&
                Node->FontType                                   != spec.FontType)
                Node->SetFont(spec.FontType);

            if ((explicitOverrides & TextStyleOverride.FontSize) == 0)
                Node->FontSize = spec.FontSize;

            if ((explicitOverrides & TextStyleOverride.LineSpacing) == 0)
                Node->LineSpacing = (byte)spec.LineSpacing;

            if ((explicitOverrides & TextStyleOverride.TextColor) == 0)
                TextColorID = spec.TextColorID;

            if ((explicitOverrides & TextStyleOverride.OutlineColor) == 0)
            {
                if (spec.TextOutlineColorID is { } outlineColorID)
                    TextOutlineColorID = outlineColorID;
                else
                    TextOutlineColor = Vector4.Zero;
            }

            if ((explicitOverrides & TextStyleOverride.TextFlags) == 0)
                Node->TextFlags = spec.TextFlags;

            if ((explicitOverrides & TextStyleOverride.Emboss) == 0)
            {
                UseThemeEmboss = spec.UseThemeEmboss;
                if (!spec.UseThemeEmboss &&
                    (spec.TextFlags & TextFlags.Emboss) == 0)
                    Node->TextFlags &= ~TextFlags.Emboss;
            }

            Node->IsDirty = true;
            UpdateText();
        }
        finally
        {
            isApplyingRoleStyle = false;
        }
    }

    private void MarkOverride(TextStyleOverride flag)
    {
        if (!isApplyingRoleStyle)
            explicitOverrides |= flag;
    }

    [Flags]
    private enum TextStyleOverride : byte
    {
        None         = 0,
        FontType     = 1 << 0,
        FontSize     = 1 << 1,
        LineSpacing  = 1 << 2,
        TextColor    = 1 << 3,
        OutlineColor = 1 << 4,
        TextFlags    = 1 << 5,
        Emboss       = 1 << 6
    }
}
