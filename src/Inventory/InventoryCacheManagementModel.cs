using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 缓存管理界面中各项容器与记录的统一状态分类。
/// </summary>
public enum CacheContainerCategoryStatus
{
    CurrentSession = 0,
    PartialSession = 1,
    Historical = 2,
    NotScanned = 3,
    NotUnlocked = 4,
    Unavailable = 5,
    Unconfirmed = 6,
    Removed = 7,
    NotInEmptyRoster = 8,
}

public enum CacheCleanupFailureReason
{
    None = 0,
    AutomationRunning = 1,
    PluginShuttingDown = 2,
    CharacterStateUnconfirmed = 3,
    CannotDeleteCurrentCharacter = 4,
    TargetNotFound = 5,
    TargetStillActiveOrUnconfirmed = 6,
    PersistenceFailed = 7,
}

public sealed record CacheCleanupResult(
    bool Succeeded,
    CacheCleanupFailureReason FailureReason,
    string Message)
{
    public static CacheCleanupResult Ok(string message) =>
        new(true, CacheCleanupFailureReason.None, message);

    public static CacheCleanupResult Fail(CacheCleanupFailureReason reason, string message) =>
        new(false, reason, message);
}

/// <summary>
/// 角色列表中的单行摘要；CharacterKey 仅作为程序内部标识，不直接展示给用户。
/// </summary>
public sealed record CachedCharacterSummary(
    string CharacterKey,
    string DisplayName,
    string? DuplicateDisambiguator,
    bool IsCurrentCharacter,
    int RetainerCount,
    int InventoryStackCount,
    int UniqueItemKindCount,
    int TotalItemQuantity,
    DateTime LastUpdatedAtUtc,
    bool CanDelete)
{
    public string FullDisplayName => string.IsNullOrEmpty(this.DuplicateDisambiguator)
        ? this.DisplayName
        : $"{this.DisplayName}（{this.DuplicateDisambiguator}）";
}

/// <summary>
/// 库存缓存管理顶部概览与角色列表模型。
/// </summary>
public sealed record CacheOverviewModel(
    int CharacterCount,
    long? CacheFileSizeBytes,
    bool HasUnsavedChanges,
    string? ActiveCharacterKey,
    IReadOnlyList<CachedCharacterSummary> Characters);

/// <summary>
/// 单个容器或收藏类记录的缓存概况。
/// </summary>
public sealed record CachedSectionSummary(
    string Title,
    CacheContainerCategoryStatus Status,
    string StatusLabel,
    string RecordSummary,
    DateTime? LastScannedAtUtc,
    int RecordCount,
    int UniqueItemCount,
    bool HasCachedData,
    bool CanClear,
    string? StatusNote = null);

/// <summary>
/// 单个已缓存雇员的仓库与装备摘要；RetainerKey 仅作为内部标识，不直接展示给用户。
/// </summary>
public sealed record CachedRetainerDetail(
    string RetainerKey,
    string DisplayName,
    string? DuplicateDisambiguator,
    int SortOrder,
    int CachedPageCount,
    int WarehouseStackCount,
    int WarehouseUniqueItemCount,
    int EquippedItemCount,
    bool IsEquipmentOnly,
    DateTime? LastScannedAtUtc,
    CacheContainerCategoryStatus Status,
    string StatusLabel,
    bool CanDelete,
    string? ActionHint = null)
{
    public string FullDisplayName => string.IsNullOrEmpty(this.DuplicateDisambiguator)
        ? this.DisplayName
        : $"{this.DisplayName}（{this.DuplicateDisambiguator}）";
}

/// <summary>
/// 单个角色的完整缓存详情视图模型。
/// </summary>
public sealed record CachedCharacterDetailModel(
    CachedCharacterSummary Summary,
    CachedSectionSummary PlayerBag,
    CachedSectionSummary SaddleBag,
    CachedSectionSummary PremiumSaddleBag,
    CachedSectionSummary ArmoryAndEquipped,
    CachedSectionSummary Armoire,
    CachedSectionSummary GlamourDresser,
    CachedSectionSummary Achievements,
    CachedSectionSummary UnlockedItems,
    IReadOnlyList<CachedRetainerDetail> Retainers,
    bool RetainerListConfirmedForCurrent,
    string? LiveStatusHint);
