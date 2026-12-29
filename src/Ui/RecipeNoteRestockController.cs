using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using StockMate.Automation;
using StockMate.Inventory;
using Note = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote;
using Recipe = Lumina.Excel.Sheets.Recipe;

namespace StockMate.Ui;

/// <summary>
/// 制作笔记（RecipeNote）贴边备料面板的共享纯业务控制器（零 ImGui、零 AddonToolkit）：
/// 同时驱动 ImGui 备料窗（回退/自由拖动）与 AddonToolkit 原生附着窗，保证双端状态、缓存与行为完全一致。
/// </summary>
internal sealed class RecipeNoteRestockController
{
    private readonly Plugin plugin;
    private readonly IGameGui gameGui;
    private readonly IGameInventory gameInventory;
    private readonly IDataManager dataManager;
    private readonly IDalamudPluginInterface pluginInterface;

    private Dictionary<uint, RecipeSubRecipeSpec>? subRecipes;
    private IReadOnlyList<RecipeRestockLine> missingMaterials = [];
    private bool lastEvaluatedRecursive;
    private RecipeRestockSummary? summary;
    private List<RecipeWithdrawTask> tasks = [];
    private uint resultIconId;
    private long snapshotRevision = -1;
    private long refreshAfterTick;
    private long artisanCheckTick;
    private bool artisanLoaded;
    private int craftCount = 1;
    private bool onlyNeeded;
    private bool recursiveProtect;
    private bool expandedFromSummary;
    private string toastMessage = string.Empty;
    private long toastUntilTick;
    private long stateVersion;

    public RecipeNoteRestockController(
        Plugin plugin,
        IGameGui gameGui,
        IGameInventory gameInventory,
        IDataManager dataManager,
        IDalamudPluginInterface pluginInterface)
    {
        this.plugin = plugin;
        this.gameGui = gameGui;
        this.gameInventory = gameInventory;
        this.dataManager = dataManager;
        this.pluginInterface = pluginInterface;
    }

    public RecipeRestockSummary? Summary => this.summary;

    public IReadOnlyList<RecipeWithdrawTask> Tasks => this.tasks;

    public uint ResultIconId => this.resultIconId;

    public long StateVersion => this.stateVersion;

    public int CraftCount => this.craftCount;

    public bool OnlyNeeded
    {
        get => this.onlyNeeded;
        set
        {
            if (this.onlyNeeded != value)
            {
                this.onlyNeeded = value;
                this.stateVersion++;
            }
        }
    }

    public bool RecursiveProtect
    {
        get => this.recursiveProtect;
        set
        {
            if (this.recursiveProtect != value)
            {
                this.recursiveProtect = value;
                this.refreshAfterTick = 0;
                this.stateVersion++;
            }
        }
    }

    public bool ExpandedFromSummary
    {
        get => this.expandedFromSummary;
        set
        {
            if (this.expandedFromSummary != value)
            {
                this.expandedFromSummary = value;
                this.stateVersion++;
            }
        }
    }

    public string ActiveToastMessage
        => Environment.TickCount64 < this.toastUntilTick ? this.toastMessage : string.Empty;

    public bool IsArtisanLoaded(long nowTick)
    {
        if (nowTick >= this.artisanCheckTick)
        {
            this.artisanCheckTick = nowTick + 3000;
            this.artisanLoaded = this.pluginInterface.InstalledPlugins.Any(p => p.IsLoaded
                && string.Equals(p.InternalName, "Artisan", StringComparison.OrdinalIgnoreCase));
        }

        return this.artisanLoaded;
    }

    public void SetCraftCount(int value)
    {
        var clamped = Math.Clamp(value, 1, 999);
        if (this.craftCount != clamped)
        {
            this.craftCount = clamped;
            this.refreshAfterTick = 0;
            this.stateVersion++;
        }
    }

    public void AdjustCraftCount(int delta)
        => this.SetCraftCount(this.craftCount + delta);

    public void SetDockMode(RecipeNoteDockMode mode)
    {
        var config = this.plugin.Configuration;
        if (config.RecipeNoteDockMode == mode)
        {
            return;
        }

        config.RecipeNoteDockMode = mode;
        this.expandedFromSummary = false;
        this.plugin.SaveConfiguration();
        this.stateVersion++;
    }

    public void Notify(string message, int durationMs = 3500)
    {
        this.toastMessage = message;
        this.toastUntilTick = Environment.TickCount64 + durationMs;
        this.stateVersion++;
    }

