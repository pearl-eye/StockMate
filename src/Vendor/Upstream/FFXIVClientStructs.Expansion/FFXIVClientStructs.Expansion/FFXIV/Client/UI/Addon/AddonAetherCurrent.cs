using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon;

/// <summary>
///     风脉泉共鸣情况窗口，显示各资料片页签与区域风脉泉卡片列表。
/// </summary>
[GenerateInterop]
[Inherits<AtkUnitBase>]
[Addon("AetherCurrent")]
[StructLayout(LayoutKind.Explicit, Size = 640)]
public unsafe partial struct AddonAetherCurrent
{
    /// <summary>
    ///     当前资料片下的区域卡片列表组件，对应界面节点 8。
    /// </summary>
    [FieldOffset(568)]
    public AtkComponentList* ZoneList;

    /// <summary>
    ///     顶部五个资料片单选页签，对应界面节点 3 至 7。
    /// </summary>
    [FieldOffset(576)]
    [FixedSizeArray]
    internal FixedSizeArray5<Pointer<AtkComponentRadioButton>> TabsStorage;

    /// <summary>
    ///     当前分页下各区域的风脉泉缓存数据数组指针。
    /// </summary>
    [FieldOffset(616)]
    public ZoneEntry* ZoneEntries;

    /// <summary>
    ///     当前分页包含的区域条目数量。
    /// </summary>
    [FieldOffset(624)]
    public uint ZoneCount;

    /// <summary>
    ///     当前选中的资料片页签索引（0 至 4）。
    /// </summary>
    [FieldOffset(628)]
    public int TabIndex;

    /// <summary>
    ///     可用的资料片页签总数。
    /// </summary>
    [FieldOffset(632)]
    public int TabCount;

    /// <summary>
    ///     窗口是否已完成初始化设置。
    /// </summary>
    [FieldOffset(636)]
    public bool IsSetupComplete;

    /// <summary>
    ///     切换至指定的资料片页签。
    /// </summary>
    /// <param name="tab">目标页签索引。</param>
    /// <returns>若成功触发切换或已位于目标页签则返回 <see langword="true" />，否则返回 <see langword="false" />。</returns>
    [MemberFunction("E8 ?? ?? ?? ?? 84 C0 74 64 8B 85 ?? ?? ?? ??")]
    public partial bool SetTab(int tab);

    /// <summary>
    ///     渲染指定索引的区域风脉泉卡片列表项。
    /// </summary>
    /// <param name="index">当前分页中的区域槽位索引。</param>
    /// <param name="columnNodes">列表项绑定的列节点指针数组。</param>
    /// <param name="renderer">对应的列表项渲染器组件。</param>
    [MemberFunction("40 55 41 54 41 56 48 83 EC ?? 4D 8B F0")]
    public partial void PopulateZoneCard(uint index, AtkResNode** columnNodes, AtkComponentListItemRenderer* renderer);

    /// <summary>
    ///     单个区域的风脉泉共鸣缓存条目。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct ZoneEntry
    {
        /// <summary>
        ///     区域名称文本指针。
        /// </summary>
        [FieldOffset(0)]
        public CStringPointer PlaceName;

        /// <summary>
        ///     已共鸣风脉泉的位掩码，最高位（0x80000000）表示该区域飞行已完全解锁。
        /// </summary>
        [FieldOffset(8)]
        public uint UnlockedBitmask;

        /// <summary>
        ///     标记各槽位是否属于任务风脉的位掩码。
        /// </summary>
        [FieldOffset(12)]
        public uint QuestBitmask;

        /// <summary>
        ///     该区域风脉泉总数。
        /// </summary>
        [FieldOffset(16)]
        public ushort TotalCount;

        /// <summary>
        ///     该区域任务风脉数量。
        /// </summary>
        [FieldOffset(18)]
        public ushort QuestCount;
    }
}
