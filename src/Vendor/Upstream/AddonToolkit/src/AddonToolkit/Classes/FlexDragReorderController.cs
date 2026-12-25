using AddonToolkit.BaseTypes;
using AddonToolkit.Internal.DragReorder;

namespace AddonToolkit.Classes;

/// <summary>
///     控制弹性布局容器的单轴子节点鼠标拖拽排序配置、自定义预览与拖拽把手。
/// </summary>
public sealed class FlexDragReorderController : DragReorderController<NodeBase>
{
    private readonly Action onHandleSelectorChanged;

    internal FlexDragReorderController
    (
        IDragReorderHost  host,
        DragReorderEngine engine,
        Action            onHandleSelectorChanged
    ) : base(host, engine) =>
        this.onHandleSelectorChanged = onHandleSelectorChanged;

    /// <summary>
    ///     自定义拖拽悬浮预览节点创建工厂；未设置或返回 <see langword="null" /> 时使用当前风格的默认半透明外框预览。
    /// </summary>
    public Func<NodeBase, NodeBase?>? PreviewFactory { get; set; }

    /// <summary>
    ///     指定每个子节点内部用于触发拖拽排序的把手节点；未设置或返回 <see langword="null" /> 时默认以子节点自身作为触发区域。
    /// </summary>
    public Func<NodeBase, NodeBase?>? DragHandleSelector
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            onHandleSelectorChanged();
        }
    }
}
