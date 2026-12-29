using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;

namespace StockMate.Automation;

public sealed record RecipeIngredientSpec(
    uint ItemId, int AmountPerCraft, bool IsCrystal, int Depth = 0, int RequiredTotalOverride = 0);

public sealed record RecipeSubRecipeSpec(
    uint ResultItemId, int YieldPerCraft, IReadOnlyList<RecipeIngredientSpec> Ingredients);

public sealed record RecipeStockSource(
    InventoryScope Scope, string? RetainerKey, string LocationName, int Quantity, int HqQuantity,
    int NqQuantity, string PageSummary, bool IsFreshThisSession,
    InventoryDataFreshness Freshness = InventoryDataFreshness.Current,
    InventoryContainerAvailability Availability = InventoryContainerAvailability.Available);

public sealed record RecipeRestockLine(
    uint ItemId, string DisplayName, uint IconId, bool IsCrystal, int AmountPerCraft, int RequiredTotal,
    int BagQuantity, int RetainerQuantity, int SaddleBagQuantity, int ToWithdrawFromRetainers,
    int Shortage, IReadOnlyList<RecipeStockSource> Sources, int Depth = 0);

public sealed record RecipeRestockSummary(
    uint RecipeId, uint ResultItemId, string ResultName, uint ResultIconId, int YieldPerCraft, int CraftCount,
    int DirectCraftableFromBag, int TotalCraftableWithAllStock, int NeedWithdrawKinds, int ShortageKinds,
    IReadOnlyList<RecipeRestockLine> Materials, IReadOnlyList<RecipeRestockLine> Crystals);

public sealed record RecipeWithdrawTask(
    string RetainerKey, string RetainerName, uint ItemId, string ItemName, uint StackSize, int QuantityNeeded,
    bool RequireHq = false);

public sealed record SaddleBagWithdrawTask(
    InventoryScope Scope, uint ItemId, string ItemName, uint StackSize, int QuantityNeeded, bool RequireHq = false);

public static class RecipeRestockPlanner
{
    public static IReadOnlyList<RecipeIngredientSpec> ExpandIngredients(
        uint rootResultItemId, int craftCount, IReadOnlyList<RecipeIngredientSpec> directIngredients,
        Func<uint, RecipeSubRecipeSpec?> resolveSubRecipe, int maxDepth = 8)
    {
        var result = new List<RecipeIngredientSpec>();
        var indices = new Dictionary<uint, int>();
        var pending = new Queue<(IReadOnlyList<RecipeIngredientSpec> Ingredients, int Crafts, int Depth, HashSet<uint> Path)>();
        pending.Enqueue((directIngredients, Math.Clamp(craftCount, 1, 999), 0, new HashSet<uint> { rootResultItemId }));

        // 按层遍历，首次遇到的材料拥有最小层级。每条路径单独记录成品，允许不同配方共用材料。
        while (pending.TryDequeue(out var parent))
        {
            foreach (var item in parent.Ingredients)
            {
                if (item.ItemId == 0 || item.AmountPerCraft <= 0 || parent.Path.Contains(item.ItemId))
                    continue;

                var amount = (long)item.AmountPerCraft * parent.Crafts;
                var previous = 0;
                if (!indices.TryGetValue(item.ItemId, out var index))
                {
                    indices[item.ItemId] = index = result.Count;
                    result.Add(new(item.ItemId, item.AmountPerCraft, item.IsCrystal || item.ItemId is >= 2 and <= 19,
                        parent.Depth, (int)Math.Min(amount, int.MaxValue)));
                }
                else
                {
                    var existing = result[index];
                    previous = existing.RequiredTotalOverride;
                    result[index] = existing with
                    {
                        AmountPerCraft = parent.Depth == 0
                            ? existing.AmountPerCraft + item.AmountPerCraft : existing.AmountPerCraft,
                        RequiredTotalOverride = (int)Math.Min(previous + amount, int.MaxValue),
                    };
                }

                var spec = result[index];
                if (spec.IsCrystal || parent.Depth >= maxDepth || resolveSubRecipe(item.ItemId) is not { } recipe)
                    continue;

                // 共用材料可使用上次制作剩余的产物，只展开新增的制作次数。
                var yieldPerCraft = Math.Max(1, recipe.YieldPerCraft);
                var crafts = CraftsNeeded(spec.RequiredTotalOverride, yieldPerCraft) - CraftsNeeded(previous, yieldPerCraft);
                if (crafts > 0)
                    pending.Enqueue((recipe.Ingredients, crafts, parent.Depth + 1, new HashSet<uint>(parent.Path) { item.ItemId }));
            }
        }

        return result;

        static int CraftsNeeded(int quantity, int yieldPerCraft)
            => quantity == 0 ? 0 : 1 + (quantity - 1) / yieldPerCraft;
    }

