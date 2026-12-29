using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StockMate.Rules;

namespace StockMate;

/// <summary>
/// 强容错、双备份、分领域防覆盖的插件配置持久化存取器（纯 C#，便于独立单元测试）。
/// 1) 完整校验 JSON 语法与逐字段反序列化错误，主文件异常时在全部备份中按“完整优先 → 最新优先”恢复；
/// 2) 区分首次安装、正常升级迁移、文件损坏、文件占用、部分字段失败与用户主动清空，绝不让自动保存破坏健康备份；
/// 3) 独立守护白名单条目、自定义白名单分组、分仓规则、雇员绑定与来源策略，并基于规范载荷对比跳过无变化重复写入。
/// </summary>
public sealed partial class ConfigurationStore
{
    private const int LoadRetryCount = 4;
    private const int DefaultLoadRetryDelayMs = 80;

    private static readonly HashSet<string> ConfigurationFields = typeof(Configuration).GetProperties()
        .Where(static property => property.CanWrite)
        .Select(static property => property.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerSettings ReadSettings = new()
    {
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        MissingMemberHandling = MissingMemberHandling.Ignore,
        NullValueHandling = NullValueHandling.Ignore,
        TypeNameHandling = TypeNameHandling.None,
    };

    private static readonly JsonSerializerSettings WriteSettings = new()
    {
        Formatting = Formatting.Indented,
        TypeNameHandling = TypeNameHandling.None,
    };

    private static readonly JsonSerializerSettings CanonicalPayloadSettings = new()
    {
        Formatting = Formatting.None,
        TypeNameHandling = TypeNameHandling.None,
        ContractResolver = new IgnoreSaveMetadataContractResolver(),
    };

    private static readonly string DefaultPolicySignature = ComputePolicySignature(new Configuration().CreatePolicy());

    private readonly string primaryPath;
    private readonly string siblingBackupPath;
    private readonly string directoryBackupPath;
    private readonly string configDirectory;
    private readonly Action<string>? logWarning;
    private readonly int retryDelayMs;
    private readonly object ioLock = new();

    private bool blockAutomaticOverwrite;
    private bool primaryNeedsWrite;
    private bool directoryBackupNeedsWrite;
    private long highestObservedSaveSequence;
    private string? lastPersistedPayloadJson;
    private ConfigurationDomainSummary loadedDomainBaseline;

    public ConfigurationStore(
        string primaryConfigPath,
        string configDirectory,
        Action<string>? logWarning = null,
        int retryDelayMs = DefaultLoadRetryDelayMs)
    {
        this.primaryPath = primaryConfigPath;
        this.siblingBackupPath = primaryConfigPath + ".bak";
        this.configDirectory = configDirectory;
        this.directoryBackupPath = Path.Combine(configDirectory, "config.backup.json");
        this.logWarning = logWarning;
        this.retryDelayMs = Math.Max(0, retryDelayMs);
    }

    public string PrimaryPath => this.primaryPath;

    public string SiblingBackupPath => this.siblingBackupPath;

    public string DirectoryBackupPath => this.directoryBackupPath;

    /// <summary>处于保护模式（文件损坏无完整备份、部分字段抢救或主文件被占用）时为 true，阻止自动保存覆盖原件或备份。</summary>
    public bool IsAutomaticOverwriteBlocked => this.blockAutomaticOverwrite;

    public ConfigurationLoadResult LastLoadResult { get; private set; } =
        new(ConfigurationLoadStatus.FirstInstall, ConfigurationLoadSource.Default, null);

    public Configuration Load(Func<Configuration?>? dalamudFallback = null)
    {
        lock (this.ioLock)
        {
            this.blockAutomaticOverwrite = false;
            this.primaryNeedsWrite = false;
            this.directoryBackupNeedsWrite = false;
            this.highestObservedSaveSequence = 0;
            this.lastPersistedPayloadJson = null;
            this.loadedDomainBaseline = default;

            var primary = this.InspectFile(this.primaryPath, ConfigurationLoadSource.Primary);
            var dirBackup = this.InspectFile(this.directoryBackupPath, ConfigurationLoadSource.DirectoryBackup);
            var siblingBackup = this.InspectFile(this.siblingBackupPath, ConfigurationLoadSource.SiblingBackup);

            this.TrackObservedSequence(primary);
            this.TrackObservedSequence(dirBackup);
            this.TrackObservedSequence(siblingBackup);

            // 1. 主文件完整可读（0 错误）
            if (primary.Kind == FileReadKind.Clean && primary.Config is not null)
            {
                string? preMigrationArchive = null;
                if (primary.IsMigrated)
                {
                    preMigrationArchive = this.ArchivePreMigrationFile(this.primaryPath, primary.RawEffectivePolicyVersion);
                    this.blockAutomaticOverwrite = preMigrationArchive is null;
                    this.primaryNeedsWrite = true;
                    this.directoryBackupNeedsWrite = true;
                    this.lastPersistedPayloadJson = null;
                    this.LastLoadResult = new ConfigurationLoadResult(
                        ConfigurationLoadStatus.MigratedPrimary,
                        ConfigurationLoadSource.Primary,
                        this.primaryPath,
                        PreMigrationBackupPath: preMigrationArchive);
                }
                else
                {
                    this.primaryNeedsWrite = false;
                    this.directoryBackupNeedsWrite = dirBackup.Kind != FileReadKind.Clean
                        || !string.Equals(dirBackup.CanonicalPayload, primary.CanonicalPayload, StringComparison.Ordinal);
                    this.lastPersistedPayloadJson = primary.CanonicalPayload;
                    this.LastLoadResult = new ConfigurationLoadResult(
                        ConfigurationLoadStatus.LoadedPrimary,
                        ConfigurationLoadSource.Primary,
                        this.primaryPath);
                }

                this.loadedDomainBaseline = ConfigurationDomainSummary.From(primary.Config);
                return primary.Config;
            }

            // 2. 主文件不可用或存在部分字段错误，优先从所有完整备份中选择最新一份
            var cleanBackups = new[] { dirBackup, siblingBackup }
                .Where(static c => c.Kind == FileReadKind.Clean && c.Config is not null)
                .OrderByDescending(static c => c.SaveSequence)
                .ThenByDescending(static c => c.SavedAtUtc)
                .ThenByDescending(static c => c.LastWriteTimeUtc)
                .ThenByDescending(static c => GetBackupSourcePriority(c.Source))
                .ToList();

            if (cleanBackups.Count > 0)
            {
                var winner = cleanBackups[0];
                var preMigrationArchive = winner.IsMigrated
                    ? this.ArchivePreMigrationFile(winner.Path, winner.RawEffectivePolicyVersion)
                    : null;
                string? corruptArchive = null;
                if (primary.Kind == FileReadKind.Locked)
                {
                    this.blockAutomaticOverwrite = true;
                    this.primaryNeedsWrite = false;
                    this.directoryBackupNeedsWrite = false;
                    this.LastLoadResult = new ConfigurationLoadResult(
                        ConfigurationLoadStatus.RecoveredWhilePrimaryLocked,
                        winner.Source,
                        winner.Path,
                        PartialErrorCount: primary.ErrorPaths.Count,
                        ErrorPaths: primary.ErrorPaths,
                        PreMigrationBackupPath: preMigrationArchive);
                    this.logWarning?.Invoke($"[StockMate] 主配置文件被其他进程占用，已从最新完整备份只读恢复（自动保存已暂停以保护原件）：{winner.Path}");
                }
                else
                {
                    if (primary.Kind is FileReadKind.Corrupt or FileReadKind.Partial)
                    {
                        corruptArchive = this.PreserveCorruptFile(this.primaryPath);
                    }

                    if (winner.Source != ConfigurationLoadSource.DirectoryBackup
                        && dirBackup.Kind is FileReadKind.Corrupt or FileReadKind.Partial)
                    {
                        this.PreserveCorruptFile(this.directoryBackupPath);
                    }

                    this.blockAutomaticOverwrite = winner.IsMigrated && preMigrationArchive is null;
                    this.primaryNeedsWrite = true;
                    this.directoryBackupNeedsWrite = winner.Source != ConfigurationLoadSource.DirectoryBackup || winner.IsMigrated;
                    this.LastLoadResult = new ConfigurationLoadResult(
                        ConfigurationLoadStatus.RecoveredFromBackup,
                        winner.Source,
                        winner.Path,
                        PartialErrorCount: primary.ErrorPaths.Count,
                        ErrorPaths: primary.ErrorPaths,
                        ArchivedCorruptPath: corruptArchive,
                        PreMigrationBackupPath: preMigrationArchive);
                    this.logWarning?.Invoke($"[StockMate] 主配置文件{(primary.Kind == FileReadKind.Partial ? "存在损坏字段" : "不可用")}，已优先从最新完整备份恢复：{winner.Path}");
                }

                this.lastPersistedPayloadJson = winner.IsMigrated ? null : winner.CanonicalPayload;
                this.loadedDomainBaseline = ConfigurationDomainSummary.From(winner.Config!);
                return winner.Config!;
            }

            // 3. 主文件与磁盘备份均不存在：检查 Dalamud 兜底或视为首次安装
            if (primary.Kind == FileReadKind.Missing
                && dirBackup.Kind == FileReadKind.Missing
                && siblingBackup.Kind == FileReadKind.Missing)
            {
                if (dalamudFallback is not null)
                {
                    try
                    {
                        if (dalamudFallback() is { } fallback)
                        {
                            fallback.Normalize();
                            this.highestObservedSaveSequence = Math.Max(this.highestObservedSaveSequence, fallback.SaveSequence);
                            this.primaryNeedsWrite = true;
                            this.directoryBackupNeedsWrite = true;
                            this.loadedDomainBaseline = ConfigurationDomainSummary.From(fallback);
                            this.LastLoadResult = new ConfigurationLoadResult(
                                ConfigurationLoadStatus.RecoveredFromBackup,
                                ConfigurationLoadSource.DalamudFallback,
                                null);
                            return fallback;
                        }
                    }
                    catch (Exception ex)
                    {
                        this.logWarning?.Invoke($"[StockMate] 通过 Dalamud 读取配置失败：{ex.Message}");
                    }
                }

                var fresh = new Configuration();
                fresh.Normalize();
                this.primaryNeedsWrite = true;
                this.directoryBackupNeedsWrite = true;
                this.loadedDomainBaseline = ConfigurationDomainSummary.From(fresh);
                this.LastLoadResult = new ConfigurationLoadResult(
                    ConfigurationLoadStatus.FirstInstall,
                    ConfigurationLoadSource.Default,
                    null);
                return fresh;
            }

            // 4. 无任何完整备份，但存在部分字段可读的候选：抢救可读配置并开启自动覆盖保护
            var partialCandidates = new[] { primary, dirBackup, siblingBackup }
                .Where(static c => c.Kind == FileReadKind.Partial && c.Config is not null)
                .OrderBy(static c => c.ErrorPaths.Count)
                .ThenByDescending(static c => ConfigurationDomainSummary.From(c.Config!).RichnessScore)
                .ThenByDescending(static c => c.SaveSequence)
                .ThenByDescending(static c => c.LastWriteTimeUtc)
                .ToList();

            if (partialCandidates.Count > 0)
            {
                var bestPartial = partialCandidates[0];
                string? corruptArchive = null;
                if (primary.Kind is FileReadKind.Corrupt or FileReadKind.Partial)
                {
                    corruptArchive = this.PreserveCorruptFile(this.primaryPath);
                }

                this.blockAutomaticOverwrite = true;
                this.loadedDomainBaseline = ConfigurationDomainSummary.From(bestPartial.Config!);
                this.LastLoadResult = new ConfigurationLoadResult(
                    ConfigurationLoadStatus.PartialSalvageProtected,
                    bestPartial.Source,
                    bestPartial.Path,
                    PartialErrorCount: bestPartial.ErrorPaths.Count,
                    ErrorPaths: bestPartial.ErrorPaths,
                    ArchivedCorruptPath: corruptArchive);
                this.logWarning?.Invoke(
                    $"[StockMate] 配置文件存在 {bestPartial.ErrorPaths.Count} 处损坏字段且无完整备份，已抢救可读配置并禁止自动覆写：{bestPartial.Path}");
                return bestPartial.Config!;
            }

            // 5. 主文件被占用且无可用备份：不归档为损坏，仅进入保护模式
            if (primary.Kind == FileReadKind.Locked)
            {
                this.blockAutomaticOverwrite = true;
                this.LastLoadResult = new ConfigurationLoadResult(
                    ConfigurationLoadStatus.LockedFallbackProtected,
                    ConfigurationLoadSource.Default,
                    this.primaryPath);
                this.logWarning?.Invoke($"[StockMate] 配置文件被占用且无可用备份，已暂停自动保存以保护原件：{this.primaryPath}");
                var lockedFallback = new Configuration();
                lockedFallback.Normalize();
                return lockedFallback;
            }

            // 6. 现有文件完全损坏且无可用备份：归档原件并禁止自动覆写
            string? archived = null;
            if (primary.Kind == FileReadKind.Corrupt)
            {
                archived = this.PreserveCorruptFile(this.primaryPath);
            }

            this.blockAutomaticOverwrite = true;
            this.LastLoadResult = new ConfigurationLoadResult(
                ConfigurationLoadStatus.CorruptFallbackProtected,
                ConfigurationLoadSource.Default,
                this.primaryPath,
                ArchivedCorruptPath: archived);
            this.logWarning?.Invoke($"[StockMate] 现有配置文件无法解析且无可用备份，已归档原件并阻止自动覆写：{this.primaryPath}");

            var created = new Configuration();
            created.Normalize();
            return created;
        }
    }

    /// <summary>
    /// 原子保存配置到主文件并维护双份备份。
    /// userInitiated 为 false 时（启动/卸载自动保存）会执行保护模式拦截与分领域防清空校验；
    /// 内容与已落盘配置完全一致且主文件与备份均健康时跳过重复写入。
    /// </summary>
    public bool Save(Configuration config, bool userInitiated = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (this.ioLock)
        {
            if (!userInitiated && this.blockAutomaticOverwrite)
            {
                this.logWarning?.Invoke($"[StockMate] 处于保护模式，跳过自动保存以保护原有配置文件与备份：{this.primaryPath}");
                return false;
            }

            config.Normalize();
            var candidatePayload = SerializeCanonicalPayload(config);
            var candidateSummary = ConfigurationDomainSummary.From(config);

            if (!userInitiated)
            {
                var diskBaseline = this.ResolveNewestCleanDiskSummary();
                var effectiveBaseline = ConfigurationDomainSummary.Max(this.loadedDomainBaseline, diskBaseline);
                if (ConfigurationDomainSummary.TryDetectRegression(effectiveBaseline, candidateSummary, out var reason))
                {
                    this.logWarning?.Invoke($"[StockMate] 拦截异常自动保存（{reason}），保留原有配置与备份：{this.primaryPath}");
                    return false;
                }
            }

            var primaryExists = File.Exists(this.primaryPath);
            var dirBackupExists = File.Exists(this.directoryBackupPath);
            var payloadUnchanged = !this.blockAutomaticOverwrite
                && this.lastPersistedPayloadJson is not null
                && string.Equals(candidatePayload, this.lastPersistedPayloadJson, StringComparison.Ordinal);

            if (payloadUnchanged && !this.primaryNeedsWrite && primaryExists)
            {
                if (!this.directoryBackupNeedsWrite && dirBackupExists)
                {
                    return false;
                }

                // 主文件健康且内容无变化，仅补齐目录备份，不旋转 .bak
                try
                {
                    EnsureParentDirectory(this.directoryBackupPath);
                    var existingPrimaryText = File.ReadAllText(this.primaryPath, Encoding.UTF8);
                    WriteAtomic(this.directoryBackupPath, existingPrimaryText);
                    this.directoryBackupNeedsWrite = false;
                    return true;
                }
                catch (Exception ex)
                {
                    this.logWarning?.Invoke($"[StockMate] 补齐目录备份失败：{ex.Message}");
                    return false;
                }
            }

            try
            {
                EnsureParentDirectory(this.primaryPath);
                EnsureParentDirectory(this.directoryBackupPath);

                // 仅当现有主文件干净完整且内容与本次写入不同（或属于待迁移的旧版结构）时，才轮转至同目录 .bak，绝不让损坏文件覆盖健康 .bak
                if (primaryExists)
                {
                    var currentPrimary = this.InspectFile(this.primaryPath, ConfigurationLoadSource.Primary);
                    if (currentPrimary.Kind == FileReadKind.Clean
                        && (currentPrimary.IsMigrated
                            || !string.Equals(currentPrimary.CanonicalPayload, candidatePayload, StringComparison.Ordinal)))
                    {
                        this.TrackObservedSequence(currentPrimary);
                        TryCopyAtomic(this.primaryPath, this.siblingBackupPath);
                    }
                }

                var nextSequence = Math.Max(this.highestObservedSaveSequence, config.SaveSequence) + 1;
                config.SaveSequence = nextSequence;
                config.SavedAtUtc = DateTime.UtcNow;

                var json = JsonConvert.SerializeObject(config, WriteSettings);
                WriteAtomic(this.primaryPath, json);

                var dirSynced = true;
                try
                {
                    WriteAtomic(this.directoryBackupPath, json);
                }
                catch (Exception ex)
                {
                    dirSynced = false;
                    this.logWarning?.Invoke($"[StockMate] 更新目录备份失败（主文件已安全保存）：{ex.Message}");
                }

                this.highestObservedSaveSequence = nextSequence;
                this.lastPersistedPayloadJson = candidatePayload;
                this.loadedDomainBaseline = candidateSummary;
                this.primaryNeedsWrite = false;
                this.directoryBackupNeedsWrite = !dirSynced;
                this.blockAutomaticOverwrite = false;
                return true;
            }
            catch (Exception ex)
            {
                this.logWarning?.Invoke($"[StockMate] 保存配置文件失败：{ex.Message}");
                return false;
            }
        }
    }

    private FileInspectionResult InspectFile(string path, ConfigurationLoadSource source)
    {
        if (!File.Exists(path))
        {
            return FileInspectionResult.Missing(path, source);
        }

        for (var attempt = 0; attempt < LoadRetryCount; attempt++)
        {
            try
            {
                string json;
                DateTime lastWriteUtc;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    json = reader.ReadToEnd();
                    lastWriteUtc = File.GetLastWriteTimeUtc(path);
                }

                if (string.IsNullOrWhiteSpace(json))
                {
                    return FileInspectionResult.Corrupt(path, source, lastWriteUtc);
                }

                JObject rootObj;
                try
                {
                    if (JToken.Parse(json) is not JObject parsedObj
                        || !parsedObj.Properties().Any(static property => ConfigurationFields.Contains(property.Name)))
                    {
                        return FileInspectionResult.Corrupt(path, source, lastWriteUtc);
                    }

                    rootObj = parsedObj;
                }
                catch (JsonException ex)
                {
                    this.logWarning?.Invoke($"[StockMate] 配置文件 JSON 语法损坏（{path}）：{ex.Message}");
                    return FileInspectionResult.Corrupt(path, source, lastWriteUtc);
                }

                var rawVersion = TryReadIntProperty(rootObj, "Version") ?? RulePolicy.CurrentVersion;
                var rawPolicyVersion = TryReadIntProperty(rootObj, "RulePolicyVersion") ?? rawVersion;
                var rawEffectivePolicyVersion = Math.Max(0, Math.Min(rawVersion, rawPolicyVersion));

                var errorPaths = new List<string>();
                var settings = new JsonSerializerSettings
                {
                    ObjectCreationHandling = ReadSettings.ObjectCreationHandling,
                    MissingMemberHandling = ReadSettings.MissingMemberHandling,
                    NullValueHandling = ReadSettings.NullValueHandling,
                    TypeNameHandling = ReadSettings.TypeNameHandling,
                    Error = (_, args) =>
                    {
                        var fieldPath = string.IsNullOrWhiteSpace(args.ErrorContext.Path)
                            ? "<root>"
                            : args.ErrorContext.Path;
                        errorPaths.Add(fieldPath);
                        args.ErrorContext.Handled = true;
                    },
                };

                var parsed = JsonConvert.DeserializeObject<Configuration>(json, settings);
                if (parsed is null)
                {
                    return FileInspectionResult.Corrupt(path, source, lastWriteUtc);
                }

                var rawSeq = Math.Max(0, parsed.SaveSequence);
                var rawSavedAt = parsed.SavedAtUtc;
                var payloadBeforeNormalize = SerializeCanonicalPayload(parsed);
                parsed.Normalize();
                var payloadAfterNormalize = SerializeCanonicalPayload(parsed);

                var isMigrated = rawEffectivePolicyVersion < RulePolicy.CurrentVersion
                    || !string.Equals(payloadBeforeNormalize, payloadAfterNormalize, StringComparison.Ordinal);

                var kind = errorPaths.Count == 0 ? FileReadKind.Clean : FileReadKind.Partial;
                if (errorPaths.Count > 0)
                {
                    this.logWarning?.Invoke(
                        $"[StockMate] 配置文件存在 {errorPaths.Count} 处字段反序列化失败（{path}，字段：{string.Join("、", errorPaths.Take(5))}）");
                }

                return new FileInspectionResult(
                    kind,
                    source,
                    path,
                    parsed,
                    payloadAfterNormalize,
                    rawSeq,
                    rawSavedAt,
                    lastWriteUtc,
                    rawEffectivePolicyVersion,
                    isMigrated,
                    errorPaths);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt + 1 < LoadRetryCount)
                {
                    this.logWarning?.Invoke($"[StockMate] 配置文件被暂时占用，稍后重试读取（第 {attempt + 1} 次）：{ex.Message}");
                    if (this.retryDelayMs > 0)
                    {
                        Thread.Sleep(this.retryDelayMs * (attempt + 1));
                    }

                    continue;
                }

                this.logWarning?.Invoke($"[StockMate] 配置文件持续被占用，无法读取（{path}）：{ex.Message}");
                return FileInspectionResult.Locked(path, source);
            }
            catch (Exception ex)
            {
                this.logWarning?.Invoke($"[StockMate] 读取配置文件异常（{path}）：{ex.Message}");
                return FileInspectionResult.Corrupt(path, source, DateTime.MinValue);
            }
        }

        return FileInspectionResult.Locked(path, source);
    }

    private ConfigurationDomainSummary ResolveNewestCleanDiskSummary()
    {
        var newest = new[]
            {
                this.InspectFile(this.primaryPath, ConfigurationLoadSource.Primary),
                this.InspectFile(this.directoryBackupPath, ConfigurationLoadSource.DirectoryBackup),
                this.InspectFile(this.siblingBackupPath, ConfigurationLoadSource.SiblingBackup),
            }
            .Where(static c => c.Kind == FileReadKind.Clean && c.Config is not null)
            .OrderByDescending(static c => c.SaveSequence)
            .ThenByDescending(static c => c.SavedAtUtc)
            .ThenByDescending(static c => c.LastWriteTimeUtc)
            .ThenByDescending(static c => GetBackupSourcePriority(c.Source))
            .FirstOrDefault();

        return newest?.Config is not null ? ConfigurationDomainSummary.From(newest.Config) : default;
    }

    private void TrackObservedSequence(FileInspectionResult inspected)
    {
        if (inspected.SaveSequence > this.highestObservedSaveSequence)
        {
            this.highestObservedSaveSequence = inspected.SaveSequence;
        }
    }
}
