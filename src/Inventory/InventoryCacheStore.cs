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
    private readonly string filePath;
    private readonly IPluginLog log;
    private readonly SemaphoreSlim saveLock = new(1, 1);

    public InventoryCacheStore(string configDirectory, IPluginLog log)
    {
        this.filePath = Path.Combine(configDirectory, "inventory-cache.json");
        this.log = log;
    }

    public string FilePath => this.filePath;

    public InventoryCache Load()
    {
        try
        {
            if (!File.Exists(this.filePath))
            {
                return new InventoryCache();
            }

            var json = File.ReadAllText(this.filePath);
            var cache = JsonConvert.DeserializeObject<InventoryCache>(json) ?? new InventoryCache();
            cache.Characters ??= [];
            foreach (var snapshot in cache.Characters.Values)
            {
                snapshot.Containers ??= [];
                snapshot.ArmoireCabinetRowIds ??= [];
                snapshot.GlamourDresserItemIds ??= [];
                snapshot.RetainerEquippedByKey ??= new(StringComparer.Ordinal);
                foreach (var equipped in snapshot.RetainerEquippedByKey.Values)
                {
                    equipped.ItemIds ??= [];
                }

                foreach (var container in snapshot.Containers)
                {
                    container.Items ??= [];
                }
            }

            return cache;
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, $"[StockMate] 读取库存缓存失败，将使用空缓存：{this.filePath}");
            return new InventoryCache();
        }
    }

    public async Task SaveAsync(InventoryCache cache, CancellationToken cancellationToken = default)
    {
        var json = JsonConvert.SerializeObject(cache, Formatting.Indented);
        await this.saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await this.WriteJsonAsync(json, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.log.Error(ex, $"[StockMate] 写入库存缓存失败：{this.filePath}");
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
            var json = JsonConvert.SerializeObject(cache, Formatting.Indented);
            this.saveLock.Wait();
            try
            {
                this.WriteJsonAsync(json, CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                this.saveLock.Release();
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, $"[StockMate] 同步写入库存缓存失败：{this.filePath}");
        }
    }

    private async Task WriteJsonAsync(string json, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(this.filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = this.filePath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, this.filePath, true);
    }
}
