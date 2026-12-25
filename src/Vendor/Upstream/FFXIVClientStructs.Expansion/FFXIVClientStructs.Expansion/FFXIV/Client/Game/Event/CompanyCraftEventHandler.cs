using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Event;

/// <summary>部队合建设备的事件处理器，管理与合建素材交纳相关的脚本会话。</summary>
[GenerateInterop]
[Inherits<LuaEventHandler>]
[StructLayout(LayoutKind.Explicit, Size = 1224)]
public unsafe partial struct CompanyCraftEventHandler
{
    /// <summary>当前合建素材的事件回调对象。</summary>
    [FieldOffset(1176)]
    public MaterialCallback Callback;

    /// <summary>在当前合建脚本会话中交纳一个背包格子的材料。</summary>
    /// <param name="index">当前工序跳过空槽后，从零开始计数的材料行号。</param>
    /// <param name="inventory">物品所在的背包。</param>
    /// <param name="slot">物品在背包中的格子序号。</param>
    public void DeliverMaterial(int index, InventoryType inventory, uint slot)
    {
        int* arguments = stackalloc int[3] { index, (int)inventory, (int)slot };
        ResumeWithIntegers(1, arguments, 3);
    }

    [MemberFunction("E8 ?? ?? ?? ?? 4C 8B 74 24 40 48 8B 6C 24 48 C6 43 08 00 EB ?? 48 8B 7E 10 83 BF 94 00 00 00 00")]
    private partial void ResumeWithIntegers(byte result, int* arguments, nuint count);

    /// <summary>合建素材交纳会话的归属与有效性信息。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct MaterialCallback
    {
        /// <summary>持有该回调的事件处理器，会话结束后为空。</summary>
        [FieldOffset(16)]
        public CompanyCraftEventHandler* Handler;

        /// <summary>创建本次会话时分配的实例编号。</summary>
        [FieldOffset(24)]
        public uint SessionID;
    }
}
