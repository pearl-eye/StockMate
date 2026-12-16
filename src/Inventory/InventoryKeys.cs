using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace StockMate.Inventory;

/// <summary>
/// 缓存键与界面显示名工具。角色/雇员 ID 只以截断哈希形式落盘。
/// </summary>
public static class InventoryKeys
{
    public static string AnonymizeId(ulong id)
    {
        Span<byte> source = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(source, id);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(source, hash);
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }

    public static string PlayerBag(int page) => $"player-bag-{page}";

    public static string SaddleBag(bool premium, int page) => $"{(premium ? "premium-" : string.Empty)}saddle-bag-{page}";

    public static string RetainerPage(string retainerKey, int page) => $"retainer-{retainerKey}-page-{page}";

    public static string GetDisplayName(ContainerSnapshot container) => container.Scope switch
    {
        InventoryScope.PlayerBag => $"背包 {container.Page}",
        InventoryScope.SaddleBag => $"陆行鸟包 {container.Page}",
        InventoryScope.PremiumSaddleBag => $"高级陆行鸟包 {container.Page}",
        InventoryScope.Retainer => $"雇员 {container.RetainerName ?? container.RetainerKey ?? "未知"} · 仓库页 {container.Page}",
        _ => container.ContainerKey,
    };
}
