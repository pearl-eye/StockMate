using System;
using System.Collections.Generic;

namespace StockMate.Market;

public sealed record MarketQualityMetrics(
    long? MinPrice, uint? MinPriceWorldId, decimal? AverageSalePrice, decimal? DailySaleVelocity,
    long? LastSalePrice, DateTimeOffset? LastSaleAtUtc, DateTimeOffset? UploadedAtUtc);

public sealed record MarketQualityScopeData(MarketQualityMetrics? World, MarketQualityMetrics? Region);

public sealed record MarketPriceSnapshot(
    uint ItemId, uint? QueriedWorldId, MarketQualityScopeData Nq, MarketQualityScopeData Hq,
    DateTimeOffset FetchedAtUtc, bool HasAnyListing)
{
    public MarketQualityMetrics? GetWorldMetrics(bool isHq) => (isHq ? this.Hq : this.Nq).World;

    public MarketQualityMetrics? GetRegionMetrics(bool isHq) => (isHq ? this.Hq : this.Nq).Region;

    public MarketQualityMetrics? GetMetrics(bool isHq, MarketPrimaryScope primaryScope, out bool usedFallback)
    {
        var data = isHq ? this.Hq : this.Nq;
        var home = primaryScope == MarketPrimaryScope.HomeWorld;
        var preferred = home ? data.World : data.Region;
        var other = home ? data.Region : data.World;
        usedFallback = preferred?.MinPrice is not > 0 && other?.MinPrice > 0;
        return usedFallback ? other : preferred ?? other;
    }

    public bool IsExpired(DateTimeOffset nowUtc, MarketConfiguration config) =>
        nowUtc - this.FetchedAtUtc >= (this.HasAnyListing
            ? TimeSpan.FromHours(config.CacheTtlHours)
            : TimeSpan.FromMinutes(config.EmptyListingCacheMinutes));
}

public sealed record MarketWorldOffer(
    uint WorldId, string WorldName, string DataCenterName, long? MinNqPrice, int NqListingCount,
    long? MinHqPrice, int HqListingCount, DateTimeOffset? LastUploadUtc);

public sealed record MarketItemWorldListingSummary(
    uint ItemId, IReadOnlyList<MarketWorldOffer> Offers, DateTimeOffset FetchedAtUtc, bool IsTruncated);
