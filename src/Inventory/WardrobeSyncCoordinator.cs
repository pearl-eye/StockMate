using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace StockMate.Inventory;

internal readonly record struct WardrobeSyncResult(
    bool CabinetLive,
    bool CabinetSynced,
    IReadOnlySet<uint>? LiveDresserItems);

/// <summary>
/// 纯 C# 只读集合适配器，防止调用方通过强转修改共享的投影台或收藏柜集合缓存。
/// </summary>
internal sealed class ReadOnlySetView<T>(HashSet<T> inner) : IReadOnlySet<T>
{
    public int Count => inner.Count;

    public bool Contains(T item) => inner.Contains(item);

    public bool IsProperSubsetOf(IEnumerable<T> other) => inner.IsProperSubsetOf(other);

    public bool IsProperSupersetOf(IEnumerable<T> other) => inner.IsProperSupersetOf(other);

    public bool IsSubsetOf(IEnumerable<T> other) => inner.IsSubsetOf(other);

    public bool IsSupersetOf(IEnumerable<T> other) => inner.IsSupersetOf(other);

    public bool Overlaps(IEnumerable<T> other) => inner.Overlaps(other);

    public bool SetEquals(IEnumerable<T> other) => inner.SetEquals(other);

    public IEnumerator<T> GetEnumerator() => inner.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => inner.GetEnumerator();
}

/// <summary>
/// 收藏柜与投影台扫描协调器（纯 C#）：
/// - 基于原始内存位图 / 800 格数组做零分配变化检测，数据未变化时跳过全量遍历、排序与集合分配；
/// - 结合背包/兵装库变化通知与自适应轮询周期（未同步或投影台已加载时 1 秒，均已同步且空闲时 5 秒）；
/// - 保护未加载容器不被识别为空仓库，同时允许已加载状态下合法清空收藏柜或投影台。
/// </summary>
internal sealed class WardrobeSyncCoordinator
{
    public const double ActiveCheckIntervalSeconds = 1.0d;
    public const double IdleCheckIntervalSeconds = 5.0d;
    public const double InventoryHintDebounceSeconds = 0.3d;

    private string? characterKey;
    private byte[]? lastCabinetBytes;
    private int lastCabinetByteLength;
    private bool hasCabinetFingerprint;

    private uint[]? lastPrismBoxRawIds;
    private uint[]? dresserSortScratch;
    private bool hasPrismBoxFingerprint;
    private ReadOnlySetView<uint>? cachedLiveDresserItems;

    private DateTime lastPollUtc = DateTime.MinValue;
    private bool inventoryHintPending;
    private DateTime inventoryHintUtc = DateTime.MinValue;
    private bool immediateCheckPending;

    public long CabinetFullScans { get; private set; }

    public long CabinetFingerprintSkips { get; private set; }

    public long DresserFullScans { get; private set; }

    public long DresserFingerprintSkips { get; private set; }

    public void ResetForCharacter(string? nextCharacterKey)
    {
        this.characterKey = nextCharacterKey;
        this.hasCabinetFingerprint = false;
        this.lastCabinetByteLength = 0;
        this.hasPrismBoxFingerprint = false;
        this.cachedLiveDresserItems = null;
        this.lastPollUtc = DateTime.MinValue;
        this.inventoryHintPending = false;
        this.inventoryHintUtc = DateTime.MinValue;
        this.immediateCheckPending = true;
    }

    public void NotifyInventoryChanged(DateTime nowUtc)
    {
        this.inventoryHintPending = true;
        this.inventoryHintUtc = nowUtc;
    }

    public void RequestImmediateCheck()
    {
        this.immediateCheckPending = true;
        this.lastPollUtc = DateTime.MinValue;
    }

    public void OnTerritoryChanged()
    {
        // 切换地图时游戏会清空 MirageManager 的 PrismBoxLoaded 状态；重置投影台瞬态指纹并在下次检查时重新核对。
        this.hasPrismBoxFingerprint = false;
        this.cachedLiveDresserItems = null;
    }

