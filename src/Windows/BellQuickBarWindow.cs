using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using StockMate.Automation;
using StockMate.Presentation;

namespace StockMate.Windows;

internal sealed class BellQuickBarWindow(Plugin plugin, IGameGui gameGui, Action openOrgBagReturn, Action openMainWindow)
{
    private Vector2 dragOffset;
    private Vector2 dragStart;
    private bool dragging;

    private void DrawHeader(float width, Vector2 screen, Vector2 origin)
    {
        if (plugin.Configuration.BellQuickBar.Mode != BellQuickBarDockMode.Free)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, "StockMate");
            return;
        }

        var title = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##bellDrag", new Vector2(width, ImGui.GetTextLineHeight()));
        ImGui.GetWindowDrawList().AddText(title, ImGui.GetColorU32(UiFormat.ColorGold), "StockMate");
        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        var released = ImGui.IsItemDeactivated() && ImGui.IsMouseReleased(ImGuiMouseButton.Left);
        if ((!ImGui.IsItemActive() && !released) || !ImGui.IsMousePosValid())
            return;

        var mouse = ImGui.GetMousePos();
        if (ImGui.IsItemActivated())
        {
            this.dragStart = mouse;
            this.dragOffset = mouse - ImGui.GetWindowPos();
            this.dragging = false;
        }

        // 快速拖动可能只有按下和松开两帧，松开时标题已经失去活动状态。
        var threshold = ImGui.GetIO().MouseDragThreshold;
        this.dragging |= Vector2.DistanceSquared(mouse, this.dragStart) >= threshold * threshold;
        if (this.dragging)
            plugin.BellQuickBar.RememberMove(mouse - this.dragOffset - origin, ImGui.GetWindowSize(), screen);
    }

    private void DrawButtons(float width, bool horizontal)
    {
        var scan = plugin.RetainerAutoScan;
        var size = new Vector2(width, 0);
        ImGui.BeginDisabled(!scan.IsRunning && plugin.IsAnyAutomationRunning);
        UiFormat.PushGoldButtonStyle();
        var clicked = ImGui.Button(scan.IsRunning ? "停止扫描雇员" : "一键扫描全部雇员", size);
        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (clicked)
        {
            if (scan.IsRunning)
            {
                scan.Stop();
            }
            else if (!scan.TryStartFullScan(out var reason))
            {
                plugin.PrintNotice(reason);
            }
        }

        if (horizontal)
            ImGui.SameLine();
        if (ImGui.Button("一键归位背包物品"u8, size))
        {
            openOrgBagReturn();
        }

        if (horizontal)
            ImGui.SameLine();
        if (ImGui.Button("打开主窗口"u8, size))
        {
            openMainWindow();
        }
    }

    public void Draw()
    {
        if (!plugin.Configuration.EnableRetainerListQuickBar || !plugin.Inventory.IsLoggedIn || gameGui.GameUiHidden)
        {
            return;
        }

        var addon = gameGui.GetAddonByName("RetainerList");
        if (addon.IsNull || !addon.IsVisible)
        {
            return;
        }

        using var scope = UiTheme.Push(plugin.Configuration.ThemeMode, plugin.UiFont);
        var screen = ImGui.GetIO().DisplaySize;
        var origin = ImGui.GetMainViewport().Pos;
        var style = ImGui.GetStyle();
        var width = MathF.Max(UiTheme.Scaled(154), ImGui.CalcTextSize("一键扫描全部雇员").X + UiTheme.Scaled(24));
        var height = ImGui.GetTextLineHeight() + 3 * (ImGui.GetFrameHeight() + style.ItemSpacing.Y);
        var column = new Vector2(MathF.Ceiling(width + 2 * style.WindowPadding.X),
            MathF.Ceiling(height + 2 * style.WindowPadding.Y));
        var host = new LayoutRect(addon.X, addon.Y, addon.ScaledWidth, addon.ScaledHeight);
        var rowInsets = ImGui.CalcTextSize("StockMate").X + 2 * style.WindowPadding.X + 3 * style.ItemSpacing.X;
        var row = new Vector2(BellQuickBarLayout.RowWidth(host.Width, MathF.Ceiling(rowInsets + 3 * width), screen.X),
            MathF.Ceiling(ImGui.GetFrameHeight() + 2 * style.WindowPadding.Y));
        var layout = plugin.BellQuickBar.Resolve(host, column, row, screen, UiTheme.Scaled(9));
        ImGui.SetNextWindowPos(origin + layout.Position);
        ImGui.SetNextWindowSize(layout.Size);
        var visible = ImGui.Begin("##StockMateBellBar", ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus);
        try
        {
            if (!visible)
            {
                return;
            }

            if (layout.Horizontal)
                ImGui.AlignTextToFramePadding();
            this.DrawHeader(width, screen, origin);
            if (layout.Horizontal)
                ImGui.SameLine();
            var buttonWidth = layout.Horizontal ? MathF.Floor((row.X - rowInsets) / 3) : width;
            this.DrawButtons(buttonWidth, layout.Horizontal);

            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        }
        finally
        {
            ImGui.End();
        }
    }
}
