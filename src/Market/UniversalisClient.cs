using System;
using System.Collections.Generic;
using System.IO;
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
        this.http.Timeout = Timeout.InfiniteTimeSpan;
        this.http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"StockMate/{version ?? typeof(UniversalisClient).Assembly.GetName().Version?.ToString() ?? "1.0"}");
    }

    public Task<MarketFetchResult<MarketAggregatedResult>> FetchAggregatedAsync(
        uint? homeWorldId, IReadOnlyList<uint> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0)
        {
            return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                MarketFetchStatus.ClientError, Error: "无法查询所选物品的市价，请刷新库存后重试。"));
        }

        var unique = new List<uint>(Math.Min(itemIds.Count, 100));
        var seen = new HashSet<uint>(Math.Min(itemIds.Count, 100));
        for (var i = 0; i < itemIds.Count; i++)
        {
            var id = itemIds[i];
            if (id == 0)
            {
                return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                    MarketFetchStatus.ClientError, Error: "无法查询所选物品的市价，请刷新库存后重试。"));
            }

            if (seen.Add(id))
            {
                if (unique.Count >= 100)
                {
                    return Task.FromResult(new MarketFetchResult<MarketAggregatedResult>(
                        MarketFetchStatus.ClientError, Error: "无法查询所选物品的市价，请刷新库存后重试。"));
                }

                unique.Add(id);
            }
        }

        var world = MarketWorldCatalog.Normalize(homeWorldId);
        return this.GetAsync<AggregateResponse, MarketAggregatedResult>(
            $"aggregated/{world?.ToString() ?? "China"}/{string.Join(",", unique)}", response =>
            {
                if (response.Results == null)
                {
                    throw new JsonException();
                }

                var now = this.clock.GetUtcNow();
                var snapshots = new List<MarketPriceSnapshot>(response.Results.Length);
                for (var i = 0; i < response.Results.Length; i++)
                {
                    var item = response.Results[i];
                    if (item?.Nq == null || item.Hq == null || !seen.Remove(item.ItemId))
                    {
                        continue;
                    }

                    var nq = ConvertQuality(item.Nq, world, item.WorldUploadTimes);
                    var hq = ConvertQuality(item.Hq, world, item.WorldUploadTimes);
                    snapshots.Add(new(item.ItemId, world, nq, hq, now,
                        nq.World?.MinPrice > 0 || nq.Region?.MinPrice > 0 ||
                        hq.World?.MinPrice > 0 || hq.Region?.MinPrice > 0));
                }

                uint[] failed;
                if (seen.Count == 0 && (response.FailedItems is null || response.FailedItems.Length == 0))
                {
                    failed = [];
                }
                else
                {
                    if (response.FailedItems != null)
                    {
                        for (var i = 0; i < response.FailedItems.Length; i++)
                        {
                            seen.Add(response.FailedItems[i]);
                        }
                    }

                    failed = new uint[seen.Count];
                    seen.CopyTo(failed);
                }

                return new(snapshots, failed);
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
                foreach (var group in response.Listings.Where(x => x is { WorldId: > 0, PricePerUnit: > 0, Quantity: > 0 })
                             .GroupBy(x => x.WorldId))
                {
                    var id = group.Key;
                    MarketWorldCatalog.TryGetTraditionalDataCenter(id, out var center);
                    var name = worldNameResolver?.Invoke(id);
                    long? minNq = null;
                    long nqQty = 0;
                    long? minHq = null;
                    long hqQty = 0;
                    foreach (var listing in group)
                    {
                        if (listing.Hq)
                        {
                            hqQty = Math.Min(int.MaxValue, hqQty + listing.Quantity);
                            if (!minHq.HasValue || listing.PricePerUnit < minHq.Value)
                            {
                                minHq = listing.PricePerUnit;
                            }
                        }
                        else
                        {
                            nqQty = Math.Min(int.MaxValue, nqQty + listing.Quantity);
                            if (!minNq.HasValue || listing.PricePerUnit < minNq.Value)
                            {
                                minNq = listing.PricePerUnit;
                            }
                        }
                    }

                    offers.Add(new(id, string.IsNullOrWhiteSpace(name) ? MarketWorldCatalog.GetFallbackWorldName(id) : name,
                        center, minNq, (int)nqQty, minHq, (int)hqQty,
                        Timestamp(response.WorldUploadTimes?.GetValueOrDefault(id))));
                }

                offers.Sort(static (a, b) =>
                {
                    var cmp = MarketWorldCatalog.Order(a.WorldId).CompareTo(MarketWorldCatalog.Order(b.WorldId));
                    if (cmp != 0)
                    {
                        return cmp;
                    }

                    var aMin = Math.Min(a.MinNqPrice ?? long.MaxValue, a.MinHqPrice ?? long.MaxValue);
                    var bMin = Math.Min(b.MinNqPrice ?? long.MaxValue, b.MinHqPrice ?? long.MaxValue);
                    cmp = aMin.CompareTo(bMin);
                    return cmp != 0 ? cmp : a.WorldId.CompareTo(b.WorldId);
                });

                return new(itemId, offers, this.clock.GetUtcNow(),
                    response.ListingsCount is int count ? count > response.Listings.Length : response.Listings.Length >= 100);
            }, ct);
    }

    public void Dispose() => this.http.Dispose();

    private static DateTimeOffset? Timestamp(long? value) => value is > 0 and <= 253402300799999
        ? DateTimeOffset.FromUnixTimeMilliseconds(value.Value) : null;

    private static long? FindUploadTime(Upload[]? uploads, uint? worldId)
    {
        if (uploads is null || worldId is not > 0)
        {
            return null;
        }

        var target = worldId.Value;

        for (var i = 0; i < uploads.Length; i++)
        {
            var entry = uploads[i];
            if (entry != null && entry.WorldId == target)
            {
                return entry.Timestamp;
            }
        }

        return null;
    }

    private static MarketQualityScopeData ConvertQuality(Quality quality, uint? home, Upload[]? uploads)
    {
        static MarketQualityMetrics? Read(Quality q, bool local, uint? homeWorld, Upload[]? uploadTimes)
        {
            var listing = local ? q.MinListing?.World : q.MinListing?.Region;
            var sale = local ? q.RecentPurchase?.World : q.RecentPurchase?.Region;
            var average = (local ? q.AverageSalePrice?.World : q.AverageSalePrice?.Region)?.Price;
            var velocity = (local ? q.DailySaleVelocity?.World : q.DailySaleVelocity?.Region)?.Quantity;
            if (listing == null && sale == null && average == null && velocity == null)
            {
                return null;
            }

            var id = local ? homeWorld : listing?.WorldId;
            var time = FindUploadTime(uploadTimes, id);
            return new(listing?.Price is > 0 ? (long)listing.Price : null,
                listing?.Price > 0 ? id : null, average > 0 ? average : null, velocity >= 0 ? velocity : null,
                sale?.Price is > 0 ? (long)sale.Price : null, Timestamp(sale?.Timestamp), Timestamp(time));
        }

        return new(home.HasValue ? Read(quality, true, home, uploads) : null, Read(quality, false, home, uploads));
    }

    private async Task<MarketFetchResult<T>> GetAsync<TResponse, T>(
        string path, Func<TResponse, T> convert, CancellationToken ct) where TResponse : class
    {
        try
        {
            // ResponseHeadersRead 在收到响应头后就返回，超时应覆盖正文读取。
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15), this.clock);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            using var response = await this.http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, request.Token).ConfigureAwait(false);
            var code = response.StatusCode;
            if (code == HttpStatusCode.TooManyRequests)
            {
                var header = response.Headers.RetryAfter;
                var delay = header?.Delta ?? (header?.Date - this.clock.GetUtcNow()) ?? TimeSpan.FromSeconds(60);
                return new(MarketFetchStatus.RateLimited, StatusCode: code,
                    RetryAfter: delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Error: "市价查询过于频繁，请稍后重试。");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new((int)code >= 500 || code == HttpStatusCode.RequestTimeout
                    ? MarketFetchStatus.TransientError : MarketFetchStatus.ClientError,
                    StatusCode: code, Error: "暂时无法获取市价，请稍后重试。");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(request.Token).ConfigureAwait(false);
            var value = await JsonSerializer.DeserializeAsync<TResponse>(stream, Json, request.Token).ConfigureAwait(false)
                ?? throw new JsonException();
            return new(MarketFetchStatus.Success, convert(value), code);
        }
        catch (OperationCanceledException)
        {
            return ct.IsCancellationRequested ? new(MarketFetchStatus.Cancelled)
                : new(MarketFetchStatus.TransientError, Error: "市价查询超时，请稍后重试。");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OverflowException or ObjectDisposedException)
        {
            return new(MarketFetchStatus.TransientError, Error: "暂时无法获取市价，请稍后重试。");
        }
    }
}
