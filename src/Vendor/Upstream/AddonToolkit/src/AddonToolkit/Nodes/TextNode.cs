using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.BaseTypes;
using Dalamud.Utility;
using Lumina.Data.Parsing.Uld;
using Lumina.Text;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>
///     Implementation of the games TextNode.
/// </summary>
public unsafe partial class TextNode : NodeBase<AtkTextNode>
{
    private ReadOnlySeString originalString;
    private ReadOnlySeString renderedText;

    /// <summary>
    ///     Constructs a new <see cref="TextNode" />
    /// </summary>
    /// <remarks>
    ///     This will default various properties to standard values
    ///     and colors for the theme that was active when this was constructed.
    /// </remarks>
    public TextNode() : base(NodeType.Text)
    {
        AlignmentType = AlignmentType.TopLeft;
        ApplyRoleStyle(ResolvedStyle);
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateText();
    }

    public Vector4 TextColor
    {
        get => Node->TextColor.ToVector4();
        set
        {
            MarkOverride(TextStyleOverride.TextColor);
            TextColorID     = null;
            Node->TextColor = value.ToByteColor();
        }
    }

    public Vector4 TextOutlineColor
    {
        get => Node->EdgeColor.ToVector4();
        set
        {
            MarkOverride(TextStyleOverride.OutlineColor);
            TextOutlineColorID = null;
            Node->EdgeColor    = value.ToByteColor();
        }
    }

    public Vector4 BackgroundColor
    {
        get => Node->BackgroundColor.ToVector4();
        set
        {
            BackgroundColorID     = null;
            Node->BackgroundColor = value.ToByteColor();
        }
    }

    public uint SelectStart
    {
        get => Node->SelectStart;
        set => Node->SelectStart = value;
    }

    public uint SelectEnd
    {
        get => Node->SelectEnd;
        set => Node->SelectEnd = value;
    }

    public AlignmentType AlignmentType
    {
        get => Node->AlignmentType;
        set
        {
            if (Node->AlignmentType == value) return;

            Node->SetAlignment(value);
            UpdateText();
        }
    }

    public FontType FontType
    {
        get => Node->FontType;
        set
        {
            MarkOverride(TextStyleOverride.FontType);
            if (Node->FontType == value) return;

            Node->SetFont(value);
            UpdateText();
        }
    }

    public TextFlags TextFlags
    {
        get => Node->TextFlags;
        set
        {
            MarkOverride(TextStyleOverride.TextFlags | TextStyleOverride.Emboss);
            if (Node->TextFlags == value) return;

            Node->TextFlags = value;
            UseThemeEmboss  = (value & TextFlags.Emboss) != 0;
            UpdateText();
        }
    }

    public uint FontSize
    {
        get => Node->FontSize;
        set
        {
            MarkOverride(TextStyleOverride.FontSize);
            if (Node->FontSize == value) return;

            Node->FontSize = (byte)value;
            UpdateText();
        }
    }

    public uint LineSpacing
    {
        get => Node->LineSpacing;
        set
        {
            MarkOverride(TextStyleOverride.LineSpacing);
            if (Node->LineSpacing == value) return;

            Node->LineSpacing = (byte)value;
            UpdateText();
        }
    }

    public uint CharSpacing
    {
        get => Node->CharSpacing;
        set
        {
            if (Node->CharSpacing == value) return;

            Node->CharSpacing = (byte)value;
            UpdateText();
        }
    }

    public NodeData.SheetType SheetType
    {
        get => (NodeData.SheetType)Node->SheetType;
        set => Node->SheetType = (byte)value;
    }

    public uint TextID
    {
        get => Node->TextId;
        set => Node->TextId = value;
    }

    public ReadOnlySeString String
    {
        get => new(Node->GetText().AsSpan());
        set
        {
            UpdateText(value);
            OnStringUpdated?.Invoke();
        }
    }

    /// <summary>
    ///     Action that is invoked when <see cref="String" /> is written to.
    /// </summary>
    public Action? OnStringUpdated { get; set; }

    public void AddTextFlags
    (
        params TextFlags[] flags
    )
    {
        MarkOverride(TextStyleOverride.TextFlags);

        foreach (var flag in flags)
        {
            Node->TextFlags |= flag;

            if ((flag & TextFlags.Emboss) != 0)
            {
                MarkOverride(TextStyleOverride.Emboss);
                UseThemeEmboss = true;
            }
        }

        UpdateText();
    }

    public void RemoveTextFlags
    (
        params TextFlags[] flags
    )
    {
        MarkOverride(TextStyleOverride.TextFlags);

        foreach (var flag in flags)
        {
            Node->TextFlags &= ~flag;

            if ((flag & TextFlags.Emboss) != 0)
            {
                MarkOverride(TextStyleOverride.Emboss);
                UseThemeEmboss = false;
            }
        }

        UpdateText();
    }

    public void SetNumber
    (
        int  number,
        bool showCommas   = false,
        bool showPlusSign = false,
        int  digits       = 0,
        bool zeroPad      = false
    )
    {
        var previousVisible = ResNode->NodeFlags.HasFlag(NodeFlags.Visible);
        var previousSize    = ResNode->Size;

        Node->SetNumber(number, showCommas, showPlusSign, (byte)digits, zeroPad);

        if (ResNode->NodeFlags.HasFlag(NodeFlags.Visible) != previousVisible ||
            ResNode->Size                                 != previousSize)
            NotifyParentLayoutInvalidated();
    }

