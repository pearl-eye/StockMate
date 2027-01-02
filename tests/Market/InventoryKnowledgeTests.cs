using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.Windows;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class InventoryKnowledgeTests
{
    [Fact]
    public void PendingIndexBlocksDisposalEvenWithManualLowAndNpcPrice()
    {
        var manual = new ManualItemOverrideEntry { ItemId = 101, VerdictOverride = ManualVerdictOverride.ForceLowDifficulty };
        var result = ManualOverrideEvaluator.PendingReview(manual, autoProtectSpecialWeapon: false);
        var row = Row(false);
        row.Verdict = result.EffectiveVerdict;
        Assert.Equal(RuleVerdict.PendingReview, row.Verdict.Verdict);
        Assert.Equal(ManualVerdictOverride.ForceLowDifficulty, result.ManualVerdict);
        Assert.False(row.CanSellToNpc);
        Assert.False(row.CanDispose(isSell: true));
        Assert.False(row.CanDispose(isSell: false));

        var model = new InventoryPageModel(InventoryScope.Retainer);
        model.ApplyPreparedSnapshot("a", 1, 1, 1, 0, [], [row], 1, 1, 1);
        Assert.False(model.SelectLowDifficultyVisible([row]));
        Assert.False(model.IsSourceCacheFresh("a", 1, 1, 1, -1));
        Assert.False(model.IsSourceCacheFresh("a", 1, 1, 1, 1));
        Assert.True(ManualOverrideEvaluator.PendingReview(null, autoProtectSpecialWeapon: true).IsAutoProtectedBySpecialWeapon);
        manual.IsProtected = true;
        Assert.True(ManualOverrideEvaluator.PendingReview(manual, autoProtectSpecialWeapon: false).IsProtected);
    }

    [Fact]
    public void MarketPricesCannotMakePendingItemsDisposable()
    {
        var pending = ManualOverrideEvaluator.PendingReview(null, autoProtectSpecialWeapon: false);
        var now = DateTimeOffset.UtcNow;
        foreach (var price in new[] { 1L, 50000L })
        {
            var snapshot = MarketTestFactory.MakeSnapshot(101, 1167, price, price, now);
            var result = MarketValueEvaluator.Evaluate(new MarketValueInput(
                pending.EffectiveVerdict.Verdict, null, false, false, false, true, false, 1, 10, null, false,
                snapshot, new MarketConfiguration { Enabled = true }, now));
            Assert.Equal(RuleVerdict.PendingReview, result.EffectiveVerdict);
            Assert.False(result.IsPromotedByHighMarketPrice);
            Assert.False(result.IsCheapMarketAlternative);
        }
    }

    [Fact]
    public void ReadyIndexRetainsManualVerdictAndDisposalGuards()
    {
        var row = Row(true);
        var verdict = new VerdictResult(RuleVerdict.HighDifficulty, 4, [], [], []);
        var evaluation = new ItemEvaluationResult(verdict, false, verdict, null, false);
        var profile = new ItemKnowledgeProfile { ItemId = row.ItemId };
        var manual = new ManualItemOverrideEntry { ItemId = row.ItemId, VerdictOverride = ManualVerdictOverride.ForceLowDifficulty };
        var summary = ManualOverrideEvaluator.Apply(evaluation, profile, manual, "原料", includeTooltip: false);
        var detailed = ManualOverrideEvaluator.Apply(evaluation, profile, manual, "原料");
        Assert.Equal(string.Empty, summary.DetailedTooltip);
        Assert.NotEmpty(detailed.DetailedTooltip);
        Assert.Equal(detailed with { DetailedTooltip = string.Empty }, summary);
        Assert.Equal(RuleVerdict.LowDifficulty, summary.EffectiveVerdict.Verdict);
        Assert.True(row.CanDispose(isSell: true));
        Assert.True(row.CanDispose(isSell: false));
        row.IsIndisposable = true;
        Assert.False(row.CanDispose(isSell: false));
        Assert.True(row.CanDispose(isSell: true));
        row.IsProtected = true;
        Assert.False(row.CanDispose(isSell: true));
        Assert.False(row.CanDispose(isSell: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownCollectableFlagCannotAuthorizeDisposal(bool sale)
    {
        var row = Row(true);
        row.HasUnconfirmedCollectable = true;
        Assert.False(row.CanDispose(sale));
        row.HasUnconfirmedCollectable = false;
        Assert.True(row.CanDispose(sale));
    }

    private static InventoryRowViewModel Row(bool ready) => new()
    {
        SelectionKey = "item",
        Scope = InventoryScope.Retainer,
        ItemId = 101,
        IsHq = false,
        IsKnowledgeReady = ready,
        NpcSellPrice = 10,
        TotalQuantity = 1,
    };
}
