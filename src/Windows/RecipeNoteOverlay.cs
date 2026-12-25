using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Inventory;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Recipe = Lumina.Excel.Sheets.Recipe;
using StockMate.Automation;
using Note = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote;

namespace StockMate.Windows;

internal sealed class RecipeNoteOverlay(
    Plugin plugin,
    IGameGui gameGui,
    IGameInventory gameInventory,
    IDataManager dataManager,
    IDalamudPluginInterface pluginInterface,
    Action openMainWindow)
{
    private static readonly string[] NearbyWindows =
    [
        "Inventory", "InventoryLarge", "InventoryExpansion", "InventoryBuddy", "InventoryBuddy2",
        "InventoryRetainer", "InventoryRetainerLarge", "Character", "RecipeTree", "RecipeMaterialList",
    ];

    private static readonly RecipeNoteDockMode[] Modes = Enum.GetValues<RecipeNoteDockMode>();
    private readonly List<LayoutRect> obstacles = [];
    private RecipeRestockSummary? summary;
    private List<RecipeWithdrawTask> tasks = [];
    private long revision;
    private long refreshAfter;
    private long layoutAfter;
    private long artisanCheck;
    private uint windowId;
    private bool artisan;
    private bool onlyNeeded;
    private bool recursive;
    private bool expanded;
    private bool positionDirty;
    private int count = 1;
    private string toast = string.Empty;
    private long toastUntil;
    private uint resultIconId;
    private readonly Dictionary<uint, uint> materialIcons = [];
    private RecipeDockPlacement placement;
    private (LayoutRect Book, Vector2 Screen, float Scale, RecipeNoteDockMode Mode, int Rows) layoutKey;

    public unsafe void Draw()
    {
        var config = plugin.Configuration;
        if (!config.EnableRecipeNotePanel || !plugin.Inventory.IsLoggedIn || gameGui.GameUiHidden)
            return;
        if (!RetainerAddonHelper.TryGetReadyAddon(gameGui, "RecipeNote", out var addon) || !addon->IsReady)
        {
            this.expanded = false;
            return;
        }

        var note = Note.Instance();
        if (note == null || !note->IsRecipeListReady || note->RecipeList == null || note->RecipeList->Recipes == null)
            return;
        var selected = note->RecipeList->SelectedRecipe;
        if (selected == null || selected->RecipeId == 0 || selected->ItemId == 0)
            return;

        var now = Environment.TickCount64;
        if (this.summary == null || this.summary.RecipeId != selected->RecipeId
            || this.summary.ResultItemId != selected->ItemId || this.summary.CraftCount != this.count
            || this.revision != plugin.Inventory.SnapshotRevision || now >= this.refreshAfter)
        {
            if (!this.Refresh(selected->RecipeId, selected->ItemId, now))
                return;
        }

        using var theme = UiTheme.Push(config.ThemeMode);
        var view = gameGui.GetAddonByName("RecipeNote");
        if (view.IsNull)
            return;
        var screen = ImGui.GetIO().DisplaySize;
        var book = new LayoutRect(view.X, view.Y, view.ScaledWidth, view.ScaledHeight);
        var mode = config.RecipeNoteDockMode;
        var free = mode == RecipeNoteDockMode.Free;
        var data = this.summary!;
        var layout = this.Place(book, screen, mode, data.Materials.Count, now);
        var position = new Vector2(layout.X, layout.Y);
        if (free && config.RecipeNoteX >= 0 && config.RecipeNoteY >= 0)
            position = ClampPosition(new(config.RecipeNoteX, config.RecipeNoteY), screen, layout);

        var mouseDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        ImGui.SetNextWindowPos(position, free && mouseDown ? ImGuiCond.Appearing : ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(layout.Width, layout.Height));
        var flags = ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse;
        if (!free)
            flags |= ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove;
        if (layout.IsCompactSummary)
            flags |= ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

        var show = ImGui.Begin("StockMate 备料###StockMateRecipeNote", flags);
        try
        {
            if (!show)
                return;
            this.windowId = ImGui.GetCurrentContext().CurrentWindow.ID;
            if (free)
            {
                var actual = ClampPosition(ImGui.GetWindowPos(), screen, layout);
                if (mouseDown && actual != position)
                {
                    config.RecipeNoteX = actual.X;
                    config.RecipeNoteY = actual.Y;
                    this.positionDirty = true;
                }
                if (!mouseDown && this.positionDirty)
                {
                    plugin.SaveConfiguration();
                    this.positionDirty = false;
                }
            }
            if (layout.IsCompactSummary)
                this.DrawSummary(data);
            else
                this.DrawPanel(data);

            UiFormat.DrawOrnateGoldWindowFrame(compact: layout.IsCompactSummary, drawTitleDivider: free);
            UiFormat.DrawCopyToastOverlay();
        }
        finally
        {
            ImGui.End();
        }
    }

    private static Vector2 ClampPosition(Vector2 pos, Vector2 screen, RecipeDockPlacement layout)
    {
        var min = new Vector2(UiTheme.Scaled(10f));
        return Vector2.Clamp(pos, min, Vector2.Max(min, screen - new Vector2(layout.Width, layout.Height) - min));
    }

    private bool Refresh(uint recipeId, uint resultId, long now)
    {
        if (!dataManager.GetExcelSheet<Recipe>().TryGetRow(recipeId, out var row) || row.ItemResult.RowId != resultId)
            return false;
        var ingredients = new List<RecipeIngredientSpec>();
        for (var i = 0; i < Math.Min(row.Ingredient.Count, row.AmountIngredient.Count); i++)
        {
            var id = row.Ingredient[i].RowId;
            var amount = row.AmountIngredient[i];
            if (id != 0 && amount > 0)
                ingredients.Add(new(id, amount, id is >= 2 and <= 19));
        }

        var crystals = new Dictionary<uint, int>();
        foreach (ref readonly var item in gameInventory.GetInventoryItems(GameInventoryType.Crystals))
            if (!item.IsEmpty)
                crystals[item.BaseItemId] = crystals.GetValueOrDefault(item.BaseItemId) + item.Quantity;

        var inventory = plugin.Inventory;
        var result = inventory.GetItemMetadata(resultId);
        var live = inventory.GetRetainerTargetsForAutoScan().ToDictionary(t => t.RetainerKey, t => (t.SortOrder, t.Name));
        var data = RecipeRestockPlanner.Evaluate(recipeId, resultId, result.Name, result.IconId,
            Math.Max(1, (int)row.AmountResult), this.count, ingredients, inventory.CurrentSnapshot,
            crystals, inventory.GetItemMetadata, live, inventory.SessionStartedAtUtc);
        this.tasks = RecipeRestockPlanner.BuildWithdrawTasks(data, inventory.GetItemMetadata);
        this.resultIconId = result.IconId;
        this.materialIcons.Clear();
        foreach (var line in data.Materials)
            this.materialIcons[line.ItemId] = inventory.GetItemMetadata(line.ItemId).IconId;
        this.summary = data;
        this.revision = inventory.SnapshotRevision;
        this.refreshAfter = now + 400;
        return true;
    }

    private RecipeDockPlacement Place(LayoutRect book, Vector2 screen, RecipeNoteDockMode mode, int rows, long now)
    {
        var scale = UiTheme.Scale;
        var key = (book, screen, scale, mode, rows);
        if (this.layoutKey == key && now < this.layoutAfter)
            return this.placement;

        this.layoutKey = key;
        this.layoutAfter = now + 300;
        if (now >= this.artisanCheck)
        {
            this.artisanCheck = now + 3000;
            this.artisan = pluginInterface.InstalledPlugins.Any(p => p.IsLoaded
                && string.Equals(p.InternalName, "Artisan", StringComparison.OrdinalIgnoreCase));
        }

        this.obstacles.Clear();
        if (mode is RecipeNoteDockMode.Auto or RecipeNoteDockMode.SummaryOnly)
            this.ReadObstacles(screen);
        var width = 580 * scale;
        var height = (270 + 30 * rows) * scale;
        var dock = RecipeNoteLayout.ComputePlacement(screen.X, screen.Y, book, width, height, scale,
            mode, this.artisan, this.obstacles, 480 * scale, ImGui.GetFrameHeight() + 24 * scale);
        if (dock.IsCompactSummary && this.expanded)
            dock = RecipeNoteLayout.ComputePlacement(screen.X, screen.Y, book, width, height, scale,
                book.X > screen.X - book.X - book.Width ? RecipeNoteDockMode.Left : RecipeNoteDockMode.Right, false);
        return this.placement = dock;
    }

    private void ReadObstacles(Vector2 screen)
    {
        foreach (var name in NearbyWindows)
        {
            var view = gameGui.GetAddonByName(name);
            if (!view.IsNull && view.IsVisible)
                this.obstacles.Add(new(view.X, view.Y, view.ScaledWidth, view.ScaledHeight));
        }

        var context = ImGui.GetCurrentContext();
        if (context.IsNull)
            return;
        var windows = context.Windows;
        const ImGuiWindowFlags ignore = ImGuiWindowFlags.ChildWindow | ImGuiWindowFlags.Popup
            | ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.NoMouseInputs;
        for (var i = 0; i < windows.Size; i++)
        {
            var window = windows[i];
            if (window.IsNull || window.ID == this.windowId || window.Hidden || !(window.Active || window.WasActive)
                || (window.Flags & ignore) != 0)
                continue;
            var pos = window.Pos;
            var size = window.Size;
            if (size.X < 24 || size.Y < 12 || (size.X >= screen.X * .98f && size.Y >= screen.Y * .98f)
                || !float.IsFinite(pos.X + pos.Y + size.X + size.Y))
                continue;
            this.obstacles.Add(new(pos.X, pos.Y, size.X, size.Y));
        }
    }

    private void DrawSummary(RecipeRestockSummary data)
    {
        var label = $"StockMate 备料 ×{data.CraftCount} · 背包可做 {data.DirectCraftableFromBag} 次 · 待取 {data.NeedWithdrawKinds} / 缺 {data.ShortageKinds}";
        if (ImGui.Button("展开"))
        {
            this.expanded = true;
            this.layoutAfter = 0;
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(label);
    }

    private void DrawPanel(RecipeRestockSummary data)
    {
        UiFormat.DrawGameIcon(plugin.TextureProvider, this.resultIconId, false, 20f);
        UiFormat.TryCopyItemNameOnClick(data.ResultName);
        var iconHovered = ImGui.IsItemHovered();
        ImGui.SameLine();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{data.ResultName} ×{data.YieldPerCraft * data.CraftCount}");
        UiFormat.TryCopyItemNameOnClick(data.ResultName);
        if (iconHovered || ImGui.IsItemHovered())
            ImGui.SetTooltip($"{data.ResultName}\n左键点击复制全称");
        ImGui.SameLine();
        ImGui.TextUnformatted($"背包可做 {data.DirectCraftableFromBag} 次 · 全库存 {data.TotalCraftableWithAllStock} 次");
        if (this.expanded)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("收起"))
            {
                this.expanded = false;
                this.layoutAfter = 0;
            }
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("制作次数");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(104));
        ImGui.InputInt("##recipeCount", ref this.count);
        this.count = Math.Clamp(this.count, 1, 999);
        ImGui.SameLine();
        if (ImGui.Button("+1"))
            this.count = Math.Min(999, this.count + 1);
        ImGui.SameLine();
        if (ImGui.Button("+10"))
            this.count = Math.Min(999, this.count + 10);
        ImGui.SameLine();
        ImGui.Checkbox("只看待补", ref this.onlyNeeded);
        ImGui.SameLine();
        this.DrawDockSelector();

        var tableHeight = Math.Max(UiTheme.Scaled(74), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(148));
        if (ImGui.BeginTable("##recipeMaterials", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.BordersInnerH, new Vector2(0, tableHeight)))
        {
            try
            {
                ImGui.TableSetupColumn("材料", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                ImGui.TableSetupColumn("需", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupColumn("背包", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupColumn("雇员 / 鸟包", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("待取", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupColumn("仍缺", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();
                foreach (var line in data.Materials)
                    if (!this.onlyNeeded || line.BagQuantity < line.RequiredTotal)
                        this.DrawRow(line);
            }
            finally
            {
                ImGui.EndTable();
            }
        }

        DrawCrystals(data);
        this.DrawActions(data);
    }

    private static void DrawCrystals(RecipeRestockSummary data)
    {
        if (!data.Crystals.Any())
            return;

        ImGui.TextUnformatted("水晶（背包/需）");
        foreach (var crystal in data.Crystals)
        {
            var quantity = $"{crystal.BagQuantity}/{crystal.RequiredTotal}"
                + (crystal.Shortage > 0 ? $"（缺 {crystal.Shortage}）" : "");
            ImGui.SameLine();
            if (ImGui.CalcTextSize($"{crystal.DisplayName} {quantity}").X > ImGui.GetContentRegionAvail().X)
                ImGui.NewLine();
            UiFormat.DrawCopyableItemName(crystal.DisplayName, alignToFrame: false);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{crystal.DisplayName}\n左键点击复制全称");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.TextUnformatted(quantity);
        }
    }

    private void DrawDockSelector()
    {
        var config = plugin.Configuration;
        ImGui.SetNextItemWidth(UiTheme.Scaled(112));
        if (!ImGui.BeginCombo("##recipeDock", RecipeNoteLayout.GetDockModeLabel(config.RecipeNoteDockMode)))
            return;
        try
        {
            foreach (var mode in Modes)
            {
                if (!ImGui.Selectable(RecipeNoteLayout.GetDockModeLabel(mode), mode == config.RecipeNoteDockMode))
                    continue;
                config.RecipeNoteDockMode = mode;
                this.expanded = false;
                this.layoutAfter = 0;
                plugin.SaveConfiguration();
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private void DrawRow(RecipeRestockLine line)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        UiFormat.DrawGameIcon(plugin.TextureProvider, this.materialIcons[line.ItemId], false, 18f);
        UiFormat.TryCopyItemNameOnClick(line.DisplayName);
        var hovered = ImGui.IsItemHovered();
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        UiFormat.DrawCopyableItemName(line.DisplayName, alignToFrame: false);
        hovered |= ImGui.IsItemHovered();
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(line.RequiredTotal.ToString());
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(line.BagQuantity.ToString());
        ImGui.TableNextColumn();
        ImGui.TextUnformatted($"{line.RetainerQuantity} / {line.SaddleBagQuantity}");
        if (hovered || ImGui.IsItemHovered())
        {
            var locations = line.Sources.Select(s =>
                $"{s.LocationName} ×{s.Quantity}（NQ {s.NqQuantity} / HQ {s.HqQuantity}） {s.PageSummary}"
                + (s.IsFreshThisSession ? "" : " · 本次登录未刷新"));
            var hint = hovered ? " · 左键点击复制全称" : string.Empty;
            ImGui.SetTooltip($"{line.DisplayName} · 每次需 {line.AmountPerCraft}{hint}\n{string.Join("\n", locations)}");
        }
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(line.ToWithdrawFromRetainers > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            line.ToWithdrawFromRetainers.ToString());
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(line.Shortage > 0 ? UiFormat.ColorDanger : UiFormat.ColorMuted, line.Shortage.ToString());
    }

    private void DrawActions(RecipeRestockSummary data)
    {
        if (ImGui.Button("一键加白名单"))
            this.Protect(data);
        ImGui.SameLine();
        ImGui.Checkbox("含递归子配方", ref this.recursive);
        ImGui.SameLine();
        if (ImGui.Button("打开主窗"))
            openMainWindow();

        var service = plugin.RecipeRestock;
        if (service.IsRunning || service.IsOpeningBell)
        {
            if (ImGui.Button("停止取料"))
                service.Stop();
            ImGui.SameLine();
            ImGui.ProgressBar(service.Progress, new Vector2(-1, ImGui.GetFrameHeight()), service.CurrentStepDescription);
        }
        else
        {
            ImGui.BeginDisabled(this.tasks.Count == 0 || data.CraftCount != this.count);
            if (ImGui.Button("从雇员取料到背包"))
            {
                service.TryStart(data.ResultName, this.tasks, out var message);
                this.Notify(message);
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "优先 NQ，可能整堆取出 · 保留 1 空格");
        }
        if (Environment.TickCount64 < this.toastUntil)
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, this.toast);
    }

    private void Protect(RecipeRestockSummary data)
    {
        if (this.recursive && !plugin.Knowledge.IsReady)
        {
            this.Notify("材料知识库正在构建，请稍后再试。");
            return;
        }

        var seen = new HashSet<uint> { data.ResultItemId };
        var pending = new Stack<uint>(data.Materials.Select(m => m.ItemId));
        while (pending.TryPop(out var id))
        {
            if (id == 0 || id is >= 2 and <= 19 || !seen.Add(id))
                continue;
            if (!this.recursive)
                continue;
            foreach (var recipe in plugin.Knowledge.GetCraftingRecipes(id))
                foreach (var ingredient in recipe.Ingredients)
                    if (ingredient.Amount > 0 && !seen.Contains(ingredient.ItemId))
                        pending.Push(ingredient.ItemId);
        }

        seen.Remove(data.ResultItemId);
        var added = plugin.ManualOverrides.AddProtectedRange(seen);
        if (added > 0)
            plugin.SaveConfiguration();
        this.Notify($"已检查 {seen.Count} 种材料，新增白名单 {added} 种。");
    }

    private void Notify(string text)
    {
        this.toast = text;
        this.toastUntil = Environment.TickCount64 + 3500;
    }
}
