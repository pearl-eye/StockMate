using BaseRaptureLogModule = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureLogModule;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Misc;

/// <summary>
///     游戏聊天日志模块扩展结构。
/// </summary>
[GenerateInterop]
[StructLayout(LayoutKind.Explicit, Size = 18128)]
[Inherits<BaseRaptureLogModule>]
public unsafe partial struct RaptureLogModule
{
    /// <summary>
    ///     处理并输出单条玩家聊天消息至日志模块。
    /// </summary>
    /// <param name="messageSub">待处理的聊天消息结构指针。</param>
    /// <returns>生成的日志消息索引。</returns>
    [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 56 57 41 56 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B F1 45 33 F6")]
    public partial uint PrintAddonMessageSub
    (
        BaseRaptureLogModule.AddonMessageSub* messageSub
    );
}
