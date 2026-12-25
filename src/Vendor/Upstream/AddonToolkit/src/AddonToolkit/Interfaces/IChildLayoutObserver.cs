using AddonToolkit.BaseTypes;

namespace AddonToolkit.Interfaces;

/// <summary>
///     供父容器监听子节点尺寸、缩放或可见性变更的内部协议。
/// </summary>
internal interface IChildLayoutObserver
{
    /// <summary>
    ///     当被管理的子节点布局相关属性发生变化时调用。
    /// </summary>
    void OnChildLayoutInvalidated(NodeBase child);
}
