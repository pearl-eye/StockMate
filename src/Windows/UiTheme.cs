using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace StockMate.Windows;

internal readonly record struct UiPalette(
    uint Base, uint Panel, uint Field, uint Ink, uint Muted, uint Edge,
    uint Accent, uint Active, uint Gain, uint Loss, uint Danger, bool IsLight);

internal readonly struct UiThemeScope(int colors, int vars, UiPalette previous) : IDisposable
{
    public void Dispose() => UiTheme.Restore(colors, vars, previous);
}

internal static unsafe class UiTheme
{
    private static readonly UiPalette[] Palettes =
    [
        new(0x282725, 0x34322F, 0x45413C, 0xF7F1E5, 0xB8AFA0, 0x8A7655, 0xF0C97A, 0x6E5631, 0x68D6A2, 0xF5B55A, 0xF26D6D, false),
        new(0xF4E6D2, 0xFBF2E2, 0xE7D2B6, 0x3A2719, 0x755B44, 0xAE8F66, 0x8C4E12, 0xCCA66D, 0x0E6E52, 0xA6520B, 0xB82E2E, true),
        new(0x111A42, 0x1B2963, 0x24377E, 0xF3F5FF, 0xAFC2E6, 0x7D90BA, 0xF7D78E, 0x4356A1, 0x70E0C6, 0xF5B873, 0xF57575, false),
        new(0x142A3D, 0x1D3A50, 0x2B4C63, 0xEFFAFF, 0xB1CDD9, 0x5F849C, 0xF7DA96, 0x346B87, 0x70E0C6, 0xF5B578, 0xF27474, false),
    ];

    public static float Scale => MathF.Max(0.75f, ImGuiHelpers.GlobalScale);

    public static float Scaled(float px) => px * Scale;

    public static UiPalette Current { get; private set; } = Palettes[0];

    public static int DetectedGameThemeIndex { get; private set; }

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
        detectedGameTheme = ReadGameThemeIndex();
        var index = (int)mode - 1;
        return Palettes[index is >= 0 and <= 3 ? index : detectedGameTheme];
    }

    public static UiThemeScope Push(UiThemeMode mode)
    {
        var previous = Current;
        var p = Current = ResolvePalette(mode, out var detected);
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
        Color(ImGuiCol.Border, p.Edge);
        Color(ImGuiCol.Separator, p.Edge);
        Color(ImGuiCol.TableBorderStrong, p.Edge);
        Color(ImGuiCol.ScrollbarGrab, p.Edge);
        Color(ImGuiCol.ResizeGrip, p.Edge);
        Color(ImGuiCol.Text, p.Ink);
        Color(ImGuiCol.TextDisabled, p.Muted);
        Color(ImGuiCol.TitleBg, p.Field);
        Color(ImGuiCol.TitleBgActive, p.Field);
        Color(ImGuiCol.TitleBgCollapsed, p.Field);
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
        Color(ImGuiCol.TableRowBgAlt, p.Ink, 0.05f);
        Color(ImGuiCol.TableBorderLight, p.Edge, 0.45f);

        Metric(ImGuiStyleVar.WindowRounding, 10f);
        Metric(ImGuiStyleVar.ChildRounding, 7f);
        Metric(ImGuiStyleVar.FrameRounding, 5f);
        Metric(ImGuiStyleVar.PopupRounding, 7f);
        Metric(ImGuiStyleVar.TabRounding, 5f);
        Metric(ImGuiStyleVar.WindowBorderSize, 1.25f);
        Metric(ImGuiStyleVar.FrameBorderSize, 1f);
        Metric(ImGuiStyleVar.ChildBorderSize, 1f);
        Metric(ImGuiStyleVar.ScrollbarSize, 11f);
        Padding(ImGuiStyleVar.WindowPadding, 13, 11);
        Padding(ImGuiStyleVar.ItemSpacing, 7, 6);
        Padding(ImGuiStyleVar.FramePadding, 9, 5);
        return new UiThemeScope(colors, vars, previous);
    }

    internal static void Restore(int colors, int vars, UiPalette previous)
    {
        if (vars > 0)
        {
            ImGui.PopStyleVar(vars);
            ImGui.PopStyleColor(colors);
            Current = previous;
        }
    }
}
