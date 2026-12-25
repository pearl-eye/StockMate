namespace AddonToolkit.Internal.Classes;

/// <summary>
///     延迟解析的界面布局部件列表引用，用于整体加载九宫格的多部件纹理。
/// </summary>
/// <param name="ULDPath">界面布局文件路径。</param>
/// <param name="PartListID">布局文件内声明的部件列表 ID。</param>
/// <param name="ResolveTheme">是否解析当前界面主题。</param>
internal readonly record struct ULDPartListRef
(
    string ULDPath,
    uint   PartListID,
    bool   ResolveTheme = true
);
