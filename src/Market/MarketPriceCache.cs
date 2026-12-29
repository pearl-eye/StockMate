using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace StockMate.Market;

public sealed class MarketPriceCache : IDisposable
{
    private const int RetentionDays = 90;
    private const int LoadRetryCount = 3;
    private const int LoadRetryDelayMs = 80;
    private static readonly TimeSpan SaveDebounceDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PeriodicSaveInterval = TimeSpan.FromSeconds(120);

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly ConcurrentDictionary<string, MarketPriceSnapshot> entries = new();
    private readonly ConcurrentDictionary<uint, MarketPriceSnapshot> regions = new();
    private readonly object saveLock = new();
    private readonly object updateLock = new();
    private readonly string path;
    private readonly string backupPath;
    private readonly TimeProvider clock;
    private readonly ITimer periodicTimer;
    private readonly ITimer debounceTimer;
    private int revision;
    private int savedRevision;
    private bool loadHadIoFailure;
    private bool clearedExplicitly;
    private bool disposed;

    public MarketPriceCache(string configDir, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.path = Path.Combine(configDir, "market-prices-v1.json");
        this.backupPath = this.path + ".bak";
        this.Load();
        this.savedRevision = this.CacheRevision;
        this.periodicTimer = this.clock.CreateTimer(_ => this.Save(false), null, PeriodicSaveInterval, PeriodicSaveInterval);
        this.debounceTimer = this.clock.CreateTimer(_ => this.Save(false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public int CacheRevision => Volatile.Read(ref this.revision);
    public int Count => this.regions.Count;
    public string? LastError { get; private set; }

    public bool TryGetPrice(uint itemId, uint? homeWorldId, out MarketPriceSnapshot? snapshot)
    {
        var world = MarketWorldCatalog.Normalize(homeWorldId);
        if (world.HasValue && this.entries.TryGetValue(Key(itemId, world), out snapshot))
        {
            return true;
        }

        return this.regions.TryGetValue(itemId, out snapshot);
    }

    public void Put(MarketPriceSnapshot snapshot)
    {
        this.PutInternal(snapshot, scheduleSave: true);
    }

    public void Clear()
    {
        lock (this.updateLock)
        {
            this.entries.Clear();
            this.regions.Clear();
            this.clearedExplicitly = true;
            this.loadHadIoFailure = false;
            Interlocked.Increment(ref this.revision);
        }

        this.Save(false);
    }

    public void Dispose()
    {
        this.periodicTimer.Dispose();
        this.debounceTimer.Dispose();
        this.Save(true);
    }

    private static string Key(uint item, uint? world) => $"{world ?? 0}:{item}";

    private void PutInternal(MarketPriceSnapshot snapshot, bool scheduleSave)
    {
        var region = snapshot with
        {
            QueriedWorldId = null,
            Nq = new(null, snapshot.Nq.Region),
            Hq = new(null, snapshot.Hq.Region),
            HasAnyListing = snapshot.Nq.Region?.MinPrice > 0 || snapshot.Hq.Region?.MinPrice > 0,
        };
        lock (this.updateLock)
        {
            var entryKey = Key(snapshot.ItemId, snapshot.QueriedWorldId);
            this.entries.AddOrUpdate(entryKey, snapshot, (_, old) =>
                old.FetchedAtUtc > snapshot.FetchedAtUtc ? old : snapshot);
            this.regions.AddOrUpdate(snapshot.ItemId, region, (_, old) =>
                old.FetchedAtUtc > region.FetchedAtUtc ? old : region);
            if (scheduleSave)
            {
                this.clearedExplicitly = false;
            }

            Interlocked.Increment(ref this.revision);
        }

        if (scheduleSave && !this.disposed)
        {
            try
            {
                this.debounceTimer.Change(SaveDebounceDelay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void Load()
    {
        var loadedCount = this.TryLoadFile(this.path, out var ioFailed);
        this.loadHadIoFailure = ioFailed;
        if (loadedCount > 0)
        {
            return;
        }

        if (File.Exists(this.backupPath))
        {
            var backupCount = this.TryLoadFile(this.backupPath, out var backupIoFailed);
            if (backupCount > 0)
            {
                this.loadHadIoFailure = false;
                this.LastError = "已从备份恢复历史市价，建议刷新报价。";
                return;
            }

            this.loadHadIoFailure |= backupIoFailed;
        }
    }

    private int TryLoadFile(string filePath, out bool ioFailed)
    {
        ioFailed = false;
        if (!File.Exists(filePath))
        {
            return 0;
        }

        for (var attempt = 0; attempt < LoadRetryCount; attempt++)
        {
            try
            {
                var loaded = 0;
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    var json = line.Trim().TrimStart(',').TrimEnd(',');
                    if (json is "[" or "]" or "")
                    {
                        continue;
                    }

                    try
                    {
                        if (json.StartsWith('['))
                        {
                            using var document = JsonDocument.Parse(json);
                            foreach (var element in document.RootElement.EnumerateArray())
                            {
                                if (this.RestoreElement(element))
                                {
                                    loaded++;
                                }
                            }
                        }
                        else
                        {
                            using var document = JsonDocument.Parse(json);
                            if (this.RestoreElement(document.RootElement))
                            {
                                loaded++;
                            }
                        }
                    }
                    catch (JsonException)
                    {
                        this.LastError = "部分历史市价无法读取，请刷新报价。";
                    }
                }

                return loaded;
            }
            catch (IOException) when (attempt + 1 < LoadRetryCount)
            {
                this.LastError = "暂时无法读取历史市价。";
                Thread.Sleep(LoadRetryDelayMs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ioFailed = true;
                this.LastError = "无法读取历史市价，请重新查询。";
                return 0;
            }
        }

        ioFailed = true;
        return 0;
    }

    private bool RestoreElement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var snapshot = ParseSnapshotCompat(element);
        if (snapshot is null || snapshot.ItemId == 0)
        {
            return false;
        }

        if (snapshot.FetchedAtUtc < this.clock.GetUtcNow().AddDays(-RetentionDays))
        {
            return false;
        }

        this.PutInternal(snapshot, scheduleSave: false);
        return true;
    }

    private static MarketPriceSnapshot? ParseSnapshotCompat(JsonElement element)
    {
        try
        {
            var direct = element.Deserialize<MarketPriceSnapshot>(ReadJsonOptions);
            if (direct is { ItemId: > 0, Nq: not null, Hq: not null })
            {
                return direct;
            }
        }
        catch (JsonException)
        {
        }

        // 版本演进新增或变更字段时，逐字段容错读取保留已有价格。
        var itemId = ReadUInt(element, "ItemId") ?? 0u;
        if (itemId == 0)
        {
            return null;
        }

        var queriedWorldId = ReadUInt(element, "QueriedWorldId");
        var nq = ReadScopeData(element, "Nq");
        var hq = ReadScopeData(element, "Hq");
        var fetchedAt = ReadDateTimeOffset(element, "FetchedAtUtc") ?? DateTimeOffset.UtcNow;
        var hasListing = ReadBool(element, "HasAnyListing")
            ?? (nq.World?.MinPrice > 0 || nq.Region?.MinPrice > 0 || hq.World?.MinPrice > 0 || hq.Region?.MinPrice > 0);
        return new MarketPriceSnapshot(itemId, queriedWorldId, nq, hq, fetchedAt, hasListing);
    }

    private static MarketQualityScopeData ReadScopeData(JsonElement parent, string name)
    {
        if (!TryGetPropertyIgnoreCase(parent, name, out var prop) || prop.ValueKind != JsonValueKind.Object)
        {
            return new MarketQualityScopeData(null, null);
        }

        var world = TryGetPropertyIgnoreCase(prop, "World", out var w) ? ReadMetrics(w) : null;
        var region = TryGetPropertyIgnoreCase(prop, "Region", out var r) ? ReadMetrics(r) : null;
        return new MarketQualityScopeData(world, region);
    }

    private static MarketQualityMetrics? ReadMetrics(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new MarketQualityMetrics(
            ReadLong(element, "MinPrice"),
            ReadUInt(element, "MinPriceWorldId"),
            ReadDecimal(element, "AverageSalePrice"),
            ReadDecimal(element, "DailySaleVelocity"),
            ReadLong(element, "LastSalePrice"),
            ReadDateTimeOffset(element, "LastSaleAtUtc"),
            ReadDateTimeOffset(element, "UploadedAtUtc"));
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static uint? ReadUInt(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetUInt32(out var n))
        {
            return n;
        }

        return prop.ValueKind == JsonValueKind.String
            && uint.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static long? ReadLong(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var n))
        {
            return n;
        }

        return prop.ValueKind == JsonValueKind.String
            && long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static decimal? ReadDecimal(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var n))
        {
            return n;
        }

        return prop.ValueKind == JsonValueKind.String
            && decimal.TryParse(prop.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static bool? ReadBool(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static DateTimeOffset? ReadDateTimeOffset(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.String && prop.TryGetDateTimeOffset(out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private void Save(bool stopping)
    {
        lock (this.saveLock)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = stopping;
            if (this.loadHadIoFailure && !this.clearedExplicitly && File.Exists(this.path))
            {
                // 启动时文件曾被占用，写入前先合并磁盘中仍可读的历史记录，避免覆盖已有报价。
                if (this.TryLoadFile(this.path, out var stillFailed) > 0 && !stillFailed)
                {
                    this.loadHadIoFailure = false;
                }
                else if (stillFailed)
                {
                    return;
                }
            }

            var cutoff = this.clock.GetUtcNow().AddDays(-RetentionDays);
            foreach (var pair in this.entries)
            {
                if (pair.Value.FetchedAtUtc < cutoff && this.entries.TryRemove(pair))
                {
                    Interlocked.Increment(ref this.revision);
                }
            }

            foreach (var pair in this.regions)
            {
                if (pair.Value.FetchedAtUtc < cutoff)
                {
                    this.regions.TryRemove(pair);
                }
            }

            var current = this.CacheRevision;
            if (current == this.savedRevision && (!stopping || current == 0 && !File.Exists(this.path)))
            {
                return;
            }

            if (this.entries.IsEmpty && !this.clearedExplicitly && this.HasNonEmptyFile(this.path))
            {
                return;
            }

            var temp = this.path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(this.path))!);
                using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
                {
                    writer.WriteLine("[");
                    var first = true;
                    foreach (var entry in this.entries)
                    {
                        if (!first)
                        {
                            writer.WriteLine(",");
                        }

                        writer.Write(JsonSerializer.Serialize(entry.Value));
                        first = false;
                    }

                    writer.WriteLine();
                    writer.WriteLine("]");
                }

                if (!this.clearedExplicitly && this.HasNonEmptyFile(this.path))
                {
                    try
                    {
                        File.Copy(this.path, this.backupPath, overwrite: true);
                    }
                    catch (IOException)
                    {
                    }
                }

                File.Move(temp, this.path, true);
                if (this.clearedExplicitly && File.Exists(this.backupPath))
                {
                    try
                    {
                        File.Delete(this.backupPath);
                    }
                    catch (IOException)
                    {
                    }
                }

                this.savedRevision = current;
                this.LastError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                this.LastError = "无法保存市价，请检查磁盘空间和文件写入权限。";
            }
        }
    }

    private bool HasNonEmptyFile(string filePath)
    {
        try
        {
            return File.Exists(filePath) && new FileInfo(filePath).Length > 16;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
