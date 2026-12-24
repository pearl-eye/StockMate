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

    /// <summary>各雇员装备栏快照（键为匿名 RetainerKey，不保存原始 RetainerId）。</summary>
    public Dictionary<string, RetainerEquippedSnapshot> RetainerEquippedByKey { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 单个雇员当前装备栏（RetainerEquippedItems）的持久化快照，用于成就奖励持有位置判定。
/// </summary>
public sealed class RetainerEquippedSnapshot
{
    public string RetainerName { get; set; } = string.Empty;

    public DateTime ScannedAtUtc { get; set; }

    /// <summary>雇员当前已穿戴装备的基础物品 ID 列表（升序去重）。</summary>
    public List<uint> ItemIds { get; set; } = [];
}
