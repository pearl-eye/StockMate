using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed partial class ItemKnowledgeService
{
    private void BuildRecipeIndex(KnowledgeIndexState target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        target.UsageByItem = MaterialUsageIndexBuilder.Build(this.EnumerateUsages(target, token), token);
    }

    private IEnumerable<RawRecipeUsageRecord> EnumerateUsages(KnowledgeIndexState target, CancellationToken token)
    {
        var sheet = this.ItemSheet;
        var craftJobNameCache = new Dictionary<uint, string>();
        var crystalIds = new HashSet<uint>();
        var nonCrystalIngredients = new Dictionary<uint, int>();

        foreach (var recipe in this.excel.GetSheet<Recipe>())
        {
            token.ThrowIfCancellationRequested();
            var resultId = recipe.ItemResult.RowId;
            var ingredientCount = Math.Min(recipe.Ingredient.Count, recipe.AmountIngredient.Count);
            nonCrystalIngredients.Clear();
            var isQuestExclusive = recipe.Quest.RowId != 0;
            target.Products.Add(resultId, recipe.RowId, recipe.AmountResult, isQuestExclusive, recipe.IsExpert);

            for (var i = 0; i < ingredientCount; i++)
            {
                var amount = recipe.AmountIngredient[i];
                if (amount == 0)
                {
                    continue;
                }

                var ingredientId = recipe.Ingredient[i].RowId;
                if (ingredientId == 0)
                {
                    continue;
                }

                if (target.RecipeIngredientIds.Add(ingredientId) && this.IsCrystalItem(ingredientId))
                {
                    crystalIds.Add(ingredientId);
                }

                if (resultId > 0 && !crystalIds.Contains(ingredientId))
                {
                    nonCrystalIngredients.TryGetValue(ingredientId, out var existingAmount);
                    nonCrystalIngredients[ingredientId] = existingAmount + amount;
                }
            }

            if (resultId == 0 || nonCrystalIngredients.Count == 0)
            {
                continue;
            }

            // 反向用途记录：包含秘籍/高难/任务标志与配方等级，用于反查材料用途与版本筛选。
            var rlt = recipe.RecipeLevelTable.ValueNullable;
            var recipeLevel = rlt.HasValue ? (int)rlt.Value.ClassJobLevel : 0;
            var stars = rlt.HasValue ? (int)rlt.Value.Stars : 0;
            var requiresMasterBook = recipe.SecretRecipeBook.RowId != 0;
            var isExpert = recipe.IsExpert;

            var craftTypeId = recipe.CraftType.RowId;
            if (!craftJobNameCache.TryGetValue(craftTypeId, out var craftJobName))
            {
                craftJobName = recipe.CraftType.ValueNullable?.Name.ToString().Trim() ?? string.Empty;
                craftJobNameCache[craftTypeId] = craftJobName;
            }

            var hasRow = sheet.TryGetRow(resultId, out var resultRow);
            if (!target.RecipeNames.TryGetValue(resultId, out var name))
            {
                name = hasRow ? resultRow.Name.ToString().Trim() : string.Empty;
                target.RecipeNames.Add(resultId, name);
            }

            foreach (var (ingredientId, totalAmount) in nonCrystalIngredients)
            {
                yield return new RawRecipeUsageRecord(
                    ingredientId,
                    resultId,
                    name,
                    hasRow ? resultRow.Icon : 0u,
                    recipeLevel,
                    stars,
                    totalAmount,
                    craftJobName,
                    requiresMasterBook,
                    isExpert,
                    isQuestExclusive);
            }

            if (!isQuestExclusive)
            {
                if (!target.RecipesByResultItem.TryGetValue(resultId, out var list))
                {
                    list = new(1);
                    target.RecipesByResultItem[resultId] = list;
                }

                // 相同原料及用量的不同职业配方只展开一次。
                if (!HasEquivalentRecipe(list, nonCrystalIngredients))
                {
                    var entries = new RecipeIngredientEntry[nonCrystalIngredients.Count];
                    var index = 0;
                    foreach (var (id, amount) in nonCrystalIngredients)
                    {
                        entries[index++] = new RecipeIngredientEntry(id, amount);
                    }

                    list.Add(new CraftingRecipeInfo(
                        recipe.RowId,
                        resultId,
                        Math.Max(1, (int)recipe.AmountResult),
                        requiresMasterBook,
                        entries));
                }
            }
        }
    }

    private static bool HasEquivalentRecipe(List<CraftingRecipeInfo> recipes, Dictionary<uint, int> ingredients)
    {
        foreach (var recipe in recipes)
        {
            if (recipe.Ingredients.Count != ingredients.Count)
            {
                continue;
            }

            var matches = true;
            foreach (var ingredient in recipe.Ingredients)
            {
                if (ingredients.GetValueOrDefault(ingredient.ItemId) != ingredient.Amount)
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private ActiveShopGraph BuildActiveShopGraph(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var graph = new ActiveShopGraph();

        var gilShopSheet = this.excel.GetSheet<GilShop>();
        var specialShopSheet = this.excel.GetSheet<SpecialShop>();
        var topicSelectSheet = this.excel.GetSheet<TopicSelect>();
        var preHandlerSheet = this.excel.GetSheet<PreHandler>();
        var customTalkSheet = this.excel.GetSheet<CustomTalk>();
        var customTalkNestSheet = this.excel.GetSubrowSheet<CustomTalkNestHandlers>();
        var inclusionShopSheet = this.excel.GetSheet<InclusionShop>();
        var inclusionSeriesSheet = this.excel.GetSubrowSheet<InclusionShopSeries>();
        var fateShopSheet = this.excel.GetSheet<FateShop>();
        var enpcSheet = this.excel.GetSheet<ENpcBase>();

        foreach (var row in gilShopSheet)
        {
            token.ThrowIfCancellationRequested();
            if (row.RowId != 0)
            {
                graph.AllGilShopIds.Add(row.RowId);
            }
        }

        foreach (var row in specialShopSheet)
        {
            token.ThrowIfCancellationRequested();
            if (row.RowId != 0)
            {
                graph.AllSpecialShopIds.Add(row.RowId);
            }
        }

        // 双色宝石商店（FateShop -> SpecialShop）
        foreach (var fateShop in fateShopSheet)
        {
            token.ThrowIfCancellationRequested();
            foreach (var ssRef in fateShop.SpecialShop)
            {
                if (ssRef.RowId != 0)
                {
                    graph.FateShopSpecialIds.Add(ssRef.RowId);
                    graph.ReachableSpecialShops.Add(ssRef.RowId);
                }
            }
        }

        // InclusionShop -> Category -> InclusionShopSeries -> SpecialShop（工票/神典石/特殊交换）
        foreach (var incShop in inclusionShopSheet)
        {
            token.ThrowIfCancellationRequested();
            var shopName = incShop.ShopName.ToString().Trim();
            foreach (var catRef in incShop.Category)
            {
                if (catRef.RowId == 0)
                {
                    continue;
                }

                var cat = catRef.ValueNullable;
                if (!cat.HasValue)
                {
                    continue;
                }

                var catName = cat.Value.Name.ToString().Trim();
                var seriesRowId = cat.Value.InclusionShopSeries.RowId;
                if (seriesRowId == 0 || !inclusionSeriesSheet.TryGetRow(seriesRowId, out var seriesSubrows))
                {
                    continue;
                }

                var label = !string.IsNullOrEmpty(shopName) && !string.IsNullOrEmpty(catName)
                    ? $"{shopName}·{catName}"
                    : !string.IsNullOrEmpty(catName)
                        ? catName
                        : shopName;

                foreach (var series in seriesSubrows)
                {
                    var ssId = series.SpecialShop.RowId;
                    if (ssId == 0)
                    {
                        continue;
                    }

                    graph.ReachableSpecialShops.Add(ssId);
                    if (!string.IsNullOrEmpty(label))
                    {
                        graph.SpecialShopNameOverrides.TryAdd(ssId, label);
                    }
                }
            }
        }

        var visitedHandlers = new Dictionary<uint, int>();
        foreach (var npc in enpcSheet)
        {
            token.ThrowIfCancellationRequested();
            foreach (var dataRef in npc.ENpcData)
            {
                var handlerId = dataRef.RowId;
                if (handlerId == 0)
                {
                    continue;
                }

                ResolveShopHandler(
                    handlerId,
                    depth: 0,
                    visitedHandlers,
                    graph,
                    topicSelectSheet,
                    preHandlerSheet,
                    customTalkSheet,
                    customTalkNestSheet,
                    fateShopSheet);
            }
        }

        return graph;
    }

    private static void ResolveShopHandler(
        uint handlerId,
        int depth,
        Dictionary<uint, int> visitedHandlers,
        ActiveShopGraph graph,
        ExcelSheet<TopicSelect>? topicSelectSheet,
        ExcelSheet<PreHandler>? preHandlerSheet,
        ExcelSheet<CustomTalk>? customTalkSheet,
        SubrowExcelSheet<CustomTalkNestHandlers>? customTalkNestSheet,
        ExcelSheet<FateShop>? fateShopSheet)
    {
        if (handlerId == 0)
        {
            return;
        }

        if (graph.AllGilShopIds.Contains(handlerId))
        {
            graph.ReachableGilShops.Add(handlerId);
            return;
        }

        if (graph.AllSpecialShopIds.Contains(handlerId))
        {
            graph.ReachableSpecialShops.Add(handlerId);
            return;
        }

        if (depth > 4)
        {
            return;
        }

        if (visitedHandlers.TryGetValue(handlerId, out var previousDepth) && previousDepth <= depth)
        {
            return;
        }

        visitedHandlers[handlerId] = depth;

        if (topicSelectSheet is not null && topicSelectSheet.TryGetRow(handlerId, out var topicSelect))
        {
            foreach (var shopRef in topicSelect.Shop)
            {
                if (shopRef.RowId != 0)
                {
                    ResolveShopHandler(
                        shopRef.RowId,
                        depth + 1,
                        visitedHandlers,
                        graph,
                        topicSelectSheet,
                        preHandlerSheet,
                        customTalkSheet,
                        customTalkNestSheet,
                        fateShopSheet);
                }
            }

            return;
        }

        if (preHandlerSheet is not null && preHandlerSheet.TryGetRow(handlerId, out var preHandler))
        {
            var targetId = preHandler.Target.RowId;
            if (targetId != 0)
            {
                if (preHandler.UnlockQuest.RowId != 0)
                {
                    graph.ShopQuestGates.TryAdd(targetId, true);
                }

                ResolveShopHandler(
                    targetId,
                    depth + 1,
                    visitedHandlers,
                    graph,
                    topicSelectSheet,
                    preHandlerSheet,
                    customTalkSheet,
                    customTalkNestSheet,
                    fateShopSheet);
            }

            return;
        }

        if (fateShopSheet is not null && fateShopSheet.TryGetRow(handlerId, out var fateShop))
        {
            foreach (var ssRef in fateShop.SpecialShop)
            {
                if (ssRef.RowId != 0)
                {
                    graph.FateShopSpecialIds.Add(ssRef.RowId);
                    graph.ReachableSpecialShops.Add(ssRef.RowId);
                }
            }

            return;
        }

        if (customTalkSheet is not null && customTalkSheet.TryGetRow(handlerId, out var customTalk))
        {
            foreach (var script in customTalk.Script)
            {
                if (script.ScriptArg != 0)
                {
                    ResolveShopHandler(
                        script.ScriptArg,
                        depth + 1,
                        visitedHandlers,
                        graph,
                        topicSelectSheet,
                        preHandlerSheet,
                        customTalkSheet,
                        customTalkNestSheet,
                        fateShopSheet);
                }
            }

            var specialLinkId = customTalk.SpecialLinks.RowId;
            if (specialLinkId != 0 && customTalkNestSheet is not null && customTalkNestSheet.TryGetRow(specialLinkId, out var nestRows))
            {
                foreach (var nest in nestRows)
                {
                    if (nest.NestHandler.RowId != 0)
                    {
                        ResolveShopHandler(
                            nest.NestHandler.RowId,
                            depth + 1,
                            visitedHandlers,
                            graph,
                            topicSelectSheet,
                            preHandlerSheet,
                            customTalkSheet,
                            customTalkNestSheet,
                            fateShopSheet);
                    }
                }
            }
        }
    }

    private void IndexGilShops(ActiveShopGraph graph, Dictionary<uint, RawItemEvidenceCollector> collectors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var gilShopSheet = this.excel.GetSheet<GilShop>();
        var gilShopItemSheet = this.excel.GetSubrowSheet<GilShopItem>();

        var filterByReachable = graph.ReachableGilShops.Count > 0;
        foreach (var shopSubrows in gilShopItemSheet)
        {
            token.ThrowIfCancellationRequested();
            var shopId = shopSubrows.RowId;
            if (shopId == 0 || !gilShopSheet.TryGetRow(shopId, out var shop))
            {
                continue;
            }

            // 排除季节活动限定商店。
            if (shop.FestivalId != 0)
            {
                continue;
            }

            if (filterByReachable && !graph.ReachableGilShops.Contains(shopId))
            {
                continue;
            }

            var shopName = shop.Name.ToString().Trim();
            if (shopName.Length == 0)
            {
                shopName = "金币商店";
            }

            var shopHasQuestGate = shop.Quest.RowId != 0 || graph.ShopQuestGates.ContainsKey(shopId);

            foreach (var entry in shopSubrows)
            {
                var itemId = entry.Item.RowId;
                if (itemId == 0 || itemId > MaxValidGameItemId)
                {
                    continue;
                }

                var hasGate = shopHasQuestGate
                    || entry.AchievementRequired.RowId != 0
                    || entry.QuestRequired.Any(static q => q.RowId != 0);

                var buyPrice = this.GetItemBuyPrice(itemId);
                var label = buyPrice > 0
                    ? $"{shopName}（{buyPrice.ToString("N0", CultureInfo.InvariantCulture)} 金币）"
                    : shopName;

                GetCollector(collectors, itemId).AddGilShop(label, hasGate, buyPrice);
            }
        }
    }

    private void IndexSpecialShops(ActiveShopGraph graph, Dictionary<uint, RawItemEvidenceCollector> collectors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var specialShopSheet = this.excel.GetSheet<SpecialShop>();

        var tomestoneSlotMap = this.BuildTomestoneSlotMap();
        var filterByReachable = graph.ReachableSpecialShops.Count > 0;

        var currencyNames = new Dictionary<uint, string>();
        var costLabels = new List<string>();
        foreach (var shop in specialShopSheet)
        {
            token.ThrowIfCancellationRequested();
            if (shop.RowId == 0 || shop.RequiredFestival.RowId != 0)
            {
                continue;
            }

            var isFateShop = graph.FateShopSpecialIds.Contains(shop.RowId);
            if (filterByReachable && !isFateShop && !graph.ReachableSpecialShops.Contains(shop.RowId))
            {
                continue;
            }

            var rawShopName = shop.Name.ToString().Trim();
            var shopName = isFateShop
                ? string.IsNullOrEmpty(rawShopName) ? "双色宝石商店" : $"双色宝石商店 · {rawShopName}"
                : graph.SpecialShopNameOverrides.TryGetValue(shop.RowId, out var overrideName)
                    ? overrideName
                    : string.IsNullOrEmpty(rawShopName) ? "特殊货币商店" : rawShopName;

            var shopHasGate = shop.Quest.RowId != 0
                || shop.RequiredContentFinderCondition.RowId != 0
                || graph.ShopQuestGates.ContainsKey(shop.RowId);

            foreach (var listing in shop.Item)
            {
                token.ThrowIfCancellationRequested();
                costLabels.Clear();
                var isPureGilListing = true;
                var total = 0L;
                foreach (var cost in listing.ItemCosts)
                {
                    if (cost.CurrencyCost == 0 || cost.ItemCost.RowId == 0)
                    {
                        continue;
                    }

                    var rawCostId = cost.ItemCost.RowId;
                    var isLiteralItemId = shop.UseCurrencyType is 0 or 16;
                    var resolvedCostId = rawCostId;
                    if (!isLiteralItemId && rawCostId <= 10 && tomestoneSlotMap.TryGetValue((int)rawCostId, out var mappedTomestone))
                    {
                        resolvedCostId = mappedTomestone;
                    }

                    var isGil = isLiteralItemId && !isFateShop && resolvedCostId == GilItemId;
                    isPureGilListing &= isGil;
                    total += cost.CurrencyCost;
                    var count = cost.CurrencyCost.ToString("N0", CultureInfo.InvariantCulture);
                    costLabels.Add(isGil
                        ? $"{count} 金币"
                        : resolvedCostId <= 10
                            ? $"{count} 枚特殊货币"
                            : $"{count}×{GetCurrencyName(resolvedCostId)}");
                }

                if (costLabels.Count == 0)
                {
                    continue;
                }

                var hasGate = shopHasGate
                    || listing.Quest.RowId != 0
                    || listing.AchievementUnlock.RowId != 0;

                var costText = costLabels.Count == 1 ? costLabels[0] : string.Join(" + ", costLabels);
                var label = $"{shopName}（{costText}）";
                foreach (var recv in listing.ReceiveItems)
                {
                    var itemId = recv.Item.RowId;
                    if (itemId <= GilItemId || itemId > MaxValidGameItemId)
                    {
                        continue;
                    }

                    var collector = GetCollector(collectors, itemId);
                    if (isPureGilListing)
                    {
                        var count = Math.Max(1L, (long)recv.ReceiveCount);
                        var unitPrice = (uint)Math.Min(uint.MaxValue, (total + count - 1) / count);
                        collector.AddGilShop(label, hasGate, unitPrice);
                    }
                    else
                    {
                        collector.AddSpecialCurrency(label, hasGate);
                    }
                }
            }
        }

        string GetCurrencyName(uint itemId)
        {
            if (!currencyNames.TryGetValue(itemId, out var name))
            {
                currencyNames[itemId] = name = this.GetItemDisplayName(itemId);
            }

            return name;
        }
    }

    private void IndexGcScripShops(Dictionary<uint, RawItemEvidenceCollector> collectors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var gcShopSheet = this.excel.GetSubrowSheet<GCScripShopItem>();

        foreach (var categorySubrows in gcShopSheet)
        {
            token.ThrowIfCancellationRequested();
            foreach (var entry in categorySubrows)
            {
                var itemId = entry.Item.RowId;
                if (entry.CostGCSeals == 0 || itemId == 0 || itemId > MaxValidGameItemId)
                {
                    continue;
                }

                var hasGate = entry.RequiredGrandCompanyRank.RowId != 0;
                var label = $"军票兑换（{entry.CostGCSeals.ToString("N0", CultureInfo.InvariantCulture)} 军票）";
                GetCollector(collectors, itemId).AddSpecialCurrency(label, hasGate);
            }
        }
    }

    private Dictionary<int, uint> BuildTomestoneSlotMap()
    {
        var map = new Dictionary<int, uint>();
        var sheet = this.excel.GetSheet<TomestonesItem>();
        if (sheet is null)
        {
            return map;
        }

        foreach (var row in sheet)
        {
            if (row.CurrencyInventorySlot > 0 && row.Item.RowId > 0)
            {
                map[row.CurrencyInventorySlot] = row.Item.RowId;
            }
        }

        return map;
    }

    private uint GetItemBuyPrice(uint itemId)
    {
        return this.ItemSheet.TryGetRow(itemId, out var row)
            ? row.PriceMid
            : 0u;
    }

    private sealed class ActiveShopGraph
    {
        public HashSet<uint> AllGilShopIds { get; } = [];

        public HashSet<uint> AllSpecialShopIds { get; } = [];

        public HashSet<uint> ReachableGilShops { get; } = [];

        public HashSet<uint> ReachableSpecialShops { get; } = [];

        public HashSet<uint> FateShopSpecialIds { get; } = [];

        public Dictionary<uint, string> SpecialShopNameOverrides { get; } = [];

        public Dictionary<uint, bool> ShopQuestGates { get; } = [];
    }
}
