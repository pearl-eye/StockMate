using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Classes;

/// <summary>
///     封装原生界面事件回调参数的零分配只读结构体。
/// </summary>
public readonly unsafe struct AtkEventArgs
(
    AtkEventType  eventType,
    AtkUnitBase*  addon,
    AtkResNode*   node,
    AtkEvent*     atkEvent,
    AtkEventData* eventData
)
{
    /// <summary>
    ///     获取本次触发的事件类型。
    /// </summary>
    public AtkEventType EventType { get; } = eventType;

    /// <summary>
    ///     获取绑定该事件的界面指针；独立节点或视口事件为 <see langword="null" />。
    /// </summary>
    public AtkUnitBase* Addon { get; } = addon;

    /// <summary>
    ///     获取触发该事件的节点指针；未绑定节点时为 <see langword="null" />。
    /// </summary>
    public AtkResNode* Node { get; } = node;

    /// <summary>
    ///     获取原生 <see cref="AtkEvent" /> 指针。
    /// </summary>
    public AtkEvent* Event { get; } = atkEvent;

    /// <summary>
    ///     获取原生 <see cref="AtkEventData" /> 指针。
    /// </summary>
    public AtkEventData* EventData { get; } = eventData;

    /// <summary>
    ///     获取本次事件是否为鼠标左键点击。
    /// </summary>
    public bool IsLeftClick => EventData != null && EventData->IsLeftClick;

    /// <summary>
    ///     获取本次事件是否为鼠标右键点击。
    /// </summary>
    public bool IsRightClick => EventData != null && EventData->IsRightClick;

    /// <summary>
    ///     获取本次事件是否未按下任何修饰键且未处于拖拽状态。
    /// </summary>
    public bool IsNoModifier => EventData != null && EventData->IsNoModifier;

    /// <summary>
    ///     获取本次事件触发时是否按住 Alt 键。
    /// </summary>
    public bool IsAltHeld => EventData != null && EventData->IsAltHeld;

    /// <summary>
    ///     获取本次事件触发时是否按住 Ctrl 键。
    /// </summary>
    public bool IsControlHeld => EventData != null && EventData->IsControlHeld;

    /// <summary>
    ///     获取本次事件触发时是否按住 Shift 键。
    /// </summary>
    public bool IsShiftHeld => EventData != null && EventData->IsShiftHeld;

    /// <summary>
    ///     获取本次事件是否处于拖拽状态。
    /// </summary>
    public bool IsDragging => EventData != null && EventData->IsDragging;

    /// <summary>
    ///     获取本次事件是否为鼠标滚轮向上滚动。
    /// </summary>
    public bool IsScrollUp => EventData != null && EventData->IsScrollUp;

    /// <summary>
    ///     获取本次事件是否为鼠标滚轮向下滚动。
    /// </summary>
    public bool IsScrollDown => EventData != null && EventData->IsScrollDown;

    /// <summary>
    ///     获取本次事件触发时的鼠标位置；事件数据为空时返回零向量。
    /// </summary>
    public Vector2 MousePosition => EventData != null ?
                                        EventData->MousePosition :
                                        Vector2.Zero;

    /// <summary>
    ///     获取本次鼠标滚轮事件的有符号滚动量；事件数据为空时返回 0。
    /// </summary>
    public int ScrollValue => EventData != null ?
                                  EventData->ScrollValue :
                                  0;

    /// <summary>
    ///     将当前原生事件标记为已处理。
    /// </summary>
    /// <param name="suppressViewportDispatch">是否阻止该事件继续向视口事件管理器派发。</param>
    public void SetHandled(bool suppressViewportDispatch = false)
    {
        if (Event == null)
            return;

        Event->SetEventIsHandled(suppressViewportDispatch);
    }
}
