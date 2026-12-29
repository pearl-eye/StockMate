using System;
using System.Collections.Generic;
using StockMate.Market;
using StockMate.Rules;
using StockMate.Windows;

namespace StockMate.Presentation;

/// <summary>
/// 纯 C# 库存页市价增量同步器：
/// 当库存快照、规则、白名单与知识库未变化时，仅重算受市价变动影响的物品行，避免整页重建与多余排序。
/// </summary>
internal static class InventoryMarketRefresher
{
    public static (int Revision, int Settings, uint World) BuildSignature(
        MarketConfiguration config,
        int cacheRevision,
        uint homeWorldId)
    {
        var world = config.Enabled ? homeWorldId : 0u;
        var settings = HashCode.Combine(
            HashCode.Combine(config.Enabled, config.PrimaryScope, config.CacheTtlHours, config.EmptyListingCacheMinutes),
            HashCode.Combine(config.EnableHighMarketPromote, config.HighMarketPromoteMinUnitPrice, config.HighMarketPromoteMinTotalValue),
            HashCode.Combine(config.EnableCheapMarketBadge, config.CheapMarketMaxUnitPrice),
            HashCode.Combine(config.EnableDisposalHighValueWarning, config.DisposalWarningMinUnitPrice, config.DisposalWarningMinProfitDiff));
        return (config.Enabled ? cacheRevision : 0, settings, world);
    }

    public static void ApplyInitialMarket(
        IReadOnlyList<InventoryRowViewModel> rows,
        InventoryPageModel model,
        MarketPriceService market,
        MarketConfiguration config,
        uint world,
        (int Revision, int Settings, uint World) signature,
        DateTimeOffset now)
    {
        model.MarketSignature = signature;
        model.MarketExpiresAt = DateTimeOffset.MaxValue;
        ResetFiltersIfDisabled(model, config);

        var minExpiry = DateTimeOffset.MaxValue;
        for (var i = 0; i < rows.Count; i++)
        {
            EvaluateRow(rows[i], market, config, world, now, ref minExpiry);
        }

        model.MarketExpiresAt = minExpiry;
    }

    public static bool RefreshExistingRows(
        InventoryPageModel model,
        MarketPriceService market,
        MarketConfiguration config,
        uint world,
        (int Revision, int Settings, uint World) nextSignature,
        DateTimeOffset now)
    {
        var prev = model.MarketSignature;
        if (prev == nextSignature && now < model.MarketExpiresAt)
        {
            return false;
        }

        ResetFiltersIfDisabled(model, config);

        uint[] changedIds = [];
        var canUseDelta = config.Enabled
            && prev.Settings == nextSignature.Settings
            && prev.World == nextSignature.World
            && now < model.MarketExpiresAt
            && market.TryGetChangedItemIdsSince(prev.Revision, out changedIds);

        if (canUseDelta)
        {
            var minExpiry = model.MarketExpiresAt;
            var anyRowChanged = false;
            var anyVerdictChanged = false;
            var anyMarketFieldChanged = false;
            var anySelectedChanged = false;

            for (var i = 0; i < changedIds.Length; i++)
            {
                if (!model.TryGetRowsByItemId(changedIds[i], out var matchedRows))
                {
                    continue;
                }

                for (var r = 0; r < matchedRows.Count; r++)
                {
                    var row = matchedRows[r];
                    var outcome = EvaluateRowAndTrackDelta(model, row, market, config, world, now, ref minExpiry);
                    if (outcome.AnyChanged)
                    {
                        anyRowChanged = true;
                        anyVerdictChanged |= outcome.VerdictChanged;
                        anyMarketFieldChanged |= outcome.MarketFieldChanged;
                        if (model.IsSelected(row.SelectionKey))
                        {
                            anySelectedChanged = true;
                        }
                    }
                }
            }

            model.MarketSignature = nextSignature;
            model.MarketExpiresAt = minExpiry;
            if (anyRowChanged)
            {
                model.NotifyMarketRowsUpdated(anyVerdictChanged, anyMarketFieldChanged, anySelectedChanged);
            }

            return anyRowChanged;
        }

        var fullMinExpiry = DateTimeOffset.MaxValue;
        var fullChanged = false;
        var fullVerdictChanged = false;
        var fullMarketFieldChanged = false;
        var fullSelectedChanged = false;
        var allRows = model.AllRows;
        for (var i = 0; i < allRows.Count; i++)
        {
            var row = allRows[i];
            var outcome = EvaluateRowAndTrackDelta(model, row, market, config, world, now, ref fullMinExpiry);
            if (outcome.AnyChanged)
            {
                fullChanged = true;
                fullVerdictChanged |= outcome.VerdictChanged;
                fullMarketFieldChanged |= outcome.MarketFieldChanged;
                if (model.IsSelected(row.SelectionKey))
                {
                    fullSelectedChanged = true;
                }
            }
        }

        model.MarketSignature = nextSignature;
        model.MarketExpiresAt = fullMinExpiry;
        if (fullChanged)
        {
            model.NotifyMarketRowsUpdated(fullVerdictChanged, fullMarketFieldChanged, fullSelectedChanged);
        }

        return fullChanged;
    }

