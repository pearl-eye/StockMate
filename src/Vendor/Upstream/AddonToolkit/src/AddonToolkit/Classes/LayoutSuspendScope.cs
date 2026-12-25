using AddonToolkit.Interfaces;

namespace AddonToolkit.Classes;

/// <summary>
///     表示一次零堆分配的布局挂起作用域，释放时自动恢复所属容器的布局计算。
/// </summary>
public struct LayoutSuspendScope : IDisposable
{
    private ILayoutSuspendable? owner;

    internal LayoutSuspendScope(ILayoutSuspendable owner) =>
        this.owner = owner;

    /// <summary>
    ///     结束当前挂起作用域并通知容器按需恢复布局重算。
    /// </summary>
    public void Dispose()
    {
        var target = owner;

        if (target is null)
            return;

        owner = null;
        target.ResumeLayout();
    }
}
