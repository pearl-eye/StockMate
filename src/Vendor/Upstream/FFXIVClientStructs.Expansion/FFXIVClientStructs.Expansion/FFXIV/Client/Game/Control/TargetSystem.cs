using NativeTargetSystem = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;

/// <summary>目标系统扩展，补充目标锁定标志位定义。</summary>
[GenerateInterop]
[Inherits<NativeTargetSystem>]
[StructLayout(LayoutKind.Explicit, Size = 28400)]
public unsafe partial struct TargetSystem
{
    /// <summary>
    ///     目标锁定状态标志位。
    ///     <see cref="IsTargetLocked" /> 表示硬目标已锁定；
    ///     <see cref="IsSoftTargetLocked" /> 表示软目标已锁定。
    /// </summary>
    [BitField<bool>(nameof(IsTargetLocked),     6)]
    [BitField<bool>(nameof(IsSoftTargetLocked), 7)]
    [FieldOffset(308)]
    public byte TargetLockFlags;
}
