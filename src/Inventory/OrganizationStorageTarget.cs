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

/// <summary>分仓预演时背包及珍稀物品中转检查所需的本次登录读取状态。</summary>
public readonly record struct OrganizationPlanningContext(bool PlayerBagReady, bool ArmoryReady);

/// <summary>分仓整理统一仓库节点。允许保留未开通或仅有历史缓存的仓库绑定。</summary>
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

    public bool CanExecute => this.IsAvailable && this.IsScannedThisSession;

    public string UnavailableReason => this switch
    {
        { CanExecute: true } => string.Empty,
        { IsAvailable: false, AccessIssue.Length: > 0 } => this.AccessIssue,
        { IsAvailable: false, Scope: InventoryScope.SaddleBag } => "尚未解锁陆行鸟鞍囊",
        { IsAvailable: false, Scope: InventoryScope.PremiumSaddleBag } => "未开通高级陆行鸟鞍囊",
        { IsAvailable: false } => "雇员当前不可用",
        { IsSaddleBag: true } => "本次登录库存尚未完整读取，请刷新背包鸟包库存",
        _ => "本次登录库存尚未完整读取，请扫描雇员仓库",
    };

    private string AccessIssue { get; init; } = string.Empty;

    public static OrganizationStorageTarget FromSaddleBag(
        LogicalContainerStatus status,
        bool? unlocked,
        bool? premiumAvailable,
        bool refreshPending)
    {
        var premium = status.Scope == InventoryScope.PremiumSaddleBag;
        var key = premium ? OrganizationStorageKeys.PremiumSaddleBagKey : OrganizationStorageKeys.SaddleBagKey;
        var issue = (unlocked, premium, premiumAvailable) switch
        {
            (null, _, _) => "鞍囊解锁状态尚未确认",
            (false, _, _) => "尚未解锁陆行鸟鞍囊",
            (_, true, null) => "高级陆行鸟鞍囊开通状态尚未确认",
            (_, true, false) => "未开通高级陆行鸟鞍囊",
            _ => string.Empty,
        };
        return new OrganizationStorageTarget(
            key,
            status.Scope,
            OrganizationStorageKeys.GetDisplayName(key),
            premium ? 1001 : 1000,
            issue.Length == 0,
            OrganizationStorageKeys.SaddleBagMaxSlots,
            status.CachedItemCount,
            status.LatestScannedAtUtc,
            status.IsScannedThisSession && !refreshPending)
        {
            AccessIssue = issue,
        };
    }

    public static OrganizationStorageTarget FromRetainer(RetainerScanInfo retainer) => FromRetainer(retainer, refreshPending: false);

    public static OrganizationStorageTarget FromRetainer(RetainerScanInfo retainer, bool refreshPending) => new(
        retainer.RetainerKey,
        InventoryScope.Retainer,
        retainer.Name,
        retainer.SortOrder,
        retainer.IsAvailable,
        OrganizationStorageKeys.RetainerMaxSlots,
        retainer.CachedItemCount,
        retainer.LastScannedAtUtc,
        retainer.IsScannedThisSession && !refreshPending,
        retainer.Comment);
}
