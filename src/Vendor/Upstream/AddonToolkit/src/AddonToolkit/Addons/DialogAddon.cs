using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Addons;

/// <summary>
///     原生对话框风格界面的基类，统一窗口外观、内容布局、屏幕定位与关闭回调。
/// </summary>
public abstract unsafe class DialogAddon : NativeAddon
{
    private bool hasCompleted;

    [SetsRequiredMembers]
    protected DialogAddon
    (
        string           internalName,
        ReadOnlySeString prompt
    )
    {
        InternalName              = internalName;
        Title                     = string.Empty;
        ContentPadding            = Vector2.Zero;
        Prompt                    = prompt;
        OpenInBounds              = true;
        RespectCloseAll           = true;
        DisableClamping           = false;
        EnableContextMenu         = false;
        DisableScaleContextOption = true;
        RememberClosePosition     = false;
    }

    /// <summary>获取对话框的提示文本。</summary>
    public ReadOnlySeString Prompt { get; }

    /// <summary>获取或设置提示文本的对齐方式，默认为左对齐。</summary>
    public AlignmentType PromptAlignment { get; init; } = AlignmentType.Left;

    /// <summary>获取或设置对话框的锚定位置；为空时显示在屏幕中央。</summary>
    public AddonPosition? InitialPosition { get; init; }

    /// <summary>获取或设置是否启用打开与关闭过渡动画，默认启用。</summary>
    public bool UseTransition { get; init; } = true;

    /// <summary>获取或设置对话框关闭时触发的回调（无论确认、取消或直接关闭，均在结果回调之后触发一次）。</summary>
    public Action? OnClosed { get; set; }

    /// <summary>获取内容布局的根容器。</summary>
    protected FlexLayoutNode? RootLayout { get; private set; }

    /// <summary>获取对话框的窗口宽度。</summary>
    protected abstract float DialogWidth { get; }

    /// <summary>获取对话框的最小窗口高度。</summary>
    protected virtual float MinimumDialogHeight => 96.0f;

    /// <summary>获取对话框内容区域的内边距。</summary>
    protected virtual LayoutEdges DialogPadding => new(28.0f, 22.0f, 28.0f, 18.0f);

    /// <inheritdoc />
    protected override bool UsesWindowConfiguration => false;

    /// <inheritdoc />
    public override void Open()
    {
        ValidateOptions();
        base.Open();
    }

    /// <inheritdoc />
    protected override void OnSetup
    (
        AtkUnitBase*   addon,
        Span<AtkValue> atkValueSpan
    )
    {
        hasCompleted = false;

        if (UseTransition)
        {
            addon->SetOpenTransition(0.1f, 0, 30, 1.0f);
            addon->SetCloseTransition(0.1f, 0, 30, 1.0f);
        }

        if (WindowNode is { } window)
        {
            window.ShowCloseButton               = true;
            window.ShowConfigButton              = false;
            window.ShowHelpButton                = false;
            window.HeaderContainerNode.IsVisible = true;
            window.HeaderCollisionNode.IsVisible = true;
            window.TitleNode.IsVisible           = false;
            window.SubtitleNode.IsVisible        = false;
            window.DividingLineNode.IsVisible    = false;
        }

        RootLayout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Vertical,
            CrossAlign  = LayoutAlignment.Stretch,
            Padding     = DialogPadding,
            AutoSize    = LayoutAutoSize.Height
        };

        using (RootLayout.SuspendLayout())
            OnSetupDialog(addon, RootLayout);

        RootLayout.AttachNode(this);

