using System.Collections.Concurrent;
using AddonToolkit.Interfaces;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AddonToolkit.Internal.Services;

internal sealed class PluginATKEnvironment
(
    IDalamudPluginInterface pluginInterface,
    IReliableFileStorage    fileStorage
) : IATKEnvironment
{
    public string HostID => pluginInterface.InternalName;

    public DirectoryInfo ConfigDirectory => pluginInterface.ConfigDirectory;

    public string AssetDirectory =>
        Path.Combine
        (
            pluginInterface.AssemblyLocation.DirectoryName ?? throw new InvalidOperationException("无法获取插件程序集所在目录。"),
            "Assets"
        );

    public ConcurrentDictionary<nint, Type> GetOrCreateSharedNodeMap() =>
        pluginInterface.GetOrCreateData(NODE_DATA_SHARE_KEY, static () => new ConcurrentDictionary<nint, Type>());

    public void RelinquishSharedNodeMap() =>
        pluginInterface.RelinquishData(NODE_DATA_SHARE_KEY);

    public Task WriteAllTextAsync(string path, string content) =>
        fileStorage.WriteAllTextAsync(path, content);

    public Task<string> ReadAllTextAsync(string path) =>
        fileStorage.ReadAllTextAsync(path);

    #region 常量

    private const string NODE_DATA_SHARE_KEY = "TypeMappedCustomNodes";

    #endregion
}
