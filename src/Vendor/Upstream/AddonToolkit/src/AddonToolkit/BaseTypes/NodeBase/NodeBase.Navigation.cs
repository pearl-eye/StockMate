using AddonToolkit.Enums;
using AddonToolkit.Internal.Navigation;
using AddonToolkit.Nodes;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    internal virtual bool HasNavigationPostProcess => false;

    /// <summary>
    ///     获取或设置本节点参与所属界面自动手柄导航的策略。
    /// </summary>
    public NavigationPolicy NavigationPolicy
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            NotifyNavigationDirty();
        }
    }

    /// <summary>
    ///     获取或设置本节点是否作为所属界面打开时的初始手柄焦点。
    /// </summary>
    public bool IsInitialFocus
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            NotifyNavigationDirty();
        }
    }

    internal NativeAddon? OwnerAddon { get; set; }

    internal NativeAddon? ResolveOwnerAddon()
    {
        var node = this;

        while (node.ParentNode is { } parent)
            node = parent;

        return node.OwnerAddon;
    }

    internal void NotifyNavigationDirty() =>
        ResolveOwnerAddon()?.MarkNavigationDirty();

    /// <summary>
    ///     由特殊复合控件覆写以接管自身子树的导航目标收集，返回 <see langword="true" /> 表示已处理。
    /// </summary>
    internal virtual bool CollectNavigationTargets
    (
        List<ControllerNavigationSolver.NavigationTarget> targets,
        List<NodeBase>                                    postProcessors,
        HashSet<nint>                                     validFocusNodes,
        float                                             offsetX,
        float                                             offsetY,
        float                                             scaleX,
        float                                             scaleY
    ) =>
        false;

    /// <summary>
    ///     导航图重建完成后执行，供需要根据滚动位置截留方向连线的控件覆写。
    /// </summary>
    internal virtual void OnNavigationRebuilt()
    {
    }

    internal void ScrollAncestorsIntoView()
    {
        var ancestor = ParentNode;

        while (ancestor is not null)
        {
            if (ancestor is ScrollingNode scrollingNode)
                scrollingNode.ScrollToNode(this);

            ancestor = ancestor.ParentNode;
        }
    }
}
