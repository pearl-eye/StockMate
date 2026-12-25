using FFXIVClientStructs.FFXIV.Client.System.String;
using NativeAtkTextInput = FFXIVClientStructs.FFXIV.Component.GUI.AtkTextInput;

namespace FFXIVClientStructs.Expansion.FFXIV.Component.GUI;

/// <summary>
///     输入法组合文本的编辑状态和富文本修饰数据，通过继承的 TextService 接收输入法事件。
/// </summary>
[GenerateInterop]
[Inherits<NativeAtkTextInput>]
[StructLayout(LayoutKind.Explicit, Size = 3312)]
public unsafe partial struct AtkTextInput
{
    /// <summary>
    ///     当前尚未提交的输入法组合文本；组合变化时更新，提交时清空。
    /// </summary>
    [FieldOffset(264)]
    public Utf8String CompositionText;

    /// <summary>
    ///     组合文本中目标转换区段的富文本起始修饰，按输入法属性标记的位置插入。
    /// </summary>
    [FieldOffset(912)]
    public Utf8String CompositionTargetPrefix;

    /// <summary>
    ///     包含组合文本的富文本之前的编辑内容，用于拼接当前显示文本。
    /// </summary>
    [FieldOffset(1016)]
    public Utf8String TextBeforeComposition;

    /// <summary>
    ///     组合文本中目标转换区段的富文本结束修饰。
    /// </summary>
    [FieldOffset(1224)]
    public Utf8String CompositionTargetSuffix;

    /// <summary>
    ///     包含组合文本的富文本之后的编辑内容，用于拼接当前显示文本。
    /// </summary>
    [FieldOffset(1328)]
    public Utf8String TextAfterComposition;

    /// <summary>
    ///     原生输入服务上次通知的输入模式值，初始化后由模式变化事件更新。
    /// </summary>
    [FieldOffset(3280)]
    public uint InputMode;

    /// <summary>
    ///     下次文本输入组件初始化时是否恢复输入服务的当前输入模式；恢复后由原生清除。
    /// </summary>
    [FieldOffset(3284)]
    public bool NeedsInputModeRestore;
}
