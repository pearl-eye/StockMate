using System;

namespace StockMate.Presentation;

/// <summary>
/// 原生窗体风格预设的纯 C# 展示文案与命令解析表（零 AddonToolkit 依赖）。
/// </summary>
internal static class NativeStyleCatalog
{
    public static readonly NativeWindowStylePreset[] AllPresets = Enum.GetValues<NativeWindowStylePreset>();

    public static string GetDisplayLabel(NativeWindowStylePreset preset) => preset switch
    {
        NativeWindowStylePreset.Island => "无人岛木纹",
        NativeWindowStylePreset.OccultCrescent => "新月岛星空",
        NativeWindowStylePreset.BlueMage => "青魔法典籍",
        NativeWindowStylePreset.CosmicExploration => "宇宙探索",
        NativeWindowStylePreset.Lobby => "登录大厅",
        _ => "标准风格（跟随游戏主题）",
    };

    public static string GetShortLabel(NativeWindowStylePreset preset) => preset switch
    {
        NativeWindowStylePreset.Island => "无人岛",
        NativeWindowStylePreset.OccultCrescent => "新月岛",
        NativeWindowStylePreset.BlueMage => "青魔法典籍",
        NativeWindowStylePreset.CosmicExploration => "宇宙探索",
        NativeWindowStylePreset.Lobby => "登录大厅",
        _ => "标准风格",
    };

    public static bool TryParseCommandKeyword(string token, out NativeWindowStylePreset preset)
    {
        switch (token.Trim().ToLowerInvariant())
        {
            case "standard" or "default" or "std":
                preset = NativeWindowStylePreset.Standard;
                return true;
            case "island" or "mji":
                preset = NativeWindowStylePreset.Island;
                return true;
            case "occult" or "occultcrescent" or "mkd":
                preset = NativeWindowStylePreset.OccultCrescent;
                return true;
            case "bluemage" or "blu" or "aoz":
                preset = NativeWindowStylePreset.BlueMage;
                return true;
            case "cosmic" or "cosmicexploration" or "wks":
                preset = NativeWindowStylePreset.CosmicExploration;
                return true;
            case "lobby":
                preset = NativeWindowStylePreset.Lobby;
                return true;
            default:
                preset = NativeWindowStylePreset.Standard;
                return false;
        }
    }
}
