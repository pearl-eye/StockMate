using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Market;

public sealed partial class MarketPriceCache : IDisposable
{
    private const int RetentionDays = 90;
    private const int LoadRetryCount = 3;
    private const int LoadRetryDelayMs = 80;
    private const int ChangeLogCapacity = 2048;
    private static readonly TimeSpan SaveDebounceDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxDirtyFlushDelay = TimeSpan.FromSeconds(30);
    private static readonly byte[] OpenArrayBytes = "[\n"u8.ToArray();
    private static readonly byte[] CommaNewLineBytes = ",\n"u8.ToArray();
    private static readonly byte[] CloseArrayBytes = "\n]\n"u8.ToArray();

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly record struct CacheKey(uint WorldId, uint ItemId);
    private readonly record struct ChangeEntry(int Revision, uint ItemId);

    private readonly ConcurrentDictionary<CacheKey, MarketPriceSnapshot> entries = new();
    private readonly ConcurrentDictionary<uint, MarketPriceSnapshot> regions = new();
    private readonly ChangeEntry[] changeLog = new ChangeEntry[ChangeLogCapacity];
    private readonly object saveLock = new();
    private readonly object updateLock = new();
    private readonly string path;
    private readonly string backupPath;
    private readonly TimeProvider clock;
    private readonly ITimer saveTimer;
    private readonly CancellationTokenSource loadCts = new();
    private readonly TaskCompletionSource initialLoadTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int revision;
    private int fullInvalidationRevision;
    private int minTrackedRevision;
    private int changeLogHead;
    private int changeLogCount;
    private long epoch;
    private long mutationVersion;
    private long savedMutationVersion;
    private bool saveScheduled;
    private DateTimeOffset dirtySinceUtc;
    private bool initialLoadStarted;
    private bool initialLoadCompleted;
    private bool loadHadIoFailure;
    private bool clearedExplicitly;
    private bool disposed;
    private int loadCtsRefs = 1;
    private Task? initialLoadTask;

