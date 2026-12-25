using FFXIVClientStructs.FFXIV.Client.Game;
using NativeRecommendEquipModule = FFXIVClientStructs.FFXIV.Client.UI.Misc.RecommendEquipModule;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Misc;

/// <summary>
///     最强装备计算模块扩展，补充槽位最优装备检索、对比类型与评分函数。
/// </summary>
[GenerateInterop]
[Inherits<NativeRecommendEquipModule>]
[StructLayout(LayoutKind.Explicit, Size = 128)]
public unsafe partial struct RecommendEquipModule
{
    /// <summary>
    ///     在指定装备槽位的兵装库容器中检索最优装备并写入推荐列表。
    /// </summary>
    /// <param name="recommendedItems">推荐装备指针数组。</param>
    /// <param name="equippedItem">当前槽位已穿戴装备指针。</param>
    /// <param name="equipSlotIndex">目标装备槽位索引。</param>
    /// <param name="race">玩家种族 ID。</param>
    /// <param name="sex">玩家性别。</param>
    /// <param name="level">目标职业等级。</param>
    /// <param name="classJobID">目标职业 ID。</param>
    /// <param name="grandCompany">玩家所属大国防联军 ID。</param>
    /// <param name="pvpRank">玩家 PvP 段位。</param>
    /// <param name="secondRingEquippedItem">另一侧戒指槽位已穿戴装备指针。</param>
    /// <param name="useSubStatCategory2">是否按副属性类别 2 规则筛选。</param>
    /// <returns>成功完成检索时返回非零值，游戏数据尚未就绪时返回零。</returns>
    [MemberFunction("44 88 4C 24 ?? 44 88 44 24 ?? 55 53")]
    public static partial byte FindBestEquipmentForSlot
    (
        InventoryItem** recommendedItems,
        InventoryItem*  equippedItem,
        byte            equipSlotIndex,
        byte            race,
        byte            sex,
        ushort          level,
        byte            classJobID,
        byte            grandCompany,
        byte            pvpRank,
        InventoryItem*  secondRingEquippedItem,
        byte            useSubStatCategory2
    );

    /// <summary>
    ///     获取指定职业与装备槽位对应的属性对比类型索引。
    /// </summary>
    /// <param name="equipSlotIndex">装备槽位索引。</param>
    /// <param name="classJobID">职业 ID。</param>
    /// <returns>用于评分计算的属性对比类型索引。</returns>
    [MemberFunction("48 89 5C 24 ?? 55 48 8D AC 24 ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 85 ?? ?? ?? ?? 0F B6 D9")]
    public static partial int GetEquipCompareType(byte equipSlotIndex, byte classJobID);

    /// <summary>
    ///     计算指定装备在特定对比类型与职业下的三维评分。
    /// </summary>
    /// <param name="primaryScore">主评分输出指针。</param>
    /// <param name="secondaryScore">次评分输出指针。</param>
    /// <param name="tertiaryScore">第三评分输出指针。</param>
    /// <param name="compareType">属性对比类型索引。</param>
    /// <param name="classJobID">职业 ID。</param>
    /// <param name="item">待评分的装备物品指针。</param>
    /// <param name="itemRow">物品表行指针，可为空以由原生逻辑自行查询。</param>
    [MemberFunction("40 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 ?? 48 8B 9D")]
    public static partial void CalcEquipScore
    (
        int*           primaryScore,
        int*           secondaryScore,
        int*           tertiaryScore,
        int            compareType,
        byte           classJobID,
        InventoryItem* item,
        void*          itemRow
    );
}
