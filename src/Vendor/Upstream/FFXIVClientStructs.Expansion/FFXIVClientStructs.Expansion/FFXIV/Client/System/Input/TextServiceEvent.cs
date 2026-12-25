using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.STD;
using NativeTextServiceEvent = FFXIVClientStructs.FFXIV.Client.System.Input.TextServiceInterface.TextServiceEvent;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.System.Input;

/// <summary>
///     输入法服务的事件接收接口，AtkModule 通过该接口将组合文本和候选状态转发给当前输入组件。
/// </summary>
[GenerateInterop]
[Inherits<NativeTextServiceEvent>]
[StructLayout(LayoutKind.Explicit, Size = 8)]
public unsafe partial struct TextServiceEvent
{
    /// <summary>
    ///     接收组合文本变化，并根据每字符属性更新高亮转换区段、组合光标和显示文本。
    /// </summary>
    /// <param name="composition">原生输入服务持有的 UTF-8 组合文本。</param>
    /// <param name="targetAttributes">每字符目标区段标记；1表示目标转换区段，0表示其他区段，可为空。</param>
    /// <param name="characterCount">属性数组的元素数。</param>
    /// <param name="cursorPosition">Windows 输入法报告的组合串光标位置。</param>
    [VirtualFunction(2)]
    public partial void OnCompositionChanged(Utf8String* composition, byte* targetAttributes, ulong characterCount, ulong cursorPosition);

    /// <summary>
    ///     提交组合文本并清空当前组合状态，将结果写入当前文本输入目标。
    /// </summary>
    /// <param name="text">待提交的 UTF-8 文本。</param>
    /// <param name="bypassSanitization">是否跳过输入类别及语言相关的原生字符过滤。</param>
    [VirtualFunction(3)]
    public partial void OnTextCommitted(Utf8String* text, bool bypassSanitization);

    /// <summary>
    ///     向当前文本输入组件转发候选向量和选中索引，触发候选内容、尺寸及位置更新。
    /// </summary>
    /// <param name="candidates">全部候选的 UTF-8 字符串指针向量，仅在回调期间有效。</param>
    /// <param name="selectedIndex">从零开始的选中索引，负值表示隐藏菜单。</param>
    [VirtualFunction(4)]
    public partial void OnCandidateListChanged(StdVector<CStringPointer>* candidates, int selectedIndex);

    /// <summary>
    ///     将传入的候选向量和选中索引重新转发至候选列表变化接口。
    /// </summary>
    /// <param name="candidates">全部候选的字符串指针向量，仅在回调期间有效。</param>
    /// <param name="selectedIndex">从零开始的选中索引，负值表示隐藏菜单。</param>
    [VirtualFunction(5)]
    public partial void OnCandidateSelectionChanged(StdVector<CStringPointer>* candidates, int selectedIndex);

    /// <summary>
    ///     通知候选列表关闭，向当前文本输入组件发送选中索引为 -1、向量为空的候选参数。
    /// </summary>
    [VirtualFunction(6)]
    public partial void OnCandidateListClosed();

    /// <summary>
    ///     保存输入模式变化后的模式值，供文本输入组件和游戏界面使用。
    /// </summary>
    /// <param name="mode">输入服务报告的模式。</param>
    [VirtualFunction(7)]
    public partial void OnInputModeChanged(TextServiceInputMode mode);
}
