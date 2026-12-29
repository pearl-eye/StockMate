using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Inventory;

[Flags]
public enum InventoryRefreshScopes
{
    None = 0,
    PlayerBag = 1 << 0,
    SaddleBag = 1 << 1,
    PremiumSaddleBag = 1 << 2,
    Retainer = 1 << 3,
    Armory = 1 << 4,
    AllContainers = PlayerBag | SaddleBag | PremiumSaddleBag | Retainer,
}

public readonly record struct RetainerEquippedCapture(bool IsLoaded, List<uint> ItemIds);

/// <summary>
/// 纯 C# 库存缓存生命周期协调器：
/// 管理登录会话时间、角色切换与登出、四类容器独立刷新重试、不可变容器替换以及带退避重试的异步持久化。
/// </summary>
public sealed partial class InventoryLifecycleCoordinator
{
    public const double InventoryDebounceSeconds = 0.3d;
    public const double ActiveRetrySeconds = 0.5d;
    public const double PassiveSaddlePollSeconds = 1.0d;
    public const double SaveDebounceSeconds = 1.5d;
    public const double InitialSaveRetryBackoffSeconds = 2.0d;
    public const double MaxSaveRetryBackoffSeconds = 30.0d;

    private struct ScopeRefreshState
    {
        public bool Needed;
        public bool ForceTimestamp;
        public DateTime EventUtc;
        public DateTime LastAttemptUtc;
    }

    private readonly InventoryCacheStore store;
    private readonly InventoryCache cache;
    private readonly Func<uint, ItemMetadata> resolveMetadata;
    private readonly Action<string>? logDebug;
    private readonly Action<string>? logWarning;

    private string? activeCharacterKey;
    private CharacterInventorySnapshot? currentSnapshot;
    private ScopeRefreshState playerBagState;
    private ScopeRefreshState saddleBagState;
    private ScopeRefreshState premiumSaddleBagState;
    private InventoryRefreshScopes changedSaddleBags;
    private bool retainerRefreshRequested;
    private bool armoryRefreshRequested;
    private bool saddleBagFreshThisSession;
    private bool premiumSaddleBagFreshThisSession;

    private long dirtyVersion;
    private long persistedVersion;
    private long inFlightSaveVersion;
    private DateTime lastDirtyUtc = DateTime.MinValue;
    private DateTime nextSaveRetryUtc = DateTime.MinValue;
    private int consecutiveSaveFailures;
    private Task<bool>? pendingSaveTask;

    public InventoryLifecycleCoordinator(
        InventoryCacheStore store,
        Func<uint, ItemMetadata> resolveMetadata,
        DateTime nowUtc,
        Action<string>? logDebug = null,
        Action<string>? logWarning = null)
    {
        this.store = store;
        this.resolveMetadata = resolveMetadata;
        this.logDebug = logDebug;
        this.logWarning = logWarning;
        this.SessionStartedAtUtc = nowUtc;
        this.cache = store.Load();
    }

    public InventoryCache Cache => this.cache;

    public DateTime SessionStartedAtUtc { get; private set; }

    public string? ActiveCharacterKey => this.activeCharacterKey;

    public CharacterInventorySnapshot? CurrentSnapshot => this.currentSnapshot;

    // 切换角色期间，游戏可能已经更新角色编号，库存仍属于上一个角色。
    internal bool IsCurrentCharacter(ulong contentId) =>
        contentId != 0 && this.currentSnapshot is { } snapshot
        && string.Equals(snapshot.CharacterKey, InventoryKeys.AnonymizeId(contentId), StringComparison.Ordinal);

    public long SnapshotRevision { get; private set; } = 1;

    public bool RetainerRefreshRequested
    {
        get => this.retainerRefreshRequested;
        set => this.retainerRefreshRequested = value;
    }

    public bool ArmoryRefreshRequested
    {
        get => this.armoryRefreshRequested;
        set => this.armoryRefreshRequested = value;
    }

    public bool HasUnsavedChanges => this.dirtyVersion > Volatile.Read(ref this.persistedVersion);

    public int ConsecutiveSaveFailures => this.consecutiveSaveFailures;

    public DateTime NextSaveRetryUtc => this.nextSaveRetryUtc;

    public bool HasPendingSaveTask => this.pendingSaveTask is { IsCompleted: false };

    public bool IsPlayerBagRefreshPending => this.playerBagState.Needed;

