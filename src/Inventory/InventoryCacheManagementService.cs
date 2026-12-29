using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 历史角色与雇员库存缓存管理服务（纯 C#）：
/// 按需生成角色概览与详情模型，隔离当前角色与历史角色状态，并协调防复活的显式清理持久化。
/// </summary>
public sealed partial class InventoryCacheManagementService
{
    private readonly InventoryLifecycleCoordinator lifecycle;
    private readonly InventoryCacheStore store;
    private readonly Func<bool> isAutomationRunning;
    private readonly Func<bool> isShuttingDown;
    private readonly Func<bool> isCurrentCharacterReady;
    private readonly Func<bool> isCharacterTransitioning;
    private readonly Func<InventoryLiveContext?> getCurrentLiveContext;
    private readonly Func<bool?> isSaddleBagUnlocked;
    private readonly Action<bool>? onActiveCharacterMutated;
    private readonly Func<DateTime> utcNow;

    public InventoryCacheManagementService(
        InventoryLifecycleCoordinator lifecycle,
        InventoryCacheStore store,
        Func<bool>? isAutomationRunning = null,
        Func<bool>? isShuttingDown = null,
        Func<bool>? isCurrentCharacterReady = null,
        Func<bool>? isCharacterTransitioning = null,
        Func<InventoryLiveContext?>? getCurrentLiveContext = null,
        Func<bool?>? isSaddleBagUnlocked = null,
        Action<bool>? onActiveCharacterMutated = null,
        Func<DateTime>? utcNow = null)
    {
        this.lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.isAutomationRunning = isAutomationRunning ?? (() => false);
        this.isShuttingDown = isShuttingDown ?? (() => false);
        this.isCurrentCharacterReady = isCurrentCharacterReady ?? (() => this.lifecycle.CurrentSnapshot is not null);
        this.isCharacterTransitioning = isCharacterTransitioning ?? (() => false);
        this.getCurrentLiveContext = getCurrentLiveContext ?? (() => null);
        this.isSaddleBagUnlocked = isSaddleBagUnlocked ?? (() => null);
        this.onActiveCharacterMutated = onActiveCharacterMutated;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public long CacheCatalogRevision => this.lifecycle.CacheCatalogRevision;

    public long SnapshotRevision => this.lifecycle.SnapshotRevision;

    public string? ActiveCharacterKey => this.lifecycle.ActiveCharacterKey;

    public bool IsOperationBlocked(out string reason)
    {
        if (this.isShuttingDown())
        {
            reason = "插件正在卸载，无法执行缓存清理。";
            return true;
        }

        if (this.isAutomationRunning())
        {
            reason = "当前有自动任务正在运行，请等待任务结束或停止后再清理缓存。";
            return true;
        }

        if (this.isCharacterTransitioning())
        {
            reason = "角色状态正在切换，请等待角色加载完成后再操作。";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    /// <summary>
    /// 主动删除指定非当前历史角色的完整库存缓存。
    /// 不修改当前角色快照、SnapshotRevision、全局配置、白名单、分仓规则与市价缓存。
    /// </summary>
    public CacheCleanupResult TryDeleteHistoricalCharacter(string characterKey)
    {
        if (this.TryGetGuardFailure(out var guardFailure))
        {
            return guardFailure;
        }

        if (string.IsNullOrWhiteSpace(characterKey))
        {
            return CacheCleanupResult.Fail(CacheCleanupFailureReason.TargetNotFound, "未指定要删除的角色记录。");
        }

        if (this.IsActiveCharacter(characterKey))
        {
            return CacheCleanupResult.Fail(
                CacheCleanupFailureReason.CannotDeleteCurrentCharacter,
                "不能直接删除当前登录角色的完整库存缓存。");
        }

        if (!this.lifecycle.Cache.Characters.TryGetValue(characterKey, out var targetSnapshot) || targetSnapshot is null)
        {
            return CacheCleanupResult.Fail(CacheCleanupFailureReason.TargetNotFound, "该角色的库存缓存记录已不存在。");
        }

        var disambiguators = BuildCharacterDisambiguators(this.lifecycle.Cache.Characters);
        var displayName = FormatCharacterLabel(targetSnapshot, disambiguators.GetValueOrDefault(characterKey));
        var now = this.utcNow();

        var saved = this.lifecycle.TryExecuteExplicitCleanup(
            affectsActiveCharacter: false,
            now,
            applyMutation: () =>
            {
                if (this.IsActiveCharacter(characterKey))
                {
                    return false;
                }

                return this.lifecycle.Cache.Characters.Remove(characterKey);
            },
            rollbackMutation: () => this.lifecycle.Cache.Characters[characterKey] = targetSnapshot);

        if (!saved)
        {
            return this.IsActiveCharacter(characterKey)
                ? CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.CannotDeleteCurrentCharacter,
                    "该角色已成为当前登录角色，已取消删除。")
                : CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.PersistenceFailed,
                    $"保存库存缓存失败，「{displayName}」的记录未被删除（文件可能正被占用）。");
        }

        return CacheCleanupResult.Ok($"已删除「{displayName}」的本地库存缓存记录。");
    }

    /// <summary>
    /// 主动删除指定角色下单名雇员的仓库页与装备栏缓存记录。
    /// 当前登录角色仅允许清理已确认移除、列表为空未出现或已停用的雇员记录；绝不修改白名单与分仓规则。
    /// </summary>
    public CacheCleanupResult TryDeleteRetainerCache(string characterKey, string retainerKey)
    {
        if (this.TryGetGuardFailure(out var guardFailure))
        {
            return guardFailure;
        }

        if (string.IsNullOrWhiteSpace(characterKey)
            || string.IsNullOrWhiteSpace(retainerKey)
            || !this.lifecycle.Cache.Characters.TryGetValue(characterKey, out var snapshot)
            || snapshot is null)
        {
            return CacheCleanupResult.Fail(CacheCleanupFailureReason.TargetNotFound, "未找到对应的角色或雇员缓存记录。");
        }

        var isCurrent = this.IsActiveCharacter(characterKey);
        string? liveRetainerName = null;
        if (isCurrent)
        {
            if (!this.isCurrentCharacterReady())
            {
                return CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.CharacterStateUnconfirmed,
                    "当前角色状态尚未就绪，暂无法清理雇员记录。");
            }

            var liveContext = this.getCurrentLiveContext();
            if (liveContext is null
                || !liveContext.RetainerListReady
                || !liveContext.RetainerListComplete
                || liveContext.LiveRetainers is null)
            {
                return CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.TargetStillActiveOrUnconfirmed,
                    "当前角色雇员列表尚未完整同步，暂无法确认并清理该雇员记录。");
            }

            if (liveContext.LiveRetainers.TryGetValue(retainerKey, out var liveState))
            {
                if (liveState.IsAvailable)
                {
                    return CacheCleanupResult.Fail(
                        CacheCleanupFailureReason.TargetStillActiveOrUnconfirmed,
                        "该雇员仍处于当前角色的可用雇员列表中，不能删除在用雇员缓存。");
                }

                liveRetainerName = liveState.Name;
            }
        }

