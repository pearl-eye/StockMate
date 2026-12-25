using System;

namespace StockMate.Market;

public enum MarketPrimaryScope
{
    RegionChina = 0,
    HomeWorld = 1,
}

public sealed class MarketConfiguration
{
    private const string DefaultUrl = "https://universalis.app";

    public bool Enabled { get; set; } = false;
    public MarketPrimaryScope PrimaryScope { get; set; } = MarketPrimaryScope.RegionChina;
    public bool ShowMarketPriceColumn { get; set; } = true;
    public bool AutoFetchVisibleItems { get; set; } = true;
    public int CacheTtlHours { get; set; } = 6;
    public int EmptyListingCacheMinutes { get; set; } = 60;
    public bool EnableHighMarketPromote { get; set; } = true;
    public long HighMarketPromoteMinUnitPrice { get; set; } = 2000;
    public long HighMarketPromoteMinTotalValue { get; set; } = 20000;
    public bool EnableCheapMarketBadge { get; set; } = true;
    public long CheapMarketMaxUnitPrice { get; set; } = 300;
    public bool EnableDisposalHighValueWarning { get; set; } = true;
    public long DisposalWarningMinUnitPrice { get; set; } = 1000;
    public long DisposalWarningMinProfitDiff { get; set; } = 10000;
    public string ApiBaseUrl { get; set; } = DefaultUrl;
    public MarketConfiguration Clone() => (MarketConfiguration)this.MemberwiseClone();

    public void Normalize()
    {
        if (!Enum.IsDefined(this.PrimaryScope))
        {
            this.PrimaryScope = MarketPrimaryScope.RegionChina;
        }

        this.CacheTtlHours = Math.Clamp(this.CacheTtlHours, 1, 72);
        this.EmptyListingCacheMinutes = Math.Clamp(this.EmptyListingCacheMinutes, 10, 720);
        this.HighMarketPromoteMinUnitPrice = Math.Max(0, this.HighMarketPromoteMinUnitPrice);
        this.HighMarketPromoteMinTotalValue = Math.Max(0, this.HighMarketPromoteMinTotalValue);
        this.CheapMarketMaxUnitPrice = Math.Max(0, this.CheapMarketMaxUnitPrice);
        this.DisposalWarningMinUnitPrice = Math.Max(0, this.DisposalWarningMinUnitPrice);
        this.DisposalWarningMinProfitDiff = Math.Max(0, this.DisposalWarningMinProfitDiff);
        this.ApiBaseUrl = Uri.TryCreate(this.ApiBaseUrl?.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp))
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri.AbsoluteUri.TrimEnd('/')
            : DefaultUrl;
    }
}
