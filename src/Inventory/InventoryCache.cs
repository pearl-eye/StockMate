using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 落盘的库存缓存，按角色匿名键隔离。
/// </summary>
public sealed class InventoryCache
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public Dictionary<string, CharacterInventorySnapshot> Characters { get; set; } = [];
}
