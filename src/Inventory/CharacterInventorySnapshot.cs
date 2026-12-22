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

    /// <summary>最近一次同步爱藏品柜（收藏柜）的 UTC 时间；default 表示尚未同步过。</summary>
    public DateTime ArmoireScannedAtUtc { get; set; }

    /// <summary>已缓存的收藏柜条目行号列表（Cabinet.RowId，升序去重）。</summary>
    public List<uint> ArmoireCabinetRowIds { get; set; } = [];

    /// <summary>最近一次同步投影台（幻化柜）的 UTC 时间；default 表示尚未同步过。</summary>
    public DateTime GlamourDresserScannedAtUtc { get; set; }

    /// <summary>已缓存的投影台物品基础 ID 列表（已去除 HQ 偏移，升序去重）。</summary>
    public List<uint> GlamourDresserItemIds { get; set; } = [];
}
