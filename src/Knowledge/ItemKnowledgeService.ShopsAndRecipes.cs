using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Rules;

namespace StockMate.Knowledge;

public sealed partial class ItemKnowledgeService
{
    private void BuildRecipeIndex(KnowledgeIndexState target)
    {
        var recipeSheet = this.dataManager.GetExcelSheet<Recipe>();
        if (recipeSheet is null)
        {
            return;
        }

        var sheet = this.GetItemSheet();
        var rawUsages = new List<RawRecipeUsageRecord>(32768);
        var craftJobNameCache = new Dictionary<uint, string>();
        var resultMetaCache = new Dictionary<uint, (string Name, uint IconId)>();

        foreach (var recipe in recipeSheet)
        {
            var resultId = recipe.ItemResult.RowId;
            if (resultId > 0)
            {
                target.CraftableItemIds.Add(resultId);
            }

            var ingredientCount = Math.Min(recipe.Ingredient.Count, recipe.AmountIngredient.Count);
            Dictionary<uint, int>? nonCrystalIngredients = null;
            var isQuestExclusive = recipe.Quest.RowId != 0;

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

                target.RecipeIngredientIds.Add(ingredientId);

                if (resultId > 0 && !this.IsCrystalItem(ingredientId))
                {
                    nonCrystalIngredients ??= [];
                    nonCrystalIngredients.TryGetValue(ingredientId, out var existingAmount);
                    nonCrystalIngredients[ingredientId] = existingAmount + amount;
                }
            }

            if (resultId == 0 || nonCrystalIngredients is not { Count: > 0 })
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
                craftJobName = recipe.CraftType.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                craftJobNameCache[craftTypeId] = craftJobName;
            }

            if (!resultMetaCache.TryGetValue(resultId, out var resultMeta))
            {
                if (sheet is not null && sheet.TryGetRow(resultId, out var resultItemRow))
                {
                    resultMeta = (resultItemRow.Name.ExtractText().Trim(), resultItemRow.Icon);
                }
                else
                {
                    resultMeta = (string.Empty, 0u);
                }

                resultMetaCache[resultId] = resultMeta;
            }

            foreach (var (ingredientId, totalAmount) in nonCrystalIngredients)
            {
                rawUsages.Add(new RawRecipeUsageRecord(
                    ingredientId,
                    resultId,
                    resultMeta.Name,
                    resultMeta.IconId,
                    recipeLevel,
                    stars,
                    totalAmount,
                    craftJobName,
                    requiresMasterBook,
                    isExpert,
                    isQuestExclusive));
            }