    public bool IsSaddleBagRefreshPending => this.saddleBagState.Needed;

    public bool IsPremiumSaddleBagRefreshPending => this.premiumSaddleBagState.Needed;

    internal InventoryRefreshScopes PendingLocalScopes =>
        (this.playerBagState.Needed ? InventoryRefreshScopes.PlayerBag : InventoryRefreshScopes.None)
        | (this.saddleBagState.Needed ? InventoryRefreshScopes.SaddleBag : InventoryRefreshScopes.None)
        | (this.premiumSaddleBagState.Needed ? InventoryRefreshScopes.PremiumSaddleBag : InventoryRefreshScopes.None);

    // 任务逐项确认本次读取，此处复核收起窗口时的缓存，防止漏掉读取之后的库存变更。
    internal bool IsLocalInventoryCurrent(bool unlocked, bool premium) =>
        !this.playerBagState.Needed && this.IsScopeFreshThisSession(InventoryScope.PlayerBag)
        && (!unlocked || (!this.saddleBagState.Needed && this.IsScopeFreshThisSession(InventoryScope.SaddleBag)))
        && (!unlocked || !premium || (!this.premiumSaddleBagState.Needed && this.IsScopeFreshThisSession(InventoryScope.PremiumSaddleBag)));

    // 切换雇员时，游戏中的编号可能已经改变，仓库和装备仍属于上一名雇员。
    internal static string? ResolveActiveRetainerKey(ulong observedId, ulong currentId) =>
        currentId != 0 && currentId == observedId ? InventoryKeys.AnonymizeId(currentId) : null;

    public void SwitchCharacter(string characterKey, string characterName, DateTime nowUtc)
    {
        if (this.activeCharacterKey is not null)
        {
            this.FlushSaveNow(nowUtc);
        }

        this.SessionStartedAtUtc = nowUtc;
        this.activeCharacterKey = characterKey;
        if (!this.cache.Characters.TryGetValue(characterKey, out var snapshot))
        {
            snapshot = new CharacterInventorySnapshot
            {
                CharacterKey = characterKey,
                CharacterName = characterName,
                UpdatedAtUtc = nowUtc,
            };
            this.cache.Characters[characterKey] = snapshot;
        }
        else if (!string.IsNullOrEmpty(characterName)
            && !string.Equals(snapshot.CharacterName, characterName, StringComparison.Ordinal))
        {
            snapshot.CharacterName = characterName;
            this.MarkDirty(nowUtc);
        }

        this.currentSnapshot = snapshot;
        this.changedSaddleBags = InventoryRefreshScopes.None;
        this.saddleBagFreshThisSession = false;
        this.premiumSaddleBagFreshThisSession = false;

        if (InventoryValidityEvaluator.BackfillLegacyCollectables(snapshot, this.resolveMetadata))
        {
            snapshot.UpdatedAtUtc = nowUtc;
            this.MarkDirty(nowUtc);
        }

        this.SnapshotRevision++;
        this.playerBagState = new ScopeRefreshState { Needed = true, EventUtc = nowUtc.AddSeconds(-1d), LastAttemptUtc = DateTime.MinValue };
        this.saddleBagState = new ScopeRefreshState { Needed = true, EventUtc = nowUtc.AddSeconds(-1d), LastAttemptUtc = DateTime.MinValue };
        this.premiumSaddleBagState = new ScopeRefreshState { Needed = true, EventUtc = nowUtc.AddSeconds(-1d), LastAttemptUtc = DateTime.MinValue };
        this.retainerRefreshRequested = true;
        this.armoryRefreshRequested = true;

        this.logDebug?.Invoke($"[StockMate] 当前库存角色：{characterName}");
    }

    public void LeaveCharacter(DateTime nowUtc)
    {
        this.FlushSaveNow(nowUtc);

        this.activeCharacterKey = null;
        this.currentSnapshot = null;
        this.SnapshotRevision++;
        this.playerBagState = default;
        this.saddleBagState = default;
        this.premiumSaddleBagState = default;
        this.retainerRefreshRequested = false;
        this.armoryRefreshRequested = false;
        this.saddleBagFreshThisSession = false;
        this.premiumSaddleBagFreshThisSession = false;
    }

