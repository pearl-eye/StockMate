namespace StockMate.Inventory;

/// <summary>
/// 单个槽位里的一叠物品。ItemId 为基础物品 ID（不含 HQ 标记）。
/// </summary>
public sealed class ItemStackSnapshot
{
    public uint ItemId { get; set; }

    public string ItemName { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public bool IsHq { get; set; }

    public bool IsCollectable { get; set; }

    public int Slot { get; set; }
}