    public bool ShouldPoll(
        DateTime nowUtc,
        CharacterInventorySnapshot? snapshot,
        DateTime sessionStartedAtUtc,
        bool prismBoxLoaded)
    {
        if (snapshot is null)
        {
            return false;
        }

        if (this.immediateCheckPending)
        {
            this.immediateCheckPending = false;
            this.inventoryHintPending = false;
            this.lastPollUtc = nowUtc;
            return true;
        }

        if (this.inventoryHintPending
            && (nowUtc - this.inventoryHintUtc).TotalSeconds >= InventoryHintDebounceSeconds)
        {
            this.inventoryHintPending = false;
            this.lastPollUtc = nowUtc;
            return true;
        }

        var bothSyncedThisSession = snapshot.ArmoireScannedAtUtc >= sessionStartedAtUtc
            && snapshot.GlamourDresserScannedAtUtc >= sessionStartedAtUtc;
        var interval = bothSyncedThisSession && !prismBoxLoaded
            ? IdleCheckIntervalSeconds
            : ActiveCheckIntervalSeconds;

        if (this.lastPollUtc == DateTime.MinValue || (nowUtc - this.lastPollUtc).TotalSeconds >= interval)
        {
            this.lastPollUtc = nowUtc;
            return true;
        }

        return false;
    }

    public WardrobeSyncResult Sync(
        CharacterInventorySnapshot? snapshot,
        DateTime sessionStartedAtUtc,
        DateTime nowUtc,
        bool forceRefresh,
        bool cabinetLoaded,
        ReadOnlySpan<byte> cabinetRawBytes,
        Func<List<uint>?> readCabinetUnlockedRowIds,
        bool prismBoxLoaded,
        ReadOnlySpan<uint> prismBoxRawItemIds,
        out bool snapshotModified) =>
        this.Sync(
            snapshot,
            sessionStartedAtUtc,
            nowUtc,
            forceRefresh,
            cabinetLoaded,
            cabinetRawBytes,
            readCabinetUnlockedRowIds,
            static reader => reader(),
            prismBoxLoaded,
            prismBoxRawItemIds,
            out snapshotModified);