    public void UpdateCharacterName(string characterName, DateTime nowUtc)
    {
        if (this.currentSnapshot is null
            || string.IsNullOrEmpty(characterName)
            || string.Equals(this.currentSnapshot.CharacterName, characterName, StringComparison.Ordinal))
        {
            return;
        }

        this.currentSnapshot.CharacterName = characterName;
        this.MarkDirty(nowUtc);
    }

    public void NotifyScopesChanged(InventoryRefreshScopes scopes, DateTime nowUtc)
    {
        if (this.currentSnapshot is null || scopes == InventoryRefreshScopes.None)
        {
            return;
        }

        this.changedSaddleBags |= scopes & (InventoryRefreshScopes.SaddleBag | InventoryRefreshScopes.PremiumSaddleBag);
        if ((scopes & InventoryRefreshScopes.PlayerBag) != 0)
        {
            this.playerBagState.Needed = true;
            this.playerBagState.EventUtc = nowUtc;
        }

        if ((scopes & InventoryRefreshScopes.SaddleBag) != 0)
        {
            this.saddleBagState.Needed = true;
            this.saddleBagState.EventUtc = nowUtc;
        }

        if ((scopes & InventoryRefreshScopes.PremiumSaddleBag) != 0)
        {
            this.premiumSaddleBagState.Needed = true;
            this.premiumSaddleBagState.EventUtc = nowUtc;
        }

        if ((scopes & InventoryRefreshScopes.Retainer) != 0)
        {
            this.retainerRefreshRequested = true;
        }

        if ((scopes & InventoryRefreshScopes.Armory) != 0)
        {
            this.armoryRefreshRequested = true;
        }
    }

