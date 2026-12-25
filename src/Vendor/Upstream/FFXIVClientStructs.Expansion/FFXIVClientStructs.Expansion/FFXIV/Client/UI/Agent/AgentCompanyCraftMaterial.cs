using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using NativeAgent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentCompanyCraftMaterial;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

/// <summary>部队合建素材代理，接收工房的工序与素材进度更新。</summary>
[GenerateInterop]
[Agent(AgentId.CompanyCraftMaterial)]
[Inherits<NativeAgent>]
[StructLayout(LayoutKind.Explicit, Size = 232)]
public unsafe partial struct AgentCompanyCraftMaterial
{
    /// <summary>交纳会话的回调对象。只读浏览时为空，关闭会话后失效。</summary>
    [FieldOffset(128)]
    public CompanyCraftEventHandler.MaterialCallback* Callback;

    /// <summary>手动交纳时尚未关闭的确认框编号。</summary>
    [FieldOffset(144)]
    public uint ConfirmationID;

    /// <summary>当前业务模式。</summary>
    [FieldOffset(152)]
    public MaterialMode Mode;

    [FieldOffset(204)]
    [FixedSizeArray]
    internal FixedSizeArray12<byte> SupplyQuantitiesStorage;

    /// <summary>上次交纳尚在等待工房更新。</summary>
    [FieldOffset(228)]
    public bool WaitingForUpdate;

    /// <summary>刷新当前工序的材料数据。传入数据仅在本次调用期间有效。</summary>
    /// <param name="update">含有本次工序状态和十二个材料槽的数据。</param>
    [MemberFunction("40 55 56 41 56 48 8D AC 24 ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 85 ?? ?? ?? ?? 48 8B 01 48 8B F2 4C 8B F1 C6 81 E4 00 00 00 00")]
    public partial void RefreshMaterials(MaterialUpdate* update);

    /// <summary>关闭素材交纳会话并释放回调与临时数据。</summary>
    [MemberFunction("48 89 6C 24 18 57 48 83 EC 20 48 8B F9 C6 81 E4 00 00 00 00 48 83 C1 28 48 89 74 24 38")]
    public partial void CloseMaterials();

    /// <summary>当前部队合建工程的素材更新数据。</summary>
    [GenerateInterop]
    [StructLayout(LayoutKind.Explicit, Size = 212)]
    public partial struct MaterialUpdate
    {
        /// <summary>工程成品的物品编号。</summary>
        [FieldOffset(8)]
        public uint ResultItemID;

        /// <summary>工程状态。4、5 和 255 会结束交纳会话。</summary>
        [FieldOffset(12)]
        public byte State;

        /// <summary>当前工序序号。</summary>
        [FieldOffset(14)]
        public byte Phase;

        /// <summary>当前部件序号。</summary>
        [FieldOffset(16)]
        public byte Part;

        [FieldOffset(20)]
        [FixedSizeArray]
        internal FixedSizeArray12<Material> MaterialsStorage;
    }

    /// <summary>单个材料槽的物品、每次交纳量和当前进度。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    public struct Material
    {
        /// <summary>所需物品编号，空槽为零。</summary>
        [FieldOffset(0)]
        public uint ItemID;

        /// <summary>每次交纳所需的物品数量。</summary>
        [FieldOffset(10)]
        public ushort Quantity;

        /// <summary>当前工序中该素材的两项交纳进度计数。</summary>
        [FieldOffset(12)]
        public ushort Progress;

        /// <summary>交纳限制标志，零表示可交纳。</summary>
        [FieldOffset(14)]
        public byte Restrictions;
    }

    /// <summary>部队合建素材代理的业务模式。</summary>
    public enum MaterialMode : byte
    {
        /// <summary>部队合建素材交纳。</summary>
        CompanyCraft = 1,

        /// <summary>其他材料交换。</summary>
        MaterialExchange = 2
    }
}
