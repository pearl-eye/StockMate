using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace StockMate.Ipc;

public static class StockMateIpcJson
{
    public const int CurrentApiVersion = 1;
    public const int IpcEmptyBagSlotReserve = 2;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json) =>
        string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}

public sealed record IpcRetainerItemEntry(string Name, int Nq, int Hq);

public sealed record IpcQueryItemEntry(
    uint ItemId,
    int BagNq,
    int BagHq,
    int Armory,
    int SaddleBagNq,
    int SaddleBagHq,
    int RetainerNq,
    int RetainerHq,
    bool RetainerEquipped,
    IReadOnlyList<IpcRetainerItemEntry> Retainers,
    bool GlamourOrArmoire);

public sealed record IpcQueryItemsResponse(
    bool CharacterReady,
    bool HasFreshRetainerScan,
    IReadOnlyList<IpcQueryItemEntry> Items);

public sealed record IpcMarketPriceEntry(
    uint ItemId,
    long MinNq,
    long MinHq,
    long WorldMinNq,
    long WorldMinHq,
    string UpdatedUtc);

public sealed record IpcQueryMarketPricesResponse(
    bool MarketEnabled,
    bool Refreshing,
    IReadOnlyList<IpcMarketPriceEntry> Items);

public sealed class IpcWithdrawItemRequest
{
    public uint ItemId { get; set; }

    public int Quantity { get; set; }

    public bool RequireHq { get; set; }

    public bool IncludeSaddleBag { get; set; } = true;
}

public sealed class IpcWithdrawStartRequest
{
    public string? Label { get; set; }

    public List<IpcWithdrawItemRequest>? Requests { get; set; }
}

public sealed record IpcActionStartResponse(bool Started, string Message);

internal sealed record IpcLocalInventoryStart(bool Started, string RequestId, string Status, string Message);

internal sealed record IpcLocalInventoryScope(string Status, int PagesRead, int TotalPages, string Message);

internal sealed record IpcLocalInventoryStatus(
    string RequestId,
    string Status,
    bool IsRunning,
    string Step,
    string Message,
    IpcLocalInventoryScope PlayerBag,
    IpcLocalInventoryScope SaddleBag,
    IpcLocalInventoryScope PremiumSaddleBag)
{
    internal static IpcLocalInventoryStatus Empty(string id, string status, string message) =>
        new(id, status, false, string.Empty, message,
            new("NotRead", 0, 4, ""), new("NotRead", 0, 2, ""), new("NotRead", 0, 2, ""));
}

public sealed record IpcWithdrawStatusResponse(
    string Status,
    bool IsRunning,
    int CompletedMoves,
    int TotalMoves,
    string Step,
    string Summary,
    IReadOnlyList<string> Skipped);