            if (!isQuestExclusive)
            {
                if (!target.RecipesByResultItem.TryGetValue(resultId, out var list))
                {
                    list = [];
                    target.RecipesByResultItem[resultId] = list;
                }

                var entries = nonCrystalIngredients
                    .Select(static pair => new RecipeIngredientEntry(pair.Key, pair.Value))
                    .ToArray();

                // 去重完全一致的配方原料组合（例如锻铁匠与铸甲匠同配方的金属锭）。
                var alreadyExists = list.Any(existing =>
                    existing.Ingredients.Count == entries.Length
                    && existing.Ingredients.All(e => nonCrystalIngredients.TryGetValue(e.ItemId, out var amt) && amt == e.Amount));
                if (!alreadyExists)
                {
                    list.Add(new CraftingRecipeInfo(
                        recipe.RowId,
                        resultId,
                        Math.Max(1, (int)recipe.AmountResult),
                        requiresMasterBook,
                        entries));
                }
            }
        }

        target.UsageByItem = MaterialUsageIndexBuilder.Build(rawUsages);
    }

    private ActiveShopGraph BuildActiveShopGraph()
    {
        var graph = new ActiveShopGraph();

        var gilShopSheet = this.dataManager.GetExcelSheet<GilShop>();
        var specialShopSheet = this.dataManager.GetExcelSheet<SpecialShop>();
        var topicSelectSheet = this.dataManager.GetExcelSheet<TopicSelect>();
        var preHandlerSheet = this.dataManager.GetExcelSheet<PreHandler>();
        var customTalkSheet = this.dataManager.GetExcelSheet<CustomTalk>();
        var customTalkNestSheet = this.dataManager.GetSubrowExcelSheet<CustomTalkNestHandlers>();
        var inclusionShopSheet = this.dataManager.GetExcelSheet<InclusionShop>();
        var inclusionSeriesSheet = this.dataManager.GetSubrowExcelSheet<InclusionShopSeries>();
        var fateShopSheet = this.dataManager.GetExcelSheet<FateShop>();
        var enpcSheet = this.dataManager.GetExcelSheet<ENpcBase>();

        if (gilShopSheet is not null)
        {
            foreach (var row in gilShopSheet)
            {
                if (row.RowId != 0)
                {
                    graph.AllGilShopIds.Add(row.RowId);
                }
            }
        }

        if (specialShopSheet is not null)
        {
            foreach (var row in specialShopSheet)
            {
                if (row.RowId != 0)
                {
                    graph.AllSpecialShopIds.Add(row.RowId);
                }
            }
        }

        // 双色宝石商店（FateShop -> SpecialShop）
        if (fateShopSheet is not null)
        {
            foreach (var fateShop in fateShopSheet)
            {
                foreach (var ssRef in fateShop.SpecialShop)
                {
                    if (ssRef.RowId != 0)
                    {
                        graph.FateShopSpecialIds.Add(ssRef.RowId);
                        graph.ReachableSpecialShops.Add(ssRef.RowId);
                    }
                }
            }
        }

        // InclusionShop -> Category -> InclusionShopSeries -> SpecialShop（工票/神典石/特殊交换）
        if (inclusionShopSheet is not null && inclusionSeriesSheet is not null)
        {
            foreach (var incShop in inclusionShopSheet)
            {
                var shopName = incShop.ShopName.ExtractText().Trim();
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

                    var catName = cat.Value.Name.ExtractText().Trim();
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
        }

        if (enpcSheet is not null)
        {
            var visitedHandlers = new HashSet<uint>();
            foreach (var npc in enpcSheet)
            {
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
        }

        return graph;
    }

    private static void ResolveShopHandler(
        uint handlerId,
        int depth,
        HashSet<uint> visitedHandlers,
        ActiveShopGraph graph,
        ExcelSheet<TopicSelect>? topicSelectSheet,
        ExcelSheet<PreHandler>? preHandlerSheet,
        ExcelSheet<CustomTalk>? customTalkSheet,
        SubrowExcelSheet<CustomTalkNestHandlers>? customTalkNestSheet,
        ExcelSheet<FateShop>? fateShopSheet)
    {
        if (handlerId == 0 || depth > 4)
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

        if (!visitedHandlers.Add(handlerId))
        {
            return;
        }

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

    private void IndexGilShops(ActiveShopGraph graph, Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var gilShopSheet = this.dataManager.GetExcelSheet<GilShop>();
        var gilShopItemSheet = this.dataManager.GetSubrowExcelSheet<GilShopItem>();
        if (gilShopSheet is null || gilShopItemSheet is null)
        {
            return;
        }

        var filterByReachable = graph.ReachableGilShops.Count > 0;
        foreach (var shopSubrows in gilShopItemSheet)
        {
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

            var shopName = shop.Name.ExtractText().Trim();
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

    private void IndexSpecialShops(ActiveShopGraph graph, Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var specialShopSheet = this.dataManager.GetExcelSheet<SpecialShop>();
        if (specialShopSheet is null)
        {
            return;
        }

        var tomestoneSlotMap = this.BuildTomestoneSlotMap();
        var filterByReachable = graph.ReachableSpecialShops.Count > 0;

        foreach (var shop in specialShopSheet)
        {
            if (shop.RowId == 0 || shop.RequiredFestival.RowId != 0)
            {
                continue;
            }

            var isFateShop = graph.FateShopSpecialIds.Contains(shop.RowId);
            if (filterByReachable && !isFateShop && !graph.ReachableSpecialShops.Contains(shop.RowId))
            {
                continue;
            }

            var rawShopName = shop.Name.ExtractText().Trim();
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
                var validCosts = new List<(uint ResolvedItemId, uint Count, bool IsKnownGil)>();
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
                    validCosts.Add((resolvedCostId, cost.CurrencyCost, isGil));
                }

                if (validCosts.Count == 0)
                {
                    continue;
                }

                var isPureGilListing = validCosts.All(static c => c.IsKnownGil);
                var hasGate = shopHasGate
                    || listing.Quest.RowId != 0
                    || listing.AchievementUnlock.RowId != 0;

                var costText = string.Join(
                    " + ",
                    validCosts.Select(c => c.IsKnownGil
                        ? $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)} 金币"
                        : c.ResolvedItemId <= 10
                            ? $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)} 枚特殊货币"
                            : $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)}×{this.GetItemDisplayName(c.ResolvedItemId)}"));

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
                        var total = validCosts.Sum(static cost => (long)cost.Count);
                        var count = Math.Max(1L, (long)recv.ReceiveCount);
                        var unitPrice = (uint)Math.Min(uint.MaxValue, (total + count - 1) / count);
                        collector.AddGilShop($"{shopName}（{costText}）", hasGate, unitPrice);
                    }
                    else
                    {
                        collector.AddSpecialCurrency($"{shopName}（{costText}）", hasGate);
                    }
                }
            }
        }
    }

    private void IndexGcScripShops(Dictionary<uint, RawItemEvidenceCollector> collectors)
    {
        var gcShopSheet = this.dataManager.GetSubrowExcelSheet<GCScripShopItem>();
        if (gcShopSheet is null)
        {
            return;
        }

        foreach (var categorySubrows in gcShopSheet)
        {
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
        var sheet = this.dataManager.GetExcelSheet<TomestonesItem>();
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
        var sheet = this.GetItemSheet();
        return sheet is not null && sheet.TryGetRow(itemId, out var row)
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
