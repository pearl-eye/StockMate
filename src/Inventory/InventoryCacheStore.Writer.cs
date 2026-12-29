using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace StockMate.Inventory;

public sealed partial class InventoryCacheStore
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static void WriteJsonFile(string path, InventoryCache cache, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536);
        using var writer = new Utf8JsonWriter(stream, WriterOptions);

        writer.WriteStartObject();
        writer.WriteNumber("Version"u8, InventoryCache.CurrentVersion);
        writer.WritePropertyName("Characters"u8);
        writer.WriteStartObject();

        foreach (var (charKey, snap) in cache.Characters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(charKey) || snap is null)
            {
                continue;
            }

            writer.WritePropertyName(charKey);
            WriteCharacterSnapshot(writer, charKey, snap, cancellationToken);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        cancellationToken.ThrowIfCancellationRequested();
        stream.Flush(flushToDisk: true);
    }

    private static void WriteCharacterSnapshot(
        Utf8JsonWriter writer,
        string fallbackKey,
        CharacterInventorySnapshot snap,
        CancellationToken cancellationToken)
    {
        writer.WriteStartObject();
        writer.WriteString("CharacterKey"u8, string.IsNullOrWhiteSpace(snap.CharacterKey) ? fallbackKey : snap.CharacterKey);
        writer.WriteString("CharacterName"u8, snap.CharacterName ?? string.Empty);
        WriteDateTime(writer, "UpdatedAtUtc"u8, snap.UpdatedAtUtc);

        writer.WritePropertyName("Containers"u8);
        writer.WriteStartArray();
        var containers = snap.Containers;
        for (var i = 0; i < containers.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var container = containers[i];
            if (container is null || string.IsNullOrWhiteSpace(container.ContainerKey))
            {
                continue;
            }

            WriteContainerSnapshot(writer, container);
        }

        writer.WriteEndArray();

        WriteDateTime(writer, "ArmoireScannedAtUtc"u8, snap.ArmoireScannedAtUtc);
        WriteUIntList(writer, "ArmoireCabinetRowIds"u8, snap.ArmoireCabinetRowIds);

        WriteDateTime(writer, "GlamourDresserScannedAtUtc"u8, snap.GlamourDresserScannedAtUtc);
        WriteUIntList(writer, "GlamourDresserItemIds"u8, snap.GlamourDresserItemIds);

        writer.WritePropertyName("RetainerEquippedByKey"u8);
        writer.WriteStartObject();
        foreach (var (retKey, equipped) in snap.RetainerEquippedByKey)
        {
            if (string.IsNullOrWhiteSpace(retKey) || equipped is null)
            {
                continue;
            }

            writer.WritePropertyName(retKey);
            writer.WriteStartObject();
            writer.WriteString("RetainerName"u8, equipped.RetainerName ?? string.Empty);
            WriteDateTime(writer, "ScannedAtUtc"u8, equipped.ScannedAtUtc);
            WriteUIntList(writer, "ItemIds"u8, equipped.ItemIds);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();

        WriteDateTime(writer, "AchievementsScannedAtUtc"u8, snap.AchievementsScannedAtUtc);
        WriteUIntList(writer, "CompletedAchievementIds"u8, snap.CompletedAchievementIds);
        writer.WriteString("AchievementRewardBitmapBase64"u8, snap.AchievementRewardBitmapBase64 ?? string.Empty);

        WriteDateTime(writer, "ArmoryScannedAtUtc"u8, snap.ArmoryScannedAtUtc);
        WriteUIntList(writer, "ArmoryAndEquippedItemIds"u8, snap.ArmoryAndEquippedItemIds);

        WriteDateTime(writer, "UnlockedActionsScannedAtUtc"u8, snap.UnlockedActionsScannedAtUtc);
        WriteUIntList(writer, "UnlockedAchievementItemIds"u8, snap.UnlockedAchievementItemIds);

        writer.WriteEndObject();
    }

    private static void WriteContainerSnapshot(Utf8JsonWriter writer, ContainerSnapshot container)
    {
        writer.WriteStartObject();
        writer.WriteString("ContainerKey"u8, container.ContainerKey);
        writer.WriteNumber("Scope"u8, (int)container.Scope);
        writer.WriteNumber("Page"u8, container.Page);
        if (container.RetainerKey is not null)
        {
            writer.WriteString("RetainerKey"u8, container.RetainerKey);
        }
        else
        {
            writer.WriteNull("RetainerKey"u8);
        }

        if (container.RetainerName is not null)
        {
            writer.WriteString("RetainerName"u8, container.RetainerName);
        }
        else
        {
            writer.WriteNull("RetainerName"u8);
        }

        if (container.RetainerOrder.HasValue)
        {
            writer.WriteNumber("RetainerOrder"u8, container.RetainerOrder.Value);
        }
        else
        {
            writer.WriteNull("RetainerOrder"u8);
        }

        WriteDateTime(writer, "LastScannedAtUtc"u8, container.LastScannedAtUtc);
        writer.WriteBoolean("HasCollectableMetadata"u8, container.HasCollectableMetadata);

        writer.WritePropertyName("Items"u8);
        writer.WriteStartArray();
        var items = container.Items;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item is null)
            {
                continue;
            }

            writer.WriteStartObject();
            writer.WriteNumber("ItemId"u8, item.ItemId);
            writer.WriteString("ItemName"u8, item.ItemName ?? string.Empty);
            writer.WriteNumber("Quantity"u8, item.Quantity);
            writer.WriteBoolean("IsHq"u8, item.IsHq);
            writer.WriteBoolean("IsCollectable"u8, item.IsCollectable);
            writer.WriteNumber("Slot"u8, item.Slot);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteDateTime(Utf8JsonWriter writer, ReadOnlySpan<byte> propertyName, DateTime value)
    {
        if (value == default)
        {
            writer.WriteString(propertyName, "0001-01-01T00:00:00"u8);
            return;
        }

        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
        writer.WriteString(propertyName, utc);
    }

    private static void WriteUIntList(Utf8JsonWriter writer, ReadOnlySpan<byte> propertyName, List<uint>? values)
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
