using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.Windows;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class InventoryCategoryTests
{
    [Fact]
    public void CategoriesUnionWithinOtherFiltersAndResetWithFocus()
    {
        var page = new InventoryPageModel(InventoryScope.Retainer);
        var bait = Row("a", 10, 1);
        var meal = Row("b", 20, 2, hq: true);
        var material = Row("a", 30, 3);
        material.IsMaterialInScope = true;
        Refresh(page, [bait, meal, material]);
        page.SetCategorySelected(1, true);
        Assert.Empty(page.GetVisibleRows());
        page.OnlyCraftingMaterials = false;
        Assert.Equal([bait], page.GetVisibleRows());
        page.SetCategorySelected(2, true);
        Assert.Equal(2, page.GetVisibleRows().Count);
        page.QualityFilter = QualityFilter.HqOnly;
        Assert.Equal([meal], page.GetVisibleRows());
        page.SelectedRetainerKey = "a";
        Assert.Empty(page.GetVisibleRows());
        page.QualityFilter = QualityFilter.All;
        page.SearchText = "10";
        Assert.Equal([bait], page.GetVisibleRows());
        page.ManualMarkFilter = ManualMarkFilter.ProtectedOnly;
        Assert.Empty(page.GetVisibleRows());
        page.ManualMarkFilter = ManualMarkFilter.All;
        page.SearchText = "";
        page.ClearCategories();
        Assert.Equal(2, page.GetVisibleRows().Count);
        page.SetCategorySelected(2, true);
        page.FocusItem(30, true);
        Assert.Equal([material], page.GetVisibleRows());
        Assert.Empty(page.SelectedCategories);
    }

    [Fact]
    public void SelectVisibleKeepsHiddenSourcesAndQualitiesSeparateAcrossSortAndRefresh()
    {
        var page = new InventoryPageModel(InventoryScope.Retainer) { OnlyCraftingMaterials = false };
        var bait = Row("a", 10, 1);
        var other = Row("b", 10, 1);
        var hq = Row("a", 10, 1, hq: true);
        var unrelated = Row("a", 20, 2);
        Refresh(page, [bait, other, hq, unrelated]);
        page.SetCategorySelected(1, true);
        page.QualityFilter = QualityFilter.NormalOnly;
        page.SelectAllVisible(page.GetVisibleRows());
        Assert.Equal(2, page.SelectedCount);
        Assert.Equal(0, page.GetHiddenSelectionCount());
        page.SelectedRetainerKey = "b";
        Assert.Equal(1, page.GetHiddenSelectionCount());
        page.SelectSortField(InventorySortField.Quantity);
        Refresh(page, [Row("a", 10, 1), hq, other, unrelated]);
        Assert.Equal(1, page.GetHiddenSelectionCount());
        Assert.False(page.IsSelected(hq.SelectionKey));
        Assert.False(page.IsSelected(unrelated.SelectionKey));
        page.QualityFilter = QualityFilter.HqOnly;
        Assert.Equal(2, page.GetHiddenSelectionCount());
        page.ClearSelection();
        Assert.Equal(0, page.GetHiddenSelectionCount());
    }

    [Fact]
    public void SelectionCannotExpandOrFollowAReplacementSlotOrAnotherSession()
    {
        var page = new InventoryPageModel(InventoryScope.Retainer);
        var source = Row("a", 10, 1);
        source.Slots.Add(source.Slots[0] with { Page = 2 });
        source.TotalQuantity += 5;
        Refresh(page, [source]);
        page.SelectAllVisible([source]);
        var remaining = Row("a", 10, 1);
        Refresh(page, [remaining]);
        Assert.True(page.IsSelected(remaining.SelectionKey));
        Refresh(page, [source]);
        Assert.Equal(0, page.SelectedCount);
        Refresh(page, [remaining]);
        page.SelectAllVisible([remaining]);
        var replaced = Row("a", 10, 1);
        replaced.Slots[0] = replaced.Slots[0] with { Slot = 4 };
        Refresh(page, [replaced]);
        Assert.Equal(0, page.SelectedCount);
        page.SelectAllVisible([replaced]);
        Refresh(page, [replaced], "other");
        Assert.Equal(0, page.SelectedCount);
        page.SelectAllVisible([replaced]);
        Refresh(page, [replaced], "other", DateTime.UtcNow);
        Assert.Equal(0, page.SelectedCount);
    }

    private static void Refresh(InventoryPageModel page, List<InventoryRowViewModel> rows,
        string character = "player", DateTime session = default) =>
        page.ApplyPreparedSnapshot(character, 1, 1, 1, 1, [], rows, rows.Count, rows.Sum(r => r.TotalQuantity),
            1, sessionStartedAt: session);

    private static InventoryRowViewModel Row(string key, uint id, uint category, bool hq = false)
    {
        var row = new InventoryRowViewModel
        {
            SelectionKey = InventoryRowViewModel.BuildSelectionKey(InventoryScope.Retainer, key, id, hq),
            Scope = InventoryScope.Retainer,
            RetainerKey = key,
            ItemId = id,
            UiCategoryId = category,
            IsHq = hq,
            TotalQuantity = 5,
        };
        row.Slots.Add(new(InventoryScope.Retainer, key, key, 1, 1, id, hq, 5));
        return row;
    }
}
