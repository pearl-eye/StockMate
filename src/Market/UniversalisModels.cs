using System;
using System.Collections.Generic;
using System.Net;

namespace StockMate.Market;

public enum MarketFetchStatus
{
    Success, RateLimited, TransientError, ClientError, Cancelled,
}

public sealed record MarketFetchResult<T>(
    MarketFetchStatus Status, T? Data = default, HttpStatusCode? StatusCode = null,
    TimeSpan? RetryAfter = null, string? Error = null);

public sealed record MarketAggregatedResult(
    IReadOnlyList<MarketPriceSnapshot> Snapshots, IReadOnlyList<uint> FailedItems);

internal sealed record AggregateResponse(AggregateItem[] Results, uint[]? FailedItems);
internal sealed record AggregateItem(uint ItemId, Quality Nq, Quality Hq, Upload[]? WorldUploadTimes);
internal sealed record Upload(uint WorldId, long Timestamp);
internal sealed record Quality(Scopes? MinListing, Scopes? RecentPurchase, Scopes? AverageSalePrice, Scopes? DailySaleVelocity);
internal sealed record Scopes(Entry? World, Entry? Region);
internal sealed record Entry(decimal? Price, uint? WorldId, decimal? Quantity, long? Timestamp);
internal sealed record ListingResponse(uint ItemId, Listing[] Listings, Dictionary<uint, long>? WorldUploadTimes, int? ListingsCount);
internal sealed record Listing(uint WorldId, bool Hq, long PricePerUnit, int Quantity);
