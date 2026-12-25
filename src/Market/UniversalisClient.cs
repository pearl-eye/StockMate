using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Market;

public sealed class UniversalisClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;
    private readonly TimeProvider clock;

    public UniversalisClient(string baseUrl = "https://universalis.app", string? version = null,
        HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        var config = new MarketConfiguration { ApiBaseUrl = baseUrl };
        config.Normalize();
        this.clock = clock ?? TimeProvider.System;
        this.http = handler == null ? new HttpClient() : new HttpClient(handler);
        this.http.BaseAddress = new Uri(config.ApiBaseUrl + "/api/v2/");
        this.http.Timeout = TimeSpan.FromSeconds(15);
        this.http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"StockMate/{version ?? typeof(UniversalisClient).Assembly.GetName().Version?.ToString() ?? "1.0"}");
    }

    public Task<MarketFetchResult<MarketAggregatedResult>> FetchAggregatedAsync(
        uint? homeWorldId, IReadOnlyList<uint> itemIds, CancellationToken ct)
    {
        var ids = itemIds.Distinct().ToArray();
        if (ids.Length is 0 or > 100 || ids.Contains(0u))
        {
            return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                MarketFetchStatus.ClientError, Error: "每次需要提供 1 至 100 个有效物品编号。"));
        }

        var world = MarketWorldCatalog.Normalize(homeWorldId);
        return this.GetAsync<AggregateResponse, MarketAggregatedResult>(
            $"aggregated/{world?.ToString() ?? "China"}/{string.Join(",", ids)}", response =>
            {
                if (response.Results == null)
                {
                    throw new JsonException();
                }

                var now = this.clock.GetUtcNow();
                var missing = ids.ToHashSet();
                var snapshots = new List<MarketPriceSnapshot>();
                foreach (var item in response.Results)
                {
                    if (item?.Nq == null || item.Hq == null || !missing.Remove(item.ItemId))
                    {
                        continue;
                    }

                    var nq = ConvertQuality(item.Nq, world, item.WorldUploadTimes);
                    var hq = ConvertQuality(item.Hq, world, item.WorldUploadTimes);
                    snapshots.Add(new(item.ItemId, world, nq, hq, now,
                        nq.World?.MinPrice > 0 || nq.Region?.MinPrice > 0 ||
                        hq.World?.MinPrice > 0 || hq.Region?.MinPrice > 0));
                }

                return new(snapshots, missing.Union(response.FailedItems ?? []).ToArray());
            }, ct);
    }

    public Task<MarketFetchResult<MarketItemWorldListingSummary>> FetchItemWorldOffersAsync(
        uint itemId, Func<uint, string>? worldNameResolver, CancellationToken ct)
    {
        return this.GetAsync<ListingResponse, MarketItemWorldListingSummary>(
            $"China/{itemId}?listings=100&entries=20", response =>
            {
                if (response.ItemId != itemId || response.Listings == null)
                {
                    throw new JsonException();
                }

                var offers = new List<MarketWorldOffer>();
                foreach (var group in response.Listings.Where(x => x is { WorldId: > 0, PricePerUnit: > 0 })
                             .GroupBy(x => x.WorldId))
                {
                    var id = group.Key;
                    MarketWorldCatalog.TryGetTraditionalDataCenter(id, out var center);
                    var name = worldNameResolver?.Invoke(id);
                    var nq = group.Where(x => !x.Hq).ToArray();
                    var hq = group.Where(x => x.Hq).ToArray();
                    offers.Add(new(id, string.IsNullOrWhiteSpace(name) ? MarketWorldCatalog.GetFallbackWorldName(id) : name,
                        center, nq.Min(x => (long?)x.PricePerUnit), nq.Sum(x => x.Quantity),
                        hq.Min(x => (long?)x.PricePerUnit), hq.Sum(x => x.Quantity),
                        Timestamp(response.WorldUploadTimes?.GetValueOrDefault(id))));
                }

                var sorted = offers.OrderBy(x => MarketWorldCatalog.Order(x.WorldId))
                    .ThenBy(x => Math.Min(x.MinNqPrice ?? long.MaxValue, x.MinHqPrice ?? long.MaxValue))
                    .ThenBy(x => x.WorldId).ToArray();
                return new(itemId, sorted, this.clock.GetUtcNow(),
                    response.ListingsCount is int count ? count > response.Listings.Length : response.Listings.Length >= 100);
            }, ct);
    }

    public void Dispose() => this.http.Dispose();

    private static DateTimeOffset? Timestamp(long? value) => value is > 0 and <= 253402300799999
        ? DateTimeOffset.FromUnixTimeMilliseconds(value.Value) : null;

    private static MarketQualityScopeData ConvertQuality(Quality quality, uint? home, Upload[]? uploads)
    {
        MarketQualityMetrics? Read(bool local)
        {
            Entry? Select(Scopes? scopes) => local ? scopes?.World : scopes?.Region;
            var listing = Select(quality.MinListing);
            var sale = Select(quality.RecentPurchase);
            var average = Select(quality.AverageSalePrice)?.Price;
            var velocity = Select(quality.DailySaleVelocity)?.Quantity;
            if (listing == null && sale == null && average == null && velocity == null)
            {
                return null;
            }

            var id = local ? home : listing?.WorldId;
            var time = uploads?.FirstOrDefault(x => x?.WorldId == id && id > 0)?.Timestamp;
            return new(listing?.Price is > 0 ? (long)listing.Price : null,
                listing?.Price > 0 ? id : null, average > 0 ? average : null, velocity >= 0 ? velocity : null,
                sale?.Price is > 0 ? (long)sale.Price : null, Timestamp(sale?.Timestamp), Timestamp(time));
        }

        return new(home.HasValue ? Read(true) : null, Read(false));
    }

    private async Task<MarketFetchResult<T>> GetAsync<TResponse, T>(
        string path, Func<TResponse, T> convert, CancellationToken ct) where TResponse : class
    {
        try
        {
            using var response = await this.http.GetAsync(path, ct).ConfigureAwait(false);
            var code = response.StatusCode;
            if (code == HttpStatusCode.TooManyRequests)
            {
                var header = response.Headers.RetryAfter;
                var delay = header?.Delta ?? (header?.Date - this.clock.GetUtcNow()) ?? TimeSpan.FromSeconds(60);
                return new(MarketFetchStatus.RateLimited, StatusCode: code,
                    RetryAfter: delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Error: "市场查询受到频率限制。");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new((int)code >= 500 || code == HttpStatusCode.RequestTimeout
                    ? MarketFetchStatus.TransientError : MarketFetchStatus.ClientError,
                    StatusCode: code, Error: $"市场查询失败，HTTP {(int)code}");
            }

            var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var value = JsonSerializer.Deserialize<TResponse>(body, Json) ?? throw new JsonException();
            return new(MarketFetchStatus.Success, convert(value), code);
        }
        catch (OperationCanceledException)
        {
            return ct.IsCancellationRequested ? new(MarketFetchStatus.Cancelled)
                : new(MarketFetchStatus.TransientError, Error: "市场查询超时。");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OverflowException)
        {
            return new(MarketFetchStatus.TransientError, Error: $"市场查询失败，{ex.Message}");
        }
    }
}
