using System.Numerics;
using AddonToolkit.BaseTypes;

namespace AddonToolkit.Styles;

/// <summary>承载风格窗口的分层外观（底层背景与装饰、顶层叠加边框）及尺寸变化更新，不包含标题栏交互逻辑。</summary>
public abstract class WindowChrome
{
    /// <summary>将底层背景与装饰节点挂接到目标窗口或扩展段节点下方。</summary>
    public abstract void AttachUnderlay(NodeBase parent);

    /// <summary>将顶层前景边框或饰条挂接到标题栏之上；默认无顶层叠加。</summary>
    public virtual void AttachOverlay(NodeBase parent)
    {
    }

    /// <summary>窗口尺寸或标题栏显示状态变化时同步更新外观节点布局。</summary>
    public abstract void UpdateLayout(Vector2 windowSize, bool showHeader);

    /// <summary>窗口焦点状态发生变化时更新焦点可见性（若依赖独立焦点节点）。</summary>
    public virtual void SetFocused(bool focused)
    {
    }

    /// <summary>获取当前窗口外观是否处于聚焦表现。</summary>
    public virtual bool IsFocused => false;
}
