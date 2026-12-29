using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 落盘的库存缓存，按角色匿名键隔离。
/// </summary>
public sealed class InventoryCache
{
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    public Dictionary<string, CharacterInventorySnapshot> Characters { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 在游戏主线程创建与可变容器集合解耦的轻量快照，供后台线程安全序列化。
    /// 依赖各容器及列表在发布后保持不可变（更新时整体替换引用）。
    /// </summary>
    public InventoryCache CreateDetachedSnapshot()
    {
        var copy = new InventoryCache
        {
            Version = CurrentVersion,
            Characters = new Dictionary<string, CharacterInventorySnapshot>(this.Characters.Count, StringComparer.Ordinal),
        };

        foreach (var (key, snapshot) in this.Characters)
        {
            if (string.IsNullOrWhiteSpace(key) || snapshot is null)
            {
                continue;
            }

            copy.Characters[key] = snapshot.CreateDetachedSnapshot();
        }

        return copy;
    }

    /// <summary>
    /// 深拷贝整个库存缓存，适用于外部直接调用保存接口且随后可能就地修改容器对象的场景。
    /// </summary>
    public InventoryCache CreateDeepClone()
    {
        var copy = new InventoryCache
        {
            Version = CurrentVersion,
            Characters = new Dictionary<string, CharacterInventorySnapshot>(this.Characters.Count, StringComparer.Ordinal),
        };

        foreach (var (key, snapshot) in this.Characters)
        {
            if (string.IsNullOrWhiteSpace(key) || snapshot is null)
            {
                continue;
            }

            copy.Characters[key] = snapshot.CreateDeepClone();
        }

        return copy;
    }
}
