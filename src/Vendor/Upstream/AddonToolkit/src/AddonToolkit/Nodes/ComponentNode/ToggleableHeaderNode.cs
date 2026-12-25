using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>
///     可折叠或可切换的标题栏节点，供 <see cref="CollapsingHeaderNode" /> 与树形列表复用列头行。
/// </summary>
/// <remarks>
///     基于原生按钮组件实现，自带悬停、按下、禁用与手柄确认反馈，折叠状态变化只会触发一次回调。
/// </remarks>
public unsafe class ToggleableHeaderNode : ButtonBase
{
    private float arrowSize         = DEFAULT_ARROW_SIZE;
    private float contentSpacing    = DEFAULT_CONTENT_SPACING;
    private float horizontalPadding = DEFAULT_HORIZONTAL_PADDING;
    private float iconSize          = DEFAULT_ICON_SIZE;
    private float indent;
    private bool  showBackground = true;

    /// <summary>
    ///     构造一个标题栏节点，默认处于展开状态。
    /// </summary>
    public ToggleableHeaderNode()
    {
        SetInternalComponentType(ComponentType.Button);

        BackgroundNode = new NineGridNode();
        BackgroundNode.AttachNode(this);

        ToggleArrowNode = new ImageNode
        {
            WrapMode = WrapMode.Stretch
        };
        ToggleArrowNode.AttachNode(this);

        IconNode = new ImageNode
        {
            IsVisible = false,
            WrapMode  = WrapMode.Stretch
        };
        IconNode.AttachNode(this);

        LabelNode = new TextNode
        {
            AlignmentType = AlignmentType.Left,
            LineSpacing   = 14,
            Role          = UITextRole.Button
        };
        LabelNode.AddTextFlags(TextFlags.Ellipsis);
        LabelNode.AttachNode(this);

        SuffixTextNode = new TextNode
        {
            AlignmentType = AlignmentType.Right,
            IsVisible     = false,
            LineSpacing   = 14,
            Role          = UITextRole.Secondary
        };
        SuffixTextNode.AddTextFlags(TextFlags.Ellipsis);
        SuffixTextNode.AttachNode(this);

        ApplyStyle(ResolvedStyle);

        Data->Nodes[0]           = LabelNode.NodeID;
        Data->Nodes[1]           = BackgroundNode.NodeID;
        Component->SoundEffectId = DEFAULT_SOUND_EFFECT_ID;

        LoadTwoPartTimelines(this, BackgroundNode);

        InitializeComponentEvents();

        Height = PreferredSize.Y;
        UpdateLayout();
    }

    /// <summary>
    ///     获取标题栏底板节点。
    /// </summary>
    public NineGridNode BackgroundNode { get; }

    /// <summary>
    ///     获取表示展开或折叠状态的箭头节点。
    /// </summary>
    public ImageNode ToggleArrowNode { get; }

    /// <summary>
    ///     获取标题栏左侧图标节点，默认隐藏。
    /// </summary>
    public ImageNode IconNode { get; }

    /// <summary>
    ///     获取标题文本节点。
    /// </summary>
    public TextNode LabelNode { get; }

    /// <summary>
    ///     获取右对齐的附加文本节点，默认隐藏。
    /// </summary>
    public TextNode SuffixTextNode { get; }

    /// <summary>
    ///     获取当前是否处于折叠状态。
    /// </summary>
    public bool IsCollapsed { get; private set; }

    /// <summary>
    ///     折叠时执行的回调。
    /// </summary>
    public Action? OnCollapse { get; set; }

    /// <summary>
    ///     展开时执行的回调。
    /// </summary>
    public Action? OnUncollapse { get; set; }

    /// <summary>
    ///     折叠或展开切换后执行的回调，参数指示当前是否展开。
    /// </summary>
    public Action<bool>? OnToggle { get; set; }

