using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace StockMate.Windows;

internal readonly record struct UiPalette(
    uint Base, uint Panel, uint Field, uint Ink, uint Muted, uint Edge,
    uint Accent, uint Active, uint Gain, uint Loss, uint Danger, bool IsLight);

internal readonly record struct UiBezelPalette(
    uint RimLight, uint RimDark,
    uint CollarLight, uint CollarDark,
    uint GrooveOuter, uint GrooveInner,
    uint BrassShadow, uint BrassMid, uint BrassHighlight,
    uint TitleBg, uint TitleBgActive,
    uint CardTopLeft, uint CardTopRight, uint CardBottomLeft, uint CardBottomRight,
    bool IsLight);

internal readonly struct UiThemeScope(
    int colors,
    int vars,
    UiPalette previous,
    int previousThemeIndex,
    float previousUserScale,
    IDisposable? fontScope) : IDisposable
{
    public void Dispose() => UiTheme.Restore(colors, vars, previous, previousThemeIndex, previousUserScale, fontScope);
}

internal static unsafe class UiTheme
{
    private static readonly UiPalette[] Palettes =
    [
        new(0x1E2128, 0x272B33, 0x343944, 0xF5F1E6, 0xA8ACB6, 0x8E826A, 0xE6CF95, 0x5B4B30, 0x68D6A2, 0xF2B25A, 0xF26D6D, false),
        new(0xF4E6D2, 0xFBF2E2, 0xE7D2B6, 0x3A2719, 0x755B44, 0x9E7E54, 0x8C4E12, 0xCCA66D, 0x0E6E52, 0xA6520B, 0xB82E2E, true),
        new(0x111A42, 0x1B2963, 0x24377E, 0xF3F5FF, 0xAFC2E6, 0x8CA2D1, 0xEED597, 0x4356A1, 0x70E0C6, 0xF5B873, 0xF57575, false),
        new(0x142A3D, 0x1D3A50, 0x2B4C63, 0xEFFAFF, 0xB1CDD9, 0x7BA6BF, 0xEED79A, 0x346B87, 0x70E0C6, 0xF5B578, 0xF27474, false),
    ];

    private static readonly UiBezelPalette[] BezelPalettes =
    [
        // 0: 经典深色 —— 直接呼应 icon_c_emblem.png 的冷钢岩灰 + 香槟哑金
        new(0x5E6A7E, 0x282F3C, 0x232B39, 0x11161F, 0x090C11, 0x05070A, 0x685736, 0xB69D63, 0xF5E6B8, 0x181C24, 0x1D232E, 0x252D3B, 0x1A202B, 0x171D28, 0x0E1219, false),
        // 1: 浅色羊皮纸 —— 暖砂岩外翻边 + 沉稳古铜哑金嵌线
        new(0xF3E6D0, 0xA48760, 0xE3CFAF, 0xCAAE86, 0x7B603F, 0x60472B, 0x6D4E1E, 0xA57F3B, 0xDFBF7C, 0xEAD6BA, 0xE1C8A5, 0xFDF6EA, 0xF7EBD7, 0xF4E6CE, 0xEAD7BA, true),
        // 2: 经典蓝 —— 深皇家蓝外翻边 + 香槟哑金嵌线
        new(0x5C70A1, 0x223059, 0x172452, 0x0C1330, 0x070B1E, 0x040714, 0x685736, 0xB89F65, 0xF5E7BA, 0x131D4A, 0x18255C, 0x1E2D6B, 0x162152, 0x141E4A, 0x0C1333, false),
        // 3: 清澈蓝 —— 深海岩青外翻边 + 香槟哑金嵌线
        new(0x5B7E96, 0x243B4D, 0x183245, 0x0D1E2B, 0x07121A, 0x040B11, 0x685736, 0xB89F65, 0xF5E7BA, 0x152B3D, 0x1A364C, 0x1E3D54, 0x162E40, 0x152C3D, 0x0D1E2B, false),
    ];

