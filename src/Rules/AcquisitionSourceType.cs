namespace StockMate.Rules;

/// <summary>
/// 纳入获取难度判定的十类物品来源；枚举数值用于配置文件持久化与历史配置兼容，不可变更。
/// </summary>
public enum AcquisitionSourceType
{
    NpcGilPurchase = 0,
    AnyTimeGathering = 1,
    TimedGathering = 2,
    SpecialCurrencyExchange = 3,
    MonsterDrop = 4,
    SubmarineAirship = 5,
    RetainerVenture = 6,
    DungeonDrop = 7,
    DesynthOrReduction = 8,
    Gardening = 9,
}
