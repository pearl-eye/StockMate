using System.Collections.Concurrent;

namespace AddonToolkit.Interfaces;

/// <summary>
///     提供 AddonToolkit 在不同宿主（插件或 Dalamud 内核）下运行所需的环境标识、目录与共享状态能力。
/// </summary>
public interface IATKEnvironment
{
    /// <summary>
    ///     获取当前宿主标识名称（插件侧为内部名称，内核侧为固定标识）。
    /// </summary>
    string HostID { get; }

    /// <summary>
    ///     获取用于存储原生界面位置与缩放配置的目录。
    /// </summary>
    DirectoryInfo ConfigDirectory { get; }

    /// <summary>
    ///     获取随附纹理等静态资源所在目录。
    /// </summary>
    string AssetDirectory { get; }

    /// <summary>
    ///     获取或创建跨上下文共享的自定义节点类型映射表。
    /// </summary>
    ConcurrentDictionary<nint, Type> GetOrCreateSharedNodeMap();

    /// <summary>
    ///     释放当前宿主对共享自定义节点类型映射表的持有。
    /// </summary>
    void RelinquishSharedNodeMap();

    /// <summary>
    ///     异步将文本写入指定路径。
    /// </summary>
    Task WriteAllTextAsync(string path, string content);

    /// <summary>
    ///     异步读取指定路径的全部文本。
    /// </summary>
    Task<string> ReadAllTextAsync(string path);
}
