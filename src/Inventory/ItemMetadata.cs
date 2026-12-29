namespace StockMate.Inventory;

/// <summary>
/// 从 Lumina Item 表读取的物品元数据，供界面展示、安全检查、堆叠分析、分仓整理与市价过滤使用。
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
    bool IsAlwaysCollectable = false,
    bool CanBeCollectable = false)
{
    public bool CanSellToNpc => this.NpcSellPrice > 0;
}
