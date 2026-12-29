using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 某一个库存容器（背包页、陆行鸟包页或某个雇员的仓库页）的读取快照。
/// </summary>
public sealed class ContainerSnapshot
{
    public string ContainerKey { get; set; } = string.Empty;

    public InventoryScope Scope { get; set; }

    /// <summary>
    /// 背包页/陆行鸟包页/雇员仓库页的页码，从 1 开始。
    /// </summary>
    public int Page { get; set; }

    /// <summary>
    /// 雇员仓库的匿名键；玩家背包与陆行鸟包为空。
    /// </summary>
    public string? RetainerKey { get; set; }

    public string? RetainerName { get; set; }

    /// <summary>
    /// 雇员在游戏内列表中的排序位置（从 0 开始）；非雇员容器或未获取到排序时为空。
    /// </summary>
    public int? RetainerOrder { get; set; }

    public DateTime LastScannedAtUtc { get; set; }

    /// <summary>
    /// 该容器快照是否记录了准确的物品收藏品标志。
    /// 从缺少 IsCollectable 字段的旧版本缓存读取时为 false，待本次实时重新扫描后置为 true。
    /// </summary>
    public bool HasCollectableMetadata { get; set; } = true;

    public List<ItemStackSnapshot> Items { get; set; } = [];

    public ContainerSnapshot CreateDeepClone()
    {
        var items = new List<ItemStackSnapshot>(this.Items.Count);
        for (var i = 0; i < this.Items.Count; i++)
        {
            var stack = this.Items[i];
            if (stack is null)
            {
                continue;
            }

            items.Add(new ItemStackSnapshot
            {
                ItemId = stack.ItemId,
                ItemName = stack.ItemName,
                Quantity = stack.Quantity,
                IsHq = stack.IsHq,
                IsCollectable = stack.IsCollectable,
                Slot = stack.Slot,
            });
        }

        return new ContainerSnapshot
        {
            ContainerKey = this.ContainerKey,
            Scope = this.Scope,
            Page = this.Page,
            RetainerKey = this.RetainerKey,
            RetainerName = this.RetainerName,
            RetainerOrder = this.RetainerOrder,
            LastScannedAtUtc = this.LastScannedAtUtc,
            HasCollectableMetadata = this.HasCollectableMetadata,
            Items = items,
        };
    }
}
