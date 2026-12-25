using AddonToolkit.Styles;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    private UIStyle? localStyle;

    /// <summary>当前节点的显式界面风格；为 null 时沿节点树向上继承，未挂接时回退到标准风格。</summary>
    public UIStyle? Style
    {
        get => localStyle;
        set
        {
            if (ReferenceEquals(localStyle, value))
                return;

            localStyle = value;
            UpdateResolvedStyle();
        }
    }

    /// <summary>当前节点实际生效的界面风格。</summary>
    public UIStyle ResolvedStyle { get; private set; } = UIStyles.Standard;

    internal void UpdateResolvedStyle()
    {
        var effective = localStyle ?? ParentNode?.ResolvedStyle ?? UIStyles.Standard;
        PropagateResolvedStyle(effective);
    }

    internal void PropagateInheritedStyle(UIStyle inheritedStyle)
    {
        if (localStyle is not null)
            return;

        PropagateResolvedStyle(inheritedStyle);
    }

    private void PropagateResolvedStyle(UIStyle nextStyle)
    {
        if (ReferenceEquals(ResolvedStyle, nextStyle))
            return;

        ResolvedStyle = nextStyle;

        if (!IsDisposed &&
            ResNode != null)
            OnStyleChanged(nextStyle);

        foreach (var child in ChildNodes)
            child.PropagateInheritedStyle(nextStyle);
    }

    /// <summary>当前节点生效的界面风格发生变化时触发，供风格感知控件刷新外观。</summary>
    protected virtual void OnStyleChanged(UIStyle style) =>
        RefreshBoundColor(style.UseThemeColor);
}
