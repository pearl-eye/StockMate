using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace StockMate.Inventory;

/// <summary>
/// 库存缓存的本地 JSON 存储。序列化在调用线程完成，磁盘写入异步串行执行。
/// </summary>
public sealed class InventoryCacheStore
{
    private const int LoadRetryCount = 3;
    private const int LoadRetryDelayMs = 80;

    private readonly string filePath;
    private readonly string backupPath;
    private readonly IPluginLog log;
    private readonly SemaphoreSlim saveLock = new(1, 1);

    public InventoryCacheStore(string configDirectory, IPluginLog log)
    {
        this.filePath = Path.Combine(configDirectory, "inventory-cache.json");
        this.backupPath = this.filePath + ".bak";
        this.log = log;
    }

    public string FilePath => this.filePath;

    public InventoryCache Load()
    {
        var primaryExists = File.Exists(this.filePath);
        if (primaryExists && this.TryLoadFromFile(this.filePath, out var primaryCache))
        {
            return primaryCache;
        }

        if (File.Exists(this.backupPath) && this.TryLoadFromFile(this.backupPath, out var backupCache))
        {
            this.log.Warning($"[StockMate] 主库存缓存不可用，已从备份文件恢复：{this.backupPath}");
            return backupCache;
        }

        if (primaryExists)
        {
            this.PreserveUnreadableFile(this.filePath);
        }

        return new InventoryCache();
    }

    public async Task SaveAsync(InventoryCache cache, CancellationToken cancellationToken = default)
    {
        // 在首次等待前序列化，避免后台写入时读取仍在变化的缓存。
        var hasCharacters = cache.Characters is { Count: > 0 };
        var json = JsonConvert.SerializeObject(cache, Formatting.Indented);
        await this.saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!hasCharacters && this.HasNonEmptyFile(this.filePath))
            {
                this.log.Warning($"[StockMate] 跳过写入空库存缓存，保留现有缓存文件：{this.filePath}");
                return;
            }

            await this.WriteJsonAsync(json, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.LogSaveError(ex);
        }
        finally
        {
            this.saveLock.Release();
        }
    }

    public void SaveNow(InventoryCache cache)
    {
        try
        {
            this.SaveAsync(cache).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // 序列化或获取锁失败时，同步刷新也不能中断退出流程。
            this.LogSaveError(ex);
        }
    }

    private bool TryLoadFromFile(string path, out InventoryCache result)
    {
        result = new InventoryCache();
        for (var attempt = 0; attempt < LoadRetryCount; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(json))
                {
                    return false;
                }

                var partialErrors = 0;
                var settings = new JsonSerializerSettings
                {
                    MissingMemberHandling = MissingMemberHandling.Ignore,
                    NullValueHandling = NullValueHandling.Ignore,
                    Error = (_, args) =>
                    {
                        partialErrors++;
                        args.ErrorContext.Handled = true;
                    },
                };

                var cache = JsonConvert.DeserializeObject<InventoryCache>(json, settings);
                if (cache is null)
                {
                    return false;
                }

                NormalizeCache(cache);
                if (partialErrors > 0)
                {
                    this.log.Warning($"[StockMate] 库存缓存存在 {partialErrors} 处旧格式或不兼容字段，已保留其余可读数据：{path}");
                }

                result = cache;
                return true;
            }
            catch (IOException ex) when (attempt + 1 < LoadRetryCount)
            {
                this.log.Debug(ex, $"[StockMate] 库存缓存正被占用，稍后重试读取（第 {attempt + 1} 次）：{path}");
                Thread.Sleep(LoadRetryDelayMs);
            }
            catch (Exception ex)
            {
                this.log.Warning(ex, $"[StockMate] 读取库存缓存失败：{path}");
                return false;
            }
        }

        return false;
    }

    private static void NormalizeCache(InventoryCache cache)
    {
        cache.Characters ??= [];
        foreach (var snapshot in cache.Characters.Values)
        {
            snapshot.Containers ??= [];
            snapshot.ArmoireCabinetRowIds ??= [];
            snapshot.GlamourDresserItemIds ??= [];
            snapshot.RetainerEquippedByKey ??= new(StringComparer.Ordinal);
            snapshot.CompletedAchievementIds ??= [];
            snapshot.AchievementRewardBitmapBase64 ??= string.Empty;
            snapshot.ArmoryAndEquippedItemIds ??= [];
            snapshot.UnlockedAchievementItemIds ??= [];
            foreach (var equipped in snapshot.RetainerEquippedByKey.Values)
            {
                equipped.ItemIds ??= [];
            }

            foreach (var container in snapshot.Containers)
            {
                container.Items ??= [];
            }
        }
    }

    private bool HasNonEmptyFile(string path)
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

    private void PreserveUnreadableFile(string path)
    {
        try
        {
            if (!this.HasNonEmptyFile(path))
            {
                return;
            }

            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            var archivePath = $"{path}.corrupt-{stamp}";
            File.Copy(path, archivePath, overwrite: true);
            this.log.Warning($"[StockMate] 已将无法解析的原库存缓存备份至：{archivePath}");
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, $"[StockMate] 备份损坏库存缓存失败：{path}");
        }
    }

    private void LogSaveError(Exception ex) =>
        this.log.Error(ex, $"[StockMate] 写入库存缓存失败：{this.filePath}");

    private async Task WriteJsonAsync(string json, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(this.filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = this.filePath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        if (this.HasNonEmptyFile(this.filePath))
        {
            try
            {
                File.Copy(this.filePath, this.backupPath, overwrite: true);
            }
            catch (IOException ex)
            {
                this.log.Debug(ex, $"[StockMate] 更新库存缓存备份失败：{this.backupPath}");
            }
        }

        File.Move(tempPath, this.filePath, true);
    }
}
