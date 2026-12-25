namespace AddonToolkit.Classes;

/// <summary>
///     保存游戏窗口的编号和显示信息快照。
/// </summary>
/// <param name="ID">窗口实例编号。</param>
/// <param name="Name">窗口内部名称。</param>
/// <param name="Title">窗口标题。</param>
/// <param name="IsVisible">采集信息时窗口是否可见。</param>
public sealed record WindowListItemData
(
    ushort ID,
    string Name,
    string Title,
    bool   IsVisible
);