    /// <summary>
    ///     获取或设置标题文本。
    /// </summary>
    public ReadOnlySeString String
    {
        get => LabelNode.String;
        set
        {
            LabelNode.String = value;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置标题文本的文本表 ID。
    /// </summary>
    public uint TextID
    {
        get => LabelNode.TextID;
        set
        {
            LabelNode.TextID = value;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置标题文本使用的文本表类型。
    /// </summary>
    public NodeData.SheetType SheetType
    {
        get => LabelNode.SheetType;
        set => LabelNode.SheetType = value;
    }

    /// <summary>
    ///     获取或设置右对齐的附加文本，设置为空值时隐藏。
    /// </summary>
    public ReadOnlySeString SuffixString
    {
        get => SuffixTextNode.String;
        set
        {
            SuffixTextNode.String    = value;
            SuffixTextNode.IsVisible = !value.IsEmpty;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置左侧图标 ID，设置为零时隐藏。
    /// </summary>
    public uint IconID
    {
        get => IconNode.IconID;
        set
        {
            IconNode.IconID    = value;
            IconNode.IsVisible = value is not 0;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置是否显示标题栏底板。
    /// </summary>
    public bool ShowBackground
    {
        get => showBackground;
        set
        {
            if (showBackground == value)
                return;

            showBackground           = value;
            BackgroundNode.IsVisible = value;
        }
    }

    /// <summary>
    ///     获取或设置标题文本相对图标右侧的缩进。
    /// </summary>
    public float Indent
    {
        get => indent;
        set
        {
            if (indent.Equals(value))
                return;

            indent = value;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置左右内边距。
    /// </summary>
    public float HorizontalPadding
    {
        get => horizontalPadding;
        set
        {
            if (horizontalPadding.Equals(value))
                return;

            horizontalPadding = value;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置箭头、图标与文本之间的间距。
    /// </summary>
    public float ContentSpacing
    {
        get => contentSpacing;
        set
        {
            if (contentSpacing.Equals(value))
                return;

            contentSpacing = value;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置折叠箭头的边长。
    /// </summary>
    public float ArrowSize
    {
        get => arrowSize;
        set
        {
            if (arrowSize.Equals(value))
                return;

            arrowSize = value;
            UpdateLayout();
        }
    }

    /// <summary>
    ///     获取或设置左侧图标的边长。
    /// </summary>
    public float IconSize
    {
        get => iconSize;
        set
        {
            if (iconSize.Equals(value))
                return;

            iconSize = value;
            UpdateLayout();
        }
    }

    /// <inheritdoc />
    public override Vector2 PreferredSize =>
        new(DEFAULT_PREFERRED_WIDTH, ResolvedStyle.CollapsingHeader.DefaultHeight);

    /// <inheritdoc />
    public override Vector2 MinimumSize => new(64.0f, ResolvedStyle.CollapsingHeader.DefaultHeight);

    /// <summary>
    ///     折叠标题栏。
    /// </summary>
    /// <param name="playSoundEffect">是否播放折叠音效。</param>
    public void Collapse
    (
        bool playSoundEffect = true
    ) =>
        SetCollapsed(true, playSoundEffect);

    /// <summary>
    ///     展开标题栏。
    /// </summary>
    /// <param name="playSoundEffect">是否播放展开音效。</param>
    public void Uncollapse
    (
        bool playSoundEffect = true
    ) =>
        SetCollapsed(false, playSoundEffect);

    /// <summary>
    ///     切换折叠状态。
    /// </summary>
    /// <param name="playSoundEffect">是否播放切换音效。</param>
    public void Toggle
    (
        bool playSoundEffect = true
    ) =>
        SetCollapsed(!IsCollapsed, playSoundEffect);

    /// <summary>
    ///     设置折叠状态，状态未变化时不触发任何回调。
    /// </summary>
    /// <param name="isCollapsed">目标折叠状态。</param>
    /// <param name="playSoundEffect">是否播放切换音效。</param>
    public void SetCollapsed
    (
        bool isCollapsed,
        bool playSoundEffect = true
    )
    {
        if (!IsEnabled ||
            IsCollapsed == isCollapsed)
            return;

        IsCollapsed = isCollapsed;
        ApplyCollapseState(playSoundEffect);

        if (isCollapsed)
        {
            OnCollapse?.Invoke();
            OnToggle?.Invoke(false);
        }
        else
        {
            OnUncollapse?.Invoke();
            OnToggle?.Invoke(true);
        }
    }

    /// <summary>
    ///     静默同步折叠状态，不播放音效也不触发任何回调。
    /// </summary>
    /// <param name="isCollapsed">目标折叠状态。</param>
    public void SetCollapsedSilently
    (
        bool isCollapsed
    )
    {
        if (IsCollapsed == isCollapsed)
            return;

        IsCollapsed = isCollapsed;
        ApplyCollapseState(false);
    }

    /// <inheritdoc />
    protected override void ClickHandler()
    {
        Toggle(playSoundEffect: false);
        base.ClickHandler();
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateLayout();
    }

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style);
    }

    private void ApplyStyle
    (
        UIStyle style
    )
    {
        var spec = style.CollapsingHeader;

        BackgroundNode.NineGrid  = spec.Background;
        BackgroundNode.IsVisible = showBackground;

        LabelNode.Role = spec.LabelRole;

        ToggleArrowNode.PartsList.Clear();
        ToggleArrowNode.AddPart(spec.ExpandedArrow.ToPart()                         ?? new Classes.Part());
        ToggleArrowNode.AddPart(spec.CollapsedArrow.ToPart(COLLAPSED_ARROW_PART_ID) ?? new Classes.Part());

        ApplyCollapseState(false);
        UpdateLayout();
    }

    private void ApplyCollapseState
    (
        bool playSoundEffect
    )
    {
        ToggleArrowNode.PartID = IsCollapsed ?
                                     COLLAPSED_ARROW_PART_ID :
                                     EXPANDED_ARROW_PART_ID;

        if (playSoundEffect &&
            Component->SoundEffectId is not -1)
            Component->PlaySoundEffect();
    }

    private void UpdateLayout()
    {
        var height = Height;

        BackgroundNode.Position = Vector2.Zero;
        BackgroundNode.Size     = Size;

        var effectiveArrowSize = MathF.Min(arrowSize, height);
        var arrowY             = (height - effectiveArrowSize) * 0.5f;

        ToggleArrowNode.Position = new Vector2(horizontalPadding,  arrowY);
        ToggleArrowNode.Size     = new Vector2(effectiveArrowSize, effectiveArrowSize);

        var cursorX = horizontalPadding + effectiveArrowSize + contentSpacing;

        if (IconNode.IsVisible)
        {
            var effectiveIconSize = MathF.Min(iconSize, height);

            IconNode.Position =  new Vector2(cursorX,           (height - effectiveIconSize) * 0.5f);
            IconNode.Size     =  new Vector2(effectiveIconSize, effectiveIconSize);
            cursorX           += effectiveIconSize + contentSpacing;
        }

        var labelRight = Width - horizontalPadding;

        if (SuffixTextNode.IsVisible)
        {
            var suffixWidth = MathF.Min(SuffixTextNode.GetTextDrawSize().X, MathF.Max(0.0f, labelRight - cursorX));
            var suffixX     = MathF.Max(cursorX, labelRight - suffixWidth);

            SuffixTextNode.Position = new Vector2(suffixX,     0.0f);
            SuffixTextNode.Size     = new Vector2(suffixWidth, height);
            labelRight              = suffixX - contentSpacing;
        }

        var labelX = cursorX + indent;

        LabelNode.Position = new Vector2(labelX, 0.0f);
        LabelNode.Size     = Vector2.Max(Vector2.Zero, new Vector2(labelRight - labelX, height));
    }

    #region 常量

    private const uint  COLLAPSED_ARROW_PART_ID    = 1;
    private const float DEFAULT_ARROW_SIZE         = 24.0f;
    private const float DEFAULT_CONTENT_SPACING    = 4.0f;
    private const float DEFAULT_HORIZONTAL_PADDING = 4.0f;
    private const float DEFAULT_ICON_SIZE          = 20.0f;
    private const float DEFAULT_PREFERRED_WIDTH    = 200.0f;
    private const short DEFAULT_SOUND_EFFECT_ID    = 1;
    private const uint  EXPANDED_ARROW_PART_ID     = 0;

    #endregion
}