        var hasWarehousePages = false;
        string? cachedRetainerName = liveRetainerName;
        for (var i = 0; i < snapshot.Containers.Count; i++)
        {
            var container = snapshot.Containers[i];
            if (container.Scope == InventoryScope.Retainer
                && IsSameKey(container.RetainerKey, retainerKey))
            {
                hasWarehousePages = true;
                if (string.IsNullOrWhiteSpace(cachedRetainerName) && !string.IsNullOrWhiteSpace(container.RetainerName))
                {
                    cachedRetainerName = container.RetainerName;
                }
            }
        }

        var hadEquipped = snapshot.RetainerEquippedByKey.TryGetValue(retainerKey, out var removedEquipped);
        if (string.IsNullOrWhiteSpace(cachedRetainerName) && !string.IsNullOrWhiteSpace(removedEquipped?.RetainerName))
        {
            cachedRetainerName = removedEquipped!.RetainerName;
        }

        if (!hasWarehousePages && !hadEquipped)
        {
            return CacheCleanupResult.Fail(CacheCleanupFailureReason.TargetNotFound, "该雇员的缓存记录已不存在。");
        }

        var retainerLabel = string.IsNullOrWhiteSpace(cachedRetainerName) ? "未命名雇员" : cachedRetainerName.Trim();
        var originalContainers = new List<ContainerSnapshot>(snapshot.Containers);
        var originalUpdatedAt = snapshot.UpdatedAtUtc;
        var now = this.utcNow();

        var saved = this.lifecycle.TryExecuteExplicitCleanup(
            affectsActiveCharacter: isCurrent,
            now,
            applyMutation: () =>
            {
                var removedPages = snapshot.Containers.RemoveAll(container =>
                    container.Scope == InventoryScope.Retainer
                    && IsSameKey(container.RetainerKey, retainerKey));
                var removedEq = snapshot.RetainerEquippedByKey.Remove(retainerKey);
                if (removedPages == 0 && !removedEq)
                {
                    return false;
                }

                if (isCurrent)
                {
                    snapshot.UpdatedAtUtc = now >= this.lifecycle.SessionStartedAtUtc
                        ? now
                        : this.lifecycle.SessionStartedAtUtc;
                }

                return true;
            },
            rollbackMutation: () =>
            {
                snapshot.Containers = originalContainers;
                if (hadEquipped)
                {
                    snapshot.RetainerEquippedByKey[retainerKey] = removedEquipped!;
                }

                snapshot.UpdatedAtUtc = originalUpdatedAt;
            });

        if (!saved)
        {
            return CacheCleanupResult.Fail(
                CacheCleanupFailureReason.PersistenceFailed,
                $"保存库存缓存失败，雇员「{retainerLabel}」的记录未被删除（文件可能正被占用）。");
        }

        if (isCurrent)
        {
            this.onActiveCharacterMutated?.Invoke(false);
        }

