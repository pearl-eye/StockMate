namespace AddonToolkit.Internal.Classes;

/// <summary>
///     延迟解析的界面布局部件引用，避免在静态初始化阶段访问游戏资源。
/// </summary>
/// <param name="ULDPath">界面布局文件路径。</param>
/// <param name="PartListID">布局文件内声明的部件列表 ID。</param>
/// <param name="PartID">部件在部件列表中的索引。</param>
/// <param name="ResolveTheme">是否解析当前界面主题。</param>
internal readonly record struct ULDPartRef
(
    string ULDPath,
    uint   PartListID,
    uint   PartID,
    bool   ResolveTheme = true
);
