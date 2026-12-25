using NativeTextService = FFXIVClientStructs.FFXIV.Client.System.Input.TextService;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.System.Input;

/// <summary>
///     Windows 输入法服务，负责候选选择、组合文本状态和输入上下文关联；不负责绘制候选界面。
/// </summary>
[GenerateInterop]
[Inherits<NativeTextService>]
[StructLayout(LayoutKind.Explicit, Size = 48)]
public unsafe partial struct TextService
{
    /// <summary>
    ///     输入法事件接收对象；游戏通常将其指向 AtkModule 内的 TextServiceEvent 子对象。
    /// </summary>
    [FieldOffset(8)]
    public TextServiceEvent* EventInterface;

    /// <summary>
    ///     构造时指定的输入服务启用状态，控制 Windows 输入上下文的初始化和关联操作。
    /// </summary>
    [FieldOffset(24)]
    public bool IsEnabled;

    /// <summary>
    ///     初始化时根据客户端平台设置的 Mac 输入处理标记。
    /// </summary>
    [FieldOffset(44)]
    public bool IsMacInput;

    /// <summary>
    ///     将当前有效的候选列表和选中索引重新通知事件接收对象。
    /// </summary>
    /// <returns>存在选中候选且事件接收对象可用时返回真，否则返回假。</returns>
    [VirtualFunction(7)]
    public partial bool RefreshCandidateList();

    /// <summary>
    ///     通过 Windows 输入法的候选选择通知选择指定候选；负索引不执行操作。
    /// </summary>
    /// <param name="candidateIndex">全部候选中从零开始的索引，不是当前页内索引。</param>
    /// <returns>Windows BOOL 返回值，非零表示请求成功；负索引不产生有效返回值。</returns>
    [VirtualFunction(8)]
    public partial int SelectCandidate(int candidateIndex);

    /// <summary>
    ///     获取输入服务当前保存的选中候选索引。
    /// </summary>
    /// <returns>从零开始的索引；没有候选列表时为 -1。</returns>
    [VirtualFunction(9)]
    public partial int GetSelectedCandidateIndex();

    /// <summary>
    ///     暂停或恢复游戏窗口与 Windows 输入上下文的关联；暂停时通知界面切换为直接输入模式。
    /// </summary>
    /// <param name="suppressed">为真时解除关联，为假时恢复原有输入上下文。</param>
    [VirtualFunction(10)]
    public partial void SetInputSuppressed(bool suppressed);

    /// <summary>
    ///     设置 Windows 输入法的输入模式，并通知界面更新模式状态。
    /// </summary>
    /// <param name="mode">游戏定义的输入模式；具体语言表现由当前输入法决定。</param>
    [VirtualFunction(11)]
    public partial void SetInputMode(TextServiceInputMode mode);

    /// <summary>
    ///     获取输入服务上次记录的输入模式。
    /// </summary>
    /// <returns>游戏保存的模式值，不直接重新读取 Windows 转换状态。</returns>
    [VirtualFunction(12)]
    public partial TextServiceInputMode GetInputMode();

    /// <summary>
    ///     查询 Windows 输入法的 IME_CMODE_ROMAN 转换标志。
    /// </summary>
    /// <returns>启用罗马字转换时返回16，否则返回0。</returns>
    [VirtualFunction(13)]
    public partial uint GetRomanConversionFlag();

    /// <summary>
    ///     设置 Windows 输入法的罗马字转换标志，保留其余转换标志和句子模式。
    /// </summary>
    /// <param name="mode">0设置罗马字转换标志，1清除该标志；其他值不修改状态。</param>
    /// <returns>最后一次 Windows 输入法状态查询或设置操作的 BOOL 返回值。</returns>
    [VirtualFunction(14)]
    public partial int SetRomanConversionMode(int mode);

    /// <summary>
    ///     向 Windows 输入法请求提交、转换后撤销或取消当前组合文本。
    /// </summary>
    /// <param name="action">原生组合文本操作。</param>
    [VirtualFunction(15)]
    public partial void ProcessComposition(TextServiceCompositionAction action);

    /// <summary>
    ///     查询输入服务是否仍有尚未提交的组合文本。
    /// </summary>
    /// <returns>收到组合串更新后为真，组合结束后为假。</returns>
    [VirtualFunction(17)]
    public partial bool IsComposing();
}
