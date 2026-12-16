namespace StockMate.Rules;

/// <summary>
/// 纳入判定的物品获取来源类型。
/// 0..4 为初版五类，5..9 为精细化扩展来源（保持旧枚举值兼容既有配置文件）。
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
