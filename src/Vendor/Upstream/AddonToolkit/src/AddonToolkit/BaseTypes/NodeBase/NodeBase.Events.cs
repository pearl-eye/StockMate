using FFXIVClientStructs.Expansion.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    private Dictionary<AtkEventType, NodeEventEntry>? eventHandlers;

    /// <summary>
    ///     Gets or sets whether this node should show a clickable cursor when hovered.
    /// </summary>
    public bool ShowClickableCursor
    {
        get => DrawFlags.HasFlag(DrawFlags.ClickableCursor);
        set
        {
            if (value)
                DrawFlags |= DrawFlags.ClickableCursor;
            else
                DrawFlags &= ~DrawFlags.ClickableCursor;
        }
    }

    /// <summary>
    ///     Adds an event forwarder for sending managed events back to native for handling.
    /// </summary>
    /// <example>
    ///     Forwarding mousewheel events from one node to an existing AtkComponentScrollbar, to make the game scroll as if the bar
    ///     was being scrolled.
    /// </example>
    public void AddLinkedEvent
    (
        AtkEventListener*     eventListener,
        uint                  eventParam,
        params AtkEventType[] eventTypes
    )
    {
        foreach (var eventType in eventTypes)
            ResNode->AtkEventManager.RegisterEvent(eventType, eventParam, null, this, eventListener, false);
    }

    /// <summary>
    ///     Adds a no-arg callback action for the specified event type.
    /// </summary>
    public void AddEvent
    (
        AtkEventType eventType,
        Action       callback
    )
    {
        eventHandlers ??= [];

        if (eventHandlers.TryGetValue(eventType, out var entry))
        {
            entry.OnActionDelegate += callback;
            return;
        }

        var handle = AtkEventManager.Instance().Register(ResNode, eventType, HandleEvents, autoSetNodeFlags: true);
        SyncHiddenRespondToMouse();
        eventHandlers[eventType] = new NodeEventEntry
        {
            Handle           = handle,
            OnActionDelegate = callback
        };
        DLog.Verbose($"[{eventType}] 为节点“{GetType()}”[{(nint)ResNode:X}] 注册事件。");
    }

    /// <summary>
    ///     Adds a callback for the specified event type receiving <see cref="AtkEventArgs" />.
    /// </summary>
    public void AddEvent
    (
        AtkEventType     eventType,
        AtkEventCallback callback
    )
    {
        eventHandlers ??= [];

        if (eventHandlers.TryGetValue(eventType, out var entry))
        {
            entry.OnCallbackDelegate += callback;
            return;
        }

        var handle = AtkEventManager.Instance().Register(ResNode, eventType, HandleEvents, autoSetNodeFlags: true);
        SyncHiddenRespondToMouse();
        eventHandlers[eventType] = new NodeEventEntry
        {
            Handle             = handle,
            OnCallbackDelegate = callback
        };
        DLog.Verbose($"[{eventType}] 为节点“{GetType()}”[{(nint)ResNode:X}] 注册事件。");
    }

    /// <summary>
    ///     Removes all event handlers for the specified event type.
    /// </summary>
    public void RemoveEvent
    (
        AtkEventType eventType
    )
    {
        if (eventHandlers is null ||
            !eventHandlers.Remove(eventType, out var entry))
            return;

        DLog.Verbose($"[{eventType}] 注销节点“{GetType()}”[{(nint)ResNode:X}] 的事件。");
        entry.Handle?.Dispose();
    }

    /// <summary>
    ///     Removes the provided callback from the list of listeners for the specified event type.
    /// </summary>
    public void RemoveEvent
    (
        AtkEventType eventType,
        Action       callback
    )
    {
        if (eventHandlers is null ||
            !eventHandlers.TryGetValue(eventType, out var entry))
            return;

        entry.OnActionDelegate -= callback;

        if (entry.OnCallbackDelegate is null &&
            entry.OnActionDelegate is null)
            RemoveEvent(eventType);
    }

    /// <summary>
    ///     Removes the provided callback from the list of listeners for the specified event type.
    /// </summary>
    public void RemoveEvent
    (
        AtkEventType     eventType,
        AtkEventCallback callback
    )
    {
        if (eventHandlers is null ||
            !eventHandlers.TryGetValue(eventType, out var entry))
            return;

        entry.OnCallbackDelegate -= callback;

        if (entry.OnCallbackDelegate is null &&
            entry.OnActionDelegate is null)
            RemoveEvent(eventType);
    }

    private void DisposeEvents()
    {
        if (eventHandlers is null)
            return;

        foreach (var entry in eventHandlers.Values)
            entry.Handle?.Dispose();

        eventHandlers.Clear();
        eventHandlers = null;
    }

    private void HandleEvents(AtkEventArgs args)
    {
        if (IsDisposed ||
            !IsVisible ||
            eventHandlers is null)
            return;

        if (!eventHandlers.TryGetValue(args.EventType, out var entry))
            return;

        foreach (var noArgHandler in Delegate.EnumerateInvocationList(entry.OnActionDelegate))
        {
            try
            {
                noArgHandler();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }

        foreach (var callbackHandler in Delegate.EnumerateInvocationList(entry.OnCallbackDelegate))
        {
            try
            {
                callbackHandler(args);
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }
    }

    private sealed class NodeEventEntry
    {
        public AtkEventHandle?   Handle;
        public Action?           OnActionDelegate;
        public AtkEventCallback? OnCallbackDelegate;
    }
}
