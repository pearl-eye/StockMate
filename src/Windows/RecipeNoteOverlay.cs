using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using StockMate.Automation;
using StockMate.Ui;

namespace StockMate.Windows;

/// <summary>
/// 制作笔记（RecipeNote）贴边备料面板的 ImGui 视图（用于 ImGui 模式、自动回退态与“自由拖动”停靠模式），
/// 与原生 <c>RecipeNoteAddon</c> 共享同一份 <see cref="RecipeNoteRestockController"/>。
/// </summary>
internal sealed class RecipeNoteOverlay(
    Plugin plugin,
    IGameGui gameGui,
    RecipeNoteRestockController controller,
    Action openMainWindow)
{
    private static readonly string[] NearbyWindows =
    [
        "Inventory", "InventoryLarge", "InventoryExpansion", "InventoryBuddy", "InventoryBuddy2",
        "InventoryRetainer", "InventoryRetainerLarge", "Character", "RecipeTree", "RecipeMaterialList",
    ];

    private static readonly RecipeNoteDockMode[] Modes = Enum.GetValues<RecipeNoteDockMode>();
    private readonly List<LayoutRect> obstacles = [];
    private long layoutAfter;
    private uint windowId;
    private bool positionDirty;
    private RecipeDockPlacement placement;
    private (LayoutRect Book, Vector2 Screen, float Scale, RecipeNoteDockMode Mode, int Rows) layoutKey;

    public unsafe void Draw()
    {
        var config = plugin.Configuration;
        if (!config.EnableRecipeNotePanel || !plugin.Inventory.IsLoggedIn || gameGui.GameUiHidden)
            return;

        var now = Environment.TickCount64;
        if (!controller.TrySyncSelectedRecipe(now, out var data))
            return;

        using var theme = UiTheme.Push(config.ThemeMode, plugin.UiFont);
        var view = gameGui.GetAddonByName("RecipeNote");
        if (view.IsNull)
            return;
        var screen = ImGui.GetIO().DisplaySize;
        var book = new LayoutRect(view.X, view.Y, view.ScaledWidth, view.ScaledHeight);
        var mode = config.RecipeNoteDockMode;
        var free = mode == RecipeNoteDockMode.Free;
        var layout = this.Place(book, screen, mode, controller.GetVisibleMaterials(data).Count, now);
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

    private RecipeDockPlacement Place(LayoutRect book, Vector2 screen, RecipeNoteDockMode mode, int visibleCount, long now)
    {
        var rows = Math.Min(visibleCount, 12);
        var scale = UiTheme.Scale;
        var key = (book, screen, scale, mode, rows);
        if (this.layoutKey == key && now < this.layoutAfter)
            return this.placement;

        this.layoutKey = key;
        this.layoutAfter = now + 300;
        var artisan = controller.IsArtisanLoaded(now);

        this.obstacles.Clear();
        if (mode is RecipeNoteDockMode.Auto or RecipeNoteDockMode.SummaryOnly)
            this.ReadObstacles(screen);
        var width = 580 * scale;
        var height = (270 + 30 * rows) * scale;
        var dock = RecipeNoteLayout.ComputePlacement(screen.X, screen.Y, book, width, height, scale,
            mode, artisan, this.obstacles, 480 * scale, ImGui.GetFrameHeight() + 24 * scale);
        if (dock.IsCompactSummary && controller.ExpandedFromSummary)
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
        var label = $"制作 {data.CraftCount} 次 · 背包可制作 {data.DirectCraftableFromBag} 次 · 待提取 {data.NeedWithdrawKinds} 种 · 缺少 {data.ShortageKinds} 种";
        if (ImGui.Button("展开"))
        {
            controller.ExpandedFromSummary = true;
            this.layoutAfter = 0;
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(label);
    }

    private void DrawPanel(RecipeRestockSummary data)
    {
        UiFormat.DrawGameIcon(plugin.TextureProvider, controller.ResultIconId, false, 20f);
        UiFormat.TryCopyItemNameOnClick(data.ResultName);
        var iconHovered = ImGui.IsItemHovered();
        ImGui.SameLine();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{data.ResultName} ×{data.YieldPerCraft * data.CraftCount}");
        UiFormat.TryCopyItemNameOnClick(data.ResultName);
        if (iconHovered || ImGui.IsItemHovered())
            ImGui.SetTooltip($"{data.ResultName}\n左键点击可复制名称");
        ImGui.SameLine();
        ImGui.TextUnformatted($"可制作：背包 {data.DirectCraftableFromBag} 次 / 全库存 {data.TotalCraftableWithAllStock} 次");
        if (controller.ExpandedFromSummary)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("收起"))
            {
                controller.ExpandedFromSummary = false;
                this.layoutAfter = 0;
            }
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("制作次数");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(104));
        var count = controller.CraftCount;
        if (ImGui.InputInt("##recipeCount", ref count))
            controller.SetCraftCount(count);
        ImGui.SameLine();
        if (ImGui.Button("+1"))
            controller.AdjustCraftCount(1);
        ImGui.SameLine();
        if (ImGui.Button("+10"))
            controller.AdjustCraftCount(10);
        ImGui.SameLine();
        var onlyNeeded = controller.OnlyNeeded;
        if (ImGui.Checkbox("仅看背包缺的材料", ref onlyNeeded))
            controller.OnlyNeeded = onlyNeeded;
        ImGui.SameLine();
        this.DrawDockSelector();

        var recursive = controller.RecursiveProtect;
        if (ImGui.Checkbox("包含各级配方材料", ref recursive))
        {
            controller.RecursiveProtect = recursive;
            this.layoutAfter = 0;
            if (!controller.TrySyncSelectedRecipe(Environment.TickCount64, out data))
                return;
        }
        ImGui.SameLine();
        if (ImGui.Button("全部加入白名单"))
            controller.ProtectMaterials(data);
        ImGui.SameLine();
        if (ImGui.Button("打开主窗口"))
            openMainWindow();

        var tableHeight = Math.Max(UiTheme.Scaled(74), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(118));
        if (ImGui.BeginTable("##recipeMaterials", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.BordersInnerH, new Vector2(0, tableHeight)))
        {
            try
            {
                ImGui.TableSetupColumn("材料", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                ImGui.TableSetupColumn("需求", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupColumn("背包", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupColumn("雇员 / 鞍囊", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("待提取", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupColumn("缺少", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54));
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();
                foreach (var line in controller.GetVisibleMaterials(data))
                    this.DrawRow(line, data.CraftCount);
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

        ImGui.TextUnformatted("水晶（背包 / 需求）");
        foreach (var crystal in data.Crystals)
        {
            var quantity = $"{crystal.BagQuantity}/{crystal.RequiredTotal}"
                + (crystal.Shortage > 0 ? $"（缺少 {crystal.Shortage}）" : "");
            ImGui.SameLine();
            if (ImGui.CalcTextSize($"{crystal.DisplayName} {quantity}").X > ImGui.GetContentRegionAvail().X)
                ImGui.NewLine();
            UiFormat.DrawCopyableItemName(crystal.DisplayName, alignToFrame: false);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{crystal.DisplayName}\n左键点击可复制名称");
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
                controller.SetDockMode(mode);
                this.layoutAfter = 0;
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private void DrawRow(RecipeRestockLine line, int craftCount)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        UiFormat.DrawGameIcon(plugin.TextureProvider, line.IconId, false, 18f);
        UiFormat.TryCopyItemNameOnClick(line.DisplayName);
        var hovered = ImGui.IsItemHovered();
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        if (line.Depth > 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, RecipeNoteRestockController.FormatMaterialName(line));
            UiFormat.TryCopyItemNameOnClick(line.DisplayName);
        }
        else
        {
            UiFormat.DrawCopyableItemName(line.DisplayName, alignToFrame: false);
        }
        hovered |= ImGui.IsItemHovered();
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(line.RequiredTotal.ToString());
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(line.BagQuantity.ToString());
        ImGui.TableNextColumn();
        ImGui.TextUnformatted($"{line.RetainerQuantity} / {line.SaddleBagQuantity}");
        if (hovered || ImGui.IsItemHovered())
            ImGui.SetTooltip(RecipeNoteRestockController.FormatMaterialTooltip(line, craftCount, hovered));
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(line.ToWithdrawFromRetainers > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            line.ToWithdrawFromRetainers.ToString());
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(line.Shortage > 0 ? UiFormat.ColorDanger : UiFormat.ColorMuted, line.Shortage.ToString());
    }

    private void DrawActions(RecipeRestockSummary data)
    {
        var service = plugin.RecipeRestock;
        if (service.IsRunning || service.IsOpeningBell)
        {
            if (ImGui.Button("停止提取材料"))
                controller.StopWithdraw();
            ImGui.SameLine();
            ImGui.ProgressBar(service.Progress, new Vector2(-1, ImGui.GetFrameHeight()), service.IsOpeningBell ? "正在使用传唤铃" : service.CurrentStepDescription);
        }
        else
        {
            ImGui.BeginDisabled(!controller.CanStartWithdraw(data));
            if (ImGui.Button("从雇员提取材料"))
                controller.StartWithdraw(data);
            ImGui.EndDisabled();
            ImGui.SameLine();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "背包请留 1 格。优先取出 NQ，可能整组取出。");
        }

        var toast = controller.ActiveToastMessage;
        if (toast.Length > 0)
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, toast);
    }
}
