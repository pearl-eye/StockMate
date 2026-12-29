using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Inventory;

public enum InventoryCacheLoadOutcome
{
    FreshStart = 0,
    CleanPrimary = 1,
    EmptyPrimaryFresh = 2,
    RecoveredFromBackup = 3,
    SalvagedCorruptPrimary = 4,
    EmptyAfterCorruption = 5,
}

public enum InventorySaveOutcome
{
    Saved = 0,
    SkippedEmptyProtected = 1,
    SkippedStaleVersion = 2,
    Cancelled = 3,
    Failed = 4,
}

/// <summary>
/// 库存缓存的本地 JSON 存储（纯 C#）。
/// 支持主备文件完整性校验与损坏恢复、原子替换、版本单调防回退、写失败状态回报以及后台线程流式 UTF-8 序列化。
/// </summary>
public sealed partial class InventoryCacheStore
{
    private const int LoadRetryCount = 3;
    private const int LoadRetryDelayMs = 80;
    private const int MoveRetryCount = 3;
    private const int MoveRetryDelayMs = 50;
    private static readonly TimeSpan ErrorLogThrottleInterval = TimeSpan.FromMinutes(5);

    private readonly string filePath;
    private readonly string backupPath;
    private readonly Action<string>? logWarning;
    private readonly Action<string, Exception?>? logError;
    private readonly Action<string>? logDebug;
    private readonly Func<DateTime> utcNow;
    private readonly SemaphoreSlim saveLock = new(1, 1);

    private bool primaryOnDiskVerifiedValid;
    private bool backupOnDiskVerifiedValid;
    private long lastWrittenVersion;
    private int consecutiveWriteErrors;
    private string? lastWriteErrorKey;
    private DateTime lastWriteErrorLoggedUtc = DateTime.MinValue;