        UpdateDialogSize();
    }

    /// <inheritdoc />
    protected override void OnSetupComplete
    (
        AtkUnitBase* addon
    )
    {
        var screenSize  = (Vector2)AtkStage.Instance()->ScreenSize;
        var addonSize   = new Vector2(addon->GetScaledWidth(true), addon->GetScaledHeight(true));
        var maxPosition = Vector2.Max(Vector2.Zero, screenSize - addonSize);

        SetWindowPosition
        (
            InitialPosition is null ?
                maxPosition / 2.0f :
                Vector2.Clamp(GetAnchoredPosition(InitialPosition, addonSize), Vector2.Zero, maxPosition)
        );
    }

    /// <inheritdoc />
    protected override void OnHide
    (
        AtkUnitBase* addon
    )
    {
        if (TryMarkCompleted())
            NotifyClosed();
    }

    /// <inheritdoc />
    protected override void OnFinalize
    (
        AtkUnitBase* addon
    ) =>
        RootLayout = null;

    /// <summary>在内容布局中创建对话框的各个节点。</summary>
    /// <param name="addon">正在初始化的原生界面。</param>
    /// <param name="rootLayout">对话框的内容布局根容器。</param>
    protected abstract void OnSetupDialog
    (
        AtkUnitBase*   addon,
        FlexLayoutNode rootLayout
    );

    /// <summary>校验对话框参数，默认校验锚定位置的坐标是否有效。</summary>
    protected virtual void ValidateOptions()
    {
        if (InitialPosition is not { Position: var position })
            return;

        if (!float.IsFinite(position.X) ||
            !float.IsFinite(position.Y))
            throw new ArgumentOutOfRangeException(nameof(InitialPosition), InitialPosition, null);
    }

    /// <summary>标记对话框已完成交互，返回是否为首次标记。</summary>
    protected bool TryMarkCompleted()
    {
        if (hasCompleted)
            return false;

        hasCompleted = true;
        return true;
    }

    /// <summary>触发 <see cref="OnClosed" /> 回调。</summary>
    protected void NotifyClosed() =>
        OnClosed?.Invoke();

    /// <summary>标记对话框已完成，关闭窗口并依次触发结果回调与 <see cref="OnClosed" />。</summary>
    /// <param name="resultCallback">在关闭后、<see cref="OnClosed" /> 之前触发的结果回调。</param>
    protected void CompleteAndClose(Action? resultCallback = null)
    {
        if (!TryMarkCompleted())
            return;

        Close();
        resultCallback?.Invoke();
        NotifyClosed();
    }

    /// <summary>标记对话框已完成，关闭窗口并依次触发带结果值的回调与 <see cref="OnClosed" />。</summary>
    /// <typeparam name="T">结果值类型。</typeparam>
    /// <param name="resultCallback">在关闭后、<see cref="OnClosed" /> 之前触发的结果回调。</param>
    /// <param name="result">传递给结果回调的值。</param>
    protected void CompleteAndClose<T>
    (
        Action<T>? resultCallback,
        T          result
    )
    {
        if (!TryMarkCompleted())
            return;

        Close();
        resultCallback?.Invoke(result);
        NotifyClosed();
    }

    /// <summary>按内容布局的当前高度重新计算窗口尺寸与内容区域。</summary>
    protected void UpdateDialogSize()
    {
        if (RootLayout is null)
            return;

        RootLayout.Position = Vector2.Zero;
        RootLayout.Width    = DialogWidth;
        RootLayout.RecalculateLayout();

        SetWindowSize(DialogWidth, MathF.Max(MinimumDialogHeight, RootLayout.Height));
    }

    /// <summary>获取内容区域的可用宽度。</summary>
    protected float GetContentWidth() =>
        DialogWidth - DialogPadding.HorizontalTotal;

    /// <summary>创建对齐到对话框文本区域的提示节点，并按文本内容测量高度。</summary>
    /// <param name="prompt">提示文本。</param>
    /// <param name="textColorID">文字使用的界面颜色行号。</param>
    /// <param name="fontSize">字号。</param>
    /// <param name="lineSpacing">行距。</param>
    protected TextNode CreatePromptNode
    (
        ReadOnlySeString prompt,
        uint             textColorID,
        uint             fontSize,
        uint             lineSpacing
    )
    {
        var node = new TextNode
        {
            Role          = UITextRole.Body,
            FontSize      = fontSize,
            LineSpacing   = lineSpacing,
            TextColorID   = textColorID,
            AlignmentType = PromptAlignment
        };

        node.RemoveTextFlags(TextFlags.Emboss);
        node.AddTextFlags(TextFlags.WordWrap, TextFlags.MultiLine);
        node.String = prompt;
        node.Width  = GetContentWidth();
        node.Height = node.GetTextDrawSize().Y;

        return node;
    }

    /// <summary>创建使用原生按钮样式与文本的对话框按钮。</summary>
    /// <param name="defaultTextID">按钮默认文本在 Addon 表中的行号。</param>
    /// <param name="text">自定义按钮文本；为空时使用原生文本。</param>
    /// <param name="onClick">点击按钮时触发的回调。</param>
    protected static ButtonNode CreateDialogButton
    (
        uint              defaultTextID,
        ReadOnlySeString? text,
        Action            onClick
    )
    {
        var button = new ButtonNode
        {
            Size      = new Vector2(100.0f, 28.0f),
            SheetType = NodeData.SheetType.Addon,
            TextID    = defaultTextID,
            OnClick   = onClick
        };

        if (text is not { } customText)
            return button;

        button.TextID = 0;
        button.String = customText;

        return button;
    }

    private static Vector2 GetAnchoredPosition
    (
        AddonPosition addonPosition,
        Vector2       addonSize
    )
    {
        var offset = addonPosition.Alignment switch
        {
            AddonPositionAlignment.TopLeft   => Vector2.Zero,
            AddonPositionAlignment.TopCenter => new(addonSize.X / 2.0f, 0.0f),
            AddonPositionAlignment.TopRight => addonSize with
            {
                Y = 0.0f
            },
            AddonPositionAlignment.RightCenter => addonSize with
            {
                Y = addonSize.Y / 2.0f
            },
            AddonPositionAlignment.BottomRight => new(addonSize.X, addonSize.Y),
            AddonPositionAlignment.BottomCenter => addonSize with
            {
                X = addonSize.X / 2.0f
            },
            AddonPositionAlignment.BottomLeft => addonSize with
            {
                X = 0.0f
            },
            AddonPositionAlignment.LeftCenter => new(0.0f, addonSize.Y / 2.0f),
            AddonPositionAlignment.Center     => new(addonSize.X       / 2.0f, addonSize.Y / 2.0f),
            _                                 => Vector2.Zero
        };

        return addonPosition.Position - offset;
    }
}
