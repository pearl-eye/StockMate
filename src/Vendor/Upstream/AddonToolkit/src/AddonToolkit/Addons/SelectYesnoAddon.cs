using System.Diagnostics.CodeAnalysis;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Addons;

/// <summary>
///     模仿原生 SelectYesno 界面、用于确认或拒绝操作的对话框。
/// </summary>
[method: SetsRequiredMembers]
public sealed unsafe class SelectYesnoAddon
(
    ReadOnlySeString prompt
) : DialogAddon(INTERNAL_NAME, prompt)
{
    /// <summary>获取或设置需要显示的按钮，默认同时显示“是”与“否”。</summary>
    public SelectYesnoButtons Buttons { get; init; } = SelectYesnoButtons.Both;

    /// <summary>获取或设置“是”按钮的自定义文本；为空时使用原生文本。</summary>
    public ReadOnlySeString? YesButtonText { get; init; }

    /// <summary>获取或设置“否”按钮的自定义文本；为空时使用原生文本。</summary>
    public ReadOnlySeString? NoButtonText { get; init; }

    /// <summary>获取或设置“是”按钮上方的确认复选框文本，勾选后才能选择“是”。</summary>
    public ReadOnlySeString? ConfirmCheckBoxText { get; init; }

    /// <summary>获取或设置选择“是”时触发的回调。</summary>
    public Action? OnYes { get; set; }

    /// <summary>获取或设置选择“否”时触发的回调。</summary>
    public Action? OnNo { get; set; }

    /// <inheritdoc />
    protected override float DialogWidth => 400.0f;

    /// <inheritdoc />
    protected override void ValidateOptions()
    {
        base.ValidateOptions();

        if ((Buttons & ~SelectYesnoButtons.Both) != 0)
            throw new ArgumentOutOfRangeException(nameof(Buttons), Buttons, null);
    }

    /// <inheritdoc />
    protected override void OnSetupDialog
    (
        AtkUnitBase*   addon,
        FlexLayoutNode rootLayout
    )
    {
        NavigationWrapMode = NavigationWrapMode.Horizontal;

        rootLayout.AddNode
        (
            CreatePromptNode(Prompt, 1, 14, 21),
            new LayoutItemOptions
            {
                Margin = new LayoutEdges(0.0f, 0.0f, 0.0f, 12.0f)
            }
        );

        ButtonNode?   yesButton = null;
        CheckboxNode? checkBox  = null;
        var           showYes   = (Buttons & SelectYesnoButtons.Yes) != 0;
        var           showNo    = (Buttons & SelectYesnoButtons.No)  != 0;

        if (showYes &&
            ConfirmCheckBoxText is { } checkBoxText)
        {
            checkBox = new CheckboxNode
            {
                Size           = new(0.0f, 20.0f),
                String         = checkBoxText,
                IsInitialFocus = true
            };

            rootLayout.AddNode
            (
                checkBox,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.Center,
                    Margin          = new LayoutEdges(0.0f, 0.0f, 0.0f, 12.0f)
                }
            );
        }

        if (showYes ||
            showNo)
        {
            var buttonRow = new FlexLayoutNode
            {
                Orientation = LayoutOrientation.Horizontal,
                Justify     = LayoutJustify.Center,
                ItemSpacing = 12.0f,
                AutoSize    = LayoutAutoSize.Height
            };

            if (showYes)
            {
                yesButton = CreateDialogButton(3, YesButtonText, SelectYes);
                buttonRow.AddNode(yesButton);
            }

            if (showNo)
                buttonRow.AddNode(CreateDialogButton(4, NoButtonText, SelectNo));

            rootLayout.AddNode(buttonRow);
        }

        if (checkBox is not null)
        {
            yesButton?.IsEnabled = checkBox.IsChecked;

            checkBox.OnClick = isChecked => yesButton?.IsEnabled = isChecked;
        }
    }

    private void SelectYes() =>
        CompleteAndClose(OnYes);

    private void SelectNo() =>
        CompleteAndClose(OnNo);

    #region 常量

    private const string INTERNAL_NAME = "AddonToolkitSelectYesno";

    #endregion
}
