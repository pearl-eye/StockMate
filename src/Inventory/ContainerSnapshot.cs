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

    public List<ItemStackSnapshot> Items { get; set; } = [];
}