    private readonly record struct RowUpdateOutcome(bool AnyChanged, bool VerdictChanged, bool MarketFieldChanged);

    private static void ResetFiltersIfDisabled(InventoryPageModel model, MarketConfiguration config)
    {
        if (!config.Enabled)
        {
            model.MarketFilter = MarketRowFilter.All;
            if (model.SortField >= InventorySortField.MarketUnitPrice)
            {
                model.SelectSortField(InventorySortField.RetainerOrPageOrder);
            }
        }
    }

    private static RowUpdateOutcome EvaluateRowAndTrackDelta(
        InventoryPageModel model,
        InventoryRowViewModel row,
        MarketPriceService market,
        MarketConfiguration config,
        uint world,
        DateTimeOffset now,
        ref DateTimeOffset minExpiry)
    {
        var oldMarket = row.Market;
        var oldVerdict = row.Verdict.Verdict;
        var oldPromoted = row.IsPromotedByHighMarketPrice;
        var oldCheap = row.IsCheapMarketAlternative;
        var oldLabel = row.CompactVerdictLabel;

        EvaluateRow(row, market, config, world, now, ref minExpiry);

        var newMarket = row.Market;
        var newVerdict = row.Verdict.Verdict;
        var newPromoted = row.IsPromotedByHighMarketPrice;
        var newCheap = row.IsCheapMarketAlternative;

        var verdictChanged = oldVerdict != newVerdict || !string.Equals(oldLabel, row.CompactVerdictLabel, StringComparison.Ordinal);
        var marketFieldChanged = !Equals(oldMarket, newMarket);
        if (!verdictChanged && !marketFieldChanged)
        {
            return default;
        }

        if (oldVerdict != newVerdict || oldPromoted != newPromoted || oldCheap != newCheap)
        {
            model.ApplyRowMarketCountDelta(row.IsMaterialInScope, oldVerdict, newVerdict, oldPromoted, newPromoted, oldCheap, newCheap);
        }

        return new RowUpdateOutcome(true, oldVerdict != newVerdict, marketFieldChanged);
    }

    private static void EvaluateRow(
        InventoryRowViewModel row,
        MarketPriceService market,
        MarketConfiguration config,
        uint world,
        DateTimeOffset now,
        ref DateTimeOffset minExpiry)
    {
        row.EnsureBaseVerdictCaptured();
        var baseVerdict = row.BaseVerdict;

        MarketPriceSnapshot? price = null;
        if (config.Enabled && row.IsMarketable && market.TryGetPrice(row.ItemId, world, out price)
            && price != null && !price.IsExpired(now, config))
        {
            var expiry = price.FetchedAtUtc + (price.HasAnyListing
                ? TimeSpan.FromHours(config.CacheTtlHours)
                : TimeSpan.FromMinutes(config.EmptyListingCacheMinutes));
            if (expiry < minExpiry)
            {
                minExpiry = expiry;
            }
        }

        var assessment = MarketValueEvaluator.Evaluate(new MarketValueInput(
            baseVerdict.Verdict,
            baseVerdict.DifficultyScore,
            row.IsProtected,
            row.ManualVerdict != ManualVerdictOverride.None,
            row.IsSpecialWeapon,
            row.IsMarketable,
            row.IsHq,
            row.TotalQuantity,
            row.NpcSellPrice,
            row.NpcBuyUnitPrice,
            row.NpcBuyHasGate,
            price,
            config,
            now));

        row.Market = assessment;
        if (assessment.IsPromotedByHighMarketPrice)
        {
            row.Verdict = baseVerdict with { Verdict = assessment.EffectiveVerdict };
            row.CompactVerdictLabel = assessment.PrimaryMinUnitPrice >= config.HighMarketPromoteMinUnitPrice
                ? "建议保留 · 市场高价"
                : "建议保留 · 市场总值高";
        }
        else
        {
            row.Verdict = baseVerdict;
            row.CompactVerdictLabel = row.BaseCompactVerdictLabel;
        }
    }
}
