using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Presentation;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private static readonly UiThemeMode[] Themes = Enum.GetValues<UiThemeMode>();
    private static readonly RecipeNoteDockMode[] DockModes = Enum.GetValues<RecipeNoteDockMode>();
    private readonly Plugin plugin;
    private string? fontPathDraft;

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

        if (ImGui.BeginTabItem("材料获取难度"u8))
        {
            this.DrawRulesTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("市场价格"u8))
        {
            this.DrawMarketTab();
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
        DrawSwatch("强调色", palette.Accent);
        ImGui.SameLine();
        DrawSwatch("收益", palette.Gain);

        ImGui.Spacing();
        changed |= this.DrawUiFontSettings(config);

        ImGui.Spacing();
        UiFormat.DrawSectionHeader("游戏交互");
        this.DrawAttachedNativeUiOptions(config);
        Toggle("启用背包右键菜单", config.EnableBagContextMenu, value => config.EnableBagContextMenu = value);
        Toggle("在传唤铃旁显示快捷栏", config.EnableRetainerListQuickBar, value => config.EnableRetainerListQuickBar = value);
        if (config.EnableRetainerListQuickBar)
            changed |= DrawBellQuickBarSettings(config);
        Toggle("自动打开传唤铃", config.EnableAutoBellInteract, value =>
        {
            config.EnableAutoBellInteract = value;
            if (!value)
            {
                this.plugin.BellInteract.Stop();
            }
        });
        Toggle("在制作笔记旁显示备料面板", config.EnableRecipeNotePanel, value => config.EnableRecipeNotePanel = value);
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

        Toggle("合并物品时自动开关陆行鸟鞍囊", config.AutoSwitchSaddleBagWindow, value => config.AutoSwitchSaddleBagWindow = value);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("在背包、雇员仓库和陆行鸟鞍囊之间合并物品时，自动打开或关闭鞍囊窗口。");
        }

        Toggle("自动保护特殊武器", config.AutoProtectSpecialWeapons, value => config.AutoProtectSpecialWeapons = value);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("自动保护绝境战武器和图腾、古代武器、深层迷宫武器等。受保护的物品无法勾选、售卖或丢弃。右键点击物品，选择“强制可精简”即可单独解除保护。");
        }

        ImGui.Spacing();
        UiFormat.DrawSectionHeader("合并物品的默认设置");
        Toggle("同时合并背包中未堆满的同类物品", config.MergeIncludePlayerBagPartials, value => config.MergeIncludePlayerBagPartials = value);
        Toggle("半自动取回物品后，打开负责存放物品的雇员仓库", config.MergeOpenTargetAfterRetrieve, value => config.MergeOpenTargetAfterRetrieve = value);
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

    private bool DrawUiFontSettings(Configuration config)
    {
        UiFormat.DrawSectionHeader("界面字体");
        var fontService = this.plugin.UiFont;
        var settings = config.UiFont;
        var presets = fontService.GetPresets();
        var shouldSave = false;

        var currentLabel = string.IsNullOrEmpty(settings.FontPath)
            ? "跟随 Dalamud 默认"
            : presets.FirstOrDefault(p => string.Equals(p.FilePath, settings.FontPath, StringComparison.OrdinalIgnoreCase)).DisplayName
                ?? $"自定义（{System.IO.Path.GetFileName(settings.FontPath)}）";

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("界面字体：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(220f));
        if (ImGui.BeginCombo("##StockMateUiFontPreset"u8, currentLabel))
        {
            if (ImGui.Selectable("跟随 Dalamud 默认"u8, string.IsNullOrEmpty(settings.FontPath)))
            {
                settings = (settings with { FontPath = string.Empty }).Normalize();
                this.fontPathDraft = settings.FontPath;
                shouldSave = true;
            }

            if (presets.Count > 0)
            {
                ImGui.Separator();
                for (var i = 0; i < presets.Count; i++)
                {
                    var preset = presets[i];
                    var selected = string.Equals(settings.FontPath, preset.FilePath, StringComparison.OrdinalIgnoreCase);
                    if (ImGui.Selectable($"{preset.DisplayName}###fontPreset_{i}", selected))
                    {
                        settings = (settings with { FontPath = preset.FilePath }).Normalize();
                        this.fontPathDraft = settings.FontPath;
                        shouldSave = true;
                    }
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.Button("重新扫描字体###StockMateScanFonts"u8))
        {
            fontService.RefreshPresets();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("字体路径：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(320f));
        var draft = this.fontPathDraft ?? settings.FontPath;
        var enterPressed = ImGui.InputTextWithHint(
            "##StockMateUiFontPath"u8,
            "留空使用默认，或粘贴本地 .ttf / .otf / .ttc 路径后回车"u8,
            ref draft,
            512,
            ImGuiInputTextFlags.EnterReturnsTrue);
        var pathCommitted = enterPressed || ImGui.IsItemDeactivatedAfterEdit();
        if (ImGui.IsItemActive())
        {
            this.fontPathDraft = draft;
        }
        else if (pathCommitted)
        {
            var next = (settings with { FontPath = draft }).Normalize();
            if (next != settings)
            {
                settings = next;
                shouldSave = true;
            }

            this.fontPathDraft = settings.FontPath;
        }
        else
        {
            this.fontPathDraft = settings.FontPath;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("字体大小：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(220f));
        var percent = settings.ScalePercent;
        if (ImGui.SliderInt("##StockMateUiFontScale"u8, ref percent, UiFontSettings.MinScalePercent, UiFontSettings.MaxScalePercent, "%d%%"u8))
        {
            settings = (settings with { ScalePercent = percent }).Normalize();
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            shouldSave = true;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.BeginDisabled(settings.IsDefault);
        if (ImGui.Button("恢复默认###StockMateResetFont"u8))
        {
            settings = settings.Reset();
            this.fontPathDraft = settings.FontPath;
            shouldSave = true;
        }

        ImGui.EndDisabled();

        if (fontService.IsBuilding)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "正在更新字体…");
        }

        if (!string.IsNullOrEmpty(fontService.StatusMessage))
        {
            UiFormat.DrawColoredTextWrapped(
                fontService.HasWarning ? UiFormat.ColorWarning : UiFormat.ColorMuted,
                fontService.StatusMessage);
        }

        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorMuted,
            "自定义字体与大小百分比作用于主窗口、弹窗及经典界面，游戏原生界面继续跟随游戏系统字体与缩放。");

        config.UiFont = settings;
        return shouldSave;
    }

    private static bool DrawBellQuickBarSettings(Configuration config)
    {
        var settings = config.BellQuickBar;
        ImGui.Indent();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("快捷栏位置");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(190));
        if (ImGui.BeginCombo("##StockMateBellQuickBarDockMode", DockLabel(settings.Mode)))
        {
            foreach (var mode in Enum.GetValues<BellQuickBarDockMode>())
            {
                if (ImGui.Selectable(DockLabel(mode), mode == settings.Mode))
                    settings = settings with { Mode = mode };
            }
            ImGui.EndCombo();
        }

        if (settings.Mode == BellQuickBarDockMode.Free)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("重置位置##bellQuickBarReset"))
                settings = settings.ResetPosition();
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "拖动快捷栏标题可调整位置，松开后自动保存。");
        }
        else if (settings.Mode == BellQuickBarDockMode.Auto)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "依次尝试右侧、左侧、下方和上方，避让游戏原生窗口和雇员管理面板。");
        }
        ImGui.Unindent();

        if (settings == config.BellQuickBar)
            return false;
        config.BellQuickBar = settings;
        return true;

        static string DockLabel(BellQuickBarDockMode mode) => mode switch
        {
            BellQuickBarDockMode.Left => "固定左侧",
            BellQuickBarDockMode.Right => "固定右侧",
            BellQuickBarDockMode.Free => "自由拖动",
            _ => "自动避让",
        };
    }

    private void DrawAttachedNativeUiOptions(Configuration config)
    {
        var host = this.plugin.UiHost;
        var useNative = config.UiEngine == UiRenderEngine.NativeAddonToolkit;
        if (UiControls.ToggleSwitch("传唤铃和制作笔记侧边栏使用游戏原生界面", ref useNative))
        {
            host.SwitchAttachedEngine(useNative ? UiRenderEngine.NativeAddonToolkit : UiRenderEngine.ImGui);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("开启后，传唤铃快捷栏和制作笔记备料面板使用游戏原生界面。关闭后使用经典界面。");
        }

        ImGui.SameLine();
        if (host.ActiveAttachedEngine == UiRenderEngine.NativeAddonToolkit && host.IsNativeBackendReady)
        {
            UiFormat.DrawStatusPill("游戏原生界面", UiFormat.ColorSuccess);
        }
        else if (host.IsNativeFallbackActive)
        {
            UiFormat.DrawStatusPill("当前使用经典界面", UiFormat.ColorWarning);
            if (ImGui.IsItemHovered() && !string.IsNullOrWhiteSpace(host.NativeFallbackReason))
            {
                ImGui.SetTooltip("传唤铃快捷栏和备料面板暂时使用经典界面。");
            }
        }
        else
        {
            UiFormat.DrawStatusPill("经典界面", UiFormat.ColorMuted);
        }

        if (config.UiEngine == UiRenderEngine.NativeAddonToolkit)
        {
            ImGui.Indent();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("窗框样式：");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(UiTheme.Scaled(210f));
            if (ImGui.BeginCombo("##StockMateNativeStyle", NativeStyleCatalog.GetDisplayLabel(config.NativeWindowStyle)))
            {
                foreach (var preset in NativeStyleCatalog.AllPresets)
                {
                    if (ImGui.Selectable(NativeStyleCatalog.GetDisplayLabel(preset), config.NativeWindowStyle == preset))
                    {
                        host.SwitchNativeStyle(preset);
                    }
                }

                ImGui.EndCombo();
            }

            if (host.IsNativeFallbackActive && !string.IsNullOrWhiteSpace(host.NativeFallbackReason))
            {
                UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "游戏原生界面暂时无法使用。");
            }
            else if (config.RecipeNoteDockMode == RecipeNoteDockMode.Free)
            {
                UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "自由拖动备料面板时使用经典界面。选择自动贴边、固定方向或仅显示摘要条，即可使用游戏原生界面。");
            }

            ImGui.Unindent();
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
        UiFormat.DrawSectionHeader("库存与配方");
        var inventory = this.plugin.Inventory;
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, $"库存保存位置：{inventory.CacheFilePath}");
        var knowledge = this.plugin.Knowledge;
        if (knowledge.IsReady)
        {
            var stats = knowledge.Stats;
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorSuccess,
                $"已加载 {stats.MaterialInScopeCount} 种制作材料和 {stats.CraftableRecipeItemCount} 种可制作的物品");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "正在加载材料和配方…");
        }

        ImGui.BeginDisabled(!inventory.IsLoggedIn || this.plugin.IsAnyAutomationRunning);
        if (ImGui.Button("重新扫描当前角色的库存"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("保存库存记录"u8))
        {
            inventory.FlushSaveNow();
        }
    }
}
