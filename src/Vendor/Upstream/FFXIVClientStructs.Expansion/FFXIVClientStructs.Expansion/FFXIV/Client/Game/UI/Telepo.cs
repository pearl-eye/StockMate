using FFXIVClientStructs.FFXIV.Client.Game.Character;
using NativeTelepo = FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.UI;

/// <summary>
///     提供传送管理器费用乘数计算的扩展接口。
/// </summary>
[GenerateInterop]
[Inherits<NativeTelepo>]
[StructLayout(LayoutKind.Explicit, Size = 88)]
public unsafe partial struct Telepo
{
    /// <summary>
    ///     计算指定角色当前的传送费用百分比乘数，综合 PlayerState 折扣标志与传送优惠状态效果。
    /// </summary>
    /// <param name="character">需要查询传送优惠状态的本地玩家角色。</param>
    /// <returns>传送费用百分比乘数，范围为 0 至 100，无折扣时返回 100。</returns>
    [MemberFunction("40 53 48 83 EC ?? 48 8B 02 48 8B CA 0F B6 1D")]
    public partial short GetTeleportCostMultiplier(BattleChara* character);
}
