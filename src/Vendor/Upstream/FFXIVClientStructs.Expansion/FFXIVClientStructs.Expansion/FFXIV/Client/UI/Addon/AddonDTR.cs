using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon;

/// <summary>
///     服务器信息栏窗口（AddonDTR）。
/// </summary>
[GenerateInterop]
[Inherits<AtkUnitBase>]
[Addon("_DTR")]
[StructLayout(LayoutKind.Explicit, Size = 896)]
public unsafe partial struct AddonDTR
{
    /// <summary>
    ///     节点 2，服务器名容器节点。
    /// </summary>
    [FieldOffset(856)]
    public AtkResNode* WorldNameContainerNode;

    /// <summary>
    ///     节点 4，服务器名文本节点。
    /// </summary>
    [FieldOffset(864)]
    public AtkTextNode* WorldNameTextNode;

    /// <summary>
    ///     节点 3，服务器图标节点。
    /// </summary>
    [FieldOffset(872)]
    public AtkResNode* WorldNameIconNode;

    /// <summary>
    ///     更新服务器名节点的文本、动画与可见性，并返回排版后的左侧 X 坐标。
    /// </summary>
    /// <param name="numberArrayData">服务器信息栏数值数组。</param>
    /// <param name="stringArrayData">服务器信息栏字符串数组。</param>
    /// <param name="currentX">当前已排版原生节点的最左侧 X 坐标。</param>
    /// <returns>计入服务器名节点后的最左侧 X 坐标。</returns>
    [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 55 41 56 41 57 48 83 EC ?? 4C 8B EA 0F 29 74 24")]
    public partial int UpdateWorldName(NumberArrayData* numberArrayData, StringArrayData* stringArrayData, int currentX);
}
