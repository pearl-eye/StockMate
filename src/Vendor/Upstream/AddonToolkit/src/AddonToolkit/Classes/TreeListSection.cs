using AddonToolkit.Nodes;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Classes;

/// <summary>
///     用于 <see cref="TreeListNode{T,TU}" /> 的可折叠分组，支持任意层级嵌套子分组。
/// </summary>
public class TreeListSection<T>
{
    /// <summary>
    ///     获取或设置分组标题文本。
    /// </summary>
    public required ReadOnlySeString Header { get; set; }

    /// <summary>
    ///     获取或设置直接隶属该分组的条目列表。
    /// </summary>
    public List<T> Entries { get; set; } = [];

    /// <summary>
    ///     获取或设置展开该分组后显示的子分组列表。
    /// </summary>
    public List<TreeListSection<T>> Children { get; set; } = [];
}