        return CacheCleanupResult.Ok($"已删除雇员「{retainerLabel}」的本地仓库与装备缓存记录。");
    }

    /// <summary>
    /// 由用户主动确认后，清除当前已停用高级陆行鸟鞍囊（或历史角色）的高级鞍囊历史缓存。
    /// 已开通或权限未确认的高级鞍囊绝不允许清除。
    /// </summary>
    public CacheCleanupResult TryClearUnavailablePremiumSaddleBag(string characterKey)
    {
        if (this.TryGetGuardFailure(out var guardFailure))
        {
            return guardFailure;
        }

        if (string.IsNullOrWhiteSpace(characterKey)
            || !this.lifecycle.Cache.Characters.TryGetValue(characterKey, out var snapshot)
            || snapshot is null)
        {
            return CacheCleanupResult.Fail(CacheCleanupFailureReason.TargetNotFound, "未找到对应的角色缓存记录。");
        }

        var isCurrent = this.IsActiveCharacter(characterKey);
        if (isCurrent)
        {
            if (!this.isCurrentCharacterReady())
            {
                return CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.CharacterStateUnconfirmed,
                    "当前角色状态尚未就绪，暂无法清除高级陆行鸟鞍囊缓存。");
            }

            var liveContext = this.getCurrentLiveContext();
            if (liveContext?.PremiumSaddleBagAvailable is true)
            {
                return CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.TargetStillActiveOrUnconfirmed,
                    "高级陆行鸟鞍囊当前处于已开通状态，无法清除。");
            }

            if (liveContext?.PremiumSaddleBagAvailable is null)
            {
                return CacheCleanupResult.Fail(
                    CacheCleanupFailureReason.TargetStillActiveOrUnconfirmed,
                    "高级陆行鸟鞍囊权限尚未确认，暂无法清除历史记录。");
            }
        }

        var hasPremiumPages = false;
        for (var i = 0; i < snapshot.Containers.Count; i++)
        {
            if (snapshot.Containers[i].Scope == InventoryScope.PremiumSaddleBag)
            {
                hasPremiumPages = true;
                break;
            }
        }

        if (!hasPremiumPages)
        {
            return CacheCleanupResult.Fail(CacheCleanupFailureReason.TargetNotFound, "该角色没有可清除的高级陆行鸟鞍囊历史缓存。");
        }

        var originalContainers = new List<ContainerSnapshot>(snapshot.Containers);
        var originalUpdatedAt = snapshot.UpdatedAtUtc;
        var now = this.utcNow();

        var saved = this.lifecycle.TryExecuteExplicitCleanup(
            affectsActiveCharacter: isCurrent,
            now,
            applyMutation: () =>
            {
                var removed = snapshot.Containers.RemoveAll(static c => c.Scope == InventoryScope.PremiumSaddleBag);
                if (removed == 0)
                {
                    return false;
                }

                if (isCurrent)
                {
                    snapshot.UpdatedAtUtc = now >= this.lifecycle.SessionStartedAtUtc
                        ? now
                        : this.lifecycle.SessionStartedAtUtc;
                }

                return true;
            },
            rollbackMutation: () =>
            {
                snapshot.Containers = originalContainers;
                snapshot.UpdatedAtUtc = originalUpdatedAt;
            },
            resetPremiumSaddleFreshness: isCurrent);

        if (!saved)
        {
            return CacheCleanupResult.Fail(
                CacheCleanupFailureReason.PersistenceFailed,
                "保存库存缓存失败，高级陆行鸟鞍囊历史记录未被清除（文件可能正被占用）。");
        }

        if (isCurrent)
        {
            this.onActiveCharacterMutated?.Invoke(true);
        }

        return CacheCleanupResult.Ok("已清除高级陆行鸟鞍囊的历史缓存记录。");
    }

    private bool TryGetGuardFailure(out CacheCleanupResult result)
    {
        if (this.isShuttingDown())
        {
            result = CacheCleanupResult.Fail(CacheCleanupFailureReason.PluginShuttingDown, "插件正在卸载，无法执行缓存清理。");
            return true;
        }

        if (this.isAutomationRunning())
        {
            result = CacheCleanupResult.Fail(
                CacheCleanupFailureReason.AutomationRunning,
                "当前有自动任务正在运行，请等待任务结束或停止后再清理缓存。");
            return true;
        }

        if (this.isCharacterTransitioning())
        {
            result = CacheCleanupResult.Fail(
                CacheCleanupFailureReason.CharacterStateUnconfirmed,
                "角色状态正在切换，请等待角色加载完成后再操作。");
            return true;
        }

        result = null!;
        return false;
    }

    private bool IsActiveCharacter(string characterKey) =>
        IsSameKey(characterKey, this.lifecycle.ActiveCharacterKey)
        || IsSameKey(characterKey, this.lifecycle.CurrentSnapshot?.CharacterKey);

    private static bool IsSameKey(string? left, string? right) =>
        !string.IsNullOrEmpty(left)
        && !string.IsNullOrEmpty(right)
        && string.Equals(left, right, StringComparison.Ordinal);
}
