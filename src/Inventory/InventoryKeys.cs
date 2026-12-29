using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace StockMate.Inventory;

/// <summary>
/// 缓存键与界面显示名工具。角色/雇员 ID 只以截断哈希形式落盘。
/// </summary>
public static class InventoryKeys
{
    private const int AnonymizeCacheLimit = 256;
    private static readonly ConcurrentDictionary<ulong, string> AnonymizedIdCache = new();

    public static string AnonymizeId(ulong id)
    {
        if (AnonymizedIdCache.TryGetValue(id, out var cached))
        {
            return cached;
        }

        Span<byte> source = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(source, id);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(source, hash);
        var key = Convert.ToHexStringLower(hash[..8]);
        if (AnonymizedIdCache.Count < AnonymizeCacheLimit)
        {
            AnonymizedIdCache.TryAdd(id, key);
        }

        return key;
    }

    public static string PlayerBag(int page) => $"player-bag-{page}";

    public static string SaddleBag(bool premium, int page) => $"{(premium ? "premium-" : string.Empty)}saddle-bag-{page}";

    public static string RetainerPage(string retainerKey, int page) => $"retainer-{retainerKey}-page-{page}";

    public static string ResolveItemDisplayName(uint itemId, string? metadataName, string? fallbackName = null) =>
        !string.IsNullOrWhiteSpace(metadataName) ? metadataName
        : !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName
        : $"未知物品（编号 {itemId}）";

    public static string GetScopeTitle(InventoryScope scope) => scope switch
    {
        InventoryScope.PlayerBag => "背包",
        InventoryScope.SaddleBag => "陆行鸟鞍囊",
        InventoryScope.PremiumSaddleBag => "高级陆行鸟鞍囊",
        InventoryScope.Retainer => "雇员仓库",
        _ => "库存",
    };

    public static string GetDisplayName(ContainerSnapshot container) => container.Scope switch
    {
        InventoryScope.PlayerBag or InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag =>
            $"{GetScopeTitle(container.Scope)} 第 {container.Page} 页",
        InventoryScope.Retainer => $"雇员「{container.RetainerName ?? "姓名未知"}」· 仓库第 {container.Page} 页",
        _ => "其他库存",
    };
}
