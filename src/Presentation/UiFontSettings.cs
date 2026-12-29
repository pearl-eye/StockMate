using System;
using System.Collections.Generic;
using System.IO;

namespace StockMate.Presentation;

public enum UiFontPathStatus
{
    Default = 0,
    Valid = 1,
    UnsupportedExtension = 2,
    NotFound = 3,
}

public sealed record UiFontSettings
{
    public const int MinScalePercent = 80;
    public const int MaxScalePercent = 150;
    public const int DefaultScalePercent = 100;
    public const int ScaleStep = 5;

    public string FontPath { get; init; } = string.Empty;

    public int ScalePercent { get; init; } = DefaultScalePercent;

    internal bool IsDefault => string.IsNullOrEmpty(this.FontPath) && this.ScalePercent == DefaultScalePercent;

    internal float ScaleFactor => this.ScalePercent / 100f;

    internal UiFontSettings Normalize()
    {
        var path = CleanPath(this.FontPath);
        var percent = this.ScalePercent <= 0
            ? DefaultScalePercent
            : Math.Clamp(this.ScalePercent, MinScalePercent, MaxScalePercent);
        return path == this.FontPath && percent == this.ScalePercent
            ? this
            : this with { FontPath = path, ScalePercent = percent };
    }

    internal UiFontSettings Reset() => new();

    internal static string CleanPath(string? rawPath) =>
        string.IsNullOrWhiteSpace(rawPath) ? string.Empty : rawPath.Trim().Trim('"').Trim();
}

internal readonly record struct UiFontPreset(string DisplayName, string FilePath);

internal static class UiFontCatalog
{
    private static readonly (string FileName, string DisplayName)[] KnownFontNames =
    [
        ("msyh.ttc", "微软雅黑"),
        ("msyhbd.ttc", "微软雅黑（粗体）"),
        ("msyhl.ttc", "微软雅黑（细体）"),
        ("Deng.ttf", "等线"),
        ("Dengb.ttf", "等线（粗体）"),
        ("Dengl.ttf", "等线（细体）"),
        ("simhei.ttf", "黑体"),
        ("simsun.ttc", "宋体"),
        ("simkai.ttf", "楷体"),
        ("simfang.ttf", "仿宋"),
        ("NotoSansCJKsc-Regular.otf", "思源黑体"),
        ("NotoSansSC-Regular.ttf", "思源黑体"),
        ("NotoSansSC-VF.ttf", "思源黑体"),
        ("SourceHanSansSC-Regular.otf", "思源黑体"),
        ("SourceHanSansCN-Regular.otf", "思源黑体"),
        ("HarmonyOS_Sans_SC_Regular.ttf", "鸿蒙黑体"),
        ("LXGWWenKai-Regular.ttf", "霞鹜文楷"),
        ("LXGWWenKaiGB-Regular.ttf", "霞鹜文楷"),
        ("MiSans-Regular.ttf", "MiSans"),
        ("MiSans-Normal.ttf", "MiSans"),
        ("SarasaUiSC-Regular.ttf", "更纱黑体 UI"),
        ("sarasa-ui-sc-regular.ttf", "更纱黑体 UI"),
    ];

    internal static bool IsSupportedExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".ttf", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".otf", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".ttc", StringComparison.OrdinalIgnoreCase);
    }

    internal static (UiFontPathStatus Status, string NormalizedPath) ValidateFontPath(
        string? rawPath, Func<string, bool> fileExists)
    {
        var path = UiFontSettings.CleanPath(rawPath);
        if (path.Length == 0)
        {
            return (UiFontPathStatus.Default, string.Empty);
        }

        if (!IsSupportedExtension(path))
        {
            return (UiFontPathStatus.UnsupportedExtension, path);
        }

        return fileExists(path)
            ? (UiFontPathStatus.Valid, path)
            : (UiFontPathStatus.NotFound, path);
    }

    internal static IReadOnlyList<UiFontPreset> DiscoverSystemPresets()
    {
        var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var userDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "Windows",
            "Fonts");
        return BuildPresets(SafeEnumerateFiles(systemDir), SafeEnumerateFiles(userDir));
    }

    internal static IReadOnlyList<UiFontPreset> BuildPresets(
        IEnumerable<string> systemFontFiles,
        IEnumerable<string> userFontFiles)
    {
        var knownMap = new Dictionary<string, (int Order, string DisplayName)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < KnownFontNames.Length; i++)
        {
            knownMap[KnownFontNames[i].FileName] = (i, KnownFontNames[i].DisplayName);
        }

        var knownMatches = new SortedDictionary<int, UiFontPreset>();
        var seenDisplayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extraUserFonts = new List<UiFontPreset>();

        void RegisterKnown(IEnumerable<string> files)
        {
            foreach (var file in files)
            {
                if (string.IsNullOrWhiteSpace(file) || !IsSupportedExtension(file))
                {
                    continue;
                }

                var fileName = Path.GetFileName(file);
                if (knownMap.TryGetValue(fileName, out var info)
                    && !knownMatches.ContainsKey(info.Order)
                    && seenDisplayNames.Add(info.DisplayName))
                {
                    knownMatches[info.Order] = new UiFontPreset(info.DisplayName, file);
                    seenFileNames.Add(fileName);
                }
            }
        }

        // 先扫描系统目录，再扫描用户目录，优先保留标准安装路径，再补充用户自行安装的字体。
        RegisterKnown(systemFontFiles);
        RegisterKnown(userFontFiles);

        foreach (var file in userFontFiles)
        {
            if (string.IsNullOrWhiteSpace(file) || !IsSupportedExtension(file))
            {
                continue;
            }

            var fileName = Path.GetFileName(file);
            if (!seenFileNames.Add(fileName))
            {
                continue;
            }

            var display = Path.GetFileNameWithoutExtension(file);
            if (!string.IsNullOrWhiteSpace(display) && seenDisplayNames.Add(display))
            {
                extraUserFonts.Add(new UiFontPreset(display, file));
            }
        }

        extraUserFonts.Sort(static (a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName));
        var result = new List<UiFontPreset>(knownMatches.Count + extraUserFonts.Count);
        foreach (var pair in knownMatches)
        {
            result.Add(pair.Value);
        }

        result.AddRange(extraUserFonts);
        return result;
    }

    private static IEnumerable<string> SafeEnumerateFiles(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(directory);
        }
        catch
        {
            return [];
        }
    }
}