    public unsafe bool HasSelectedRecipeReady()
    {
        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, "RecipeNote", out var addon) || !addon->IsReady)
        {
            this.expandedFromSummary = false;
            return false;
        }

        var note = Note.Instance();
        if (note == null || !note->IsRecipeListReady || note->RecipeList == null || note->RecipeList->Recipes == null)
        {
            return false;
        }

        var selected = note->RecipeList->SelectedRecipe;
        return selected != null && selected->RecipeId != 0 && selected->ItemId != 0;
    }

    public unsafe bool TrySyncSelectedRecipe(long nowTick, out RecipeRestockSummary data)
    {
        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, "RecipeNote", out var addon) || !addon->IsReady)
        {
            this.expandedFromSummary = false;
            data = default!;
            return false;
        }

        var note = Note.Instance();
        if (note == null || !note->IsRecipeListReady || note->RecipeList == null || note->RecipeList->Recipes == null)
        {
            data = default!;
            return false;
        }

        var selected = note->RecipeList->SelectedRecipe;
        if (selected == null || selected->RecipeId == 0 || selected->ItemId == 0)
        {
            data = default!;
            return false;
        }

        if (this.summary == null
            || this.summary.RecipeId != selected->RecipeId
            || this.summary.ResultItemId != selected->ItemId
            || this.summary.CraftCount != this.craftCount
            || this.lastEvaluatedRecursive != this.recursiveProtect
            || this.snapshotRevision != this.plugin.Inventory.SnapshotRevision
            || nowTick >= this.refreshAfterTick)
        {
            if (!this.RefreshCore(selected->RecipeId, selected->ItemId, nowTick))
            {
                data = default!;
                return false;
            }
        }

        data = this.summary!;
        return true;
    }

    public IReadOnlyList<RecipeRestockLine> GetVisibleMaterials(RecipeRestockSummary data)
        => this.onlyNeeded ? this.missingMaterials : data.Materials;

    public void ProtectMaterials(RecipeRestockSummary data)
    {
        var seen = new HashSet<uint> { data.ResultItemId };
        var pending = new Stack<uint>(data.Materials.Where(static m => !m.IsCrystal).Select(static m => m.ItemId));
        while (pending.TryPop(out var id))
        {
            if (id == 0 || id is >= 2 and <= 19 || !seen.Add(id))
            {
                continue;
            }

            if (!this.recursiveProtect)
            {
                continue;
            }

            var recipes = this.plugin.Knowledge.GetCraftingRecipes(id);
            if (recipes.Count == 0 && this.subRecipes != null && this.subRecipes.TryGetValue(id, out var subRecipe))
            {
                foreach (var item in subRecipe.Ingredients)
                {
                    if (!item.IsCrystal && !seen.Contains(item.ItemId))
                        pending.Push(item.ItemId);
                }
            }

            foreach (var recipe in recipes)
            {
                foreach (var ingredient in recipe.Ingredients)
                {
                    if (ingredient.Amount > 0 && !seen.Contains(ingredient.ItemId))
                    {
                        pending.Push(ingredient.ItemId);
                    }
                }
            }
        }

        seen.Remove(data.ResultItemId);
        var result = this.plugin.AddToWhitelist(seen);
        var groupName = this.plugin.ManualOverrides.DefaultGroup.Name;
        this.Notify(result.Changed
            ? $"已将 {result.AddedToGroupCount} 种材料加入「{groupName}」，其中新增保护 {result.NewlyProtectedCount} 种。"
            : $"没有需要加入「{groupName}」的材料。");
    }

    public bool CanStartWithdraw(RecipeRestockSummary data)
        => this.tasks.Count > 0 && data.CraftCount == this.craftCount && this.lastEvaluatedRecursive == this.recursiveProtect;

    public void StartWithdraw(RecipeRestockSummary data)
    {
        this.plugin.RecipeRestock.TryStart(data.ResultName, this.tasks, out var message);
        this.Notify(message);
    }

    public void StopWithdraw()
    {
        this.plugin.RecipeRestock.Stop();
        this.stateVersion++;
    }

    public static string FormatMaterialName(RecipeRestockLine line)
        => line.Depth > 0 ? new string(' ', line.Depth * 2) + "└ " + line.DisplayName : line.DisplayName;

    public static string FormatMaterialTooltip(RecipeRestockLine line, int craftCount, bool includeCopyHint)
    {
        var locations = line.Sources.Select(static s =>
        {
            var freshnessNote = s.Freshness switch
            {
                InventoryDataFreshness.Current => string.Empty,
                InventoryDataFreshness.Partial => " · 部分页面为历史记录",
                InventoryDataFreshness.Unconfirmed => " · 未确认记录",
                _ => " · 本次登录前的记录",
            };
            return $"{s.LocationName} ×{s.Quantity}（普通品质 {s.NqQuantity} / 高品质 {s.HqQuantity}） {s.PageSummary}{freshnessNote}";
        });
        var hint = includeCopyHint ? " · 左键点击可复制名称" : string.Empty;
        var body = line.IsCrystal ? $"背包 ×{line.BagQuantity}" : string.Join("\n", locations);
        var need = line.Depth > 0
            ? $"用于制作半成品 · 制作 {craftCount} 次共需 {line.RequiredTotal} 件"
            : line.RequiredTotal != line.AmountPerCraft * craftCount
                ? $"含半成品用料 · 制作 {craftCount} 次共需 {line.RequiredTotal} 件"
                : $"每次制作需要 {line.AmountPerCraft} 件";
        return $"{line.DisplayName} · {need}{hint}\n{(body.Length == 0 ? "暂无库存记录" : body)}";
    }

    public static string FormatCrystalsInline(RecipeRestockSummary data)
    {
        if (data.Crystals.Count == 0)
        {
            return string.Empty;
        }

        var parts = new string[data.Crystals.Count];
        for (var i = 0; i < data.Crystals.Count; i++)
        {
            var c = data.Crystals[i];
            parts[i] = $"{c.DisplayName} {c.BagQuantity}/{c.RequiredTotal}"
                + (c.Shortage > 0 ? $"（缺少 {c.Shortage}）" : string.Empty);
        }

        return $"水晶（背包 / 需求）：{string.Join("  ·  ", parts)}";
    }

    private Dictionary<uint, RecipeSubRecipeSpec> BuildSubRecipes()
    {
        var selected = new Dictionary<uint, Recipe>();
        foreach (var recipe in this.dataManager.GetExcelSheet<Recipe>())
        {
            var id = recipe.ItemResult.RowId;
            if (id == 0 || id is >= 2 and <= 19 || recipe.AmountResult == 0)
                continue;
            if (!selected.TryGetValue(id, out var current) || Rank(recipe).CompareTo(Rank(current)) < 0)
                selected[id] = recipe;
        }

        return selected.ToDictionary(pair => pair.Key, pair =>
            new RecipeSubRecipeSpec(pair.Key, pair.Value.AmountResult, ReadIngredients(pair.Value)));

        static (bool Quest, bool Expert, uint RowId) Rank(Recipe recipe)
            => (recipe.Quest.RowId != 0, recipe.IsExpert, recipe.RowId);
    }

    private static IReadOnlyList<RecipeIngredientSpec> ReadIngredients(Recipe row)
    {
        var ingredients = new List<RecipeIngredientSpec>();
        for (var i = 0; i < Math.Min(row.Ingredient.Count, row.AmountIngredient.Count); i++)
        {
            var id = row.Ingredient[i].RowId;
            var amount = row.AmountIngredient[i];
            if (id != 0 && amount > 0)
            {
                ingredients.Add(new(id, amount, id is >= 2 and <= 19));
            }
        }

        return ingredients;
    }

    private bool RefreshCore(uint recipeId, uint resultId, long nowTick)
    {
        if (!this.dataManager.GetExcelSheet<Recipe>().TryGetRow(recipeId, out var row) || row.ItemResult.RowId != resultId)
            return false;

        var ingredients = ReadIngredients(row);
        if (this.recursiveProtect)
        {
            var recipes = this.subRecipes ??= this.BuildSubRecipes();
            ingredients = RecipeRestockPlanner.ExpandIngredients(resultId, this.craftCount, ingredients,
                id => recipes.GetValueOrDefault(id));
        }

        var crystals = new Dictionary<uint, int>();
        foreach (ref readonly var item in this.gameInventory.GetInventoryItems(GameInventoryType.Crystals))
        {
            if (!item.IsEmpty)
            {
                crystals[item.BaseItemId] = crystals.GetValueOrDefault(item.BaseItemId) + item.Quantity;
            }
        }

        var inventory = this.plugin.Inventory;
        var result = inventory.GetItemMetadata(resultId);
        var liveContext = inventory.GetLiveContext();
        var live = liveContext.LiveRetainers?.ToDictionary(
            static pair => pair.Key,
            static pair => (pair.Value.SortOrder, pair.Value.Name),
            StringComparer.Ordinal);
        var data = RecipeRestockPlanner.Evaluate(
            recipeId,
            resultId,
            result.Name,
            result.IconId,
            Math.Max(1, (int)row.AmountResult),
            this.craftCount,
            ingredients,
            inventory.CurrentSnapshot,
            crystals,
            inventory.GetItemMetadata,
            live,
            inventory.SessionStartedAtUtc,
            liveContext);

        this.tasks = RecipeRestockPlanner.BuildWithdrawTasks(data, inventory.GetItemMetadata);
        this.resultIconId = result.IconId;
        this.missingMaterials = data.Materials.Where(static line => line.BagQuantity < line.RequiredTotal).ToArray();
        this.lastEvaluatedRecursive = this.recursiveProtect;
        this.summary = data;
        this.snapshotRevision = inventory.SnapshotRevision;
        this.refreshAfterTick = nowTick + 400;
        this.stateVersion++;
        return true;
    }
}
