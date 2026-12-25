using System.Collections.Generic;

namespace StockMate.Market;

public static class MarketWorldCatalog
{
    private static readonly Dictionary<uint, (string Name, string Center, int Order)> Worlds = new()
    {
        [1167] = ("红玉海", "陆行鸟", 0),
        [1081] = ("神意之地", "陆行鸟", 0),
        [1042] = ("拉诺西亚", "陆行鸟", 0),
        [1044] = ("幻影群岛", "陆行鸟", 0),
        [1060] = ("萌芽池", "陆行鸟", 0),
        [1173] = ("宇宙和音", "陆行鸟", 0),
        [1174] = ("沃仙曦染", "陆行鸟", 0),
        [1175] = ("晨曦王座", "陆行鸟", 0),
        [1172] = ("白银乡", "莫古力", 1),
        [1076] = ("白金幻象", "莫古力", 1),
        [1171] = ("神拳痕", "莫古力", 1),
        [1170] = ("潮风亭", "莫古力", 1),
        [1113] = ("旅人栈桥", "莫古力", 1),
        [1121] = ("拂晓之间", "莫古力", 1),
        [1166] = ("龙巢神殿", "莫古力", 1),
        [1176] = ("梦羽宝境", "莫古力", 1),
        [1043] = ("紫水栈桥", "猫小胖", 2),
        [1169] = ("延夏", "猫小胖", 2),
        [1106] = ("静语庄园", "猫小胖", 2),
        [1045] = ("摩杜纳", "猫小胖", 2),
        [1177] = ("海猫茶屋", "猫小胖", 2),
        [1178] = ("柔风海湾", "猫小胖", 2),
        [1179] = ("琥珀原", "猫小胖", 2),
        [1192] = ("水晶塔", "豆豆柴", 3),
        [1183] = ("银泪湖", "豆豆柴", 3),
        [1180] = ("太阳海岸", "豆豆柴", 3),
        [1186] = ("伊修加德", "豆豆柴", 3),
        [1201] = ("红茶川", "豆豆柴", 3),
    };

    public static bool TryGetTraditionalDataCenter(uint worldId, out string dcName)
    {
        var found = Worlds.TryGetValue(worldId, out var world);
        dcName = world.Center ?? string.Empty;
        return found;
    }

    public static bool IsChinaWorld(uint worldId) => Worlds.ContainsKey(worldId);

    public static string GetFallbackWorldName(uint worldId) =>
        Worlds.TryGetValue(worldId, out var world) ? world.Name : $"服务器 {worldId}";

    internal static int Order(uint id) => Worlds.TryGetValue(id, out var world) ? world.Order : int.MaxValue;

    internal static uint? Normalize(uint? id) => IsChinaWorld(id ?? 0) ? id : null;
}
