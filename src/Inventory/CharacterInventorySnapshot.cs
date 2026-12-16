using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 单个角色的库存缓存。角色键使用 ContentId 的匿名哈希，不保存原始 ContentId。
/// </summary>
public sealed class CharacterInventorySnapshot
{
    public string CharacterKey { get; set; } = string.Empty;

    public string CharacterName { get; set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; set; }

    public List<ContainerSnapshot> Containers { get; set; } = [];
}
