using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace StockMate.Market;

public sealed partial class MarketPriceCache
{
    private void LoadIntoMemory(long expectedEpoch, CancellationToken ct)
    {
        var loaded = this.ReadFileSnapshots(this.path, expectedEpoch, ct, out var ioFailed, out var parseError);
        var fromBackup = false;
        if (loaded.Count == 0 && !ct.IsCancellationRequested && expectedEpoch == Volatile.Read(ref this.epoch) && File.Exists(this.backupPath))
        {
            var backupLoaded = this.ReadFileSnapshots(this.backupPath, expectedEpoch, ct, out var backupIoFailed, out var backupParseError);
            if (backupLoaded.Count > 0)
            {
                loaded = backupLoaded;
                ioFailed = false;
                fromBackup = true;
                parseError = "已从备份恢复历史市价，建议刷新报价。";
            }
            else
            {
                ioFailed |= backupIoFailed;
                parseError ??= backupParseError;
            }
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        lock (this.updateLock)
        {
            if (this.disposed || this.clearedExplicitly || expectedEpoch != this.epoch)
            {
                return;
            }

            this.loadHadIoFailure = ioFailed;
            if (fromBackup || parseError != null)
            {
                this.LastError = parseError;
            }

            if (loaded.Count == 0)
            {
                return;
            }

            var applied = 0;
            for (var i = 0; i < loaded.Count; i++)
            {
                if (this.UpsertLocked(loaded[i]))
                {
                    applied++;
                }
            }

            if (applied > 0)
            {
                var nextRev = Interlocked.Increment(ref this.revision);
                this.fullInvalidationRevision = nextRev;
            }
        }
    }

    private List<MarketPriceSnapshot> ReadFileSnapshots(
        string filePath,
        long expectedEpoch,
        CancellationToken ct,
        out bool ioFailed,
        out string? error)
    {
        ioFailed = false;
        error = null;
        var results = new List<MarketPriceSnapshot>();
        if (!File.Exists(filePath))
        {
            return results;
        }

        var cutoff = this.clock.GetUtcNow().AddDays(-RetentionDays);
        for (var attempt = 0; attempt < LoadRetryCount; attempt++)
        {
            results.Clear();
            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
                if (stream.Length == 0)
                {
                    return results;
                }

                if (TryReadFastUtf8Array(stream, cutoff, results))
                {
                    if (ct.IsCancellationRequested || expectedEpoch != Volatile.Read(ref this.epoch))
                    {
                        results.Clear();
                    }

                    return results;
                }

                // 快路径遇到坏行或旧版非常规字段时回退到逐行容错解析，尽可能抢救有效报价。
                results.Clear();
                stream.Position = 0;
                this.ReadSnapshotsLineByLine(stream, cutoff, expectedEpoch, ct, results, out error);
                return results;
            }
            catch (IOException) when (attempt + 1 < LoadRetryCount)
            {
                error = "暂时无法读取历史市价。";
                if (ct.IsCancellationRequested)
                {
                    results.Clear();
                    return results;
                }

                Thread.Sleep(LoadRetryDelayMs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ioFailed = true;
                error = "无法读取历史市价，请重新查询。";
                results.Clear();
                return results;
            }
        }

        ioFailed = true;
        results.Clear();
        return results;
    }

    private static bool TryReadFastUtf8Array(
        Stream stream,
        DateTimeOffset cutoff,
        List<MarketPriceSnapshot> results)
    {
        try
        {
            var raw = JsonSerializer.Deserialize<List<MarketPriceSnapshot?>>(stream);
            if (raw is null)
            {
                return false;
            }

            if (results.Capacity < raw.Count)
            {
                results.Capacity = raw.Count;
            }

            for (var i = 0; i < raw.Count; i++)
            {
                var item = raw[i];
                if (item is null || item.ItemId == 0 || item.Nq is null || item.Hq is null)
                {
                    return false;
                }

                if (item.FetchedAtUtc >= cutoff)
                {
                    results.Add(item);
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void ReadSnapshotsLineByLine(
        Stream stream,
        DateTimeOffset cutoff,
        long expectedEpoch,
        CancellationToken ct,
        List<MarketPriceSnapshot> results,
        out string? error)
    {
        error = null;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536, leaveOpen: true);
        var lineIndex = 0;
        while (reader.ReadLine() is { } line)
        {
            if ((++lineIndex & 63) == 0 && (ct.IsCancellationRequested || expectedEpoch != Volatile.Read(ref this.epoch)))
            {
                results.Clear();
                return;
            }

            var span = line.AsSpan().Trim();
            if (span.Length == 0)
            {
                continue;
            }

            if (span[0] == ',')
            {
                span = span[1..].TrimStart();
            }

            if (span.Length > 0 && span[^1] == ',')
            {
                span = span[..^1].TrimEnd();
            }

            if (span.Length == 0 || (span.Length == 1 && (span[0] == '[' || span[0] == ']')))
            {
                continue;
            }

            try
            {
                if (span[0] == '[')
                {
                    using var document = JsonDocument.Parse(span.ToString());
                    foreach (var element in document.RootElement.EnumerateArray())
                    {
                        var parsed = ParseSnapshotCompat(element);
                        if (parsed is { ItemId: > 0 } && parsed.FetchedAtUtc >= cutoff)
                        {
                            results.Add(parsed);
                        }
                    }
                }
                else
                {
                    var parsed = TryParseSingleLine(span);
                    if (parsed is { ItemId: > 0 } && parsed.FetchedAtUtc >= cutoff)
                    {
                        results.Add(parsed);
                    }
                }
            }
            catch (JsonException)
            {
                error = "部分历史市价无法读取，请刷新报价。";
            }
        }
    }

    private static MarketPriceSnapshot? TryParseSingleLine(ReadOnlySpan<char> json)
    {
        try
        {
            var direct = JsonSerializer.Deserialize<MarketPriceSnapshot>(json, ReadJsonOptions);
            if (direct is { ItemId: > 0, Nq: not null, Hq: not null })
            {
                return direct;
            }
        }
        catch (JsonException)
        {
        }

        using var document = JsonDocument.Parse(json.ToString());
        return ParseSnapshotCompat(document.RootElement);
    }

    private static MarketPriceSnapshot? ParseSnapshotCompat(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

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

        return prop.ValueKind == JsonValueKind.String && prop.TryGetDateTimeOffset(out var parsed)
            ? parsed : null;
    }

    private void Save(bool stopping)
    {
        lock (this.saveLock)
        {
            if (this.disposed)
            {
                return;
            }

            if (stopping)
            {
                lock (this.updateLock)
                {
                    this.disposed = true;
                    this.saveScheduled = false;
                }
            }
            else
            {
                lock (this.updateLock)
                {
                    this.saveScheduled = false;
                }
            }

            var currentMutation = Volatile.Read(ref this.mutationVersion);
            if (currentMutation == Volatile.Read(ref this.savedMutationVersion))
            {
                return;
            }

            bool needDiskMerge;
            bool isCleared;
            long currentEpoch;
            lock (this.updateLock)
            {
                isCleared = this.clearedExplicitly;
                currentEpoch = this.epoch;
                needDiskMerge = !isCleared && (!this.initialLoadCompleted || this.loadHadIoFailure) && File.Exists(this.path);
            }

            if (needDiskMerge)
            {
                // 写入前确保磁盘中仍可读的历史记录已合并，避免覆盖老用户报价。
                var diskSnapshots = this.ReadFileSnapshots(this.path, currentEpoch, CancellationToken.None, out var stillFailed, out _);
                if (stillFailed)
                {
                    return;
                }

                lock (this.updateLock)
                {
                    if (!this.clearedExplicitly && currentEpoch == this.epoch)
                    {
                        for (var i = 0; i < diskSnapshots.Count; i++)
                        {
                            this.UpsertLocked(diskSnapshots[i]);
                        }

                        this.loadHadIoFailure = false;
                        this.initialLoadCompleted = true;
                    }
                }
            }

            var cutoff = this.clock.GetUtcNow().AddDays(-RetentionDays);
            var pruned = false;
            foreach (var pair in this.entries)
            {
                if (pair.Value.FetchedAtUtc < cutoff && this.entries.TryRemove(pair))
                {
                    pruned = true;
                }
            }

            foreach (var pair in this.regions)
            {
                if (pair.Value.FetchedAtUtc < cutoff)
                {
                    this.regions.TryRemove(pair);
                }
            }

            if (pruned)
            {
                lock (this.updateLock)
                {
                    var nextRev = Interlocked.Increment(ref this.revision);
                    this.fullInvalidationRevision = nextRev;
                }
            }

            lock (this.updateLock)
            {
                isCleared = this.clearedExplicitly;
            }

            if (this.entries.IsEmpty && !isCleared && this.HasNonEmptyFile(this.path))
            {
                return;
            }

            var temp = $"{this.path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(this.path))!);
                using (var fileStream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                using (var buffered = new BufferedStream(fileStream, 65536))
                {
                    buffered.Write(OpenArrayBytes);
                    var first = true;
                    foreach (var entry in this.entries)
                    {
                        if (!first)
                        {
                            buffered.Write(CommaNewLineBytes);
                        }

                        JsonSerializer.Serialize(buffered, entry.Value);
                        first = false;
                    }

                    buffered.Write(CloseArrayBytes);
                    buffered.Flush();
                }

                if (!isCleared && this.HasNonEmptyFile(this.path))
                {
                    try
                    {
                        File.Copy(this.path, this.backupPath, overwrite: true);
                    }
                    catch (IOException)
                    {
                    }
                }

                File.Move(temp, this.path, overwrite: true);
                if (isCleared && File.Exists(this.backupPath))
                {
                    try
                    {
                        File.Delete(this.backupPath);
                    }
                    catch (IOException)
                    {
                    }
                }

                Volatile.Write(ref this.savedMutationVersion, currentMutation);
                this.LastError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                this.LastError = "无法保存市价，请检查磁盘空间和文件写入权限。";
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (IOException)
                {
                }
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
