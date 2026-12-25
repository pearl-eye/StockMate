using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Classes;

/// <summary>
///     Data entry representing a tab bar entry.
/// </summary>
public class TabBarEntry
{
    /// <summary>
    ///     The displayed label.
    /// </summary>
    public ReadOnlySeString Label { get; set; }

    /// <summary>
    ///     Tooltip shown when hovering the tab.
    /// </summary>
    public ReadOnlySeString? Tooltip { get; set; }

    /// <summary>
    ///     Game text id for loading a label automatically.
    /// </summary>
    public uint TextID { get; set; }

    /// <summary>
    ///     Game text sheet type for loading a label automatically.
    /// </summary>
    public NodeData.SheetType SheetType { get; set; }

    /// <summary>
    ///     获取或设置选中此页签时执行的可选回调。
    /// </summary>
    public Action? OnClick { get; set; }

    /// <summary>
    ///     获取或设置此页签初始是否可用，默认为真。
    /// </summary>
    public bool IsEnabled { get; set; } = true;
}
