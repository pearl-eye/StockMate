using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Addons;

/// <summary>
///     模仿原生 InputString 界面、用于输入文本的对话框，支持单行与多行输入。
/// </summary>
[method: SetsRequiredMembers]
public sealed unsafe class InputStringAddon
(
    ReadOnlySeString prompt
) : DialogAddon(INTERNAL_NAME, prompt)
{
    /// <summary>获取或设置输入框上方的说明文本。</summary>
    public ReadOnlySeString? Label { get; init; }

    /// <summary>获取或设置输入框的初始文本。</summary>
    public ReadOnlySeString? DefaultText { get; init; }

    /// <summary>获取或设置输入框为空时显示的占位文本。</summary>
    public string? Placeholder { get; init; }

    /// <summary>获取或设置允许输入的最大字符数，为 0 时不限制。</summary>
    public int MaxCharacters { get; init; }

    /// <summary>获取或设置允许输入的最大行数，大于 1 时启用多行输入。</summary>
    public uint MaxLines { get; init; } = 1;

    /// <summary>获取或设置是否允许提交空文本，默认允许。</summary>
    public bool AllowEmpty { get; init; } = true;

    /// <summary>获取或设置对话框的窗口宽度。</summary>
    public float WindowWidth { get; init; } = 606.0f;

    /// <summary>获取或设置确认按钮的自定义文本；为空时使用原生文本。</summary>
    public ReadOnlySeString? ConfirmButtonText { get; init; }

    /// <summary>获取或设置取消按钮的自定义文本；为空时使用原生文本。</summary>
    public ReadOnlySeString? CancelButtonText { get; init; }

    /// <summary>获取或设置确认输入时触发的回调，参数为最终文本。</summary>
    public Action<ReadOnlySeString>? OnConfirmed { get; set; }

    /// <summary>获取或设置取消输入时触发的回调。</summary>
    public Action? OnCancelled { get; set; }

    /// <summary>获取当前输入框中的文本。</summary>
    public ReadOnlySeString Value =>
        InputNode is { } inputNode ?
            inputNode.String :
            default;

    /// <inheritdoc />
    protected override float DialogWidth => WindowWidth;

    /// <inheritdoc />
    protected override float MinimumDialogHeight => 130.0f;

    /// <inheritdoc />
    protected override LayoutEdges DialogPadding => new(17.0f, 15.0f, 17.0f, 18.0f);

    private TextInputNode? InputNode { get; set; }

    private ButtonNode? ConfirmButton { get; set; }

    /// <inheritdoc />
    protected override void ValidateOptions()
    {
        base.ValidateOptions();

        if (MaxCharacters < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxCharacters), MaxCharacters, null);

        if (MaxLines is < 1 or > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(MaxLines), MaxLines, null);

        if (!float.IsFinite(WindowWidth) ||
            WindowWidth < MINIMUM_WINDOW_WIDTH)
            throw new ArgumentOutOfRangeException(nameof(WindowWidth), WindowWidth, null);
    }

    /// <inheritdoc />
    protected override void OnSetupDialog
    (
        AtkUnitBase*   addon,
        FlexLayoutNode rootLayout
    )
    {
        rootLayout.AddNode
        (
            CreatePromptNode(Prompt, 8, 14, 21),
            new LayoutItemOptions
            {
                Margin = new LayoutEdges(0.0f, 0.0f, 0.0f, 18.0f)
            }
        );

        if (Label is { } label)
        {
            var labelNode = new TextNode
            {
                Role          = UITextRole.Secondary,
                AlignmentType = AlignmentType.Left,
                Width         = GetContentWidth()
            };

            labelNode.RemoveTextFlags(TextFlags.Emboss);
            labelNode.String = label;
            labelNode.Height = labelNode.GetTextDrawSize().Y;

            rootLayout.AddNode
            (
                labelNode,
                new LayoutItemOptions
                {
                    Margin = new LayoutEdges(0.0f, 0.0f, 0.0f, 16.0f)
                }
            );
        }

        var isMultiLine = MaxLines > 1;

        InputNode = new TextInputNode(isMultiLine)
        {
            Size = new Vector2
            (
                GetContentWidth(),
                isMultiLine ?
                    56.0f :
                    28.0f
            ),
            PlaceholderString = Placeholder,
            MaxCharacters     = MaxCharacters,
            MaxLines          = MaxLines,
            ShowLimitText     = MaxCharacters > 0,
            AutoUpdateHeight  = isMultiLine,
            OnInputComplete   = _ => Confirm(),
            OnEscapeEntered   = Cancel,
            OnInputReceived   = _ => UpdateConfirmState(),
            HeightChanged     = _ => UpdateDialogSize(),
            IsInitialFocus    = true
        };

        if (DefaultText is { } defaultText)
            InputNode.String = defaultText;

        rootLayout.AddNode
        (
            InputNode,
            new LayoutItemOptions
            {
                Margin = new LayoutEdges(0.0f, 0.0f, 0.0f, 10.0f)
            }
        );

        var buttonRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            Justify     = LayoutJustify.Center,
            ItemSpacing = 8.0f,
            AutoSize    = LayoutAutoSize.Height
        };

        ConfirmButton = CreateDialogButton(572, ConfirmButtonText, Confirm);
        buttonRow.AddNode(ConfirmButton);
        buttonRow.AddNode(CreateDialogButton(2, CancelButtonText, Cancel));
        rootLayout.AddNode(buttonRow);

        UpdateConfirmState();
    }

    /// <inheritdoc />
    protected override void OnFinalize
    (
        AtkUnitBase* addon
    )
    {
        base.OnFinalize(addon);

        InputNode     = null;
        ConfirmButton = null;
    }

    private void UpdateConfirmState()
    {
        if (AllowEmpty ||
            ConfirmButton is null)
            return;

        ConfirmButton.IsEnabled = InputNode is { } inputNode &&
                                  !string.IsNullOrEmpty(inputNode.String.ToString());
    }

    private void Confirm()
    {
        var value = Value;

        if (!AllowEmpty &&
            string.IsNullOrEmpty(value.ToString()))
            return;

        CompleteAndClose(OnConfirmed, value);
    }

    private void Cancel() =>
        CompleteAndClose(OnCancelled);

    #region 常量

    private const string INTERNAL_NAME        = "AddonToolkitInputString";
    private const float  MINIMUM_WINDOW_WIDTH = 260.0f;

    #endregion
}