    private static float activeUserScale = 1f;

    public static float GlobalScale => MathF.Max(0.75f, ImGuiHelpers.GlobalScale);

    public static float Scale => GlobalScale * activeUserScale;

    public static float Scaled(float px) => px * Scale;

    public static UiPalette Current { get; private set; } = Palettes[0];

    public static int ActiveThemeIndex { get; private set; }

    public static int DetectedGameThemeIndex { get; private set; }

    public static UiBezelPalette GetBezelPalette() => BezelPalettes[Math.Clamp(ActiveThemeIndex, 0, BezelPalettes.Length - 1)];

    public static Vector4 Rgb(uint hex, float alpha = 1f)
        => new(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f, alpha);

    public static uint RgbU32(uint hex, float alpha = 1f)
        => ImGui.ColorConvertFloat4ToU32(Rgb(hex, alpha));

    public static string GetThemeModeLabel(UiThemeMode mode)
        => mode == UiThemeMode.AutoGameTheme ? "跟随游戏主题" : GetGameThemeName((int)mode - 1);

    public static string GetGameThemeName(int index) => index switch
    {
        1 => "浅色羊皮纸",
        2 => "经典蓝",
        3 => "清澈蓝",
        _ => "经典深色",
    };

    public static int ReadGameThemeIndex()
    {
        var stage = AtkStage.Instance();
        return stage == null || stage->AtkUIColorHolder == null
            ? 0
            : Math.Clamp((int)stage->AtkUIColorHolder->ActiveColorThemeType, 0, 3);
    }

    public static UiPalette ResolvePalette(UiThemeMode mode, out int detectedGameTheme)
    {
        var index = ResolveThemeIndex(mode, out detectedGameTheme);
        return Palettes[index];
    }

    private static int ResolveThemeIndex(UiThemeMode mode, out int detectedGameTheme)
    {
        detectedGameTheme = ReadGameThemeIndex();
        var index = (int)mode - 1;
        return index is >= 0 and <= 3 ? index : detectedGameTheme;
    }