    public MarketPriceCache(
        string configDir,
        TimeProvider? clock = null,
        long initialEpoch = 1,
        int initialRevision = 0,
        bool deferLoad = false)
    {
        this.clock = clock ?? TimeProvider.System;
        this.path = Path.Combine(configDir, "market-prices-v1.json");
        this.backupPath = this.path + ".bak";
        this.epoch = initialEpoch;
        this.revision = initialRevision;
        this.fullInvalidationRevision = initialRevision;
        this.minTrackedRevision = initialRevision;
        this.saveTimer = this.clock.CreateTimer(_ => this.Save(false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        if (!deferLoad)
        {
            this.initialLoadStarted = true;
            this.LoadIntoMemory(initialEpoch, CancellationToken.None);
            this.initialLoadCompleted = true;
            this.initialLoadTcs.TrySetResult();
        }
    }

    public int CacheRevision => Volatile.Read(ref this.revision);
    public long Epoch => Volatile.Read(ref this.epoch);
    public int Count => this.regions.Count;
    public string? LastError { get; private set; }
    public bool HasUnsavedChanges => Volatile.Read(ref this.mutationVersion) != Volatile.Read(ref this.savedMutationVersion);
    internal Task InitialLoadTask => this.initialLoadTask ?? Task.CompletedTask;

    internal void StartBackgroundLoad(Task? prerequisite = null)
    {
        long targetEpoch;
        lock (this.updateLock)
        {
            if (this.initialLoadStarted || this.disposed)
            {
                return;
            }

            this.initialLoadStarted = true;
            targetEpoch = this.epoch;
        }

        Interlocked.Increment(ref this.loadCtsRefs);
        var token = this.loadCts.Token;
        this.initialLoadTask = Task.Run(async () =>
        {
            try
            {
                if (prerequisite != null)
                {
                    try
                    {
                        await prerequisite.WaitAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                    }
                }

                if (token.IsCancellationRequested || targetEpoch != Volatile.Read(ref this.epoch))
                {
                    return;
                }

                this.LoadIntoMemory(targetEpoch, token);
            }
            finally
            {
                lock (this.updateLock)
                {
                    this.initialLoadCompleted = true;
                }

                this.initialLoadTcs.TrySetResult();
                this.ReleaseLoadCts();
            }
        });
    }

    internal Task WaitForInitialLoadAsync(CancellationToken ct = default)
        => this.initialLoadTcs.Task.IsCompleted ? Task.CompletedTask : this.initialLoadTcs.Task.WaitAsync(ct);

    public bool TryGetPrice(uint itemId, uint? homeWorldId, out MarketPriceSnapshot? snapshot)
    {
        var world = MarketWorldCatalog.Normalize(homeWorldId);
        if (world.HasValue && this.entries.TryGetValue(new CacheKey(world.Value, itemId), out snapshot))
        {
            return true;
        }

        return this.regions.TryGetValue(itemId, out snapshot);
    }

    public void Put(MarketPriceSnapshot snapshot)
        => this.TryPut(snapshot, Volatile.Read(ref this.epoch));

    public bool TryPut(MarketPriceSnapshot snapshot, long expectedEpoch)
    {
        lock (this.updateLock)
        {
            if (this.disposed || expectedEpoch != this.epoch)
            {
                return false;
            }

            if (!this.UpsertLocked(snapshot))
            {
                return false;
            }

            this.clearedExplicitly = false;
            var nextRev = Interlocked.Increment(ref this.revision);
            this.RecordChangeLocked(nextRev, snapshot.ItemId);
            Interlocked.Increment(ref this.mutationVersion);
            this.ScheduleSaveLocked();
        }

        return true;
    }

    public int PutBatch(IReadOnlyList<MarketPriceSnapshot> snapshots, long expectedEpoch)
    {
        if (snapshots.Count == 0)
        {
            return 0;
        }

        var updatedCount = 0;
        lock (this.updateLock)
        {
            if (this.disposed || expectedEpoch != this.epoch)
            {
                return 0;
            }

            List<uint>? changedItems = snapshots.Count <= ChangeLogCapacity ? new List<uint>(snapshots.Count) : null;
            for (var i = 0; i < snapshots.Count; i++)
            {
                var snapshot = snapshots[i];
                if (this.UpsertLocked(snapshot))
                {
                    updatedCount++;
                    changedItems?.Add(snapshot.ItemId);
                }
            }

            if (updatedCount == 0)
            {
                return 0;
            }

            this.clearedExplicitly = false;
            var nextRev = Interlocked.Increment(ref this.revision);
            if (changedItems is null || changedItems.Count > ChangeLogCapacity)
            {
                this.fullInvalidationRevision = nextRev;
            }
            else
            {
                for (var i = 0; i < changedItems.Count; i++)
                {
                    this.RecordChangeLocked(nextRev, changedItems[i]);
                }
            }

            Interlocked.Increment(ref this.mutationVersion);
            this.ScheduleSaveLocked();
        }

        return updatedCount;
    }

    public bool TryGetChangedItemIdsSince(int sinceRevision, out uint[] changedItemIds)
    {
        lock (this.updateLock)
        {
            var current = this.revision;
            if (sinceRevision == current)
            {
                changedItemIds = [];
                return true;
            }

            if (sinceRevision > current
                || sinceRevision < this.fullInvalidationRevision
                || sinceRevision < this.minTrackedRevision)
            {
                changedItemIds = [];
                return false;
            }

            var start = (this.changeLogHead - this.changeLogCount + ChangeLogCapacity) % ChangeLogCapacity;
            var unique = new HashSet<uint>();
            for (var i = 0; i < this.changeLogCount; i++)
            {
                var entry = this.changeLog[(start + i) % ChangeLogCapacity];
                if (entry.Revision > sinceRevision)
                {
                    unique.Add(entry.ItemId);
                }
            }

            if (unique.Count == 0)
            {
                changedItemIds = [];
                return true;
            }

            changedItemIds = new uint[unique.Count];
            unique.CopyTo(changedItemIds);
            return true;
        }
    }

    public void Clear() => this.Clear(Interlocked.Read(ref this.epoch) + 1);

    public void Clear(long nextEpoch)
    {
        try
        {
            this.loadCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        lock (this.updateLock)
        {
            if (this.disposed)
            {
                return;
            }

            this.epoch = nextEpoch;
            this.entries.Clear();
            this.regions.Clear();
            this.clearedExplicitly = true;
            this.loadHadIoFailure = false;
            this.initialLoadCompleted = true;
            var nextRev = Interlocked.Increment(ref this.revision);
            this.fullInvalidationRevision = nextRev;
            this.changeLogHead = 0;
            this.changeLogCount = 0;
            Interlocked.Increment(ref this.mutationVersion);
            this.saveScheduled = false;
        }

        this.initialLoadTcs.TrySetResult();
        this.CancelTimerSafe();
        this.Save(false);
    }

    public static string? ClearFilesOnDisk(string configDir)
    {
        var path = Path.Combine(configDir, "market-prices-v1.json");
        var backupPath = path + ".bak";
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法清空本地市价缓存，请检查文件访问权限。";
        }
    }

    public void Dispose()
    {
        this.CancelTimerSafe();
        this.saveTimer.Dispose();

        var needFlush = this.HasUnsavedChanges;
        if (!needFlush)
        {
            try
            {
                this.loadCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        lock (this.saveLock)
        {
            if (this.disposed)
            {
                this.ReleaseLoadCts();
                return;
            }

            if (!needFlush)
            {
                lock (this.updateLock)
                {
                    this.disposed = true;
                }

                this.initialLoadTcs.TrySetResult();
                this.ReleaseLoadCts();
                return;
            }
        }

        this.Save(stopping: true);
        this.initialLoadTcs.TrySetResult();
        this.ReleaseLoadCts();
    }

    private void ReleaseLoadCts()
    {
        if (Interlocked.Decrement(ref this.loadCtsRefs) == 0)
        {
            try
            {
                this.loadCts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void CancelTimerSafe()
    {
        try
        {
            this.saveTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ScheduleSaveLocked()
    {
        if (this.disposed)
        {
            return;
        }

        var now = this.clock.GetUtcNow();
        if (!this.saveScheduled)
        {
            this.saveScheduled = true;
            this.dirtySinceUtc = now;
            this.ChangeTimerSafe(SaveDebounceDelay);
            return;
        }

        // 持续批量刷新时保留最长落盘间隔上限，避免 5 秒防抖无限推迟落盘。
        if (now - this.dirtySinceUtc < MaxDirtyFlushDelay)
        {
            this.ChangeTimerSafe(SaveDebounceDelay);
        }
    }

    private void ChangeTimerSafe(TimeSpan dueTime)
    {
        try
        {
            this.saveTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RecordChangeLocked(int rev, uint itemId)
    {
        if (this.changeLogCount == ChangeLogCapacity)
        {
            var evicted = this.changeLog[this.changeLogHead];
            if (evicted.Revision > this.minTrackedRevision)
            {
                this.minTrackedRevision = evicted.Revision;
            }
        }
        else
        {
            this.changeLogCount++;
        }

        this.changeLog[this.changeLogHead] = new ChangeEntry(rev, itemId);
        this.changeLogHead = (this.changeLogHead + 1) % ChangeLogCapacity;
    }

    private bool UpsertLocked(MarketPriceSnapshot snapshot)
    {
        var changed = false;
        var entryKey = new CacheKey(snapshot.QueriedWorldId ?? 0u, snapshot.ItemId);
        if (!this.entries.TryGetValue(entryKey, out var oldEntry) || snapshot.FetchedAtUtc >= oldEntry.FetchedAtUtc)
        {
            this.entries[entryKey] = snapshot;
            changed = true;
        }

        var region = CreateRegionSnapshot(snapshot);
        if (!this.regions.TryGetValue(snapshot.ItemId, out var oldRegion) || region.FetchedAtUtc >= oldRegion.FetchedAtUtc)
        {
            this.regions[snapshot.ItemId] = region;
            changed = true;
        }

        return changed;
    }

    private static MarketPriceSnapshot CreateRegionSnapshot(MarketPriceSnapshot snapshot)
    {
        if (snapshot.QueriedWorldId is null && snapshot.Nq.World is null && snapshot.Hq.World is null)
        {
            return snapshot;
        }

        return snapshot with
        {
            QueriedWorldId = null,
            Nq = new(null, snapshot.Nq.Region),
            Hq = new(null, snapshot.Hq.Region),
            HasAnyListing = snapshot.Nq.Region?.MinPrice > 0 || snapshot.Hq.Region?.MinPrice > 0,
        };
    }
}