    public InventoryCacheStore(
        string configDirectory,
        Action<string>? logWarning = null,
        Action<string, Exception?>? logError = null,
        Action<string>? logDebug = null,
        Func<DateTime>? utcNow = null)
    {
        this.filePath = Path.Combine(configDirectory, "inventory-cache.json");
        this.backupPath = this.filePath + ".bak";
        this.logWarning = logWarning;
        this.logError = logError;
        this.logDebug = logDebug;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public string FilePath => this.filePath;

    public string BackupPath => this.backupPath;

    public InventoryCacheLoadOutcome LastLoadOutcome { get; private set; } = InventoryCacheLoadOutcome.FreshStart;

    public bool PrimaryOnDiskVerifiedValid => this.primaryOnDiskVerifiedValid;

    /// <summary>仅供自动化测试模拟临时写入失败或同步阻塞。</summary>
    internal Action? BeforePrimaryReplaceHook { get; set; }

    /// <summary>仅供自动化测试模拟备份文件写入受阻。</summary>
    internal Action? BeforeBackupReplaceHook { get; set; }

    /// <summary>仅供自动化测试在进入写入锁前控制异步保存完成顺序。</summary>
    internal Func<long, CancellationToken, Task>? BeforeAcquireSaveLockHook { get; set; }

    internal long LastWrittenVersion => Volatile.Read(ref this.lastWrittenVersion);

    /// <summary>按需读取主缓存文件大小（字节）；文件不存在或无法读取时返回 null。</summary>
    public long? TryGetCacheFileSizeBytes()
    {
        try
        {
            var info = new FileInfo(this.filePath);
            return info.Exists ? info.Length : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public InventoryCache Load()
    {
        this.primaryOnDiskVerifiedValid = false;
        this.backupOnDiskVerifiedValid = false;

        var primaryExists = File.Exists(this.filePath);
        var primary = primaryExists ? this.ReadFile(this.filePath) : ParseResult.NotFound;

        if (primary.Readable && primary.CorruptionCount == 0 && primary.HasMeaningfulData)
        {
            this.primaryOnDiskVerifiedValid = true;
            this.LastLoadOutcome = InventoryCacheLoadOutcome.CleanPrimary;
            return primary.Cache;
        }

        var backupExists = File.Exists(this.backupPath);
        var backup = backupExists ? this.ReadFile(this.backupPath) : ParseResult.NotFound;
        if (backup.Readable && backup.CorruptionCount == 0 && backup.HasMeaningfulData)
        {
            this.backupOnDiskVerifiedValid = true;
        }

        if (!primaryExists)
        {
            if (backup.Readable && (backup.CorruptionCount == 0 || backup.HasMeaningfulData))
            {
                this.logWarning?.Invoke($"[StockMate] 主库存缓存不存在，已从备份文件恢复：{this.backupPath}");
                this.LastLoadOutcome = InventoryCacheLoadOutcome.RecoveredFromBackup;
                return backup.Cache;
            }

            this.LastLoadOutcome = InventoryCacheLoadOutcome.FreshStart;
            return new InventoryCache();
        }

        if (primary.Readable && primary.CorruptionCount == 0 && !primary.HasMeaningfulData)
        {
            if (backup.Readable && backup.HasMeaningfulData)
            {
                this.PreserveProblematicPrimary(this.filePath, "empty");
                this.logWarning?.Invoke($"[StockMate] 主库存缓存为空或缺少有效角色数据，已从备份文件恢复：{this.backupPath}");
                this.LastLoadOutcome = InventoryCacheLoadOutcome.RecoveredFromBackup;
                return backup.Cache;
            }

            this.LastLoadOutcome = InventoryCacheLoadOutcome.EmptyPrimaryFresh;
            return primary.Cache;
        }

        // 主文件存在解析失败或部分字段损坏：先归档原件，再优先恢复更健康的备份。
        this.PreserveProblematicPrimary(this.filePath, "corrupt");

        if (ShouldPreferBackup(primary, backup))
        {
            this.logWarning?.Invoke($"[StockMate] 主库存缓存损坏（异常字段 {primary.CorruptionCount} 处），已从备份文件恢复：{this.backupPath}");
            this.LastLoadOutcome = InventoryCacheLoadOutcome.RecoveredFromBackup;
            return backup.Cache;
        }

        if (primary.Readable && primary.HasMeaningfulData)
        {
            this.logWarning?.Invoke($"[StockMate] 主库存缓存存在 {primary.CorruptionCount} 处损坏字段且无更完整备份，已归档原件并保留其余可读数据：{this.filePath}");
            this.LastLoadOutcome = InventoryCacheLoadOutcome.SalvagedCorruptPrimary;
            return primary.Cache;
        }

        if (backup.Readable && backup.CorruptionCount == 0)
        {
            this.logWarning?.Invoke($"[StockMate] 主库存缓存无法解析，已从备份文件恢复：{this.backupPath}");
            this.LastLoadOutcome = InventoryCacheLoadOutcome.RecoveredFromBackup;
            return backup.Cache;
        }

        this.logWarning?.Invoke($"[StockMate] 主库存缓存与备份均无法恢复有效数据，已归档损坏文件并初始化空缓存：{this.filePath}");
        this.LastLoadOutcome = InventoryCacheLoadOutcome.EmptyAfterCorruption;
        return new InventoryCache();
    }

    /// <summary>
    /// 在调用线程深拷贝缓存快照后，转入后台线程序列化并原子写入磁盘。
    /// 返回 true 表示已持久化成功（或按保护策略跳过空写入），返回 false 表示写入失败。
    /// </summary>
    public Task<bool> SaveAsync(InventoryCache cache, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        var detached = cache.CreateDeepClone();
        return this.SaveDetachedSnapshotAsync(detached, cancellationToken);
    }

    /// <summary>
    /// 对已与主线程解耦的不可变快照执行后台序列化与原子写盘。
    /// 调用方须保证 detachedSnapshot 内的容器与列表在调用后不再被修改。
    /// </summary>
    public Task<bool> SaveDetachedSnapshotAsync(InventoryCache detachedSnapshot, CancellationToken cancellationToken = default)
        => this.SaveDetachedSnapshotAsync(detachedSnapshot, snapshotVersion: 0, cancellationToken);

    public async Task<bool> SaveDetachedSnapshotAsync(
        InventoryCache detachedSnapshot,
        long snapshotVersion,
        CancellationToken cancellationToken = default)
    {
        var outcome = await this.SaveDetachedSnapshotWithOutcomeAsync(detachedSnapshot, snapshotVersion, cancellationToken).ConfigureAwait(false);
        return IsSuccessOutcome(outcome);
    }

    internal Task<InventorySaveOutcome> SaveDetachedSnapshotWithOutcomeAsync(
        InventoryCache detachedSnapshot,
        long snapshotVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(detachedSnapshot);
        return Task.Run(() => this.WriteSnapshotLockedAsync(detachedSnapshot, snapshotVersion, cancellationToken));
    }

    public bool SaveNow(InventoryCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        var detached = cache.CreateDeepClone();
        return this.SaveDetachedNow(detached);
    }

    public bool SaveDetachedNow(InventoryCache detachedSnapshot)
        => this.SaveDetachedNow(detachedSnapshot, snapshotVersion: 0);

    public bool SaveDetachedNow(InventoryCache detachedSnapshot, long snapshotVersion)
        => IsSuccessOutcome(this.SaveDetachedNowWithOutcome(detachedSnapshot, snapshotVersion));

    internal InventorySaveOutcome SaveDetachedNowWithOutcome(
        InventoryCache detachedSnapshot,
        long snapshotVersion,
        bool explicitUserCleanup = false)
    {
        ArgumentNullException.ThrowIfNull(detachedSnapshot);
        try
        {
            return this.WriteSnapshotLockedAsync(
                detachedSnapshot,
                snapshotVersion,
                CancellationToken.None,
                explicitUserCleanup).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            this.LogSaveError(ex);
            return InventorySaveOutcome.Failed;
        }
    }

    internal static bool IsSuccessOutcome(InventorySaveOutcome outcome) => outcome is
        InventorySaveOutcome.Saved
        or InventorySaveOutcome.SkippedEmptyProtected
        or InventorySaveOutcome.SkippedStaleVersion;

    public static bool HasMeaningfulData(InventoryCache? cache)
    {
        if (cache?.Characters is not { Count: > 0 })
        {
            return false;
        }

        foreach (var snapshot in cache.Characters.Values)
        {
            if (HasCharacterData(snapshot))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasCharacterData(CharacterInventorySnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return false;
        }

        return snapshot.Containers.Count > 0
            || snapshot.RetainerEquippedByKey.Count > 0
            || snapshot.ArmoireScannedAtUtc != default
            || snapshot.ArmoireCabinetRowIds.Count > 0
            || snapshot.GlamourDresserScannedAtUtc != default
            || snapshot.GlamourDresserItemIds.Count > 0
            || snapshot.AchievementsScannedAtUtc != default
            || snapshot.CompletedAchievementIds.Count > 0
            || snapshot.ArmoryScannedAtUtc != default
            || snapshot.ArmoryAndEquippedItemIds.Count > 0
            || snapshot.UnlockedActionsScannedAtUtc != default
            || snapshot.UnlockedAchievementItemIds.Count > 0;
    }

    private static bool ShouldPreferBackup(ParseResult primary, ParseResult backup)
    {
        if (!backup.Readable || !backup.HasMeaningfulData)
        {
            return false;
        }

        if (!primary.Readable || !primary.HasMeaningfulData)
        {
            return true;
        }

        if (backup.CorruptionCount == 0 && primary.CorruptionCount > 0)
        {
            return true;
        }

        if (backup.CorruptionCount < primary.CorruptionCount)
        {
            return true;
        }

        return backup.CorruptionCount == primary.CorruptionCount && backup.DataScore > primary.DataScore;
    }

    private async Task<InventorySaveOutcome> WriteSnapshotLockedAsync(
        InventoryCache snapshot,
        long snapshotVersion,
        CancellationToken cancellationToken,
        bool explicitUserCleanup = false)
    {
        if (this.BeforeAcquireSaveLockHook is { } preHook)
        {
            try
            {
                await preHook(snapshotVersion, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return InventorySaveOutcome.Cancelled;
            }
        }

        try
        {
            await this.saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return InventorySaveOutcome.Cancelled;
        }

        try
        {
            if (snapshotVersion > 0 && snapshotVersion <= this.lastWrittenVersion)
            {
                return InventorySaveOutcome.SkippedStaleVersion;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return InventorySaveOutcome.Cancelled;
            }

            var hasMeaningful = HasMeaningfulData(snapshot);
            if (!explicitUserCleanup && !hasMeaningful && this.HasProtectedDiskData())
            {
                this.logWarning?.Invoke($"[StockMate] 跳过写入空库存缓存，保留磁盘上已有数据：{this.filePath}");
                return InventorySaveOutcome.SkippedEmptyProtected;
            }

            this.WriteSnapshotAtomic(snapshot, cancellationToken, explicitUserCleanup);
            if (snapshotVersion > this.lastWrittenVersion)
            {
                Volatile.Write(ref this.lastWrittenVersion, snapshotVersion);
            }

            this.RecordWriteRecoveredIfNeeded();
            return InventorySaveOutcome.Saved;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return InventorySaveOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            this.LogSaveError(ex);
            return InventorySaveOutcome.Failed;
        }
        finally
        {
            this.saveLock.Release();
        }
    }

    private bool HasProtectedDiskData() =>
        this.primaryOnDiskVerifiedValid
        || this.backupOnDiskVerifiedValid
        || this.HasNonEmptyFile(this.filePath)
        || this.HasNonEmptyFile(this.backupPath);

    private void WriteSnapshotAtomic(InventoryCache snapshot, CancellationToken cancellationToken, bool explicitUserCleanup)
    {
        var directory = Path.GetDirectoryName(this.filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var token = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var tempPath = $"{this.filePath}.{token}.tmp";
        string? backupTempPath = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteJsonFile(tempPath, snapshot, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (explicitUserCleanup)
            {
                this.CommitExplicitCleanupAtomic(snapshot, tempPath, token, ref backupTempPath, cancellationToken);
                tempPath = string.Empty;
                return;
            }

            this.BeforePrimaryReplaceHook?.Invoke();

            // 仅当磁盘上的主文件已验证有效时才轮转覆盖 .bak，保护最后一份有效备份不被损坏或空主文件覆盖。
            if (this.primaryOnDiskVerifiedValid && this.HasNonEmptyFile(this.filePath))
            {
                backupTempPath = $"{this.backupPath}.{token}.tmp";
                File.Copy(this.filePath, backupTempPath, overwrite: true);
                this.BeforeBackupReplaceHook?.Invoke();
                MoveWithRetry(backupTempPath, this.backupPath);
                backupTempPath = null;
                this.backupOnDiskVerifiedValid = true;
            }

            MoveWithRetry(tempPath, this.filePath);
            tempPath = string.Empty;
            this.primaryOnDiskVerifiedValid = HasMeaningfulData(snapshot);

            // 若此前磁盘尚无有效备份（不存在或已损坏），首次写入健康主文件后补齐一份原子备份。
            // 主文件已提交完成，补齐备份失败不得阻断版本号推进或覆盖失败状态。
            if (this.primaryOnDiskVerifiedValid && !this.backupOnDiskVerifiedValid)
            {
                try
                {
                    backupTempPath = $"{this.backupPath}.{token}.seed.tmp";
                    File.Copy(this.filePath, backupTempPath, overwrite: true);
                    this.BeforeBackupReplaceHook?.Invoke();
                    MoveWithRetry(backupTempPath, this.backupPath);
                    backupTempPath = null;
                    this.backupOnDiskVerifiedValid = true;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    this.logWarning?.Invoke($"[StockMate] 主缓存已写入，但补齐初始备份失败，将在下次保存时重试：{ex.Message}");
                }
            }
        }
        finally
        {
            TryDeleteSilent(tempPath);
            TryDeleteSilent(backupTempPath);
        }
    }

    /// <summary>
    /// 用户主动清理缓存后的原子落盘：将主文件与备份文件同步更新为清理后的新快照，
    /// 防止重启或异常恢复时旧备份将已删除记录重新带回，并在主备任一替换失败时尽量保持原磁盘状态一致。
    /// </summary>
    private void CommitExplicitCleanupAtomic(
        InventoryCache snapshot,
        string primaryTempPath,
        string token,
        ref string? backupTempPath,
        CancellationToken cancellationToken)
    {
        var hasMeaningful = HasMeaningfulData(snapshot);
        var primary = (Path: this.filePath, Temp: primaryTempPath, BeforeReplace: this.BeforePrimaryReplaceHook);
        var backup = (Path: this.backupPath, Temp: $"{this.backupPath}.{token}.cleanup.tmp", BeforeReplace: this.BeforeBackupReplaceHook);
        backupTempPath = backup.Temp;
        File.Copy(primary.Temp, backup.Temp);
        cancellationToken.ThrowIfCancellationRequested();

        // 最后替换当前可信的一份。先保留另一份的原状，回滚时不能依赖可能已被锁定的文件。
        var (first, second) = this.primaryOnDiskVerifiedValid && this.HasNonEmptyFile(this.filePath)
            ? (backup, primary)
            : (primary, backup);
        string? rollbackPath = File.Exists(first.Path) ? $"{first.Path}.{token}.rollback.tmp" : null;
        var firstReplaced = false;
        try
        {
            if (rollbackPath is not null)
            {
                File.Copy(first.Path, rollbackPath);
            }

            first.BeforeReplace?.Invoke();
            MoveWithRetry(first.Temp, first.Path);
            firstReplaced = true;
            second.BeforeReplace?.Invoke();
            MoveWithRetry(second.Temp, second.Path);
            backupTempPath = null;
        }
        catch when (firstReplaced)
        {
            try
            {
                if (rollbackPath is null)
                {
                    File.Delete(first.Path);
                }
                else
                {
                    MoveWithRetry(rollbackPath, first.Path);
                }
            }
            catch (Exception ex)
            {
                var recovery = rollbackPath is null ? string.Empty : $" 原文件副本：{rollbackPath}";
                rollbackPath = null;
                this.logWarning?.Invoke($"[StockMate] 清理失败后未能还原 {first.Path}：{ex.Message}{recovery}");
            }

            throw;
        }
        finally
        {
            TryDeleteSilent(rollbackPath);
        }

        this.primaryOnDiskVerifiedValid = hasMeaningful;
        this.backupOnDiskVerifiedValid = hasMeaningful;
    }

    private bool HasNonEmptyFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void PreserveProblematicPrimary(string path, string reasonTag)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                return;
            }

            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            var archivePath = $"{path}.{reasonTag}-{stamp}";
            File.Copy(path, archivePath, overwrite: true);
            this.logWarning?.Invoke($"[StockMate] 已将异常库存缓存归档至：{archivePath}");
        }
        catch (Exception ex)
        {
            this.logWarning?.Invoke($"[StockMate] 归档异常库存缓存失败：{path}（{ex.Message}）");
        }
    }

    private static void MoveWithRetry(string sourcePath, string destinationPath)
    {
        for (var attempt = 0; attempt < MoveRetryCount; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt + 1 < MoveRetryCount)
            {
                Thread.Sleep(MoveRetryDelayMs);
            }
        }

        File.Move(sourcePath, destinationPath, overwrite: true);
    }

    private static void TryDeleteSilent(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件清理失败不影响主流程。
        }
    }

    private void RecordWriteRecoveredIfNeeded()
    {
        if (this.consecutiveWriteErrors <= 0)
        {
            return;
        }

        var priorFailures = this.consecutiveWriteErrors;
        this.consecutiveWriteErrors = 0;
        this.lastWriteErrorKey = null;
        this.lastWriteErrorLoggedUtc = DateTime.MinValue;
        this.logDebug?.Invoke($"[StockMate] 库存缓存写入已恢复正常（此前连续失败 {priorFailures} 次）：{this.filePath}");
    }

    private void LogSaveError(Exception ex)
    {
        var now = this.utcNow();
        this.consecutiveWriteErrors++;
        var errorKey = $"{ex.GetType().Name}:{ex.HResult}";
        var shouldLogError = this.consecutiveWriteErrors == 1
            || !string.Equals(this.lastWriteErrorKey, errorKey, StringComparison.Ordinal)
            || this.lastWriteErrorLoggedUtc == DateTime.MinValue
            || (now - this.lastWriteErrorLoggedUtc) >= ErrorLogThrottleInterval;

        if (shouldLogError)
        {
            this.lastWriteErrorKey = errorKey;
            this.lastWriteErrorLoggedUtc = now;
            this.logError?.Invoke($"[StockMate] 写入库存缓存失败（连续第 {this.consecutiveWriteErrors} 次）：{this.filePath}", ex);
        }
        else
        {
            this.logDebug?.Invoke($"[StockMate] 写入库存缓存仍受阻（连续第 {this.consecutiveWriteErrors} 次）：{ex.Message}");
        }
    }

    private readonly record struct ParseResult(
        bool Readable,
        int CorruptionCount,
        bool HasMeaningfulData,
        int DataScore,
        InventoryCache Cache)
    {
        public static readonly ParseResult NotFound = new(false, 0, false, 0, new InventoryCache());
        public static readonly ParseResult Unreadable = new(false, 1, false, 0, new InventoryCache());
    }
}