    public static RecipeRestockSummary Evaluate(
        uint recipeId, uint resultItemId, string resultName, uint resultIconId, int yieldPerCraft,
        int craftCount, IReadOnlyList<RecipeIngredientSpec> ingredients, CharacterInventorySnapshot? snapshot,
        IReadOnlyDictionary<uint, int> crystalBagCounts, Func<uint, ItemMetadata> resolveMetadata,
        IReadOnlyDictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null,
        DateTime? sessionStartedAtUtc = null,
        InventoryLiveContext? liveContext = null)
    {
        craftCount = Math.Clamp(craftCount, 1, 999);
        var effectiveContext = liveContext ?? InventoryLiveContext.FromRetainerMap(
            liveRetainerMap,
            sessionStartedAtUtc,
            retainerListReady: false,
            premiumSaddleBagAvailable: null);
        var logicalStatuses = InventoryValidityEvaluator.EvaluateAllLogicalContainers(snapshot, effectiveContext);

        var specs = ingredients.Where(i => i.ItemId != 0 && i.AmountPerCraft > 0)
            .GroupBy(i => i.ItemId)
            .Select(g =>
            {
                var depth = g.Min(i => i.Depth);
                var amountPerCraft = (int)Math.Min(g.Where(i => i.Depth == depth).Sum(i => (long)i.AmountPerCraft), int.MaxValue);
                var requiredTotal = (int)Math.Min(
                    g.Sum(i => i.RequiredTotalOverride > 0 ? (long)i.RequiredTotalOverride : (long)i.AmountPerCraft * craftCount),
                    int.MaxValue);
                return new RecipeIngredientSpec(g.Key, amountPerCraft,
                    g.Key is >= 2 and <= 19 || g.Any(i => i.IsCrystal), depth,
                    requiredTotal);
            })
            .ToList();
        var wanted = specs.Where(i => !i.IsCrystal).Select(i => i.ItemId).ToHashSet();
        var stock = (from page in snapshot?.Containers ?? new List<ContainerSnapshot>()
                     let availability = InventoryValidityEvaluator.EvaluateAvailability(page.Scope, page.RetainerKey, effectiveContext)
                     where InventoryValidityEvaluator.CanIncludeInActiveStock(availability)
                     from stack in page.Items
                     where stack.Quantity > 0
                         && wanted.Contains(stack.ItemId)
                         && !InventoryValidityEvaluator.IsStackEffectivelyCollectable(stack, resolveMetadata(stack.ItemId))
                     select (page, stack, availability)).ToLookup(x => x.stack.ItemId);

        var materials = new List<RecipeRestockLine>();
        var crystals = new List<RecipeRestockLine>();
        var direct = specs.Any(i => i.Depth == 0) ? int.MaxValue : 0;
        var total = direct;
        var shortages = 0;
        foreach (var spec in specs)
        {
            var meta = resolveMetadata(spec.ItemId);
            var required = spec.RequiredTotalOverride;
            var sources = new List<RecipeStockSource>();
            var bag = spec.IsCrystal ? crystalBagCounts.GetValueOrDefault(spec.ItemId) : 0;
            var retainers = 0;
            var saddle = 0;
            foreach (var group in stock[spec.ItemId].GroupBy(x => (x.page.Scope,
                         Key: x.page.Scope == InventoryScope.Retainer ? x.page.RetainerKey : null))
                         .OrderBy(g => g.Key.Scope)
                         .ThenBy(g => g.Key.Key is { } key && effectiveContext.LiveRetainers != null
                             && effectiveContext.LiveRetainers.TryGetValue(key, out var live)
                             ? live.SortOrder : g.First().page.RetainerOrder ?? int.MaxValue))
            {
                var (scope, key) = group.Key;
                var quantity = (int)Math.Min(group.Sum(x => (long)x.stack.Quantity), int.MaxValue);
                var hq = (int)Math.Min(group.Where(x => x.stack.IsHq).Sum(x => (long)x.stack.Quantity), int.MaxValue);
                string name;
                switch (scope)
                {
                    case InventoryScope.PlayerBag:
                        bag = (int)Math.Min((long)bag + quantity, int.MaxValue);
                        name = "背包";
                        break;
                    case InventoryScope.Retainer:
                        retainers = (int)Math.Min((long)retainers + quantity, int.MaxValue);
                        name = key != null && effectiveContext.LiveRetainers != null && effectiveContext.LiveRetainers.TryGetValue(key, out var live)
                            ? live.Name : group.First().page.RetainerName ?? "雇员";
                        break;
                    case InventoryScope.SaddleBag:
                    case InventoryScope.PremiumSaddleBag:
                        saddle = (int)Math.Min((long)saddle + quantity, int.MaxValue);
                        name = scope == InventoryScope.SaddleBag ? "陆行鸟鞍囊" : "高级陆行鸟鞍囊";
                        break;
                    default:
                        continue;
                }

                var pages = group.GroupBy(x => x.page.Page).OrderBy(g => g.Key)
                    .Select(g => $"第{g.Key}页×{g.Sum(x => (long)x.stack.Quantity)}");
                var logical = logicalStatuses.TryGetValue((scope, key), out var foundStatus)
                    ? foundStatus
                    : InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, scope, key, effectiveContext);
                var fresh = logical.Freshness == InventoryDataFreshness.Current;
                sources.Add(new(scope, key, name, quantity, hq, quantity - hq, string.Join("、", pages),
                    fresh, logical.Freshness, logical.Availability));
            }

            var missing = Math.Max(0, required - bag);
            var shortage = (int)Math.Max(0L, (long)missing - retainers - saddle);
            if (shortage > 0)
                shortages++;
            if (spec.Depth == 0)
            {
                direct = Math.Min(direct, bag / spec.AmountPerCraft);
                total = Math.Min(total, (int)Math.Min(((long)bag + retainers + saddle) / spec.AmountPerCraft, int.MaxValue));
            }
            (spec.IsCrystal ? crystals : materials).Add(new(spec.ItemId, meta.Name, meta.IconId, spec.IsCrystal,
                spec.AmountPerCraft, required, bag, retainers, saddle, Math.Min(missing, retainers), shortage, sources, spec.Depth));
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
                         && !string.IsNullOrWhiteSpace(s.RetainerKey)
                         && s.Quantity > 0
                         && InventoryValidityEvaluator.CanExecuteDisposalOrWithdraw(s.Availability))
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
