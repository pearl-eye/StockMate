namespace StockMate.Inventory;

/// <summary>
/// 从 Lumina Item 表读取的轻量物品元数据，用于界面展示与安全检查。
/// </summary>
public readonly record struct ItemMetadata(
    uint ItemId,
    string Name,
    uint IconId,
    uint NpcSellPrice,
    bool IsIndisposable,
    uint StackSize = 1u,
    bool IsUnique = false,
    bool IsMarketable = false,
    uint ItemLevel = 0u,
    bool IsAlwaysCollectable = false)
{
    public bool CanSellToNpc => this.NpcSellPrice > 0;
}
