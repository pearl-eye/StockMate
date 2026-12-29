using System;
using System.Collections.Generic;
using StockMate.Inventory;

namespace StockMate.Windows;

/// <summary>
/// 白名单页面共用持有量。角色或库存变化时立即更新，其他时间每半秒核对雇员和鞍囊可用性。
/// </summary>
internal sealed class WhitelistQuantityCache
{
    private (string? CharacterKey, long Revision) key;
    private long nextCheck;
    private IReadOnlyDictionary<uint, int>? quantities;

    public IReadOnlyDictionary<uint, int> Get(InventoryScanService inventory)
    {
        var current = (inventory.CurrentSnapshot?.CharacterKey, inventory.SnapshotRevision);
        var now = Environment.TickCount64;
        if (this.quantities is null || this.key != current || now >= this.nextCheck)
        {
            this.quantities = inventory.GetOwnedQuantityByItem();
            this.key = current;
            this.nextCheck = now + 500;
        }

        return this.quantities;
    }
}