    public static UiThemeScope Push(UiThemeMode mode, StockMate.Ui.UiFontService? fontService = null)
    {
        var previous = Current;
        var previousThemeIndex = ActiveThemeIndex;
        var previousUserScale = activeUserScale;
        var userScale = fontService is null
            ? 1f
            : Math.Clamp(fontService.EffectiveScalePercent, StockMate.Presentation.UiFontSettings.MinScalePercent, StockMate.Presentation.UiFontSettings.MaxScalePercent) / 100f;
        activeUserScale = userScale;
        var resolvedIndex = ResolveThemeIndex(mode, out var detected);
        ActiveThemeIndex = resolvedIndex;
        var p = Current = Palettes[resolvedIndex];
        var bezel = BezelPalettes[resolvedIndex];
        DetectedGameThemeIndex = detected;
        var colors = 0;
        var vars = 0;
        void Color(ImGuiCol key, uint rgb, float alpha = 1f)
        {
            ImGui.PushStyleColor(key, Rgb(rgb, alpha));
            colors++;
        }

        void Metric(ImGuiStyleVar key, float value)
        {
            ImGui.PushStyleVar(key, Scaled(value));
            vars++;
        }

        void Padding(ImGuiStyleVar key, float x, float y)
        {
            ImGui.PushStyleVar(key, new Vector2(x, y) * Scale);
            vars++;
        }

        Color(ImGuiCol.WindowBg, p.Base);
        Color(ImGuiCol.ScrollbarBg, p.Base);
        Color(ImGuiCol.ChildBg, p.Panel);
        Color(ImGuiCol.PopupBg, p.Panel);
        Color(ImGuiCol.TabUnfocused, p.Panel);
        Color(ImGuiCol.Border, p.Edge, p.IsLight ? 0.86f : 0.82f);
        Color(ImGuiCol.Separator, p.Edge, 0.50f);
        Color(ImGuiCol.TableBorderStrong, p.Edge, 0.62f);
        Color(ImGuiCol.ScrollbarGrab, p.Edge, 0.85f);
        Color(ImGuiCol.ResizeGrip, p.Edge, 0.72f);
        Color(ImGuiCol.Text, p.Ink);
        Color(ImGuiCol.TextDisabled, p.Muted);
        Color(ImGuiCol.TitleBg, bezel.TitleBg);
        Color(ImGuiCol.TitleBgActive, bezel.TitleBgActive);
        Color(ImGuiCol.TitleBgCollapsed, bezel.TitleBg);
        Color(ImGuiCol.Button, p.Field);
        Color(ImGuiCol.FrameBg, p.Field);
        Color(ImGuiCol.Header, p.Field);
        Color(ImGuiCol.Tab, p.Field);
        Color(ImGuiCol.TableHeaderBg, p.Field);
        Color(ImGuiCol.ButtonHovered, p.Active);
        Color(ImGuiCol.ButtonActive, p.Active);
        Color(ImGuiCol.FrameBgHovered, p.Active);
        Color(ImGuiCol.FrameBgActive, p.Active);
        Color(ImGuiCol.HeaderHovered, p.Active);
        Color(ImGuiCol.HeaderActive, p.Active);
        Color(ImGuiCol.TabHovered, p.Active);
        Color(ImGuiCol.TabActive, p.Active);
        Color(ImGuiCol.TabUnfocusedActive, p.Active);
        Color(ImGuiCol.CheckMark, p.Accent);
        Color(ImGuiCol.SliderGrab, p.Accent);
        Color(ImGuiCol.SliderGrabActive, p.Accent);
        Color(ImGuiCol.PlotHistogram, p.Accent);
        Color(ImGuiCol.ScrollbarGrabHovered, p.Accent);
        Color(ImGuiCol.ScrollbarGrabActive, p.Accent);
        Color(ImGuiCol.ResizeGripHovered, p.Accent);
        Color(ImGuiCol.ResizeGripActive, p.Accent);
        Color(ImGuiCol.TableRowBgAlt, p.Ink, 0.045f);
        Color(ImGuiCol.TableBorderLight, p.Edge, 0.35f);

        Metric(ImGuiStyleVar.WindowRounding, 10f);
        Metric(ImGuiStyleVar.ChildRounding, 7f);
        Metric(ImGuiStyleVar.FrameRounding, 5f);
        Metric(ImGuiStyleVar.PopupRounding, 8f);
        Metric(ImGuiStyleVar.TabRounding, 5f);
        Metric(ImGuiStyleVar.WindowBorderSize, 0f);
        Metric(ImGuiStyleVar.FrameBorderSize, 1.15f);
        Metric(ImGuiStyleVar.ChildBorderSize, 1.1f);
        Metric(ImGuiStyleVar.ScrollbarSize, 11f);
        Padding(ImGuiStyleVar.WindowPadding, 14, 12);
        Padding(ImGuiStyleVar.ItemSpacing, 7, 6);
        Padding(ImGuiStyleVar.FramePadding, 9, 6);
        IDisposable? fontScope = null;
        try
        {
            fontScope = fontService?.PushFont();
        }
        catch
        {
            Restore(colors, vars, previous, previousThemeIndex, previousUserScale, null);
            throw;
        }

        return new UiThemeScope(colors, vars, previous, previousThemeIndex, previousUserScale, fontScope);
    }

    internal static void Restore(
        int colors,
        int vars,
        UiPalette previous,
        int previousThemeIndex,
        float previousUserScale,
        IDisposable? fontScope)
    {
        try
        {
            fontScope?.Dispose();
        }
        finally
        {
            if (vars > 0)
            {
                ImGui.PopStyleVar(vars);
                ImGui.PopStyleColor(colors);
                Current = previous;
                ActiveThemeIndex = previousThemeIndex;
                activeUserScale = previousUserScale;
            }
        }
    }
}
