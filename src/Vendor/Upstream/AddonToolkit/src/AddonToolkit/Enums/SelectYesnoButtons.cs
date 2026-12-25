namespace AddonToolkit.Enums;

/// <summary>
///     选择对话框需要显示的按钮。
/// </summary>
[Flags]
public enum SelectYesnoButtons : byte
{
    /// <summary>
    ///     不显示任何按钮。
    /// </summary>
    None = 0,

    /// <summary>
    ///     显示“是”按钮。
    /// </summary>
    Yes = 1,

    /// <summary>
    ///     显示“否”按钮。
    /// </summary>
    No = 2,

    /// <summary>
    ///     同时显示“是”与“否”按钮。
    /// </summary>
    Both = Yes | No
}
