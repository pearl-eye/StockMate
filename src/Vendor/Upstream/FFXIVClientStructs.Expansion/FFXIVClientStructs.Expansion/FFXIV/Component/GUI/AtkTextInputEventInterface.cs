using NativeAtkTextInputEventInterface = FFXIVClientStructs.FFXIV.Component.GUI.AtkTextInput.AtkTextInputEventInterface;

namespace FFXIVClientStructs.Expansion.FFXIV.Component.GUI;

/// <summary>
///     文本输入目标的候选显示接口。AtkComponentTextInput 的接口子对象位于组件起始地址之后480字节。
/// </summary>
[GenerateInterop]
[Inherits<NativeAtkTextInputEventInterface>]
[StructLayout(LayoutKind.Explicit, Size = 8)]
public unsafe partial struct AtkTextInputEventInterface
{
    /// <summary>
    ///     更新候选文本、页码、背景尺寸及菜单位置；对于文本输入组件，此函数同时处理输入法和自动翻译候选。
    /// </summary>
    /// <param name="candidateList">本次候选参数，仅在调用期间有效。</param>
    /// <remarks>
    ///     本接口指针必须指向继承的 AtkTextInputEventInterface 子对象，不能直接使用组件起始地址。
    ///     原生函数固定使用九个按钮和九项分页；调整布局字段不会改变分页数量。
    /// </remarks>
    [VirtualFunction(2)]
    public partial void UpdateCandidateList(TextInputCandidateList* candidateList);
}
