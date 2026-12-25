using System.Collections.Concurrent;
using System.Collections.Frozen;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;

namespace AddonToolkit.Classes;

/// <summary>
///     解析并缓存界面布局文件中各部件列表的纹理信息，避免重复读取布局资源。
/// </summary>
public static class ULDPartResolver
{
    private static readonly ConcurrentDictionary<string, FrozenDictionary<uint, ULDPartInfo[]>> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     获取指定布局的部件列表，索引为布局文件内声明的部件列表 ID。
    /// </summary>
    public static bool TryGetPartList
    (
        string            uldPath,
        uint              partListID,
        out ULDPartInfo[] parts
    )
    {
        parts = [];

        if (string.IsNullOrWhiteSpace(uldPath) ||
            !uldPath.EndsWith(".uld", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Cache.TryGetValue(uldPath, out var partLists))
        {
            partLists = LoadPartLists(uldPath);
            if (partLists is null)
                return false;

            partLists = Cache.GetOrAdd(uldPath, partLists);
        }

        return partLists.TryGetValue(partListID, out parts!);
    }

    /// <summary>
    ///     获取指定布局部件列表中的单个部件。
    /// </summary>
    public static bool TryGetPart
    (
        string          uldPath,
        uint            partListID,
        uint            partID,
        out ULDPartInfo partInfo
    )
    {
        partInfo = default;

        if (!TryGetPartList(uldPath, partListID, out var parts) ||
            partID >= parts.Length)
            return false;

        partInfo = parts[partID];
        return true;
    }

    /// <summary>
    ///     清空全部布局解析缓存，应在界面主题或游戏资源发生变化后调用。
    /// </summary>
    public static void ClearCache() =>
        Cache.Clear();

    private static FrozenDictionary<uint, ULDPartInfo[]>? LoadPartLists
    (
        string uldPath
    )
    {
        var uldFile = IDataManager.Instance().GetFile<UldFile>(uldPath);
        if (uldFile is null)
            return null;

        if (uldFile.Parts.Length is 0)
            return FrozenDictionary<uint, ULDPartInfo[]>.Empty;

        var assets          = new Dictionary<uint, (string Path, bool SupportsTheme)>();
        var assetsHaveTheme = uldFile.WidgetData.AssetsHaveThemeSupport;

        foreach (var asset in uldFile.AssetData)
        {
            if (asset.Path is null)
                continue;

            var path = new string(asset.Path).TrimEnd('\0');
            if (path.Length is 0)
                continue;

            assets[asset.Id] = (path, assetsHaveTheme && asset.ThemeSupportBitmask is not 0);
        }

        var partLists = new Dictionary<uint, ULDPartInfo[]>(uldFile.Parts.Length);

        foreach (var partList in uldFile.Parts)
        {
            if (partList.Parts is not { } parts)
            {
                partLists[partList.Id] = [];
                continue;
            }

            var result = new ULDPartInfo[parts.Length];

            for (var index = 0; index < parts.Length; index++)
            {
                var part   = parts[index];
                var exists = assets.TryGetValue(part.TextureId, out var asset);

                result[index] = new ULDPartInfo
                (
                    exists ?
                        asset.Path :
                        string.Empty,
                    part.U,
                    part.V,
                    part.W,
                    part.H,
                    exists && asset.SupportsTheme
                );
            }

            partLists[partList.Id] = result;
        }

        return partLists.ToFrozenDictionary();
    }
}
