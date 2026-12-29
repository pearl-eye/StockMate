using System;

namespace StockMate.Inventory;

/// <summary>
/// 分仓整理仓库节点的固定标识与容量工具。
/// 雇员继续沿用 16 位十六进制匿名哈希键，陆行鸟鞍囊使用固定保留键以保证零冲突和旧配置兼容。
/// </summary>
public static class OrganizationStorageKeys
{
    public const string SaddleBagKey = "__saddlebag__";
    public const string PremiumSaddleBagKey = "__premium_saddlebag__";

    public const int RetainerMaxSlots = 175;
    public const int SaddleBagMaxSlots = 70;

    public static bool IsSaddleBagKey(string? storageKey) =>
        string.Equals(storageKey, SaddleBagKey, StringComparison.Ordinal);

    public static bool IsPremiumSaddleBagKey(string? storageKey) =>
        string.Equals(storageKey, PremiumSaddleBagKey, StringComparison.Ordinal);

    public static bool IsAnySaddleBagKey(string? storageKey) =>
        IsSaddleBagKey(storageKey) || IsPremiumSaddleBagKey(storageKey);

    public static bool TryGetKeyForScope(InventoryScope scope, out string storageKey)
    {
        switch (scope)
        {
            case InventoryScope.SaddleBag:
                storageKey = SaddleBagKey;
                return true;
            case InventoryScope.PremiumSaddleBag:
                storageKey = PremiumSaddleBagKey;
                return true;
            default:
                storageKey = string.Empty;
                return false;
        }
    }

    public static InventoryScope ResolveScope(string? storageKey)
    {
        if (IsSaddleBagKey(storageKey))
        {
            return InventoryScope.SaddleBag;
        }

        if (IsPremiumSaddleBagKey(storageKey))
        {
            return InventoryScope.PremiumSaddleBag;
        }

        return InventoryScope.Retainer;
    }

    public static int GetMaxSlots(InventoryScope scope) => scope switch
    {
        InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag => SaddleBagMaxSlots,
        _ => RetainerMaxSlots,
    };

    public static int GetMaxSlots(string? storageKey) => GetMaxSlots(ResolveScope(storageKey));

    public static string GetDisplayName(string? storageKey, string? fallback = null)
    {
        if (IsSaddleBagKey(storageKey))
        {
            return "陆行鸟鞍囊";
        }

        if (IsPremiumSaddleBagKey(storageKey))
        {
            return "高级陆行鸟鞍囊";
        }

        return string.IsNullOrWhiteSpace(fallback) ? "找不到该仓库" : fallback;
    }
}

/// <summary>
/// 分仓整理统一仓库节点（雇员仓库、陆行鸟鞍囊、高级陆行鸟鞍囊），纯 C# 无游戏运行态依赖。
/// </summary>
public sealed record OrganizationStorageTarget(
    string StorageKey,
    InventoryScope Scope,
    string Name,
    int SortOrder,
    bool IsAvailable,
    int MaxSlots,
    int CachedItemCount,
    DateTime? LastScannedAtUtc = null,
    bool IsScannedThisSession = false,
    string Comment = "")
{
    public bool IsSaddleBag => this.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag;

    public static OrganizationStorageTarget FromRetainer(RetainerScanInfo retainer) => new(
        retainer.RetainerKey,
        InventoryScope.Retainer,
        retainer.Name,
        retainer.SortOrder,
        retainer.IsAvailable,
        OrganizationStorageKeys.RetainerMaxSlots,
        retainer.CachedItemCount,
        retainer.LastScannedAtUtc,
        retainer.IsScannedThisSession,
        retainer.Comment);
}
