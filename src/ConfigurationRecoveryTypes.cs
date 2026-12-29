using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using StockMate.Rules;

namespace StockMate;

public enum ConfigurationLoadStatus
{
    FirstInstall = 0,
    LoadedPrimary = 1,
    MigratedPrimary = 2,
    RecoveredFromBackup = 3,
    RecoveredWhilePrimaryLocked = 4,
    PartialSalvageProtected = 5,
    CorruptFallbackProtected = 6,
    LockedFallbackProtected = 7,
}

public enum ConfigurationLoadSource
{
    Default = 0,
    Primary = 1,
    DirectoryBackup = 2,
    SiblingBackup = 3,
    DalamudFallback = 4,
}

public sealed record ConfigurationLoadResult(
    ConfigurationLoadStatus Status,
    ConfigurationLoadSource Source,
    string? SourcePath,
    int PartialErrorCount = 0,
    IReadOnlyList<string>? ErrorPaths = null,
    string? ArchivedCorruptPath = null,
    string? PreMigrationBackupPath = null);

public sealed partial class ConfigurationStore
{
    private string? PreserveCorruptFile(string path)
    {
        try
        {
            var sourceBytes = File.ReadAllBytes(path);
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            var fileName = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                var existingSame = FindIdenticalArchive(dir, $"{fileName}.corrupt-*", sourceBytes);
                if (existingSame is not null)
                {
                    return existingSame;
                }
            }

            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
            var archivePath = AllocateUniqueArchivePath($"{path}.corrupt-{stamp}");
            File.WriteAllBytes(archivePath, sourceBytes);
            this.logWarning?.Invoke($"[StockMate] 已归档无法完整解析的原配置文件至：{archivePath}");
            return archivePath;
        }
        catch (Exception ex)
        {
            this.logWarning?.Invoke($"[StockMate] 归档原配置文件失败：{ex.Message}");
            return null;
        }
    }

    private string? ArchivePreMigrationFile(string path, int oldVersion)
    {
        try
        {
            Directory.CreateDirectory(this.configDirectory);
            var sourceBytes = File.ReadAllBytes(path);
            var existingSame = FindIdenticalArchive(this.configDirectory, $"config.pre-migration-v{oldVersion}-*.json", sourceBytes);
            if (existingSame is not null)
            {
                return existingSame;
            }

            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
            var archivePath = AllocateUniqueArchivePath(Path.Combine(this.configDirectory, $"config.pre-migration-v{oldVersion}-{stamp}.json"));
            File.WriteAllBytes(archivePath, sourceBytes);
            this.logWarning?.Invoke($"[StockMate] 检测到旧版配置迁移，已先保留迁移前原件：{archivePath}");
            return archivePath;
        }
        catch (Exception ex)
        {
            this.logWarning?.Invoke($"[StockMate] 保留迁移前原件失败：{ex.Message}");
            return null;
        }
    }

    private static string? FindIdenticalArchive(string directory, string searchPattern, byte[] sourceBytes)
    {
        try
        {
            foreach (var candidate in Directory.GetFiles(directory, searchPattern))
            {
                var info = new FileInfo(candidate);
                if (info.Length == sourceBytes.Length && File.ReadAllBytes(candidate).AsSpan().SequenceEqual(sourceBytes))
                {
                    return candidate;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string AllocateUniqueArchivePath(string basePath)
    {
        if (!File.Exists(basePath))
        {
            return basePath;
        }

        var ext = Path.GetExtension(basePath);
        var stem = ext.Length > 0 ? basePath[..^ext.Length] : basePath;
        for (var suffix = 1; suffix < 1000; suffix++)
        {
            var candidate = $"{stem}-{suffix}{ext}";
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return $"{stem}-{Guid.NewGuid():N}{ext}";
    }

    private static int GetBackupSourcePriority(ConfigurationLoadSource source) => source switch
    {
        ConfigurationLoadSource.Primary => 3,
        ConfigurationLoadSource.DirectoryBackup => 2,
        ConfigurationLoadSource.SiblingBackup => 1,
        _ => 0,
    };

    private static int? TryReadIntProperty(JObject root, string propertyName)
    {
        if (!root.TryGetValue(propertyName, StringComparison.OrdinalIgnoreCase, out var token)
            || token.Type != JTokenType.Integer)
        {
            return null;
        }

        try
        {
            var raw = token.Value<long>();
            return raw is >= int.MinValue and <= int.MaxValue ? (int)raw : null;
        }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
        {
            return null;
        }
    }

    private static string SerializeCanonicalPayload(Configuration config) =>
        JsonConvert.SerializeObject(config, CanonicalPayloadSettings);

    private static string ComputePolicySignature(RulePolicy policy) =>
        JsonConvert.SerializeObject(new
        {
            policy.LowDifficultyMaxScore,
            policy.PriorityKeepMinScore,
            policy.NpcGilPurchaseMaxUnitPrice,
            policy.ExpensiveNpcGilWeight,
            Rules = policy.Rules.Select(static r => new { r.Type, r.Tier, r.Weight }),
        });

    private static void WriteAtomic(string targetPath, string content)
    {
        var tempPath = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            TryDeleteSilent(tempPath);
        }
    }

    private static void TryCopyAtomic(string src, string dst)
    {
        try
        {
            var content = File.ReadAllText(src, Encoding.UTF8);
            WriteAtomic(dst, content);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteSilent(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void EnsureParentDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private enum FileReadKind
    {
        Missing = 0,
        Locked = 1,
        Corrupt = 2,
        Partial = 3,
        Clean = 4,
    }

    private sealed record FileInspectionResult(
        FileReadKind Kind,
        ConfigurationLoadSource Source,
        string Path,
        Configuration? Config,
        string CanonicalPayload,
        long SaveSequence,
        DateTime SavedAtUtc,
        DateTime LastWriteTimeUtc,
        int RawEffectivePolicyVersion,
        bool IsMigrated,
        IReadOnlyList<string> ErrorPaths)
    {
        public static FileInspectionResult Missing(string path, ConfigurationLoadSource source) =>
            new(FileReadKind.Missing, source, path, null, string.Empty, 0, default, DateTime.MinValue, RulePolicy.CurrentVersion, false, []);

        public static FileInspectionResult Locked(string path, ConfigurationLoadSource source) =>
            new(FileReadKind.Locked, source, path, null, string.Empty, 0, default, DateTime.MinValue, RulePolicy.CurrentVersion, false, []);

        public static FileInspectionResult Corrupt(string path, ConfigurationLoadSource source, DateTime lastWriteUtc) =>
            new(FileReadKind.Corrupt, source, path, null, string.Empty, 0, default, lastWriteUtc, RulePolicy.CurrentVersion, false, []);
    }

    private readonly record struct ConfigurationDomainSummary(
        int WhitelistEntryCount,
        int ProtectedEntryCount,
        int CustomWhitelistGroupCount,
        int OrganizationCharacterCount,
        int OrganizationRuleCount,
        int AssignedStorageCount,
        bool HasCustomPolicy)
    {
        public int RichnessScore =>
            (this.WhitelistEntryCount > 0 ? 2 : 0)
            + (this.CustomWhitelistGroupCount > 0 ? 2 : 0)
            + (this.OrganizationRuleCount > 0 ? 3 : 0)
            + (this.AssignedStorageCount > 0 ? 2 : 0)
            + (this.HasCustomPolicy ? 2 : 0);

        public static ConfigurationDomainSummary From(Configuration config)
        {
            var entries = config.ManualOverrides ?? [];
            var groups = config.WhitelistGroups ?? [];
            var orgByChar = config.OrganizationRulesByCharacter ?? [];

            var orgChars = 0;
            var orgRules = 0;
            var assignedStorages = 0;
            foreach (var pair in orgByChar)
            {
                if (pair.Value is not { Count: > 0 })
                {
                    continue;
                }

                orgChars++;
                orgRules += pair.Value.Count;
                foreach (var rule in pair.Value)
                {
                    if (rule?.AssignedRetainerKeys is { Count: > 0 })
                    {
                        assignedStorages += rule.AssignedRetainerKeys.Count;
                    }
                }
            }

            var hasCustomPolicy = !string.Equals(
                ComputePolicySignature(config.CreatePolicy()),
                DefaultPolicySignature,
                StringComparison.Ordinal);

            return new ConfigurationDomainSummary(
                WhitelistEntryCount: entries.Count(static e => e is not null && !e.IsEmpty),
                ProtectedEntryCount: entries.Count(static e => e is not null && e.IsProtected),
                CustomWhitelistGroupCount: groups.Count(static g => g is not null && !g.IsDefault),
                OrganizationCharacterCount: orgChars,
                OrganizationRuleCount: orgRules,
                AssignedStorageCount: assignedStorages,
                HasCustomPolicy: hasCustomPolicy);
        }

        public static ConfigurationDomainSummary Max(ConfigurationDomainSummary a, ConfigurationDomainSummary b) => new(
            Math.Max(a.WhitelistEntryCount, b.WhitelistEntryCount),
            Math.Max(a.ProtectedEntryCount, b.ProtectedEntryCount),
            Math.Max(a.CustomWhitelistGroupCount, b.CustomWhitelistGroupCount),
            Math.Max(a.OrganizationCharacterCount, b.OrganizationCharacterCount),
            Math.Max(a.OrganizationRuleCount, b.OrganizationRuleCount),
            Math.Max(a.AssignedStorageCount, b.AssignedStorageCount),
            a.HasCustomPolicy || b.HasCustomPolicy);

        public static bool TryDetectRegression(
            ConfigurationDomainSummary baseline,
            ConfigurationDomainSummary candidate,
            out string reason)
        {
            if (baseline.WhitelistEntryCount > 0 && candidate.WhitelistEntryCount == 0)
            {
                reason = "白名单与手动标记条目将被清空";
                return true;
            }

            if (baseline.ProtectedEntryCount > 0 && candidate.ProtectedEntryCount == 0)
            {
                reason = "永久保护白名单将被清空";
                return true;
            }

            if (baseline.CustomWhitelistGroupCount > 0 && candidate.CustomWhitelistGroupCount == 0)
            {
                reason = "自定义白名单分组将被清空";
                return true;
            }

            if (baseline.OrganizationRuleCount > 0 && candidate.OrganizationRuleCount == 0)
            {
                reason = "分仓规则将被清空";
                return true;
            }

            if (baseline.OrganizationCharacterCount > 0 && candidate.OrganizationCharacterCount < baseline.OrganizationCharacterCount)
            {
                reason = "部分角色的分仓规则将丢失";
                return true;
            }

            if (baseline.AssignedStorageCount > 0 && candidate.AssignedStorageCount == 0)
            {
                reason = "分仓雇员与仓库绑定将被清空";
                return true;
            }

            if (baseline.HasCustomPolicy && !candidate.HasCustomPolicy)
            {
                reason = "自定义来源判定策略将被重置为默认";
                return true;
            }

            reason = string.Empty;
            return false;
        }
    }

    private sealed class IgnoreSaveMetadataContractResolver : DefaultContractResolver
    {
        protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
        {
            var property = base.CreateProperty(member, memberSerialization);
            if (string.Equals(property.PropertyName, nameof(Configuration.SaveSequence), StringComparison.Ordinal)
                || string.Equals(property.PropertyName, nameof(Configuration.SavedAtUtc), StringComparison.Ordinal))
            {
                property.ShouldSerialize = static _ => false;
            }

            return property;
        }
    }
}
