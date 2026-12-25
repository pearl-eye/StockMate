using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace StockMate.Windows;

internal sealed class BellQuickBarWindow(Plugin plugin, IGameGui gameGui, Action openOrgBagReturn, Action openMainWindow)
{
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

        using var scope = UiTheme.Push(plugin.Configuration.ThemeMode);
        var screen = ImGui.GetIO().DisplaySize;
        var width = MathF.Max(UiTheme.Scaled(154), ImGui.CalcTextSize("一键扫描全部雇员").X + UiTheme.Scaled(24));
        var totalWidth = width + UiTheme.Scaled(26);
        var height = ImGui.GetTextLineHeight() + 3 * ImGui.GetFrameHeight() + UiTheme.Scaled(40);
        var gap = UiTheme.Scaled(9);
        var edgeMargin = UiTheme.Scaled(8);
        var right = addon.X + addon.ScaledWidth + gap;
        var x = right + totalWidth + edgeMargin <= screen.X ? right : MathF.Max(edgeMargin, addon.X - totalWidth - gap);
        var y = Math.Clamp(addon.Y + UiTheme.Scaled(24), edgeMargin, MathF.Max(edgeMargin, screen.Y - height - edgeMargin));
        ImGui.SetNextWindowPos(new Vector2(x, y));
        var visible = ImGui.Begin("##StockMateBellBar", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing);
        try
        {
            if (!visible)
            {
                return;
            }

            UiFormat.DrawColoredText(UiFormat.ColorGold, "StockMate");
            var scan = plugin.RetainerAutoScan;
            var size = new Vector2(width, 0);
            ImGui.BeginDisabled(!scan.IsRunning && plugin.IsAnyAutomationRunning);
            UiFormat.PushGoldButtonStyle();
            var clicked = ImGui.Button(scan.IsRunning ? "停止扫描" : "一键扫描全部雇员", size);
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

            if (ImGui.Button("背包一键归位"u8, size))
            {
                openOrgBagReturn();
            }

            if (ImGui.Button("打开主窗口"u8, size))
            {
                openMainWindow();
            }

            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        }
        finally
        {
            ImGui.End();
        }
    }
}
