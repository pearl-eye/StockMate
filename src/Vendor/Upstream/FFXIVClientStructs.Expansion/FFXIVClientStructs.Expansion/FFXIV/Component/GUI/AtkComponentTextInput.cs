using NativeAtkComponentTextInput = FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentTextInput;

namespace FFXIVClientStructs.Expansion.FFXIV.Component.GUI;

/// <summary>
///     文本输入组件的输入法候选菜单布局数据。菜单同时承载输入法候选和自动翻译候选，并非独立界面。
/// </summary>
[GenerateInterop]
[Inherits<NativeAtkComponentTextInput>]
[StructLayout(LayoutKind.Explicit, Size = 1544)]
public unsafe partial struct AtkComponentTextInput
{
    /// <summary>
    ///     相邻候选按钮的纵向间距，在组件初始化时根据前两个按钮的位置计算。
    /// </summary>
    [FieldOffset(1088)]
    public short CandidateRowHeight;

    /// <summary>
    ///     候选菜单初始化时保存的布局值，原生初始化固定写入 4；其余用途尚未确认。
    /// </summary>
    [FieldOffset(1090)]
    public short CandidateLayoutValue;

    /// <summary>
    ///     候选背景初始化时的高度，原生边界检测用它估计菜单是否越过屏幕底部。
    /// </summary>
    [FieldOffset(1092)]
    public ushort CandidateInitialBackgroundHeight;

    /// <summary>
    ///     下次更新候选时是否根据输入框和屏幕边界重新定位菜单；原生完成定位后清除。
    /// </summary>
    [FieldOffset(1094)]
    public bool NeedsCandidatePositionUpdate;

    /// <summary>
    ///     第一个候选按钮与背景左侧的距离，参与候选背景宽度计算。
    /// </summary>
    [FieldOffset(1096)]
    public int CandidateLeftPadding;

    /// <summary>
    ///     候选根节点初始化时的纵向偏移，自动定位时加到光标容器的位置上。
    /// </summary>
    [FieldOffset(1100)]
    public int CandidateInitialOffsetY;

    /// <summary>
    ///     页码文本右侧与背景右侧的距离，参与背景宽度及页码位置计算。
    /// </summary>
    [FieldOffset(1104)]
    public int CandidateRightPadding;

    /// <summary>
    ///     页码文本下侧与背景下侧的距离，参与候选背景高度计算。
    /// </summary>
    [FieldOffset(1108)]
    public int CandidateBottomPadding;

    /// <summary>
    ///     隐藏候选根节点、背景、页码和全部候选按钮，并将继承的 CompletionOffset 设置为 -1。
    /// </summary>
    [MemberFunction("48 8B 81 ?? ?? ?? ?? 48 85 C0 0F 84 ?? ?? ?? ?? C7 81")]
    public partial void HideCandidateList();
}
