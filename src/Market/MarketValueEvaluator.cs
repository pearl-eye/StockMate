using System;
using StockMate.Rules;

namespace StockMate.Market;

public sealed record MarketValueInput(
    RuleVerdict BaseVerdict, double? BaseDifficultyScore, bool IsProtected, bool IsManualOverride,
    bool IsSpecialWeapon, bool IsMarketable, bool IsHq, int Quantity, uint NpcSellUnitPrice,
    uint? NpcBuyUnitPrice, bool NpcBuyHasGate, MarketPriceSnapshot? Snapshot,
    MarketConfiguration Config, DateTimeOffset NowUtc);

public sealed record MarketValueAssessment(
    long? WorldMinUnitPrice, long? RegionMinUnitPrice, uint? RegionMinWorldId, long? PrimaryMinUnitPrice,
    decimal? AverageSalePrice, decimal? DailySaleVelocity, DateTimeOffset? UploadedAtUtc,
    DateTimeOffset? FetchedAtUtc, bool IsPriceStale, bool HasMarketData, bool HasNoListings,
    long? EstimatedMarketTotal, long? SellReferenceUnitPrice, long? SellReferenceTotal,
    long? MarketOverNpcDiff, long? RebuyUnitPrice, long? RebuyTotalCost,
    bool IsPromotedByHighMarketPrice, RuleVerdict EffectiveVerdict,
    bool IsCheapMarketAlternative, bool IsDisposalHighValueWarning, bool UsedFallback);

public static class MarketValueEvaluator
{
    public static MarketValueAssessment Evaluate(MarketValueInput input)
    {
        var config = input.Config;
        var snapshot = input.IsMarketable ? input.Snapshot : null;
        var region = snapshot?.GetRegionMetrics(input.IsHq);
        var worldPrice = Positive(snapshot?.GetWorldMetrics(input.IsHq)?.MinPrice);
        var regionPrice = Positive(region?.MinPrice);
        var fallback = false;
        var metrics = snapshot?.GetMetrics(input.IsHq, config.PrimaryScope, out fallback);
        var primary = Positive(metrics?.MinPrice);
        var stale = snapshot?.IsExpired(input.NowUtc, config) == true;
        var quantity = Math.Max(0, input.Quantity);
        var total = Total(primary, quantity);
        var sell = worldPrice ?? regionPrice;
        var sellTotal = Total(sell, quantity);
        var diff = sellTotal - (long)input.NpcSellUnitPrice * quantity;
        var rebuy = primary;
        if (!input.IsHq && !input.NpcBuyHasGate && input.NpcBuyUnitPrice is > 0 and var npc)
        {
            rebuy = Math.Min(primary ?? long.MaxValue, npc);
        }

        var promote = config.Enabled && config.EnableHighMarketPromote
            && !input.IsProtected && !input.IsManualOverride && input.BaseVerdict == RuleVerdict.LowDifficulty
            && primary > 0 && (primary >= config.HighMarketPromoteMinUnitPrice || total >= config.HighMarketPromoteMinTotalValue);
        var effectiveVerdict = promote ? RuleVerdict.HighDifficulty : input.BaseVerdict;
        var cheap = config.Enabled && config.EnableCheapMarketBadge && !input.IsProtected && !input.IsSpecialWeapon
            && !promote && input.BaseVerdict is RuleVerdict.HighDifficulty or RuleVerdict.PriorityKeep
            && !stale && primary > 0 && primary <= config.CheapMarketMaxUnitPrice;
        var warning = config.Enabled && config.EnableDisposalHighValueWarning && sell > 0
            && sell >= config.DisposalWarningMinUnitPrice && diff >= config.DisposalWarningMinProfitDiff;

        return new(worldPrice, regionPrice, regionPrice.HasValue ? region?.MinPriceWorldId : null, primary,
            metrics?.AverageSalePrice, metrics?.DailySaleVelocity, metrics?.UploadedAtUtc, snapshot?.FetchedAtUtc,
            stale, snapshot != null, snapshot != null && primary == null, total, sell, sellTotal, diff,
            rebuy, Total(rebuy, quantity), promote, effectiveVerdict, cheap, warning, fallback);
    }

    private static long? Positive(long? value) => value > 0 ? value : null;

    private static long? Total(long? price, int quantity) =>
        quantity > 0 && price > long.MaxValue / quantity ? long.MaxValue : price * quantity;
}
