using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Addons;

/// <summary>
///     模仿原生 InputNumeric 界面、用于输入整数的对话框。
/// </summary>
[method: SetsRequiredMembers]
public sealed unsafe class InputNumericAddon
(
    ReadOnlySeString prompt
) : DialogAddon(INTERNAL_NAME, prompt)
{
    /// <summary>获取或设置输入框的初始值。</summary>
    public int InitialValue { get; init; }

    /// <summary>获取或设置允许输入的最小值。</summary>
    public int Min { get; init; }

    /// <summary>获取或设置允许输入的最大值。</summary>
    public int Max { get; init; } = int.MaxValue;

    /// <summary>获取或设置单次调整的步长。</summary>
    public int Step { get; init; } = 1;

    /// <summary>获取或设置确认按钮的自定义文本；为空时使用原生文本。</summary>
    public ReadOnlySeString? ConfirmButtonText { get; init; }

    /// <summary>获取或设置取消按钮的自定义文本；为空时使用原生文本。</summary>
    public ReadOnlySeString? CancelButtonText { get; init; }

    /// <summary>获取或设置确认输入时触发的回调，参数为最终数值。</summary>
    public Action<int>? OnConfirmed { get; set; }

    /// <summary>获取或设置取消输入时触发的回调。</summary>
    public Action? OnCancelled { get; set; }

    /// <summary>获取或设置输入框数值变化时触发的回调。</summary>
    public Action<int>? OnValueChanged { get; set; }

    /// <summary>获取当前输入框中的数值。</summary>
    public int Value =>
        InputNode?.Value ?? InitialValue;

    /// <inheritdoc />
    protected override float DialogWidth => 280.0f;

    /// <inheritdoc />
    protected override float MinimumDialogHeight => 130.0f;

    private NumericInputNode? InputNode { get; set; }

    /// <inheritdoc />
    protected override void ValidateOptions()
    {
        base.ValidateOptions();

        if (Min > Max)
            throw new ArgumentOutOfRangeException(nameof(Min), Min, null);

        if (Step <= 0)
            throw new ArgumentOutOfRangeException(nameof(Step), Step, null);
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
            CreatePromptNode(Prompt, 8, 12, 18),
            new LayoutItemOptions
            {
                Margin = new LayoutEdges(0.0f, 0.0f, 0.0f, 8.0f)
            }
        );

        InputNode = new NumericInputNode
        {
            Size            = new Vector2(146.0f, 28.0f),
            Min             = Min,
            Max             = Max,
            Step            = Step,
            OnValueUpdate   = value => OnValueChanged?.Invoke(value),
            OnInputComplete = _ => Confirm(),
            IsInitialFocus  = true
        };
        InputNode.SetValueSilent(InitialValue);

        rootLayout.AddNode
        (
            InputNode,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Center,
                Margin          = new LayoutEdges(0.0f, 0.0f, 0.0f, 10.0f)
            }
        );

        var buttonRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            Justify     = LayoutJustify.Center,
            ItemSpacing = 8.0f,
            AutoSize    = LayoutAutoSize.Height
        };

        buttonRow.AddNode(CreateDialogButton(572, ConfirmButtonText, Confirm));
        buttonRow.AddNode(CreateDialogButton(2,   CancelButtonText,  Cancel));
        rootLayout.AddNode(buttonRow);
    }

    /// <inheritdoc />
    protected override void OnFinalize
    (
        AtkUnitBase* addon
    )
    {
        base.OnFinalize(addon);

        InputNode = null;
    }

    private void Confirm() =>
        CompleteAndClose(OnConfirmed, Value);

    private void Cancel() =>
        CompleteAndClose(OnCancelled);

    #region 常量

    private const string INTERNAL_NAME = "AddonToolkitInputNumeric";

    #endregion
}
