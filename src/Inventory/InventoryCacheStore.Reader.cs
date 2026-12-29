using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace StockMate.Inventory;

public sealed partial class InventoryCacheStore
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private ParseResult ReadFile(string path)
    {
        for (var attempt = 0; attempt < LoadRetryCount; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 65536);
                if (stream.Length == 0)
                {
                    return ParseResult.Unreadable;
                }

                using var doc = JsonDocument.Parse(stream, ParseOptions);
                return ParseDocument(doc.RootElement);
            }
            catch (IOException ex) when (attempt + 1 < LoadRetryCount)
            {
                this.logDebug?.Invoke($"[StockMate] 库存缓存正被占用，稍后重试读取（第 {attempt + 1} 次）：{path} ({ex.Message})");
                Thread.Sleep(LoadRetryDelayMs);
            }
            catch (Exception ex)
            {
                this.logWarning?.Invoke($"[StockMate] 读取库存缓存失败：{path}（{ex.Message}）");
                return ParseResult.Unreadable;
            }
        }

        return ParseResult.Unreadable;
    }

    private static ParseResult ParseDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return ParseResult.Unreadable;
        }

        var corruptionCount = 0;
        var fileVersion = 1;
        var hasCharactersProperty = false;
        JsonElement charactersElement = default;

        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Name.Equals("Version", StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var parsedVer) && parsedVer >= 1)
                {
                    fileVersion = parsedVer;
                }
                else
                {
                    corruptionCount++;
                }
            }
            else if (prop.Name.Equals("Characters", StringComparison.OrdinalIgnoreCase))
            {
                hasCharactersProperty = true;
                charactersElement = prop.Value;
            }
        }

        if (!hasCharactersProperty || charactersElement.ValueKind != JsonValueKind.Object)
        {
            return ParseResult.Unreadable;
        }

        var cache = new InventoryCache
        {
            Version = InventoryCache.CurrentVersion,
            Characters = new Dictionary<string, CharacterInventorySnapshot>(StringComparer.Ordinal),
        };

        var totalContainers = 0;
        var totalStacks = 0;
        var auxScore = 0;

        foreach (var charProp in charactersElement.EnumerateObject())
        {
            var dictKey = charProp.Name;
            if (string.IsNullOrWhiteSpace(dictKey) || charProp.Value.ValueKind != JsonValueKind.Object)
            {
                corruptionCount++;
                continue;
            }

            var snapshot = ParseCharacter(dictKey, charProp.Value, fileVersion, ref corruptionCount, ref totalContainers, ref totalStacks, ref auxScore);
            cache.Characters[dictKey] = snapshot;
        }

        var meaningful = HasMeaningfulData(cache);
        var dataScore = (cache.Characters.Count * 1000) + (totalContainers * 20) + totalStacks + auxScore;
        return new ParseResult(true, corruptionCount, meaningful, dataScore, cache);
    }

    private static CharacterInventorySnapshot ParseCharacter(
        string dictKey,
        JsonElement element,
        int fileVersion,
        ref int corruptionCount,
        ref int totalContainers,
        ref int totalStacks,
        ref int auxScore)
    {
        var snapshot = new CharacterInventorySnapshot { CharacterKey = dictKey };
        var hasContainersArray = false;

        foreach (var prop in element.EnumerateObject())
        {
            var name = prop.Name;
            var val = prop.Value;

            if (name.Equals("CharacterKey", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var keyText, ref corruptionCount)
                    && !string.IsNullOrWhiteSpace(keyText)
                    && !string.Equals(keyText, dictKey, StringComparison.Ordinal))
                {
                    corruptionCount++;
                }
            }
            else if (name.Equals("CharacterName", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var charName, ref corruptionCount))
                {
                    snapshot.CharacterName = charName;
                }
            }
            else if (name.Equals("UpdatedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.UpdatedAtUtc = ReadDateTime(val, ref corruptionCount);
            }
            else if (name.Equals("Containers", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Array)
                {
                    hasContainersArray = true;
                    var seenPages = new Dictionary<(InventoryScope Scope, string? RetainerKey, int Page), int>();
                    foreach (var containerEl in val.EnumerateArray())
                    {
                        var parsed = ParseContainer(containerEl, fileVersion, ref corruptionCount);
                        if (parsed is null)
                        {
                            continue;
                        }

                        var dedupKey = (parsed.Scope, parsed.Scope == InventoryScope.Retainer ? parsed.RetainerKey : null, parsed.Page);
                        if (seenPages.TryGetValue(dedupKey, out var existingIndex))
                        {
                            corruptionCount++;
                            var existing = snapshot.Containers[existingIndex];
                            if (parsed.LastScannedAtUtc > existing.LastScannedAtUtc)
                            {
                                totalStacks = totalStacks - existing.Items.Count + parsed.Items.Count;
                                snapshot.Containers[existingIndex] = parsed;
                            }

                            continue;
                        }

                        seenPages[dedupKey] = snapshot.Containers.Count;
                        snapshot.Containers.Add(parsed);
                        totalContainers++;
                        totalStacks += parsed.Items.Count;
                    }
                }
                else if (val.ValueKind != JsonValueKind.Null)
                {
                    corruptionCount++;
                }
            }
            else if (name.Equals("ArmoireScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.ArmoireScannedAtUtc = ReadDateTime(val, ref corruptionCount);
                if (snapshot.ArmoireScannedAtUtc != default) auxScore += 5;
            }
            else if (name.Equals("ArmoireCabinetRowIds", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.ArmoireCabinetRowIds = ReadSortedUniqueUIntList(val, ref corruptionCount);
                auxScore += snapshot.ArmoireCabinetRowIds.Count;
            }
            else if (name.Equals("GlamourDresserScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.GlamourDresserScannedAtUtc = ReadDateTime(val, ref corruptionCount);
                if (snapshot.GlamourDresserScannedAtUtc != default) auxScore += 5;
            }
            else if (name.Equals("GlamourDresserItemIds", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.GlamourDresserItemIds = ReadSortedUniqueUIntList(val, ref corruptionCount);
                auxScore += snapshot.GlamourDresserItemIds.Count;
            }
            else if (name.Equals("RetainerEquippedByKey", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Object)
                {
                    foreach (var eqProp in val.EnumerateObject())
                    {
                        if (string.IsNullOrWhiteSpace(eqProp.Name) || eqProp.Value.ValueKind != JsonValueKind.Object)
                        {
                            corruptionCount++;
                            continue;
                        }

                        var eq = ParseRetainerEquipped(eqProp.Value, ref corruptionCount);
                        snapshot.RetainerEquippedByKey[eqProp.Name] = eq;
                        auxScore += 3 + eq.ItemIds.Count;
                    }
                }
                else if (val.ValueKind != JsonValueKind.Null)
                {
                    corruptionCount++;
                }
            }
            else if (name.Equals("AchievementsScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.AchievementsScannedAtUtc = ReadDateTime(val, ref corruptionCount);
                if (snapshot.AchievementsScannedAtUtc != default) auxScore += 5;
            }
            else if (name.Equals("CompletedAchievementIds", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.CompletedAchievementIds = ReadSortedUniqueUIntList(val, ref corruptionCount);
                auxScore += snapshot.CompletedAchievementIds.Count;
            }
            else if (name.Equals("AchievementRewardBitmapBase64", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var bitmap, ref corruptionCount))
                {
                    snapshot.AchievementRewardBitmapBase64 = bitmap;
                }
            }
            else if (name.Equals("ArmoryScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.ArmoryScannedAtUtc = ReadDateTime(val, ref corruptionCount);
                if (snapshot.ArmoryScannedAtUtc != default) auxScore += 5;
            }
            else if (name.Equals("ArmoryAndEquippedItemIds", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.ArmoryAndEquippedItemIds = ReadSortedUniqueUIntList(val, ref corruptionCount);
                auxScore += snapshot.ArmoryAndEquippedItemIds.Count;
            }
            else if (name.Equals("UnlockedActionsScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.UnlockedActionsScannedAtUtc = ReadDateTime(val, ref corruptionCount);
                if (snapshot.UnlockedActionsScannedAtUtc != default) auxScore += 5;
            }
            else if (name.Equals("UnlockedAchievementItemIds", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.UnlockedAchievementItemIds = ReadSortedUniqueUIntList(val, ref corruptionCount);
                auxScore += snapshot.UnlockedAchievementItemIds.Count;
            }
        }

        // 版本 2 始终写出数组。保留其他可读数据，同时让完整备份优先于残缺记录。
        if (fileVersion >= 2 && !hasContainersArray)
        {
            corruptionCount++;
        }

        return snapshot;
    }

    private static RetainerEquippedSnapshot ParseRetainerEquipped(JsonElement element, ref int corruptionCount)
    {
        var snap = new RetainerEquippedSnapshot();
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name.Equals("RetainerName", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(prop.Value, out var name, ref corruptionCount))
                {
                    snap.RetainerName = name;
                }
            }
            else if (prop.Name.Equals("ScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                snap.ScannedAtUtc = ReadDateTime(prop.Value, ref corruptionCount);
            }
            else if (prop.Name.Equals("ItemIds", StringComparison.OrdinalIgnoreCase))
            {
                snap.ItemIds = ReadSortedUniqueUIntList(prop.Value, ref corruptionCount);
            }
        }

        return snap;
    }

    private static ContainerSnapshot? ParseContainer(JsonElement element, int fileVersion, ref int corruptionCount)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            corruptionCount++;
            return null;
        }

        string? containerKey = null;
        InventoryScope? scope = null;
        int? page = null;
        string? retainerKey = null;
        string? retainerName = null;
        int? retainerOrder = null;
        DateTime lastScanned = default;
        bool? explicitCollectableMetadata = null;
        var items = new List<ItemStackSnapshot>();
        var hasItemsArray = false;
        var sawMissingIsCollectable = false;

        foreach (var prop in element.EnumerateObject())
        {
            var name = prop.Name;
            var val = prop.Value;

            if (name.Equals("ContainerKey", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var key, ref corruptionCount)) containerKey = key;
            }
            else if (name.Equals("Scope", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadScope(val, out var parsedScope)) scope = parsedScope;
                else corruptionCount++;
            }
            else if (name.Equals("Page", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var parsedPage) && parsedPage >= 1) page = parsedPage;
                else corruptionCount++;
            }
            else if (name.Equals("RetainerKey", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var rk, ref corruptionCount)) retainerKey = rk;
            }
            else if (name.Equals("RetainerName", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var rn, ref corruptionCount)) retainerName = rn;
            }
            else if (name.Equals("RetainerOrder", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var parsedOrder)) retainerOrder = parsedOrder;
                else if (val.ValueKind != JsonValueKind.Null) corruptionCount++;
            }
            else if (name.Equals("LastScannedAtUtc", StringComparison.OrdinalIgnoreCase))
            {
                lastScanned = ReadDateTime(val, ref corruptionCount);
            }
            else if (name.Equals("HasCollectableMetadata", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind is JsonValueKind.True or JsonValueKind.False) explicitCollectableMetadata = val.GetBoolean();
                else if (val.ValueKind != JsonValueKind.Null) corruptionCount++;
            }
            else if (name.Equals("Items", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Array)
                {
                    hasItemsArray = true;
                    foreach (var itemEl in val.EnumerateArray())
                    {
                        var stack = ParseItemStack(itemEl, ref corruptionCount, out var hasCollectableProperty);
                        if (stack is not null)
                        {
                            items.Add(stack);
                            if (!hasCollectableProperty)
                            {
                                sawMissingIsCollectable = true;
                            }
                        }
                    }
                }
                else if (val.ValueKind != JsonValueKind.Null)
                {
                    corruptionCount++;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(containerKey)
            || !scope.HasValue
            || !page.HasValue
            || page.Value > InventoryValidityEvaluator.GetExpectedPageCount(scope.Value)
            || (scope.Value == InventoryScope.Retainer && string.IsNullOrWhiteSpace(retainerKey))
            || (fileVersion >= 2 && !hasItemsArray))
        {
            corruptionCount++;
            return null;
        }

        var hasCollectableMetadata = explicitCollectableMetadata
            ?? (items.Count == 0 || (fileVersion >= 2 && !sawMissingIsCollectable));

        return new ContainerSnapshot
        {
            ContainerKey = containerKey,
            Scope = scope.Value,
            Page = page.Value,
            RetainerKey = retainerKey,
            RetainerName = retainerName,
            RetainerOrder = retainerOrder,
            LastScannedAtUtc = lastScanned,
            HasCollectableMetadata = hasCollectableMetadata,
            Items = items,
        };
    }

    private static ItemStackSnapshot? ParseItemStack(JsonElement element, ref int corruptionCount, out bool hasCollectableProperty)
    {
        hasCollectableProperty = false;
        if (element.ValueKind != JsonValueKind.Object)
        {
            corruptionCount++;
            return null;
        }

        uint? itemId = null;
        var itemName = string.Empty;
        int? quantity = null;
        var isHq = false;
        var isCollectable = false;
        var slot = 0;

        foreach (var prop in element.EnumerateObject())
        {
            var name = prop.Name;
            var val = prop.Value;

            if (name.Equals("ItemId", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetUInt32(out var id)) itemId = id;
                else corruptionCount++;
            }
            else if (name.Equals("ItemName", StringComparison.OrdinalIgnoreCase))
            {
                if (TryReadString(val, out var text, ref corruptionCount)) itemName = text;
            }
            else if (name.Equals("Quantity", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var qty) && qty >= 0) quantity = qty;
                else corruptionCount++;
            }
            else if (name.Equals("IsHq", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind is JsonValueKind.True or JsonValueKind.False) isHq = val.GetBoolean();
                else corruptionCount++;
            }
            else if (name.Equals("IsCollectable", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    isCollectable = val.GetBoolean();
                    hasCollectableProperty = true;
                }
                else if (val.ValueKind != JsonValueKind.Null)
                {
                    corruptionCount++;
                }
            }
            else if (name.Equals("Slot", StringComparison.OrdinalIgnoreCase))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var s) && s >= 0) slot = s;
                else corruptionCount++;
            }
        }

        if (!itemId.HasValue || !quantity.HasValue)
        {
            corruptionCount++;
            return null;
        }

        return new ItemStackSnapshot
        {
            ItemId = itemId.Value,
            ItemName = itemName,
            Quantity = quantity.Value,
            IsHq = isHq,
            IsCollectable = isCollectable,
            Slot = slot,
        };
    }

    private static bool TryReadString(JsonElement val, out string text, ref int corruptionCount)
    {
        if (val.ValueKind == JsonValueKind.String)
        {
            text = val.GetString() ?? string.Empty;
            return true;
        }

        if (val.ValueKind != JsonValueKind.Null)
        {
            corruptionCount++;
        }

        text = string.Empty;
        return false;
    }

    private static bool TryReadScope(JsonElement val, out InventoryScope scope)
    {
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var numeric) && Enum.IsDefined((InventoryScope)numeric))
        {
            scope = (InventoryScope)numeric;
            return true;
        }

        if (val.ValueKind == JsonValueKind.String
            && Enum.TryParse<InventoryScope>(val.GetString(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            scope = parsed;
            return true;
        }

        scope = default;
        return false;
    }

    private static DateTime ReadDateTime(JsonElement val, ref int corruptionCount)
    {
        if (val.ValueKind == JsonValueKind.Null)
        {
            return default;
        }

        if (val.ValueKind == JsonValueKind.String)
        {
            var text = val.GetString();
            if (string.IsNullOrWhiteSpace(text))
            {
                return default;
            }

            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                if (parsed == default)
                {
                    return default;
                }

                return parsed.Kind == DateTimeKind.Local
                    ? parsed.ToUniversalTime()
                    : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            }
        }

        corruptionCount++;
        return default;
    }

    private static List<uint> ReadSortedUniqueUIntList(JsonElement val, ref int corruptionCount)
    {
        var result = new List<uint>();
        if (val.ValueKind == JsonValueKind.Null)
        {
            return result;
        }

        if (val.ValueKind != JsonValueKind.Array)
        {
            corruptionCount++;
            return result;
        }

        var seen = new HashSet<uint>();
        foreach (var el in val.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt32(out var id))
            {
                if (id != 0 && seen.Add(id))
                {
                    result.Add(id);
                }
            }
            else
            {
                corruptionCount++;
            }
        }

        result.Sort();
        return result;
    }
}
