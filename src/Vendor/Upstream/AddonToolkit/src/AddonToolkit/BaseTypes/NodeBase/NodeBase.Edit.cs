using System.Numerics;
using AddonToolkit.Internal.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    private NodeEditState? editState;

    /// <summary>
    ///     节点缩放拖拽结束、松开鼠标后触发的回调。
    /// </summary>
    public Action<NodeBase>? OnResizeComplete { get; set; }

    /// <summary>
    ///     节点移动拖拽结束、松开鼠标后触发的回调。
    /// </summary>
    public Action<NodeBase>? OnMoveComplete { get; set; }

    /// <summary>
    ///     节点移动或缩放编辑完成后触发的回调。
    /// </summary>
    public Action<NodeBase>? OnEditComplete { get; set; }

    /// <summary>
    ///     获取或设置当前节点是否允许拖拽移动。
    /// </summary>
    public bool EnableMoving
    {
        get;
        set
        {
            field = value;
            if (value)
                EnableEditMode(NodeEditMode.Move);
            else
                DisableEditMode(NodeEditMode.Move);
        }
    }

    /// <summary>
    ///     获取或设置当前节点是否允许拖拽缩放。
    /// </summary>
    public bool EnableResizing
    {
        get;
        set
        {
            field = value;
            if (value)
                EnableEditMode(NodeEditMode.Resize);
            else
                DisableEditMode(NodeEditMode.Resize);
        }
    }

    /// <summary>
    ///     启用指定编辑模式，并按需创建编辑覆盖层与视口拖拽事件监听。
    /// </summary>
    public void EnableEditMode
    (
        NodeEditMode mode
    )
    {
        var state = editState ??= new NodeEditState();
        state.CurrentEditMode |= mode;

        if (state.OverlayNode is null)
        {
            state.OverlayNode = new NodeEditOverlayNode
            {
                Position = new Vector2(-16.0f, -16.0f),
                Size     = Size + new Vector2(32.0f, 32.0f)
            };
            state.OverlayNode.AttachNode(this);
        }

        state.OverlayNode.ShowParts = state.CurrentEditMode.HasFlag(NodeEditMode.Resize);

        state.EditBaseEventsHandle ??= AtkEventManager.Instance().RegisterViewport
        (
            [AtkEventType.MouseMove, AtkEventType.MouseDown],
            OnEditEvent,
            state.OverlayNode
        );
    }

    /// <summary>
    ///     关闭指定编辑模式，当移动与缩放均关闭时清理覆盖层与鼠标状态。
    /// </summary>
    public void DisableEditMode
    (
        NodeEditMode mode
    )
    {
        var state = editState;
        if (state is null)
            return;

        state.CurrentEditMode &= ~mode;

        if (state.CurrentEditMode.HasFlag(NodeEditMode.Resize) ||
            state.CurrentEditMode.HasFlag(NodeEditMode.Move))
            return;

        CleanupEditState(state, false);
        editState = null;
    }

    private void DisposeEditMode
    (
        bool isNativeDestructor
    )
    {
        var state = editState;
        if (state is null)
            return;

        editState = null;
        CleanupEditState(state, isNativeDestructor);
    }

    private static void CleanupEditState
    (
        NodeEditState state,
        bool          isNativeDestructor
    )
    {
        state.IsMoving   = false;
        state.IsResizing = false;

        if (state.IsCursorSet)
        {
            ResetCursor();
            state.IsCursorSet = false;
        }

        state.EditMouseUpHandle?.Dispose();
        state.EditMouseUpHandle = null;

        state.EditBaseEventsHandle?.Dispose();
        state.EditBaseEventsHandle = null;

        if (state.OverlayNode is null)
            return;

        if (!isNativeDestructor)
        {
            state.OverlayNode.DetachNode();
            state.OverlayNode.Dispose();
        }

        state.OverlayNode = null;
    }

    private void OnEditEvent
    (
        AtkEventArgs args
    )
    {
        var state = editState;
        if (state?.OverlayNode is null ||
            state.EditBaseEventsHandle is null)
            return;

        var     overlay       = state.OverlayNode;
        var     atkEventData  = args.EventData;
        var     atkEvent      = args.Event;
        ref var mouseData     = ref atkEventData->MouseData;
        var     mousePosition = new Vector2(mouseData.PosX, mouseData.PosY);
        var     mouseDelta    = mousePosition - state.ClickStartPosition;

        switch (args.EventType)
        {
            case AtkEventType.MouseMove when state.IsMoving:
                Position                 += mouseDelta;
                state.ClickStartPosition =  mousePosition;
                atkEvent->SetEventIsHandled(true);
                break;

            case AtkEventType.MouseMove when !state.IsResizing:
                overlay.UpdateHover(atkEventData);
                break;

            case AtkEventType.MouseMove when state.IsResizing:
                Position                 += overlay.GetPositionDelta(mouseDelta);
                Size                     += overlay.GetSizeDelta(mouseDelta);
                overlay.Size             =  Size + new Vector2(32.0f, 32.0f);
                state.ClickStartPosition =  mousePosition;
                atkEvent->SetEventIsHandled(true);
                break;

            case AtkEventType.MouseDown when !state.IsResizing && overlay.AnyHovered() && state.CurrentEditMode.HasFlag(NodeEditMode.Resize):
                state.EditMouseUpHandle  ??= AtkEventManager.Instance().RegisterViewport(AtkEventType.MouseUp, OnEditEvent, overlay);
                state.IsResizing         =   true;
                state.ClickStartPosition =   mousePosition;
                atkEvent->SetEventIsHandled(true);
                break;

            case AtkEventType.MouseUp when state.IsResizing:
                OnResizeComplete?.Invoke(this);
                OnEditComplete?.Invoke(this);
                state.IsResizing = false;
                state.EditMouseUpHandle?.Dispose();
                state.EditMouseUpHandle = null;
                break;

            case AtkEventType.MouseDown when !overlay.AnyHovered()                &&
                                             overlay.CheckCollision(atkEventData) &&
                                             !state.IsMoving                      &&
                                             state.CurrentEditMode.HasFlag(NodeEditMode.Move):
                state.EditMouseUpHandle  ??= AtkEventManager.Instance().RegisterViewport(AtkEventType.MouseUp, OnEditEvent, overlay);
                state.IsMoving           =   true;
                state.ClickStartPosition =   mousePosition;
                atkEvent->SetEventIsHandled(true);
                break;

            case AtkEventType.MouseUp when state.IsMoving:
                OnMoveComplete?.Invoke(this);
                OnEditComplete?.Invoke(this);
                state.IsMoving = false;
                state.EditMouseUpHandle?.Dispose();
                state.EditMouseUpHandle = null;
                break;
        }

        if (state.IsCursorSet)
        {
            ResetCursor();
            state.IsCursorSet = false;
        }

        if (state.CurrentEditMode.HasFlag(NodeEditMode.Move))
        {
            if (state.IsMoving)
            {
                SetCursor(AtkCursor.CursorType.Grab);
                state.IsCursorSet = true;
            }
            else if (CheckCollision(atkEventData))
            {
                SetCursor(AtkCursor.CursorType.Hand);
                state.IsCursorSet = true;
            }
        }

        if (overlay.AnyHovered() &&
            state.CurrentEditMode.HasFlag(NodeEditMode.Resize))
        {
            overlay.SetCursor();
            state.IsCursorSet = true;
        }
    }

    private static void SetCursor
    (
        AtkCursor.CursorType cursor
    ) =>
        AtkCursor.Instance()->SetOverride(cursor);

    private static void ResetCursor() =>
        AtkCursor.Instance()->ResetOverride();

    private sealed class NodeEditState
    {
        public Vector2              ClickStartPosition = Vector2.Zero;
        public NodeEditMode         CurrentEditMode;
        public AtkEventHandle?      EditBaseEventsHandle;
        public AtkEventHandle?      EditMouseUpHandle;
        public bool                 IsCursorSet;
        public bool                 IsMoving;
        public bool                 IsResizing;
        public NodeEditOverlayNode? OverlayNode;
    }
}
