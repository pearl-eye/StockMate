using NativeControl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;

/// <summary>客户端全局控制管理器，包含本地玩家控制器与移动阻断状态检查。</summary>
[GenerateInterop]
[Inherits<NativeControl>]
[StructLayout(LayoutKind.Explicit, Size = 30448)]
public unsafe partial struct Control
{
    /// <summary>本地玩家控制器实例。</summary>
    [FieldOffset(28848)]
    public PlayerController PlayerController;

    /// <summary>检查当前全局控制状态是否阻断了玩家移动。</summary>
    /// <returns>若当前全局状态阻止玩家移动则返回真，否则返回假。</returns>
    [MemberFunction("40 53 48 83 EC ?? 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 75 ?? E8")]
    public partial bool IsMovementBlocked();
}
