namespace AddonToolkit.Interfaces;

/// <summary>
///     提供显式重算节点布局的能力。
/// </summary>
public interface ILayoutUpdatable
{
    /// <summary>
    ///     按当前尺寸和内容重新计算布局。
    /// </summary>
    void RecalculateLayout();
}