    /// <summary>
    ///     测量指定文本在当前字体、字号与排版设置下的绘制尺寸。
    /// </summary>
    /// <param name="text">要测量的文本内容。</param>
    /// <param name="considerScale">
    ///     是否计入节点渲染变换矩阵（<see cref="AtkResNode.Transform" />）的累积缩放（包含节点自身缩放、父级与窗口缩放及全局界面缩放），默认为 <see langword="false" />。
    ///     <list type="bullet">
    ///         <item>
    ///             <description>
    ///                 <see langword="false" />：返回节点本地逻辑坐标系下的未缩放尺寸，适用于绝大多数原生界面内部布局计算（如设置节点 <see cref="NodeBase.Width" />/<see cref="NodeBase.Height" />/<see cref="NodeBase.Size" />、排布同级节点相对坐标、计算窗口内容尺寸，或与节点逻辑尺寸比较以裁剪或缩减字号）。
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 <see langword="true" />：返回乘以累积缩放倍率后的屏幕实际绘制像素尺寸，适用于需要与屏幕像素坐标对齐的外部绘制或边界计算（如 ImGui 覆盖层叠加绘制、屏幕空间命中检测等；节点尚未挂入已渲染界面树或变换矩阵未刷新时可能未反映最终缩放）。
    ///             </description>
    ///         </item>
    ///     </list>
    /// </param>
    /// <returns>文本的绘制宽高。</returns>
    public Vector2 GetTextDrawSize
    (
        ReadOnlySeString text,
        bool             considerScale = false
    )
    {
        using var _ = SeStringBuilder.Rent(out var builder);

        ushort sizeX = 0;
        ushort sizeY = 0;

        fixed (byte* ptr = builder.Append(text).GetViewAsSpan())
            Node->GetTextDrawSize(&sizeX, &sizeY, ptr, considerScale: considerScale);

        return new Vector2(sizeX, sizeY);
    }

    /// <summary>
    ///     测量节点当前文本在当前字体、字号与排版设置下的绘制尺寸。
    /// </summary>
    /// <param name="considerScale">
    ///     是否计入节点渲染变换矩阵（<see cref="AtkResNode.Transform" />）的累积缩放（包含节点自身缩放、父级与窗口缩放及全局界面缩放），默认为 <see langword="false" />。
    ///     <list type="bullet">
    ///         <item>
    ///             <description>
    ///                 <see langword="false" />：返回节点本地逻辑坐标系下的未缩放尺寸，适用于绝大多数原生界面内部布局计算（如设置节点 <see cref="NodeBase.Width" />/<see cref="NodeBase.Height" />/<see cref="NodeBase.Size" />、排布同级节点相对坐标、计算窗口内容尺寸，或与节点逻辑尺寸比较以裁剪或缩减字号）。
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 <see langword="true" />：返回乘以累积缩放倍率后的屏幕实际绘制像素尺寸，适用于需要与屏幕像素坐标对齐的外部绘制或边界计算（如 ImGui 覆盖层叠加绘制、屏幕空间命中检测等；节点尚未挂入已渲染界面树或变换矩阵未刷新时可能未反映最终缩放）。
    ///             </description>
    ///         </item>
    ///     </list>
    /// </param>
    /// <returns>当前文本的绘制宽高。</returns>
    public Vector2 GetTextDrawSize
    (
        bool considerScale = false
    )
    {
        ushort sizeX = 0;
        ushort sizeY = 0;

        Node->GetTextDrawSize(&sizeX, &sizeY, considerScale: considerScale);

        return new Vector2(sizeX, sizeY);
    }

    /// <summary>
    ///     根据当前的 <see cref="String" /> 宽度和节点宽度，自动<b>缩小</b> <see cref="FontSize" /> 到合适的宽度。
    /// </summary>
    /// <remarks><see cref="FontSize" />最小会为 1。</remarks>
    public void AutoAdjustTextSize()
    {
        while (FontSize > 1 && GetTextDrawSize(String).X > Size.X)
            FontSize--;
    }

    internal void UpdateText(ReadOnlySeString? text = null)
    {
        var previousVisible = ResNode->NodeFlags.HasFlag(NodeFlags.Visible);
        var previousSize    = ResNode->Size;
        var currentText     = Node->GetText().AsReadOnlySeString();

        if (text is { } source)
            originalString = source;
        else if (!currentText.Equals(renderedText))
            originalString = currentText;

        using var _ = SeStringBuilder.Rent(out var builder);
        Node->SetText(builder.Append(originalString).GetViewAsSpan());

        currentText = Node->GetText().AsReadOnlySeString();
        if (!currentText.Equals(renderedText))
            renderedText = currentText;

        if (ResNode->NodeFlags.HasFlag(NodeFlags.Visible) != previousVisible ||
            ResNode->Size                                 != previousSize)
            NotifyParentLayoutInvalidated();
    }
}
