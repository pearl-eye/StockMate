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
        var gap = UiTheme.Scaled(4);
        var right = addon.X + addon.ScaledWidth + gap;
        var x = right + totalWidth <= screen.X ? right : MathF.Max(0, addon.X - totalWidth - gap);
        var y = Math.Clamp(addon.Y + UiTheme.Scaled(24), 0, MathF.Max(0, screen.Y - height));
        ImGui.SetNextWindowPos(new Vector2(x, y));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var visible = ImGui.Begin("##StockMateBellBar", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar();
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
        }
        finally
        {
            ImGui.End();
        }
    }
}
