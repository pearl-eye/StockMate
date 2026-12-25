using FFXIVClientStructs.STD;

namespace FFXIVClientStructs.Expansion.FFXIV.Component.GUI;

/// <summary>
///     传递给文本输入组件的候选显示参数。仅在原生回调期间使用，字符串及向量由原生输入系统持有。
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
public unsafe struct TextInputCandidateList
{
    /// <summary>
    ///     从零开始的选中候选索引；负值表示关闭菜单。绘制函数按此索引计算每页九项的页首位置。
    /// </summary>
    [FieldOffset(0)]
    public int SelectedIndex;

    /// <summary>
    ///     全部候选的 UTF-8 普通字符串指针向量；为空或没有元素时关闭菜单。不得跨回调保存其地址或元素。
    /// </summary>
    [FieldOffset(8)]
    public StdVector<CStringPointer>* Candidates;
}
