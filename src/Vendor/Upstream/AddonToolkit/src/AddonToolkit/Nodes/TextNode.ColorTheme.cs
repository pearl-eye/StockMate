using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public unsafe partial class TextNode
{
    private ByteColor previousTextColor;
    private ByteColor previousOutlineColor;
    private ByteColor previousBackgroundColor;
    private bool      textStyleChangedOnThemeRefresh;

    /// <summary>
    /// 绑定正文颜色使用的 UIColor 行号。直接设置 TextColor 会取消绑定。
    /// </summary>
    public uint? TextColorID
    {
        get;
        set
        {
            MarkOverride(TextStyleOverride.TextColor);
            field = value;
            if (value is not { } colorID)
                return;

            Node->TextColor   = AtkUIColorHolder.Instance()->GetColorByte(colorID, ResolvedStyle.UseThemeColor);
            previousTextColor = Node->TextColor;
            Node->IsDirty     = true;
        }
    }

    /// <summary>
    /// 绑定描边颜色使用的 UIColor 行号。直接设置 TextOutlineColor 会取消绑定。
    /// </summary>
    public uint? TextOutlineColorID
    {
        get;
        set
        {
            MarkOverride(TextStyleOverride.OutlineColor);
            field = value;
            if (value is not { } colorID)
                return;

            Node->EdgeColor      = AtkUIColorHolder.Instance()->GetColorByte(colorID, ResolvedStyle.UseThemeColor);
            previousOutlineColor = Node->EdgeColor;
            Node->IsDirty        = true;
        }
    }

    /// <summary>
    /// 绑定背景颜色使用的 UIColor 行号。直接设置 BackgroundColor 会取消绑定。
    /// </summary>
    public uint? BackgroundColorID
    {
        get;
        set
        {
            field = value;
            if (value is not { } colorID)
                return;

            Node->BackgroundColor   = AtkUIColorHolder.Instance()->GetColorByte(colorID, ResolvedStyle.UseThemeColor);
            previousBackgroundColor = Node->BackgroundColor;
            Node->IsDirty           = true;
        }
    }

    /// <summary>
    /// 是否根据当前主题启用默认主题的文字浮雕。
    /// </summary>
    public bool UseThemeEmboss
    {
        get;
        set
        {
            MarkOverride(TextStyleOverride.Emboss);
            field = value;
            if (!value)
                return;

            if (!ResolvedStyle.UseThemeColor ||
                AtkStage.Instance()->AtkUIColorHolder->ActiveColorThemeType == 0)
                Node->TextFlags |= TextFlags.Emboss;
            else
                Node->TextFlags &= ~TextFlags.Emboss;

            Node->IsDirty = true;
        }
    }

    internal bool ConsumeTextStyleChanged()
    {
        if (!textStyleChangedOnThemeRefresh)
            return false;

        textStyleChangedOnThemeRefresh = false;
        return true;
    }

    /// <inheritdoc />
    protected override void OnColorThemeChanged()
    {
        base.OnColorThemeChanged();

        textStyleChangedOnThemeRefresh = RefreshThemeColors(ResolvedStyle.UseThemeColor);
    }

    private bool RefreshThemeColors(bool useThemeColor)
    {
        if (IsDisposed ||
            Node == null)
            return false;

        var changed = false;

        if (TextColorID is { } textColorID)
            changed |= AddonThemeManager.RefreshColor(ref Node->TextColor, textColorID, ref previousTextColor, useThemeColor);

        if (TextOutlineColorID is { } outlineColorID)
            changed |= AddonThemeManager.RefreshColor(ref Node->EdgeColor, outlineColorID, ref previousOutlineColor, useThemeColor);

        if (BackgroundColorID is { } backgroundColorID)
            changed |= AddonThemeManager.RefreshColor(ref Node->BackgroundColor, backgroundColorID, ref previousBackgroundColor, useThemeColor);

        if (UseThemeEmboss)
        {
            var previousFlags = Node->TextFlags;

            if (!useThemeColor ||
                AtkStage.Instance()->AtkUIColorHolder->ActiveColorThemeType == 0)
                Node->TextFlags |= TextFlags.Emboss;
            else
                Node->TextFlags &= ~TextFlags.Emboss;

            if (Node->TextFlags != previousFlags)
                changed = true;
        }

        if (changed)
            Node->IsDirty = true;

        return changed;
    }
}
