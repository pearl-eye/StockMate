using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace StockMate.Inventory;

public sealed partial class InventoryCacheStore
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static void WriteJsonFile(string path, InventoryCache cache)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536);
        using var writer = new Utf8JsonWriter(stream, WriterOptions);

        writer.WriteStartObject();
        writer.WriteNumber("Version", InventoryCache.CurrentVersion);
        writer.WritePropertyName("Characters");
        writer.WriteStartObject();

        foreach (var (charKey, snap) in cache.Characters)
        {
            if (string.IsNullOrWhiteSpace(charKey) || snap is null)
            {
                continue;
            }

            writer.WritePropertyName(charKey);
            WriteCharacterSnapshot(writer, charKey, snap);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static void WriteCharacterSnapshot(Utf8JsonWriter writer, string fallbackKey, CharacterInventorySnapshot snap)
    {
        writer.WriteStartObject();
        writer.WriteString("CharacterKey", string.IsNullOrWhiteSpace(snap.CharacterKey) ? fallbackKey : snap.CharacterKey);
        writer.WriteString("CharacterName", snap.CharacterName ?? string.Empty);
        WriteDateTime(writer, "UpdatedAtUtc", snap.UpdatedAtUtc);

        writer.WritePropertyName("Containers");
        writer.WriteStartArray();
        foreach (var container in snap.Containers)
        {
            if (container is null || string.IsNullOrWhiteSpace(container.ContainerKey))
            {
                continue;
            }

            WriteContainerSnapshot(writer, container);
        }

        writer.WriteEndArray();

        WriteDateTime(writer, "ArmoireScannedAtUtc", snap.ArmoireScannedAtUtc);
        WriteUIntList(writer, "ArmoireCabinetRowIds", snap.ArmoireCabinetRowIds);

        WriteDateTime(writer, "GlamourDresserScannedAtUtc", snap.GlamourDresserScannedAtUtc);
        WriteUIntList(writer, "GlamourDresserItemIds", snap.GlamourDresserItemIds);

        writer.WritePropertyName("RetainerEquippedByKey");
        writer.WriteStartObject();
        foreach (var (retKey, equipped) in snap.RetainerEquippedByKey)
        {
            if (string.IsNullOrWhiteSpace(retKey) || equipped is null)
            {
                continue;
            }

            writer.WritePropertyName(retKey);
            writer.WriteStartObject();
            writer.WriteString("RetainerName", equipped.RetainerName ?? string.Empty);
            WriteDateTime(writer, "ScannedAtUtc", equipped.ScannedAtUtc);
            WriteUIntList(writer, "ItemIds", equipped.ItemIds);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();

        WriteDateTime(writer, "AchievementsScannedAtUtc", snap.AchievementsScannedAtUtc);
        WriteUIntList(writer, "CompletedAchievementIds", snap.CompletedAchievementIds);
        writer.WriteString("AchievementRewardBitmapBase64", snap.AchievementRewardBitmapBase64 ?? string.Empty);

        WriteDateTime(writer, "ArmoryScannedAtUtc", snap.ArmoryScannedAtUtc);
        WriteUIntList(writer, "ArmoryAndEquippedItemIds", snap.ArmoryAndEquippedItemIds);

        WriteDateTime(writer, "UnlockedActionsScannedAtUtc", snap.UnlockedActionsScannedAtUtc);
        WriteUIntList(writer, "UnlockedAchievementItemIds", snap.UnlockedAchievementItemIds);

        writer.WriteEndObject();
    }

    private static void WriteContainerSnapshot(Utf8JsonWriter writer, ContainerSnapshot container)
    {
        writer.WriteStartObject();
        writer.WriteString("ContainerKey", container.ContainerKey);
        writer.WriteNumber("Scope", (int)container.Scope);
        writer.WriteNumber("Page", container.Page);
        if (container.RetainerKey is not null)
        {
            writer.WriteString("RetainerKey", container.RetainerKey);
        }
        else
        {
            writer.WriteNull("RetainerKey");
        }

        if (container.RetainerName is not null)
        {
            writer.WriteString("RetainerName", container.RetainerName);
        }
        else
        {
            writer.WriteNull("RetainerName");
        }

        if (container.RetainerOrder.HasValue)
        {
            writer.WriteNumber("RetainerOrder", container.RetainerOrder.Value);
        }
        else
        {
            writer.WriteNull("RetainerOrder");
        }

        WriteDateTime(writer, "LastScannedAtUtc", container.LastScannedAtUtc);
        writer.WriteBoolean("HasCollectableMetadata", container.HasCollectableMetadata);

        writer.WritePropertyName("Items");
        writer.WriteStartArray();
        foreach (var item in container.Items)
        {
            if (item is null)
            {
                continue;
            }

            writer.WriteStartObject();
            writer.WriteNumber("ItemId", item.ItemId);
            writer.WriteString("ItemName", item.ItemName ?? string.Empty);
            writer.WriteNumber("Quantity", item.Quantity);
            writer.WriteBoolean("IsHq", item.IsHq);
            writer.WriteBoolean("IsCollectable", item.IsCollectable);
            writer.WriteNumber("Slot", item.Slot);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteDateTime(Utf8JsonWriter writer, string propertyName, DateTime value)
    {
        if (value == default)
        {
            writer.WriteString(propertyName, "0001-01-01T00:00:00");
            return;
        }

        var utc = value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        writer.WriteString(propertyName, utc.ToString("O", CultureInfo.InvariantCulture));
    }

    private static void WriteUIntList(Utf8JsonWriter writer, string propertyName, List<uint>? values)
    {
        writer.WritePropertyName(propertyName);
        writer.WriteStartArray();
        if (values is not null)
        {
            for (var i = 0; i < values.Count; i++)
            {
                writer.WriteNumberValue(values[i]);
            }
        }

        writer.WriteEndArray();
    }
}
