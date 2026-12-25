using FFXIVClientStructs.Interop;
using NativeMJIManager = FFXIVClientStructs.FFXIV.Client.Game.MJI.MJIManager;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.MJI;

/// <summary>
///     开拓无人岛管理器，补充包含虚表指针的工房建筑状态并修正关键道具解锁判定。
/// </summary>
[GenerateInterop]
[Inherits<NativeMJIManager>]
[StructLayout(LayoutKind.Explicit, Size = 1088)]
public unsafe partial struct MJIManager
{
    /// <summary>
    ///     四个工房的建筑位置、等级及施工状态。
    /// </summary>
    [FieldOffset(208)]
    public MJIWorkshops Workshops;

    /// <summary>
    ///     检查指定无人岛关键道具是否已解锁。
    /// </summary>
    /// <param name="keyItemID">MJIKeyItem 表行 ID（从 1 开始，对应 UnlockedKeyItems 位索引为 keyItemID - 1）。</param>
    /// <returns>若已解锁则返回 <c>true</c>，否则返回 <c>false</c>。</returns>
    public bool IsKeyItemUnlocked(ushort keyItemID) =>
        keyItemID != 0 && IslandState.UnlockedKeyItems.CheckBitInSpan((uint)(keyItemID - 1));
}
