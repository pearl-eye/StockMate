using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private static readonly UiThemeMode[] Themes = Enum.GetValues<UiThemeMode>();
    private static readonly RecipeNoteDockMode[] DockModes = Enum.GetValues<RecipeNoteDockMode>();
    private readonly Plugin plugin;

    public SettingsView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        if (!ImGui.BeginTabBar("##StockMateSettings"))
        {
            return;
        }

        if (ImGui.BeginTabItem("外观与交互"u8))
        {
            this.DrawPreferences();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("材料规则策略"u8))
        {
            this.DrawRulesTab();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawPreferences()
    {
        var config = this.plugin.Configuration;
        var changed = false;
        UiFormat.DrawSectionHeader("界面主题");
        ImGui.SetNextItemWidth(UiTheme.Scaled(190));
        if (ImGui.BeginCombo("##StockMateTheme", UiTheme.GetThemeModeLabel(config.ThemeMode)))
        {
            foreach (var mode in Themes)
            {
                if (ImGui.Selectable(UiTheme.GetThemeModeLabel(mode), config.ThemeMode == mode))
                {
                    config.ThemeMode = mode;
                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        UiFormat.DrawStatusPill($"游戏主题 · {UiTheme.GetGameThemeName(UiTheme.DetectedGameThemeIndex)}", UiFormat.ColorSuccess);
        var palette = UiTheme.ResolvePalette(config.ThemeMode, out _);
        DrawSwatch("背景", palette.Base);
        ImGui.SameLine();
        DrawSwatch("面板", palette.Panel);
        ImGui.SameLine();
        DrawSwatch("强调", palette.Accent);
        ImGui.SameLine();
        DrawSwatch("增益", palette.Gain);

        ImGui.Spacing();
        UiFormat.DrawSectionHeader("游戏交互");
        Toggle("启用游戏背包右键菜单", config.EnableBagContextMenu, value => config.EnableBagContextMenu = value);
        Toggle("启用传唤铃旁悬浮快捷条", config.EnableRetainerListQuickBar, value => config.EnableRetainerListQuickBar = value);
        Toggle("启用一键自动找铃 / 开铃", config.EnableAutoBellInteract, value =>
        {
            config.EnableAutoBellInteract = value;
            if (!value)
            {
                this.plugin.BellInteract.Stop();
            }
        });
        Toggle("启用制作笔记（RecipeNote）贴边备料面板", config.EnableRecipeNotePanel, value => config.EnableRecipeNotePanel = value);
        if (config.EnableRecipeNotePanel)
        {
            ImGui.Indent();
            ImGui.TextUnformatted("停靠位置：");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(UiTheme.Scaled(190));
            if (ImGui.BeginCombo("##StockMateRecipeNoteDockMode", RecipeNoteLayout.GetDockModeLabel(config.RecipeNoteDockMode)))
            {
                foreach (var mode in DockModes)
                {
                    if (ImGui.Selectable(RecipeNoteLayout.GetDockModeLabel(mode), config.RecipeNoteDockMode == mode))
                    {
                        config.RecipeNoteDockMode = mode;
                        changed = true;
                    }
                }

                ImGui.EndCombo();
            }

            ImGui.Unindent();
        }

        Toggle("堆叠合并自动开关陆行鸟鞍囊窗口", config.AutoSwitchSaddleBagWindow, value => config.AutoSwitchSaddleBagWindow = value);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("在雇员、背包与陆行鸟鞍囊之间合并堆叠时，按需自动打开或关闭鞍囊窗口，无需手动切换。");
        }

        ImGui.Spacing();
        UiFormat.DrawSectionHeader("堆叠合并默认选项");
        Toggle("堆叠合并默认同步汇入背包碎格", config.MergeIncludePlayerBagPartials, value => config.MergeIncludePlayerBagPartials = value);
        Toggle("堆叠半自动取回后默认打开主存雇员", config.MergeOpenTargetAfterRetrieve, value => config.MergeOpenTargetAfterRetrieve = value);
        if (changed)
        {
            this.plugin.SaveConfiguration();
        }

        ImGui.Spacing();
        if (UiFormat.BeginCardPanel("##StockMateCache", new Vector2(0, MathF.Max(UiTheme.Scaled(165), ImGui.GetContentRegionAvail().Y))))
        {
            this.DrawCache();
        }

        UiFormat.EndCardPanel();

        void Toggle(string label, bool value, Action<bool> apply)
        {
            if (UiControls.ToggleSwitch(label, ref value))
            {
                apply(value);
                changed = true;
            }
        }
    }

    private static void DrawSwatch(string label, uint color)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(UiTheme.Scaled(30), ImGui.GetTextLineHeight());
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, UiTheme.RgbU32(color), UiTheme.Scaled(4));
        draw.AddRect(pos, pos + size, UiTheme.RgbU32(UiTheme.Current.Edge), UiTheme.Scaled(4));
        ImGui.Dummy(size);
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
    }

    private void DrawCache()
    {
        UiFormat.DrawSectionHeader("本地数据与缓存");
        var inventory = this.plugin.Inventory;
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, $"缓存文件：{inventory.CacheFilePath}");
        var knowledge = this.plugin.Knowledge;
        if (knowledge.IsReady)
        {
            var stats = knowledge.Stats;
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorSuccess,
                $"知识索引已就绪 · {stats.MaterialInScopeCount} 种材料 · {stats.CraftableRecipeItemCount} 种可递归子配方 · {stats.BuildElapsedMs} ms");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "正在构建本地知识索引…");
        }

        ImGui.BeginDisabled(!inventory.IsLoggedIn || this.plugin.IsAnyAutomationRunning);
        if (ImGui.Button("重新扫描当前角色缓存"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("立即保存缓存到磁盘"u8))
        {
            inventory.FlushSaveNow();
        }
    }
}
