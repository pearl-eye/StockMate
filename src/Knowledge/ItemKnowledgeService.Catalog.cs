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
    private sealed record UiCategoryCache(
        IReadOnlyList<(uint Id, string Name)> Selectable,
        IReadOnlyDictionary<uint, string> Names);

    private readonly object uiCategoryLock = new();
    private volatile UiCategoryCache? uiCategoryCache;
    private volatile ExcelSheet<ItemAction>? itemActionSheet;

    public IReadOnlyList<(uint Id, string Name)> GetSelectableUiCategories() =>
        this.EnsureUiCategoriesLoaded().Selectable;

    public string GetUiCategoryName(uint uiCategoryId)
    {
        if (uiCategoryId == 0u)
        {
            return string.Empty;
        }

        return this.EnsureUiCategoriesLoaded().Names.TryGetValue(uiCategoryId, out var name) ? name : string.Empty;
    }

    private UiCategoryCache EnsureUiCategoriesLoaded()
    {
        var cached = this.uiCategoryCache;
        if (cached is not null)
        {
            return cached;
        }

        lock (this.uiCategoryLock)
        {
            if (this.uiCategoryCache is not null)
            {
                return this.uiCategoryCache;
            }

            var list = new List<(uint Id, string Name, byte OrderMajor, byte OrderMinor)>(128);
            var map = new Dictionary<uint, string>(128);
            try
            {
                var sheet = this.dataManager.GetExcelSheet<ItemUICategory>();
                if (sheet is not null)
                {
                    foreach (var row in sheet)
                    {
                        if (row.RowId == 0u)
                        {
                            continue;
                        }

                        var name = row.Name.ToString().Trim();
                        if (string.IsNullOrEmpty(name))
                        {
                            continue;
                        }

                        map[row.RowId] = name;
                        if (row.RowId is 59u or 62u or 100u)
                        {
                            continue;
                        }

                        list.Add((row.RowId, name, row.OrderMajor, row.OrderMinor));
                    }
                }
            }
            catch (Exception ex)
            {
                this.log.Warning(ex, "[StockMate] 读取 ItemUICategory 分类表失败。");
            }

            list.Sort(static (a, b) =>
            {
                var cmp = a.OrderMajor.CompareTo(b.OrderMajor);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = a.OrderMinor.CompareTo(b.OrderMinor);
                return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
            });

            cached = new UiCategoryCache(list.Select(static x => (x.Id, x.Name)).ToList(), map);
            this.uiCategoryCache = cached;
            return cached;
        }
    }

    public IReadOnlyList<WhitelistPresetDefinition> GetWhitelistPresets()
    {
        this.EnsureCatalogAndPresetsBuilt();
        return this.whitelistPresets;
    }

    public CatalogItemEntry? GetCatalogItem(uint itemId)
    {
        this.EnsureCatalogAndPresetsBuilt();
        return this.catalogById.TryGetValue(itemId, out var entry) ? entry : null;
    }

    public uint GetItemUiCategoryId(uint itemId)
    {
        if (itemId == 0)
        {
            return 0u;
        }

        if (this.catalogBuilt && this.catalogById.TryGetValue(itemId, out var cached))
        {
            return cached.UiCategoryId;
        }

        this.itemSheet ??= this.dataManager.GetExcelSheet<Item>();
        return this.itemSheet is not null && this.itemSheet.TryGetRow(itemId, out var row)
            ? row.ItemUICategory.RowId
            : 0u;
    }

    public ItemSpecialSubtype GetItemSpecialSubtype(uint itemId, bool isMaterialInScope)
    {
        if (itemId == 0)
        {
            return ItemSpecialSubtype.None;
        }

        this.itemSheet ??= this.dataManager.GetExcelSheet<Item>();
        if (this.itemSheet is null || !this.itemSheet.TryGetRow(itemId, out var row))
        {
            return ItemSpecialSubtype.None;
        }

        var uiCatId = row.ItemUICategory.RowId;
        if (uiCatId is not (61u or 63u))
        {
            return ItemSpecialSubtype.None;
        }

        ushort actionType = 0;
        ushort actionData1 = 0;
        var actionRowId = row.ItemAction.RowId;
        if (actionRowId != 0)
        {
            this.itemActionSheet ??= this.dataManager.GetExcelSheet<ItemAction>();
            if (this.itemActionSheet is not null && this.itemActionSheet.TryGetRow(actionRowId, out var actionRow))
            {
                actionType = (ushort)actionRow.Action.RowId;
                if (actionRow.Data.Count > 1)
                {
                    actionData1 = actionRow.Data[1];
                }
            }
        }

        return ItemCategoryTaxonomy.ClassifySpecialSubtype(
            uiCatId,
            isMaterialInScope,
            row.FilterGroup,
            actionType,
            actionData1);
    }

    public int GetCatalogItemCount()
    {
        this.EnsureCatalogAndPresetsBuilt();
        return this.catalogItems.Count;
    }

    /// <summary>
    /// 在本地全量游戏物品目录中按名称或 ID 模糊检索（支持搜索玩家尚未持有的物品）。
    /// </summary>
    public List<CatalogItemEntry> SearchCatalogItems(
        string query,
        CatalogSearchCategory category,
        int maxResults = 250)
    {
        this.EnsureCatalogAndPresetsBuilt();

        var term = (query ?? string.Empty).Trim();
        var hasTerm = term.Length > 0;
        var parsedId = uint.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var idVal)
            ? idVal
            : 0u;

        var matched = new List<(CatalogItemEntry Item, int Score)>();
        foreach (var item in this.catalogItems)
        {
            if (!MatchesCatalogCategory(item, category))
            {
                continue;
            }

            if (hasTerm)
            {
                var score = ScoreCatalogMatch(item, term, parsedId);
                if (score < 0)
                {
                    continue;
                }

                matched.Add((item, score));
            }
            else
            {
                // 空搜索时按版本装等由新到旧展示热门/当前版本条目，方便直接浏览。
                matched.Add((item, 0));
            }
        }

        return matched
            .OrderByDescending(static m => m.Score)
            .ThenByDescending(static m => m.Item.ItemLevel)
            .ThenByDescending(static m => m.Item.IsMaterialInScope)
            .ThenBy(static m => m.Item.Name.Length)
            .ThenBy(static m => m.Item.Name, StringComparer.CurrentCulture)
            .Take(Math.Max(1, maxResults))
            .Select(static m => m.Item)
            .ToList();
    }

    public List<ExpandedRecipeMaterial> ExpandRecipeMaterials(
        IReadOnlyList<WhitelistPresetItem> targets,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        this.EnsureCatalogAndPresetsBuilt();
        return WhitelistPresetExpander.Expand(
            targets,
            this.GetCraftingRecipes,
            this.ResolveCatalogExpandInfo,
            includeSubRecipeMaterials,
            leafMaterialsOnly);
    }

    public List<ExpandedRecipeMaterial> ExpandSingleItemRecipeMaterials(
        uint itemId,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        this.EnsureCatalogAndPresetsBuilt();
        if (!this.catalogById.TryGetValue(itemId, out var entry) || !entry.IsCraftable)
        {
            return [];
        }

        var target = new WhitelistPresetItem(entry.ItemId, entry.Name, entry.IconId, entry.ItemLevel, entry.EquipLevel, entry.Rarity);
        return this.ExpandRecipeMaterials([target], includeSubRecipeMaterials, leafMaterialsOnly);
    }

    private (string Name, uint IconId, bool IsCrystal) ResolveCatalogExpandInfo(uint itemId)
    {
        if (this.catalogById.TryGetValue(itemId, out var entry))
        {
            return (entry.Name, entry.IconId, entry.IsCrystal);
        }

        return (this.GetItemDisplayName(itemId), 0u, this.IsCrystalItem(itemId));
    }

    private static bool MatchesCatalogCategory(CatalogItemEntry item, CatalogSearchCategory category) => category switch
    {
        CatalogSearchCategory.CraftingMaterials => item.IsMaterialInScope,
        CatalogSearchCategory.Meals => item.IsMeal,
        CatalogSearchCategory.Medicines => item.IsMedicine,
        CatalogSearchCategory.CraftableGear => item.IsGear && item.IsCraftable,
        CatalogSearchCategory.CraftableOutputs => item.IsCraftable,
        _ => true,
    };

    private static int ScoreCatalogMatch(CatalogItemEntry item, string term, uint parsedId)
    {
        if (parsedId > 0 && item.ItemId == parsedId)
        {
            return 1000;
        }

        if (string.Equals(item.Name, term, StringComparison.OrdinalIgnoreCase))
        {
            return 900;
        }

        if (item.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase))
        {
            return 700;
        }

        if (item.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return 500;
        }

        // 支持空格分词组合搜索（例如“宫廷 爱人”“4级 宝药”）。
        if (term.Contains(' ', StringComparison.Ordinal))
        {
            var tokens = term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length >= 2 && tokens.All(t => item.Name.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                return 450;
            }
        }

        if (parsedId > 0 && item.ItemId.ToString(CultureInfo.InvariantCulture).StartsWith(term, StringComparison.Ordinal))
        {
            return 300;
        }

        return -1;
    }

    private void WaitForIndexReady()
    {
        if (this.currentState.IsReady)
        {
            return;
        }

        try
        {
            this.indexBuildTask.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, "[StockMate] 等待后台知识索引完成时发生异常。");
        }
    }

    private void EnsureCatalogAndPresetsBuilt()
    {
        if (this.catalogBuilt)
        {
            return;
        }

        this.WaitForIndexReady();

        lock (this.catalogBuildLock)
        {
            if (this.catalogBuilt)
            {
                return;
            }

            var state = this.currentState;
            var startedAt = Environment.TickCount64;
            var items = new List<CatalogItemEntry>(36000);
            var byId = new Dictionary<uint, CatalogItemEntry>(36000);

            try
            {
                var sheet = this.GetItemSheet();
                var itemFoodSheet = this.dataManager.GetExcelSheet<ItemFood>();
                var uiCategoryNameCache = new Dictionary<uint, string>();

                if (sheet is not null)
                {
                    foreach (var row in sheet)
                    {
                        var itemId = row.RowId;
                        if (itemId == 0 || itemId > MaxValidGameItemId)
                        {
                            continue;
                        }

                        var name = row.Name.ToString().Trim();
                        if (string.IsNullOrEmpty(name))
                        {
                            continue;
                        }

                        var uiCatId = row.ItemUICategory.RowId;
                        if (!uiCategoryNameCache.TryGetValue(uiCatId, out var uiCatName))
                        {
                            uiCatName = row.ItemUICategory.ValueNullable?.Name.ToString().Trim() ?? string.Empty;
                            uiCategoryNameCache[uiCatId] = uiCatName;
                        }

                        var (isCrystal, isGear, _, isMeal, isMedicine, isMaterial) =
                            ClassifyItemScope(row, state.RecipeIngredientIds.Contains(itemId), out _);
                        var isCraftable = state.RecipesByResultItem.ContainsKey(itemId);

                        var itemLevel = row.LevelItem.RowId;
                        var gearRole = CraftedGearRole.None;
                        if (isGear && isCraftable && itemLevel >= 50u)
                        {
                            gearRole = ClassifyCraftedGearRole(row);
                        }

                        var isBurstTincture = false;
                        var isDoHlDraught = false;
                        if (isMedicine && isCraftable && row.ItemAction.RowId != 0)
                        {
                            ClassifyCraftedMedicine(row, itemFoodSheet, out isBurstTincture, out isDoHlDraught);
                        }

                        var entry = new CatalogItemEntry(
                            itemId,
                            name,
                            row.Icon,
                            itemLevel,
                            row.LevelEquip,
                            row.Rarity,
                            uiCatId,
                            uiCatName,
                            isCraftable,
                            isMaterial,
                            isMeal,
                            isMedicine,
                            isGear,
                            isCrystal,
                            isBurstTincture,
                            isDoHlDraught,
                            gearRole);

                        items.Add(entry);
                        byId[itemId] = entry;
                    }
                }
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[StockMate] 构建全物品检索目录与版本预设失败。");
            }

            this.catalogItems = items;
            this.catalogById = byId;
            this.whitelistPresets = WhitelistPresetCatalogBuilder.Build(items);
            this.catalogBuilt = true;

            var elapsed = Environment.TickCount64 - startedAt;
            this.log.Information(
                $"[StockMate] 全物品目录与版本预设构建完成（{elapsed} ms）：可检索物品 {items.Count} 种，动态识别预设 {this.whitelistPresets.Count} 个。");
        }
    }

    private static CraftedGearRole ClassifyCraftedGearRole(Item row)
    {
        for (var i = 0; i < row.BaseParam.Count; i++)
        {
            var bpId = row.BaseParam[i].RowId;
            if (bpId is 10u or 11u or 70u or 71u or 72u or 73u)
            {
                return CraftedGearRole.CrafterGatherer;
            }
        }

        var cjcNullable = row.ClassJobCategory.ValueNullable;
        if (!cjcNullable.HasValue)
        {
            return CraftedGearRole.None;
        }

        var cjc = cjcNullable.Value;
        var hasCrafter = cjc.CRP || cjc.BSM || cjc.ARM || cjc.GSM || cjc.LTW || cjc.WVR || cjc.ALC || cjc.CUL;
        var hasGatherer = cjc.MIN || cjc.BTN || cjc.FSH;
        var hasCombat = cjc.GLA || cjc.PGL || cjc.MRD || cjc.LNC || cjc.ARC || cjc.CNJ || cjc.THM
            || cjc.PLD || cjc.MNK || cjc.WAR || cjc.DRG || cjc.BRD || cjc.WHM || cjc.BLM
            || cjc.ACN || cjc.SMN || cjc.SCH || cjc.ROG || cjc.NIN || cjc.MCH || cjc.DRK
            || cjc.AST || cjc.SAM || cjc.RDM || cjc.GNB || cjc.DNC || cjc.RPR || cjc.SGE
            || cjc.VPR || cjc.PCT;

        if ((hasCrafter || hasGatherer) && !hasCombat)
        {
            return CraftedGearRole.CrafterGatherer;
        }

        if (hasCombat && !hasCrafter && !hasGatherer)
        {
            return CraftedGearRole.Combat;
        }

        return CraftedGearRole.None;
    }

    private static void ClassifyCraftedMedicine(
        Item row,
        ExcelSheet<ItemFood>? itemFoodSheet,
        out bool isCombatBurstTincture,
        out bool isCrafterGathererDraught)
    {
        isCombatBurstTincture = false;
        isCrafterGathererDraught = false;

        var actionNullable = row.ItemAction.ValueNullable;
        if (!actionNullable.HasValue)
        {
            return;
        }

        var action = actionNullable.Value;
        // Action 846 + Data[0] == 49 (强化药 Status)
        if (action.Action.RowId != 846u || action.Data.Count < 3 || action.Data[0] != 49u)
        {
            return;
        }

        var foodId = (uint)action.Data[1];
        var durationSeconds = action.Data[2];
        if (foodId == 0u || itemFoodSheet is null || !itemFoodSheet.TryGetRow(foodId, out var food))
        {
            return;
        }

        var hasCombatMainStat = false;
        var hasDoHlStat = false;
        for (var i = 0; i < food.Params.Count; i++)
        {
            var bp = food.Params[i].BaseParam.RowId;
            if (bp is 1u or 2u or 3u or 4u or 5u)
            {
                hasCombatMainStat = true;
            }
            else if (bp is 10u or 11u or 70u or 71u or 72u or 73u)
            {
                hasDoHlStat = true;
            }
        }

        if (durationSeconds <= 60 && hasCombatMainStat)
        {
            isCombatBurstTincture = true;
        }
        else if (durationSeconds >= 300 && hasDoHlStat)
        {
            isCrafterGathererDraught = true;
        }
    }
}
