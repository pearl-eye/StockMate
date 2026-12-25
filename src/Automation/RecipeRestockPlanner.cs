using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;

namespace StockMate.Automation;

public sealed record RecipeIngredientSpec(uint ItemId, int AmountPerCraft, bool IsCrystal);

public sealed record RecipeStockSource(
    InventoryScope Scope, string? RetainerKey, string LocationName, int Quantity, int HqQuantity,
    int NqQuantity, string PageSummary, bool IsFreshThisSession);

public sealed record RecipeRestockLine(
    uint ItemId, string DisplayName, uint IconId, bool IsCrystal, int AmountPerCraft, int RequiredTotal,
    int BagQuantity, int RetainerQuantity, int SaddleBagQuantity, int ToWithdrawFromRetainers,
    int Shortage, IReadOnlyList<RecipeStockSource> Sources);

public sealed record RecipeRestockSummary(
    uint RecipeId, uint ResultItemId, string ResultName, uint ResultIconId, int YieldPerCraft, int CraftCount,
    int DirectCraftableFromBag, int TotalCraftableWithAllStock, int NeedWithdrawKinds, int ShortageKinds,
    IReadOnlyList<RecipeRestockLine> Materials, IReadOnlyList<RecipeRestockLine> Crystals);

public sealed record RecipeWithdrawTask(
    string RetainerKey, string RetainerName, uint ItemId, string ItemName, uint StackSize, int QuantityNeeded);

public static class RecipeRestockPlanner
{
    public static RecipeRestockSummary Evaluate(
        uint recipeId, uint resultItemId, string resultName, uint resultIconId, int yieldPerCraft,
        int craftCount, IReadOnlyList<RecipeIngredientSpec> ingredients, CharacterInventorySnapshot? snapshot,
        IReadOnlyDictionary<uint, int> crystalBagCounts, Func<uint, ItemMetadata> resolveMetadata,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null,
        DateTime? sessionStartedAtUtc = null)
    {
        craftCount = Math.Clamp(craftCount, 1, 999);
        var specs = ingredients.Where(i => i.ItemId != 0 && i.AmountPerCraft > 0)
            .GroupBy(i => i.ItemId)
            .Select(g => new RecipeIngredientSpec(g.Key, g.Sum(i => i.AmountPerCraft),
                g.Key is >= 2 and <= 19 || g.Any(i => i.IsCrystal)))
            .ToList();
        var wanted = specs.Where(i => !i.IsCrystal).Select(i => i.ItemId).ToHashSet();
        var stock = (from page in snapshot?.Containers ?? new List<ContainerSnapshot>()
                     from stack in page.Items
                     where stack.Quantity > 0 && wanted.Contains(stack.ItemId)
                     select (page, stack)).ToLookup(x => x.stack.ItemId);

        var materials = new List<RecipeRestockLine>();
        var crystals = new List<RecipeRestockLine>();
        var direct = specs.Count == 0 ? 0 : int.MaxValue;
        var total = direct;
        var shortages = 0;
        foreach (var spec in specs)
        {
            var meta = resolveMetadata(spec.ItemId);
            var required = spec.AmountPerCraft * craftCount;
            var sources = new List<RecipeStockSource>();
            var bag = spec.IsCrystal ? crystalBagCounts.GetValueOrDefault(spec.ItemId) : 0;
            var retainers = 0;
            var saddle = 0;
            foreach (var group in stock[spec.ItemId].GroupBy(x => (x.page.Scope,
                         Key: x.page.Scope == InventoryScope.Retainer ? x.page.RetainerKey : null))
                         .OrderBy(g => g.Key.Scope)
                         .ThenBy(g => g.Key.Key is { } key && liveRetainerMap != null
                             && liveRetainerMap.TryGetValue(key, out var live)
                             ? live.SortOrder : g.First().page.RetainerOrder ?? int.MaxValue))
            {
                var (scope, key) = group.Key;
                var quantity = group.Sum(x => x.stack.Quantity);
                var hq = group.Where(x => x.stack.IsHq).Sum(x => x.stack.Quantity);
                string name;
                switch (scope)
                {
                    case InventoryScope.PlayerBag:
                        bag += quantity;
                        name = "背包";
                        break;
                    case InventoryScope.Retainer:
                        retainers += quantity;
                        name = key != null && liveRetainerMap != null && liveRetainerMap.TryGetValue(key, out var live)
                            ? live.Name : group.First().page.RetainerName ?? "雇员";
                        break;
                    case InventoryScope.SaddleBag:
                    case InventoryScope.PremiumSaddleBag:
                        saddle += quantity;
                        name = scope == InventoryScope.SaddleBag ? "陆行鸟包" : "高级陆行鸟包";
                        break;
                    default:
                        continue;
                }

                var pages = group.GroupBy(x => x.page.Page).OrderBy(g => g.Key)
                    .Select(g => $"第{g.Key}页×{g.Sum(x => x.stack.Quantity)}");
                var fresh = sessionStartedAtUtc == null || group.All(x => x.page.LastScannedAtUtc >= sessionStartedAtUtc.Value);
                sources.Add(new(scope, key, name, quantity, hq, quantity - hq, string.Join("、", pages), fresh));
            }

            var missing = Math.Max(0, required - bag);
            var shortage = Math.Max(0, missing - retainers - saddle);
            if (shortage > 0)
                shortages++;
            direct = Math.Min(direct, bag / spec.AmountPerCraft);
            total = Math.Min(total, (bag + retainers + saddle) / spec.AmountPerCraft);
            (spec.IsCrystal ? crystals : materials).Add(new(spec.ItemId, meta.Name, meta.IconId, spec.IsCrystal,
                spec.AmountPerCraft, required, bag, retainers, saddle, Math.Min(missing, retainers), shortage, sources));
        }

        return new(recipeId, resultItemId, resultName, resultIconId, yieldPerCraft, craftCount, direct, total,
            materials.Count(m => m.ToWithdrawFromRetainers > 0), shortages, materials, crystals);
    }

    public static List<RecipeWithdrawTask> BuildWithdrawTasks(
        RecipeRestockSummary summary, Func<uint, ItemMetadata> resolveMetadata)
    {
        var tasks = new List<RecipeWithdrawTask>();
        foreach (var line in summary.Materials)
        {
            var remaining = line.ToWithdrawFromRetainers;
            if (remaining <= 0 || line.IsCrystal)
                continue;
            var stackSize = resolveMetadata(line.ItemId).StackSize;
            foreach (var source in line.Sources.Where(s => s.Scope == InventoryScope.Retainer
                         && !string.IsNullOrWhiteSpace(s.RetainerKey) && s.Quantity > 0)
                         .OrderByDescending(s => s.Quantity))
            {
                var amount = Math.Min(remaining, source.Quantity);
                tasks.Add(new(source.RetainerKey!, source.LocationName, line.ItemId, line.DisplayName, stackSize, amount));
                remaining -= amount;
                if (remaining == 0)
                    break;
            }
        }

        return tasks;
    }
}
