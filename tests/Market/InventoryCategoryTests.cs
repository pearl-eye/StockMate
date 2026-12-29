using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.Windows;
using Xunit;

namespace StockMate.Market.Tests;

public sealed class InventoryCategoryTests
{
    [Fact]
    public void CategorySearchAndSelectAllCoverNonMaterialsAndKeepOtherSelections()
    {
        var names = new[] { "捕鱼用具", "餐食", "药品", "魔晶石", "染剂", "杂货", "栽培用品", "家具" };
        var categories = names.Select((name, index) => (Id: (uint)index + 100, Name: name)).ToArray();
        var page = new InventoryPageModel(InventoryScope.Retainer) { OnlyCraftingMaterials = false };
        Refresh(page, categories.Select(c => Row("a", c.Id, c.Id)).ToList());
        page.SelectCategories(InventoryPageModel.SearchCategories(categories, " 用具 "));
        Assert.Equal(100u, Assert.Single(page.GetVisibleRows()).UiCategoryId);
        page.SelectCategories(InventoryPageModel.SearchCategories(categories, "品"));
        Assert.Equal(3, page.GetVisibleRows().Count);
        Assert.Empty(InventoryPageModel.SearchCategories(categories, "不存在"));
        page.SelectCategories(InventoryPageModel.SearchCategories(categories, ""));
        Assert.Equal(names.Length, page.GetVisibleRows().Count);
        page.SetCategorySelected(100, false);
        Assert.Equal(names.Length - 1, page.GetVisibleRows().Count);
        page.ClearCategories();
        Assert.Equal(names.Length, page.GetVisibleRows().Count);
    }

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
        page.UnselectHidden();
        Assert.Equal([other], page.GetSelectionSummary().Rows);
        Assert.Equal(0, page.GetHiddenSelectionCount());
        page.QualityFilter = QualityFilter.HqOnly;
        Assert.Equal(1, page.GetHiddenSelectionCount());
        page.ClearSelection();
        Assert.Equal(0, page.GetHiddenSelectionCount());
    }

    [Fact]
    public void PartialStackKeepsOnlyTheCurrentRemainderAndRequiresNewSelectionIfQuantityGrows()
    {
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var row = Row("a", 101, 1);
        Refresh(model, [row]);
        model.SelectAllVisible([row]);
        var remaining = Row("a", 101, 1);
        remaining.Slots[0] = remaining.Slots[0] with { Quantity = 3 };
        remaining.TotalQuantity = 3;
        Refresh(model, [remaining]);
        Assert.Equal(3, model.GetSelectionSummary().TotalQuantity);
        Refresh(model, [row]);
        Assert.Equal(0, model.SelectedCount);
        model.SelectAllVisible([row]);
        Refresh(model, []);
        Assert.Equal(0, model.SelectedCount);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProtectedRowsRequireTransferOnlyAndStayProtected(bool weapon)
    {
        var model = new InventoryPageModel(InventoryScope.Retainer);
        var protectedRow = Row("a", 110, 1);
        protectedRow.IsProtected = true;
        protectedRow.IsAutoProtectedBySpecialWeapon = weapon;
        var regular = Row("a", 111, 1);
        var unavailable = Row("b", 110, 1);
        unavailable.Availability = InventoryContainerAvailability.Unavailable;
        Refresh(model, [protectedRow, regular, unavailable]);
        model.SelectAllVisible(model.AllRows);
        Assert.Equal([regular], model.GetSelectionSummary().Rows);
        model.SetTransferOnly(true);
        model.SelectAllVisible(model.AllRows);
        Refresh(model, [protectedRow, regular, unavailable]);
        Assert.Equal([protectedRow, regular], model.GetSelectionSummary().Rows);
        Assert.False(protectedRow.CanDispose(true));
        Assert.False(protectedRow.CanDispose(false));
        model.SetTransferOnly(false);
        Assert.Equal([regular], model.GetSelectionSummary().Rows);
        Assert.True(protectedRow.IsProtected);
    }

    [Fact]
    public void TransferSlotMappingIsDetachedAndRejectsMismatchedSourceOrQuality()
    {
        var row = Row("a", 120, 1);
        var slot = row.Slots[0];
        row.Slots.Add(slot with { Page = 4, Slot = 3, Quantity = 17 });
        var frozen = row.GetTransferSlots();
        row.Slots[0] = slot with { RetainerKey = "b" };
        Assert.Empty(row.GetTransferSlots());
        row.Slots[0] = slot with { ItemId = 121 };
        Assert.Empty(row.GetTransferSlots());
        row.Slots[0] = slot with { IsHq = true };
        Assert.Empty(row.GetTransferSlots());
        row.Slots[0] = slot with { Scope = InventoryScope.PlayerBag };
        Assert.Empty(row.GetTransferSlots());
        Assert.Equal([(1, 1, 5), (4, 3, 17)], frozen);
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
            IsKnowledgeReady = true,
            NpcSellPrice = 10,
            TotalQuantity = 5,
        };
        row.Slots.Add(new(InventoryScope.Retainer, key, key, 1, 1, id, hq, 5));
        return row;
    }
}
