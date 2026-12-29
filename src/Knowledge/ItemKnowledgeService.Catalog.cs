using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
                var sheet = this.excel.GetSheet<ItemUICategory>();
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
                list.Clear();
                map.Clear();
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

    private sealed record CatalogSnapshot(
        CatalogSearchIndex Index,
        IReadOnlyDictionary<uint, CatalogItemEntry> ById,
        IReadOnlyList<WhitelistPresetDefinition> Presets);

    public bool HasCatalogFailed => this.HasFailed || this.catalog.Status == IndexBuildStatus.Failed;

    public bool EnsureCatalogReady() => this.RequestCatalog() is not null;

    private CatalogSnapshot? RequestCatalog()
    {
        var snapshot = this.catalog.Value;
        if (snapshot is null && this.IsReady && this.catalog.Status == IndexBuildStatus.NotStarted)
        {
            _ = this.catalog.Start();
        }

        return snapshot;
    }

    public IReadOnlyList<WhitelistPresetDefinition> GetWhitelistPresets() =>
        this.RequestCatalog()?.Presets ?? [];

    public CatalogItemEntry? GetCatalogItem(uint itemId) =>
        this.RequestCatalog()?.ById.GetValueOrDefault(itemId);

    public uint GetItemUiCategoryId(uint itemId)
    {
        if (itemId == 0)
        {
            return 0u;
        }

        if (this.catalog.Value is { } snapshot && snapshot.ById.TryGetValue(itemId, out var cached))
        {
            return cached.UiCategoryId;
        }

        return this.ItemSheet.TryGetRow(itemId, out var row)
            ? row.ItemUICategory.RowId
            : 0u;
    }

    public ItemSpecialSubtype GetItemSpecialSubtype(uint itemId, bool isMaterialInScope)
    {
        if (itemId == 0)
        {
            return ItemSpecialSubtype.None;
        }

        if (!this.ItemSheet.TryGetRow(itemId, out var row))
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
            this.itemActionSheet ??= this.excel.GetSheet<ItemAction>();
            if (this.itemActionSheet.TryGetRow(actionRowId, out var actionRow))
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

    public int GetCatalogItemCount() => this.RequestCatalog()?.ById.Count ?? 0;

    /// <summary>
    /// 按名称或 ID 模糊检索全部游戏物品。界面调用前通过 EnsureCatalogReady 检查加载状态。
    /// </summary>
    public List<CatalogItemEntry> SearchCatalogItems(
        string query,
        CatalogSearchCategory category,
        int maxResults = 250) =>
        this.RequestCatalog()?.Index.Search(query, category, maxResults) ?? [];

    public List<ExpandedRecipeMaterial> ExpandRecipeMaterials(
        IReadOnlyList<WhitelistPresetItem> targets,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        if (this.RequestCatalog() is not { } snapshot)
        {
            return [];
        }

        return WhitelistPresetExpander.Expand(
            targets,
            this.GetCraftingRecipes,
            id => snapshot.ById.TryGetValue(id, out var item)
                ? (item.Name, item.IconId, item.IsCrystal)
                : (this.GetItemDisplayName(id), 0u, this.IsCrystalItem(id)),
            includeSubRecipeMaterials,
            leafMaterialsOnly);
    }

    public List<ExpandedRecipeMaterial> ExpandSingleItemRecipeMaterials(
        uint itemId,
        bool includeSubRecipeMaterials = true,
        bool leafMaterialsOnly = false)
    {
        if (this.GetCatalogItem(itemId) is not { IsCraftable: true } entry)
        {
            return [];
        }

        var target = new WhitelistPresetItem(entry.ItemId, entry.Name, entry.IconId, entry.ItemLevel, entry.EquipLevel, entry.Rarity);
        return this.ExpandRecipeMaterials([target], includeSubRecipeMaterials, leafMaterialsOnly);
    }

    private CatalogSnapshot BuildCatalog(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = this.index.Value!;
        var startedAt = Environment.TickCount64;
        var sheet = this.ItemSheet;
        var items = new List<CatalogItemEntry>(sheet.Count);
        var byId = new Dictionary<uint, CatalogItemEntry>(sheet.Count);
        var itemFoodSheet = this.excel.GetSheet<ItemFood>();
        var uiCategoryNameCache = new Dictionary<uint, string>();

        foreach (var row in sheet)
        {
            token.ThrowIfCancellationRequested();
            var itemId = row.RowId;
            if (itemId == 0 || itemId > MaxValidGameItemId)
            {
                continue;
            }

            var name = this.GetRawItemName(row);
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
                gearRole)
            {
                IsAlwaysCollectable = row.AlwaysCollectable,
            };

            items.Add(entry);
            byId.Add(itemId, entry);
        }

        token.ThrowIfCancellationRequested();
        var presets = WhitelistPresetCatalogBuilder.Build(items);
        token.ThrowIfCancellationRequested();
        var search = new CatalogSearchIndex(items);
        token.ThrowIfCancellationRequested();

        var elapsed = Environment.TickCount64 - startedAt;
        this.log.Information(
            $"[StockMate] 全物品目录与版本预设构建完成（{elapsed} ms）：可检索物品 {items.Count} 种，动态识别预设 {presets.Count} 个。");
        return new CatalogSnapshot(search, byId, presets);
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
