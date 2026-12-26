using System;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace StockMate;

/// <summary>
/// 强容错、双备份的插件配置持久化存取器（纯 C#，便于独立单元测试）。
/// 1) 始终优先读取主配置文件 StockMate.json，支持跨版本字段演进的逐字段容错；
/// 2) 维护同目录 .bak 与插件数据目录 config.backup.json 双份备份，主文件异常或占用时自动恢复；
/// 3) 拒绝在加载失败后静默用空白默认配置覆盖已有非空文件，损坏原件自动归档保留。
/// </summary>
public sealed class ConfigurationStore
{
    private const int LoadRetryCount = 3;
    private const int LoadRetryDelayMs = 80;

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

    private readonly string primaryPath;
    private readonly string siblingBackupPath;
    private readonly string directoryBackupPath;
    private readonly Action<string>? logWarning;
    private readonly object ioLock = new();

    private bool blockAutomaticOverwrite;

    public ConfigurationStore(
        string primaryConfigPath,
        string configDirectory,
        Action<string>? logWarning = null)
    {
        this.primaryPath = primaryConfigPath;
        this.siblingBackupPath = primaryConfigPath + ".bak";
        this.directoryBackupPath = Path.Combine(configDirectory, "config.backup.json");
        this.logWarning = logWarning;
    }

    public string PrimaryPath => this.primaryPath;

    public string SiblingBackupPath => this.siblingBackupPath;

    public string DirectoryBackupPath => this.directoryBackupPath;

    /// <summary>主文件损坏且备份也不可用时置为 true，禁止启动自动保存覆盖磁盘原件。</summary>
    public bool IsAutomaticOverwriteBlocked => this.blockAutomaticOverwrite;

    public Configuration Load(Func<Configuration?>? dalamudFallback = null)
    {
        lock (this.ioLock)
        {
            this.blockAutomaticOverwrite = false;

            var primaryExists = File.Exists(this.primaryPath);
            if (primaryExists && this.TryReadFromFile(this.primaryPath, out var primaryConfig))
            {
                primaryConfig.Normalize();
                return primaryConfig;
            }

            if (File.Exists(this.siblingBackupPath) && this.TryReadFromFile(this.siblingBackupPath, out var siblingConfig))
            {
                siblingConfig.Normalize();
                this.logWarning?.Invoke($"[StockMate] 主配置文件不可用，已从备份恢复：{this.siblingBackupPath}");
                return siblingConfig;
            }

            if (File.Exists(this.directoryBackupPath) && this.TryReadFromFile(this.directoryBackupPath, out var dirConfig))
            {
                dirConfig.Normalize();
                this.logWarning?.Invoke($"[StockMate] 主配置文件不可用，已从目录备份恢复：{this.directoryBackupPath}");
                return dirConfig;
            }

            if (dalamudFallback is not null)
            {
                try
                {
                    if (dalamudFallback() is { } fallback)
                    {
                        fallback.Normalize();
                        return fallback;
                    }
                }
                catch (Exception ex)
                {
                    this.logWarning?.Invoke($"[StockMate] 通过 Dalamud 读取配置失败：{ex.Message}");
                }
            }

            if (primaryExists && HasNonEmptyFile(this.primaryPath))
            {
                this.PreserveCorruptFile(this.primaryPath);
                this.blockAutomaticOverwrite = true;
                this.logWarning?.Invoke($"[StockMate] 现有配置文件无法解析且无可用备份，已归档原件并阻止自动覆写：{this.primaryPath}");
            }

            var created = new Configuration();
            created.Normalize();
            return created;
        }
    }