    public WardrobeSyncResult Sync<TState>(
        CharacterInventorySnapshot? snapshot,
        DateTime sessionStartedAtUtc,
        DateTime nowUtc,
        bool forceRefresh,
        bool cabinetLoaded,
        ReadOnlySpan<byte> cabinetRawBytes,
        TState cabinetReaderState,
        Func<TState, List<uint>?> readCabinetUnlockedRowIds,
        bool prismBoxLoaded,
        ReadOnlySpan<uint> prismBoxRawItemIds,
        out bool snapshotModified)
    {
        snapshotModified = false;

        if (snapshot is not null
            && !string.Equals(this.characterKey, snapshot.CharacterKey, StringComparison.Ordinal))
        {
            this.ResetForCharacter(snapshot.CharacterKey);
        }

        var effectiveNow = nowUtc >= sessionStartedAtUtc ? nowUtc : sessionStartedAtUtc;
        var cabinetSynced = false;

        // 1) 收藏柜（爱藏品柜）
        if (!cabinetLoaded)
        {
            // 未加载时保留历史缓存，不得误判为空仓库。
            this.hasCabinetFingerprint = false;
            this.lastCabinetByteLength = 0;
        }
        else if (snapshot is not null)
        {
            var canSkipCabinet = !forceRefresh
                && this.hasCabinetFingerprint
                && snapshot.ArmoireScannedAtUtc != default
                && snapshot.ArmoireScannedAtUtc >= sessionStartedAtUtc
                && cabinetRawBytes.Length > 0
                && cabinetRawBytes.Length == this.lastCabinetByteLength
                && this.lastCabinetBytes is not null
                && cabinetRawBytes.SequenceEqual(this.lastCabinetBytes.AsSpan(0, this.lastCabinetByteLength));

            if (canSkipCabinet)
            {
                this.CabinetFingerprintSkips++;
                cabinetSynced = true;
            }
            else
            {
                this.CabinetFullScans++;
                var unlocked = readCabinetUnlockedRowIds(cabinetReaderState);
                // 数据表不可读时保留快照并在下次轮询重试。空列表表示已确认空柜。
                if (unlocked is not null && cabinetRawBytes.Length > 0)
                {
                    if (this.lastCabinetBytes is null || this.lastCabinetBytes.Length < cabinetRawBytes.Length)
                    {
                        this.lastCabinetBytes = new byte[cabinetRawBytes.Length];
                    }

                    cabinetRawBytes.CopyTo(this.lastCabinetBytes);
                    this.lastCabinetByteLength = cabinetRawBytes.Length;
                    this.hasCabinetFingerprint = true;
                }
                else
                {
                    this.hasCabinetFingerprint = false;
                    this.lastCabinetByteLength = 0;
                }

                cabinetSynced = unlocked is not null;
                if (unlocked is not null
                    && ShouldUpdateList(snapshot.ArmoireCabinetRowIds, unlocked, snapshot.ArmoireScannedAtUtc, sessionStartedAtUtc, forceRefresh))
                {
                    snapshot.ArmoireCabinetRowIds = unlocked;
                    snapshot.ArmoireScannedAtUtc = effectiveNow;
                    snapshot.UpdatedAtUtc = effectiveNow;
                    snapshotModified = true;
                }
            }
        }

        // 2) 投影台（幻化柜）
        if (!prismBoxLoaded)
        {
            // 未加载时保留历史缓存，不得误判为空仓库。
            this.hasPrismBoxFingerprint = false;
            this.cachedLiveDresserItems = null;
            return new WardrobeSyncResult(cabinetLoaded, cabinetSynced, null);
        }

        var canSkipDresser = !forceRefresh
            && this.hasPrismBoxFingerprint
            && this.cachedLiveDresserItems is not null
            && this.lastPrismBoxRawIds is not null
            && prismBoxRawItemIds.Length == this.lastPrismBoxRawIds.Length
            && (snapshot is null || (snapshot.GlamourDresserScannedAtUtc != default && snapshot.GlamourDresserScannedAtUtc >= sessionStartedAtUtc))
            && prismBoxRawItemIds.SequenceEqual(this.lastPrismBoxRawIds);

        if (canSkipDresser)
        {
            this.DresserFingerprintSkips++;
            return new WardrobeSyncResult(cabinetLoaded, cabinetSynced, this.cachedLiveDresserItems);
        }

        this.DresserFullScans++;
        if (this.lastPrismBoxRawIds is null || this.lastPrismBoxRawIds.Length != prismBoxRawItemIds.Length)
        {
            this.lastPrismBoxRawIds = new uint[prismBoxRawItemIds.Length];
            this.dresserSortScratch = new uint[prismBoxRawItemIds.Length];
        }

        prismBoxRawItemIds.CopyTo(this.lastPrismBoxRawIds);
        this.hasPrismBoxFingerprint = true;

        var scratch = this.dresserSortScratch!;
        var nonZeroCount = 0;
        for (var i = 0; i < prismBoxRawItemIds.Length; i++)
        {
            var rawId = prismBoxRawItemIds[i];
            if (rawId == 0)
            {
                continue;
            }

            var baseId = rawId >= 1_000_000u ? rawId % 1_000_000u : rawId;
            if (baseId != 0)
            {
                scratch[nonZeroCount++] = baseId;
            }
        }

        Array.Sort(scratch, 0, nonZeroCount);

        var uniqueCount = 0;
        for (var i = 0; i < nonZeroCount; i++)
        {
            var id = scratch[i];
            if (uniqueCount == 0 || scratch[uniqueCount - 1] != id)
            {
                scratch[uniqueCount++] = id;
            }
        }

        var sortedItems = new List<uint>(uniqueCount);
        var uniqueItems = new HashSet<uint>(uniqueCount);
        for (var i = 0; i < uniqueCount; i++)
        {
            var id = scratch[i];
            sortedItems.Add(id);
            uniqueItems.Add(id);
        }

        var liveView = new ReadOnlySetView<uint>(uniqueItems);
        this.cachedLiveDresserItems = liveView;

        if (snapshot is not null
            && ShouldUpdateList(snapshot.GlamourDresserItemIds, sortedItems, snapshot.GlamourDresserScannedAtUtc, sessionStartedAtUtc, forceRefresh))
        {
            snapshot.GlamourDresserItemIds = sortedItems;
            snapshot.GlamourDresserScannedAtUtc = effectiveNow;
            snapshot.UpdatedAtUtc = effectiveNow;
            snapshotModified = true;
        }

        return new WardrobeSyncResult(cabinetLoaded, cabinetSynced, liveView);
    }

    private static bool ShouldUpdateList(
        List<uint> cached,
        List<uint> live,
        DateTime scannedAt,
        DateTime sessionStart,
        bool forceTimestampUpdate) =>
        scannedAt == default
        || scannedAt < sessionStart
        || forceTimestampUpdate
        || !CollectionsMarshal.AsSpan(cached).SequenceEqual(CollectionsMarshal.AsSpan(live));
}