    // 登录后的首次后台刷新可能还在等待容器加载。只有实际变更才使完整的历史缓存失效。
    internal bool HasSaddleBagCache(bool includePremium)
    {
        var required = InventoryRefreshScopes.SaddleBag
            | (includePremium ? InventoryRefreshScopes.PremiumSaddleBag : InventoryRefreshScopes.None);
        return (this.changedSaddleBags & required) == 0
            && HasPages(InventoryScope.SaddleBag)
            && (!includePremium || HasPages(InventoryScope.PremiumSaddleBag));

        bool HasPages(InventoryScope scope)
        {
            var pages = InventoryValidityEvaluator.GetExpectedPageCount(scope);
            for (var page = 1; page <= pages; page++)
            {
                if (this.currentSnapshot?.Containers.Any(c => c.Scope == scope && c.Page == page && c.LastScannedAtUtc != default) != true)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public void RequestImmediateRefresh(DateTime nowUtc, bool forceTimestampUpdate = true)
    {
        var pastEvent = nowUtc.AddSeconds(-1d);
        this.playerBagState = new ScopeRefreshState
        {
            Needed = true,
            ForceTimestamp = forceTimestampUpdate,
            EventUtc = pastEvent,
            LastAttemptUtc = DateTime.MinValue,
        };
        this.saddleBagState = new ScopeRefreshState
        {
            Needed = true,
            ForceTimestamp = forceTimestampUpdate,
            EventUtc = pastEvent,
            LastAttemptUtc = DateTime.MinValue,
        };
        this.premiumSaddleBagState = new ScopeRefreshState
        {
            Needed = true,
            ForceTimestamp = forceTimestampUpdate,
            EventUtc = pastEvent,
            LastAttemptUtc = DateTime.MinValue,
        };
        this.retainerRefreshRequested = true;
        this.armoryRefreshRequested = true;
    }

    public bool ShouldAttemptPlayerBagRefresh(DateTime nowUtc)
    {
        if (this.currentSnapshot is null || !this.playerBagState.Needed)
        {
            return false;
        }

        return IsDue(this.playerBagState, nowUtc, ActiveRetrySeconds);
    }

    /// <summary>
    /// 快速判断当前帧是否存在需要检查的本地容器（背包/普通鞍囊/高级鞍囊），
    /// 避免在所有本地容器均已完成本会话同步且无待刷新状态时逐帧查询 PendingOperations 与鞍囊窗口。
    /// </summary>
    internal bool HasLocalRefreshWork(
        DateTime nowUtc,
        bool? premiumAvailable,
        out bool checkPlayerBag,
        out bool checkSaddleBag,
        out bool checkPremiumSaddleBag)
    {
        if (this.currentSnapshot is null)
        {
            checkPlayerBag = false;
            checkSaddleBag = false;
            checkPremiumSaddleBag = false;
            return false;
        }

        checkPlayerBag = this.playerBagState.Needed && IsDue(this.playerBagState, nowUtc, ActiveRetrySeconds);

        // 鞍囊已在本会话完成完整读取且未置脏时，无需每帧探测鞍囊窗口。
        checkSaddleBag = this.saddleBagState.Needed
            ? IsDue(this.saddleBagState, nowUtc, ActiveRetrySeconds)
            : !this.saddleBagFreshThisSession;

        if (premiumAvailable is false)
        {
            this.premiumSaddleBagState.Needed = false;
            this.premiumSaddleBagState.ForceTimestamp = false;
            checkPremiumSaddleBag = false;
        }
        else if (premiumAvailable is null)
        {
            checkPremiumSaddleBag = false;
        }
        else
        {
            checkPremiumSaddleBag = this.premiumSaddleBagState.Needed
                ? IsDue(this.premiumSaddleBagState, nowUtc, ActiveRetrySeconds)
                : !this.premiumSaddleBagFreshThisSession;
        }

        return checkPlayerBag || checkSaddleBag || checkPremiumSaddleBag;
    }

    public bool ShouldAttemptSaddleBagRefresh(DateTime nowUtc, bool isSaddleBagOpen)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        if (!this.saddleBagState.Needed)
        {
            if (isSaddleBagOpen && !this.saddleBagFreshThisSession && !this.IsScopeFreshThisSession(InventoryScope.SaddleBag))
            {
                this.saddleBagState.Needed = true;
                this.saddleBagState.EventUtc = nowUtc.AddSeconds(-1d);
            }
            else
            {
                return false;
            }
        }

        var retryInterval = isSaddleBagOpen || this.saddleBagState.ForceTimestamp
            ? ActiveRetrySeconds
            : PassiveSaddlePollSeconds;
        return IsDue(this.saddleBagState, nowUtc, retryInterval);
    }

    public bool ShouldAttemptPremiumSaddleBagRefresh(DateTime nowUtc, bool? premiumAvailable, bool isSaddleBagOpen)
    {
        if (this.currentSnapshot is null || premiumAvailable is null)
        {
            return false;
        }

        if (premiumAvailable is false)
        {
            // 已确认停用高级鞍囊，停止轮询但保留历史缓存记录。
            this.premiumSaddleBagState.Needed = false;
            this.premiumSaddleBagState.ForceTimestamp = false;
            return false;
        }

        if (!this.premiumSaddleBagState.Needed)
        {
            if (isSaddleBagOpen && !this.premiumSaddleBagFreshThisSession && !this.IsScopeFreshThisSession(InventoryScope.PremiumSaddleBag))
            {
                this.premiumSaddleBagState.Needed = true;
                this.premiumSaddleBagState.EventUtc = nowUtc.AddSeconds(-1d);
            }
            else
            {
                return false;
            }
        }

        var retryInterval = isSaddleBagOpen || this.premiumSaddleBagState.ForceTimestamp
            ? ActiveRetrySeconds
            : PassiveSaddlePollSeconds;
        return IsDue(this.premiumSaddleBagState, nowUtc, retryInterval);
    }

    public void RecordScopeRefreshFailed(InventoryScope scope, DateTime nowUtc)
    {
        switch (scope)
        {
            case InventoryScope.PlayerBag:
                this.playerBagState.Needed = true;
                this.playerBagState.LastAttemptUtc = nowUtc;
                break;
            case InventoryScope.SaddleBag:
                this.saddleBagState.Needed = true;
                this.saddleBagState.LastAttemptUtc = nowUtc;
                break;
            case InventoryScope.PremiumSaddleBag:
                this.premiumSaddleBagState.Needed = true;
                this.premiumSaddleBagState.LastAttemptUtc = nowUtc;
                break;
        }
    }

    /// <summary>
    /// 以整组原子方式提交背包、普通鞍囊或高级鞍囊的全部页面。
    /// 若与当前会话已有快照完全一致则跳过无效脏标记，避免主线程和磁盘重复开销。
    /// </summary>
    public bool CommitAtomicPlayerScope(
        InventoryScope scope,
        IReadOnlyList<List<ItemStackSnapshot>> pages,
        DateTime nowUtc,
        bool? forceTimestampOverride = null)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        var expectedPages = InventoryValidityEvaluator.GetExpectedPageCount(scope);
        if (pages.Count != expectedPages)
        {
            this.RecordScopeRefreshFailed(scope, nowUtc);
            return false;
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        var forceTimestamp = forceTimestampOverride ?? this.GetForceTimestampFlag(scope);
        var anyModified = false;

        for (var i = 0; i < expectedPages; i++)
        {
            var pageNumber = i + 1;
            var containerKey = scope switch
            {
                InventoryScope.PlayerBag => InventoryKeys.PlayerBag(pageNumber),
                InventoryScope.SaddleBag => InventoryKeys.SaddleBag(false, pageNumber),
                InventoryScope.PremiumSaddleBag => InventoryKeys.SaddleBag(true, pageNumber),
                _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
            };

            if (this.ReplaceContainerIfNeeded(
                    containerKey,
                    scope,
                    pageNumber,
                    retainerKey: null,
                    retainerName: null,
                    retainerOrder: null,
                    pages[i],
                    effectiveNow,
                    forceTimestamp))
            {
                anyModified = true;
            }
        }

        if (anyModified)
        {
            this.currentSnapshot.UpdatedAtUtc = effectiveNow;
            this.MarkDirty(effectiveNow);
        }

        this.ClearScopeRefreshNeeded(scope, effectiveNow);
        return true;
    }

    /// <summary>
    /// 原子提交单个雇员的 7 页仓库与可选装备栏快照。
    /// </summary>
    public bool TryCommitRetainerCapture(
        string retainerKey,
        string retainerName,
        int? retainerOrder,
        IReadOnlyList<List<ItemStackSnapshot>> pageItems,
        bool allPagesLoaded,
        int expectedItemCount,
        bool allowEmptyOverwrite,
        bool retainerListConfirmed,
        DateTime nowUtc,
        RetainerEquippedCapture? equippedCapture,
        out int capturedStacks)
    {
        capturedStacks = 0;
        if (this.currentSnapshot is null
            || string.IsNullOrWhiteSpace(retainerKey)
            || pageItems.Count != InventoryValidityEvaluator.RetainerPageCount)
        {
            return false;
        }

        var totalStacks = 0;
        for (var i = 0; i < pageItems.Count; i++)
        {
            totalStacks += pageItems[i].Count;
        }

        // 操作后雇员列表的数量可能尚未更新。只有七页全部加载完成，才允许确认仓库已清空。
        if (totalStacks == 0 && (allowEmptyOverwrite ? !allPagesLoaded : expectedItemCount > 0))
        {
            return false;
        }

        // 未置位 IsLoaded 的回退读取读到 0 格时，若已有非空历史缓存或雇员列表未确认 0 物品，则拒绝覆写。
        if (!allPagesLoaded && totalStacks == 0)
        {
            var hadItems = this.currentSnapshot.Containers.Any(
                container => container.Scope == InventoryScope.Retainer
                    && string.Equals(container.RetainerKey, retainerKey, StringComparison.Ordinal)
                    && container.Items.Count > 0);
            if (hadItems || !retainerListConfirmed)
            {
                return false;
            }
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        var anyModified = false;
        for (var i = 0; i < pageItems.Count; i++)
        {
            var pageNumber = i + 1;
            if (this.ReplaceContainerIfNeeded(
                    InventoryKeys.RetainerPage(retainerKey, pageNumber),
                    InventoryScope.Retainer,
                    pageNumber,
                    retainerKey,
                    retainerName,
                    retainerOrder,
                    pageItems[i],
                    effectiveNow,
                    forceTimestamp: false))
            {
                anyModified = true;
            }
        }

        if (equippedCapture is { } eq)
        {
            if (this.UpdateRetainerEquippedIfNeeded(retainerKey, retainerName, eq, effectiveNow))
            {
                anyModified = true;
            }
        }

        if (anyModified)
        {
            this.currentSnapshot.UpdatedAtUtc = effectiveNow;
            this.MarkDirty(effectiveNow);
        }

        this.retainerRefreshRequested = false;
        capturedStacks = totalStacks;
        return true;
    }

    /// <summary>
    /// 更新雇员装备栏快照：实时已加载时允许合法清空；回退模式下读到空集合时保留非空历史记录。
    /// </summary>
    public bool UpdateRetainerEquippedIfNeeded(
        string retainerKey,
        string retainerName,
        RetainerEquippedCapture capture,
        DateTime nowUtc)
    {
        if (this.currentSnapshot is null || string.IsNullOrWhiteSpace(retainerKey))
        {
            return false;
        }

        var hasExisting = this.currentSnapshot.RetainerEquippedByKey.TryGetValue(retainerKey, out var existing);
        if (!capture.IsLoaded && capture.ItemIds.Count == 0 && hasExisting && existing!.ItemIds.Count > 0)
        {
            return false;
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        var normalizedIds = NormalizeSortedDistinctIds(capture.ItemIds);
        var needsUpdate = !hasExisting
            || existing!.ScannedAtUtc < this.SessionStartedAtUtc
            || !string.Equals(existing.RetainerName, retainerName, StringComparison.Ordinal)
            || !CollectionsMarshal.AsSpan(existing.ItemIds).SequenceEqual(CollectionsMarshal.AsSpan(normalizedIds));

        if (!needsUpdate)
        {
            return false;
        }

        this.currentSnapshot.RetainerEquippedByKey[retainerKey] = new RetainerEquippedSnapshot
        {
            RetainerName = retainerName,
            ScannedAtUtc = effectiveNow,
            ItemIds = normalizedIds,
        };
        return true;
    }

    /// <summary>
    /// 在已确认当前角色的实时雇员列表后，清理已解雇雇员的仓库页与装备栏残留记录。
    /// </summary>
    public bool PruneRemovedRetainers(IReadOnlySet<string> liveRetainerKeys, DateTime nowUtc)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        var removedContainers = this.currentSnapshot.Containers.RemoveAll(container =>
            container.Scope == InventoryScope.Retainer
            && !string.IsNullOrEmpty(container.RetainerKey)
            && !liveRetainerKeys.Contains(container.RetainerKey));

        var removedEquippedKeys = new List<string>();
        foreach (var key in this.currentSnapshot.RetainerEquippedByKey.Keys)
        {
            if (!liveRetainerKeys.Contains(key))
            {
                removedEquippedKeys.Add(key);
            }
        }

        for (var i = 0; i < removedEquippedKeys.Count; i++)
        {
            this.currentSnapshot.RetainerEquippedByKey.Remove(removedEquippedKeys[i]);
        }

        if (removedContainers == 0 && removedEquippedKeys.Count == 0)
        {
            return false;
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        this.currentSnapshot.UpdatedAtUtc = effectiveNow;
        this.MarkDirty(effectiveNow);
        this.logDebug?.Invoke($"[StockMate] 已清理已解雇雇员缓存：{removedContainers} 页仓库，{removedEquippedKeys.Count} 条装备记录。");
        return true;
    }

    public void MarkDirty(DateTime nowUtc)
    {
        this.dirtyVersion++;
        this.SnapshotRevision++;
        this.lastDirtyUtc = nowUtc;
    }

    private bool IsScopeFreshThisSession(InventoryScope scope)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        var status = InventoryValidityEvaluator.EvaluateLogicalContainer(
            this.currentSnapshot,
            scope,
            retainerKey: null,
            new InventoryLiveContext
            {
                SessionStartedAtUtc = this.SessionStartedAtUtc,
                PremiumSaddleBagAvailable = scope == InventoryScope.PremiumSaddleBag ? true : null,
            });
        return status.Freshness == InventoryDataFreshness.Current;
    }

    private DateTime EnsureSessionTimestamp(DateTime nowUtc) =>
        nowUtc >= this.SessionStartedAtUtc ? nowUtc : this.SessionStartedAtUtc;

    private bool GetForceTimestampFlag(InventoryScope scope) => scope switch
    {
        InventoryScope.PlayerBag => this.playerBagState.ForceTimestamp,
        InventoryScope.SaddleBag => this.saddleBagState.ForceTimestamp,
        InventoryScope.PremiumSaddleBag => this.premiumSaddleBagState.ForceTimestamp,
        _ => false,
    };

    private void ClearScopeRefreshNeeded(InventoryScope scope, DateTime nowUtc)
    {
        switch (scope)
        {
            case InventoryScope.PlayerBag:
                this.playerBagState.Needed = false;
                this.playerBagState.ForceTimestamp = false;
                this.playerBagState.LastAttemptUtc = nowUtc;
                break;
            case InventoryScope.SaddleBag:
                this.changedSaddleBags &= ~InventoryRefreshScopes.SaddleBag;
                this.saddleBagFreshThisSession = true;
                this.saddleBagState.Needed = false;
                this.saddleBagState.ForceTimestamp = false;
                this.saddleBagState.LastAttemptUtc = nowUtc;
                break;
            case InventoryScope.PremiumSaddleBag:
                this.changedSaddleBags &= ~InventoryRefreshScopes.PremiumSaddleBag;
                this.premiumSaddleBagFreshThisSession = true;
                this.premiumSaddleBagState.Needed = false;
                this.premiumSaddleBagState.ForceTimestamp = false;
                this.premiumSaddleBagState.LastAttemptUtc = nowUtc;
                break;
        }
    }

    private static List<uint> NormalizeSortedDistinctIds(List<uint> source)
    {
        var alreadyNormalized = true;
        uint previous = 0;
        for (var i = 0; i < source.Count; i++)
        {
            var id = source[i];
            if (id == 0 || (i > 0 && id <= previous))
            {
                alreadyNormalized = false;
                break;
            }

            previous = id;
        }

        if (alreadyNormalized)
        {
            return source;
        }

        var unique = new HashSet<uint>(source.Count);
        var result = new List<uint>(source.Count);
        for (var i = 0; i < source.Count; i++)
        {
            var id = source[i];
            if (id != 0 && unique.Add(id))
            {
                result.Add(id);
            }
        }

        result.Sort();
        return result;
    }

    private static bool IsDue(ScopeRefreshState state, DateTime nowUtc, double retrySeconds)
    {
        if (state.LastAttemptUtc != DateTime.MinValue
            && (nowUtc - state.LastAttemptUtc).TotalSeconds < retrySeconds)
        {
            return false;
        }

        if (state.EventUtc != DateTime.MinValue
            && (nowUtc - state.EventUtc).TotalSeconds < InventoryDebounceSeconds)
        {
            return false;
        }

        return true;
    }

    private bool ReplaceContainerIfNeeded(
        string containerKey,
        InventoryScope scope,
        int page,
        string? retainerKey,
        string? retainerName,
        int? retainerOrder,
        List<ItemStackSnapshot> items,
        DateTime effectiveNow,
        bool forceTimestamp)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        var existingIndex = -1;
        ContainerSnapshot? existing = null;
        for (var i = 0; i < this.currentSnapshot.Containers.Count; i++)
        {
            if (string.Equals(this.currentSnapshot.Containers[i].ContainerKey, containerKey, StringComparison.Ordinal))
            {
                existingIndex = i;
                existing = this.currentSnapshot.Containers[i];
                break;
            }
        }

        var resolvedOrder = retainerOrder ?? existing?.RetainerOrder;
        var unchanged = existing is not null
            && !forceTimestamp
            && existing.HasCollectableMetadata
            && existing.LastScannedAtUtc >= this.SessionStartedAtUtc
            && existing.Scope == scope
            && existing.Page == page
            && string.Equals(existing.RetainerKey, retainerKey, StringComparison.Ordinal)
            && string.Equals(existing.RetainerName, retainerName, StringComparison.Ordinal)
            && existing.RetainerOrder == resolvedOrder
            && ItemStacksEqual(existing.Items, items);

        if (unchanged)
        {
            return false;
        }

        // 每次更新整体替换容器实例，保证后台线程读到的已发布容器对象保持不可变。
        var replacement = new ContainerSnapshot
        {
            ContainerKey = containerKey,
            Scope = scope,
            Page = page,
            RetainerKey = retainerKey,
            RetainerName = retainerName,
            RetainerOrder = resolvedOrder,
            LastScannedAtUtc = effectiveNow,
            HasCollectableMetadata = true,
            Items = items,
        };

        if (existingIndex >= 0)
        {
            this.currentSnapshot.Containers[existingIndex] = replacement;
        }
        else
        {
            this.currentSnapshot.Containers.Add(replacement);
        }

        return true;
    }

    private static bool ItemStacksEqual(List<ItemStackSnapshot> left, List<ItemStackSnapshot> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.ItemId != b.ItemId
                || a.Quantity != b.Quantity
                || a.IsHq != b.IsHq
                || a.IsCollectable != b.IsCollectable
                || a.Slot != b.Slot
                || !string.Equals(a.ItemName, b.ItemName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