    /// <summary>
    /// 原子保存配置到主文件并更新两份备份。
    /// userInitiated 为 false 时（如启动初始化），若处于保护模式或可能覆写已有白名单/分仓数据则自动跳过。
    /// </summary>
    public bool Save(Configuration config, bool userInitiated = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (this.ioLock)
        {
            if (!userInitiated && this.blockAutomaticOverwrite)
            {
                this.logWarning?.Invoke($"[StockMate] 跳过启动自动保存，保护原有配置文件：{this.primaryPath}");
                return false;
            }

            if (!userInitiated && !HasUserCustomData(config) && this.ExistingFileHasUserCustomData())
            {
                this.logWarning?.Invoke($"[StockMate] 检测到自动保存将清空已有白名单或分仓规则，已拦截覆写：{this.primaryPath}");
                return false;
            }

            var json = JsonConvert.SerializeObject(config, WriteSettings);
            try
            {
                EnsureParentDirectory(this.primaryPath);
                EnsureParentDirectory(this.directoryBackupPath);

                if (HasNonEmptyFile(this.primaryPath))
                {
                    TryCopySilent(this.primaryPath, this.siblingBackupPath);
                }

                WriteAtomic(this.primaryPath, json);
                WriteAtomic(this.directoryBackupPath, json);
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

    private bool TryReadFromFile(string path, out Configuration result)
    {
        result = new Configuration();
        for (var attempt = 0; attempt < LoadRetryCount; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var json = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(json))
                {
                    return false;
                }

                var partialErrors = 0;
                var settings = new JsonSerializerSettings
                {
                    ObjectCreationHandling = ReadSettings.ObjectCreationHandling,
                    MissingMemberHandling = ReadSettings.MissingMemberHandling,
                    NullValueHandling = ReadSettings.NullValueHandling,
                    TypeNameHandling = ReadSettings.TypeNameHandling,
                    Error = (_, args) =>
                    {
                        partialErrors++;
                        args.ErrorContext.Handled = true;
                    },
                };

                var parsed = JsonConvert.DeserializeObject<Configuration>(json, settings);
                if (parsed is null)
                {
                    return false;
                }

                if (partialErrors > 0)
                {
                    this.logWarning?.Invoke($"[StockMate] 配置文件存在 {partialErrors} 处旧格式或不兼容字段，已保留其余可读配置：{path}");
                }

                result = parsed;
                return true;
            }
            catch (IOException ex) when (attempt + 1 < LoadRetryCount)
            {
                this.logWarning?.Invoke($"[StockMate] 配置文件被暂时占用，稍后重试读取（第 {attempt + 1} 次）：{ex.Message}");
                Thread.Sleep(LoadRetryDelayMs);
            }
            catch (Exception ex)
            {
                this.logWarning?.Invoke($"[StockMate] 读取配置文件失败（{path}）：{ex.Message}");
                return false;
            }
        }

        return false;
    }

    private bool ExistingFileHasUserCustomData()
    {
        if (!File.Exists(this.primaryPath) || !this.TryReadFromFile(this.primaryPath, out var existing))
        {
            return false;
        }

        return HasUserCustomData(existing);
    }

    private static bool HasUserCustomData(Configuration config) =>
        (config.ManualOverrides is { Count: > 0 })
        || (config.OrganizationRulesByCharacter is { Count: > 0 });

    private void PreserveCorruptFile(string path)
    {
        try
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            var archivePath = $"{path}.corrupt-{stamp}";
            File.Copy(path, archivePath, overwrite: true);
            this.logWarning?.Invoke($"[StockMate] 已备份无法解析的原配置文件至：{archivePath}");
        }
        catch (Exception ex)
        {
            this.logWarning?.Invoke($"[StockMate] 归档原配置文件失败：{ex.Message}");
        }
    }

    private static void WriteAtomic(string targetPath, string content)
    {
        var tempPath = targetPath + ".tmp";
        File.WriteAllText(tempPath, content, new UTF8Encoding(false));
        File.Move(tempPath, targetPath, true);
    }

    private static void EnsureParentDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static bool HasNonEmptyFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 16;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void TryCopySilent(string src, string dst)
    {
        try
        {
            File.Copy(src, dst, overwrite: true);
        }
        catch (IOException)
        {
        }
    }
}
