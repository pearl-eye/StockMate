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

    /// <summary>最近一次同步角色成就完成位图的 UTC 时间；default 表示尚未同步过。</summary>
    public DateTime AchievementsScannedAtUtc { get; set; }

    /// <summary>已缓存的角色已完成成就 ID 列表（升序去重）。</summary>
    public List<uint> CompletedAchievementIds { get; set; } = [];

    /// <summary>已缓存的 26 字节成就奖励领取位图（Base64）。</summary>
    public string AchievementRewardBitmapBase64 { get; set; } = string.Empty;

    /// <summary>最近一次同步已装备与兵装库物品的 UTC 时间；default 表示尚未同步过。</summary>
    public DateTime ArmoryScannedAtUtc { get; set; }

    /// <summary>已缓存的已装备与兵装库物品基础 ID 列表（升序去重）。</summary>
    public List<uint> ArmoryAndEquippedItemIds { get; set; } = [];

    /// <summary>最近一次同步成就非入柜道具已解锁状态的 UTC 时间；default 表示尚未同步过。</summary>
    public DateTime UnlockedActionsScannedAtUtc { get; set; }

    /// <summary>已缓存的成就非入柜已解锁道具 ID 列表（升序排列）。</summary>
    public List<uint> UnlockedAchievementItemIds { get; set; } = [];

    public CharacterInventorySnapshot CreateDetachedSnapshot()
    {
        var containers = new List<ContainerSnapshot>(this.Containers.Count);
        for (var i = 0; i < this.Containers.Count; i++)
        {
            var container = this.Containers[i];
            if (container is not null)
            {
                containers.Add(container);
            }
        }

        var equipped = new Dictionary<string, RetainerEquippedSnapshot>(this.RetainerEquippedByKey.Count, StringComparer.Ordinal);
        foreach (var (key, value) in this.RetainerEquippedByKey)
        {
            if (!string.IsNullOrWhiteSpace(key) && value is not null)
            {
                equipped[key] = value;
            }
        }

        return new CharacterInventorySnapshot
        {
            CharacterKey = this.CharacterKey,
            CharacterName = this.CharacterName,
            UpdatedAtUtc = this.UpdatedAtUtc,
            Containers = containers,
            ArmoireScannedAtUtc = this.ArmoireScannedAtUtc,
            ArmoireCabinetRowIds = this.ArmoireCabinetRowIds,
            GlamourDresserScannedAtUtc = this.GlamourDresserScannedAtUtc,
            GlamourDresserItemIds = this.GlamourDresserItemIds,
            RetainerEquippedByKey = equipped,
            AchievementsScannedAtUtc = this.AchievementsScannedAtUtc,
            CompletedAchievementIds = this.CompletedAchievementIds,
            AchievementRewardBitmapBase64 = this.AchievementRewardBitmapBase64,
            ArmoryScannedAtUtc = this.ArmoryScannedAtUtc,
            ArmoryAndEquippedItemIds = this.ArmoryAndEquippedItemIds,
            UnlockedActionsScannedAtUtc = this.UnlockedActionsScannedAtUtc,
            UnlockedAchievementItemIds = this.UnlockedAchievementItemIds,
        };
    }

    public CharacterInventorySnapshot CreateDeepClone()
    {
        var containers = new List<ContainerSnapshot>(this.Containers.Count);
        for (var i = 0; i < this.Containers.Count; i++)
        {
            var container = this.Containers[i];
            if (container is not null)
            {
                containers.Add(container.CreateDeepClone());
            }
        }

        var equipped = new Dictionary<string, RetainerEquippedSnapshot>(this.RetainerEquippedByKey.Count, StringComparer.Ordinal);
        foreach (var (key, value) in this.RetainerEquippedByKey)
        {
            if (!string.IsNullOrWhiteSpace(key) && value is not null)
            {
                equipped[key] = new RetainerEquippedSnapshot
                {
                    RetainerName = value.RetainerName,
                    ScannedAtUtc = value.ScannedAtUtc,
                    ItemIds = [.. value.ItemIds],
                };
            }
        }

        return new CharacterInventorySnapshot
        {
            CharacterKey = this.CharacterKey,
            CharacterName = this.CharacterName,
            UpdatedAtUtc = this.UpdatedAtUtc,
            Containers = containers,
            ArmoireScannedAtUtc = this.ArmoireScannedAtUtc,
            ArmoireCabinetRowIds = [.. this.ArmoireCabinetRowIds],
            GlamourDresserScannedAtUtc = this.GlamourDresserScannedAtUtc,
            GlamourDresserItemIds = [.. this.GlamourDresserItemIds],
            RetainerEquippedByKey = equipped,
            AchievementsScannedAtUtc = this.AchievementsScannedAtUtc,
            CompletedAchievementIds = [.. this.CompletedAchievementIds],
            AchievementRewardBitmapBase64 = this.AchievementRewardBitmapBase64,
            ArmoryScannedAtUtc = this.ArmoryScannedAtUtc,
            ArmoryAndEquippedItemIds = [.. this.ArmoryAndEquippedItemIds],
            UnlockedActionsScannedAtUtc = this.UnlockedActionsScannedAtUtc,
            UnlockedAchievementItemIds = [.. this.UnlockedAchievementItemIds],
        };
    }
}

/// <summary>
/// 单个雇员当前装备栏（RetainerEquippedItems）的持久化快照，供全容器持有定位与 IPC 查询使用。
/// </summary>
public sealed class RetainerEquippedSnapshot
{
    public string RetainerName { get; set; } = string.Empty;

    public DateTime ScannedAtUtc { get; set; }

    /// <summary>雇员当前已穿戴装备的基础物品 ID 列表（升序去重）。</summary>
    public List<uint> ItemIds { get; set; } = [];
}
