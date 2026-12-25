using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AddonToolkit.Classes;
using AddonToolkit.Internal.Services;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Services;

/// <summary>
///     统一管理原生界面节点事件、独立节点事件与全局视口事件的底层服务。
/// </summary>
public sealed unsafe class AtkEventManager
{
    private static readonly List<nint> DeferredFreeListeners = [];

    private static AtkEventManager? ActiveInstance;
    private static int              ActiveDispatchDepth;
    private static bool             IsDeferredFreeScheduled;

    private readonly ConcurrentDictionary<uint, EventRegistration> registrations = [];

    private AtkEventListener* eventListener;
    private uint              nextParamKey;

    private AtkEventManager() { }

    /// <summary>
    ///     获取当前是否正处于原生事件回调派发过程中。
    /// </summary>
    public static bool IsDispatchingEvent => Volatile.Read(ref ActiveDispatchDepth) > 0;

    /// <summary>
    ///     获取当前活动的原生界面事件管理器实例。
    /// </summary>
    public static AtkEventManager Instance() =>
        ActiveInstance ?? throw new InvalidOperationException("AddonToolkit 尚未初始化，无法访问 AtkEventManager。");

    internal static void Initialize()
    {
        if (ActiveInstance is not null)
            return;

        var instance = new AtkEventManager();
        instance.InitCore();
    }

    internal static void Dispose()
    {
        var instance = ActiveInstance;
        instance?.UninitCore();
    }

    private void InitCore()
    {
        var listener = IMemorySpace.GetUISpace()->MallocZeroed<AtkEventListener>();
        var vtable   = IMemorySpace.GetUISpace()->MallocZeroed<AtkEventListener.AtkEventListenerVirtualTable>();

        vtable->Dtor               = (delegate* unmanaged<AtkEventListener*, byte, AtkEventListener*>)(delegate* unmanaged<void>)&NullSub;
        vtable->ReceiveGlobalEvent = (delegate* unmanaged<AtkEventListener*, AtkEventType, int, AtkEvent*, AtkEventData*, void>)(delegate* unmanaged<void>)&NullSub;
        vtable->ReceiveEvent       = &ReceiveEventUnmanaged;

        listener->VirtualTable = vtable;

        eventListener  = listener;
        ActiveInstance = this;

        IAddonLifecycle.Instance().RegisterListener(AddonEvent.PreFinalize, OnAddonPreFinalize);
    }

    private void UninitCore()
    {
        IAddonLifecycle.Instance().UnregisterListener(OnAddonPreFinalize);

        var listener = eventListener;

        foreach (var (_, registration) in registrations)
        {
            if (listener != null)
                TryRemoveFromNative(listener, registration);
        }

        registrations.Clear();

        if (ReferenceEquals(ActiveInstance, this))
            ActiveInstance = null;

        eventListener = null;

        if (listener == null)
            return;

        if (IsDispatchingEvent)
        {
            DeferredFreeListeners.Add((nint)listener);
            ScheduleDeferredFree();
            return;
        }

        FreeListener(listener);
    }

    /// <summary>
    ///     标记进入原生事件回调派发，嵌套派发会累加深度。
    /// </summary>
    public static void EnterDispatch()
        => Interlocked.Increment(ref ActiveDispatchDepth);

    /// <summary>
    ///     标记离开原生事件回调派发。
    /// </summary>
    public static void ExitDispatch()
    {
        var current = Interlocked.Decrement(ref ActiveDispatchDepth);
        if (current < 0)
            Interlocked.CompareExchange(ref ActiveDispatchDepth, 0, current);
    }

    /// <summary>
    ///     立即回收全部在派发期间入队的原生事件监听器。
    /// </summary>
    public static void DrainDeferredFreesNow()
    {
        if (IsDeferredFreeScheduled)
        {
            IsDeferredFreeScheduled      =  false;
            IFramework.Instance().Update -= OnFrameworkUpdate;
        }

        if (DeferredFreeListeners.Count == 0)
            return;

        if (IFramework.Instance().IsFrameworkUnloading)
        {
            DeferredFreeListeners.Clear();
            return;
        }

        foreach (var listenerPtr in DeferredFreeListeners)
            FreeListener((AtkEventListener*)listenerPtr);

        DeferredFreeListeners.Clear();
    }

    /// <summary>
    ///     在指定原生界面的节点上注册单个事件（无参回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkUnitBase* addon,
        AtkResNode*  node,
        AtkEventType eventType,
        Action       callback,
        bool         markHandled      = false,
        bool         autoSetNodeFlags = false
    )
    {
        if (addon == null ||
            node  == null)
            return null;

        return RegisterNodeCore(addon, node, [eventType], callback, null, markHandled, autoSetNodeFlags);
    }

    /// <summary>
    ///     在指定原生界面的节点上注册单个事件（带事件上下文参数回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkUnitBase*     addon,
        AtkResNode*      node,
        AtkEventType     eventType,
        AtkEventCallback callback,
        bool             markHandled      = false,
        bool             autoSetNodeFlags = false
    )
    {
        if (addon == null ||
            node  == null)
            return null;

        return RegisterNodeCore(addon, node, [eventType], null, callback, markHandled, autoSetNodeFlags);
    }

    /// <summary>
    ///     在指定原生界面的节点上批量注册多个事件（无参回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkUnitBase*               addon,
        AtkResNode*                node,
        ReadOnlySpan<AtkEventType> eventTypes,
        Action                     callback,
        bool                       markHandled      = false,
        bool                       autoSetNodeFlags = false
    )
    {
        if (addon == null ||
            node  == null)
            return null;

        return RegisterNodeCore(addon, node, eventTypes, callback, null, markHandled, autoSetNodeFlags);
    }

    /// <summary>
    ///     在指定原生界面的节点上批量注册多个事件（带事件上下文参数回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkUnitBase*               addon,
        AtkResNode*                node,
        ReadOnlySpan<AtkEventType> eventTypes,
        AtkEventCallback           callback,
        bool                       markHandled      = false,
        bool                       autoSetNodeFlags = false
    )
    {
        if (addon == null ||
            node  == null)
            return null;

        return RegisterNodeCore(addon, node, eventTypes, null, callback, markHandled, autoSetNodeFlags);
    }

    /// <summary>
    ///     在独立节点或自建节点上注册单个事件（无参回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkResNode*  node,
        AtkEventType eventType,
        Action       callback,
        bool         markHandled      = false,
        bool         autoSetNodeFlags = false
    ) =>
        node == null ?
            null :
            RegisterNodeCore(null, node, [eventType], callback, null, markHandled, autoSetNodeFlags);

    /// <summary>
    ///     在独立节点或自建节点上注册单个事件（带事件上下文参数回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkResNode*      node,
        AtkEventType     eventType,
        AtkEventCallback callback,
        bool             markHandled      = false,
        bool             autoSetNodeFlags = false
    ) =>
        node == null ?
            null :
            RegisterNodeCore(null, node, [eventType], null, callback, markHandled, autoSetNodeFlags);

    /// <summary>
    ///     在独立节点或自建节点上批量注册多个事件（无参回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkResNode*                node,
        ReadOnlySpan<AtkEventType> eventTypes,
        Action                     callback,
        bool                       markHandled      = false,
        bool                       autoSetNodeFlags = false
    ) =>
        node == null ?
            null :
            RegisterNodeCore(null, node, eventTypes, callback, null, markHandled, autoSetNodeFlags);

    /// <summary>
    ///     在独立节点或自建节点上批量注册多个事件（带事件上下文参数回调）。
    /// </summary>
    public AtkEventHandle? Register
    (
        AtkResNode*                node,
        ReadOnlySpan<AtkEventType> eventTypes,
        AtkEventCallback           callback,
        bool                       markHandled      = false,
        bool                       autoSetNodeFlags = false
    ) =>
        node == null ?
            null :
            RegisterNodeCore(null, node, eventTypes, null, callback, markHandled, autoSetNodeFlags);

    /// <summary>
    ///     在全局视口事件管理器上注册单个事件（无参回调）。
    /// </summary>
    public AtkEventHandle? RegisterViewport
    (
        AtkEventType eventType,
        Action       callback,
        AtkResNode*  node        = null,
        bool         markHandled = false
    )
        => RegisterViewportCore([eventType], callback, null, node, markHandled);

    /// <summary>
    ///     在全局视口事件管理器上注册单个事件（带事件上下文参数回调）。
    /// </summary>
    public AtkEventHandle? RegisterViewport
    (
        AtkEventType     eventType,
        AtkEventCallback callback,
        AtkResNode*      node        = null,
        bool             markHandled = false
    )
        => RegisterViewportCore([eventType], null, callback, node, markHandled);

    /// <summary>
    ///     在全局视口事件管理器上批量注册多个事件（无参回调）。
    /// </summary>
    public AtkEventHandle? RegisterViewport
    (
        ReadOnlySpan<AtkEventType> eventTypes,
        Action                     callback,
        AtkResNode*                node        = null,
        bool                       markHandled = false
    )
        => RegisterViewportCore(eventTypes, callback, null, node, markHandled);

    /// <summary>
    ///     在全局视口事件管理器上批量注册多个事件（带事件上下文参数回调）。
    /// </summary>
    public AtkEventHandle? RegisterViewport
    (
        ReadOnlySpan<AtkEventType> eventTypes,
        AtkEventCallback           callback,
        AtkResNode*                node        = null,
        bool                       markHandled = false
    )
        => RegisterViewportCore(eventTypes, null, callback, node, markHandled);

    /// <summary>
    ///     注销指定句柄关联的全部原生事件；传入 <see langword="null" /> 或重复调用均安全。
    /// </summary>
    public void Unregister(AtkEventHandle? handle)
    {
        if (handle == null)
            return;

        var removed = new List<EventRegistration>(handle.ParamKeys.Length);

        foreach (var paramKey in handle.ParamKeys)
        {
            if (registrations.TryRemove(paramKey, out var registration))
                removed.Add(registration);
        }

        if (removed.Count == 0)
            return;

        if (IFramework.Instance().IsInFrameworkUpdateThread)
        {
            RemoveRegistrationsOnMainThread(removed);
            return;
        }

        IFramework.Instance().RunOnFrameworkThread(() => RemoveRegistrationsOnMainThread(removed));
    }

    private AtkEventHandle? RegisterNodeCore
    (
        AtkUnitBase*               addon,
        AtkResNode*                node,
        ReadOnlySpan<AtkEventType> eventTypes,
        Action?                    simpleCallback,
        AtkEventCallback?          callback,
        bool                       markHandled,
        bool                       autoSetNodeFlags
    )
    {
        var listener = eventListener;
        if (listener == null ||
            eventTypes.IsEmpty)
            return null;

        var paramKeys = new uint[eventTypes.Length];

        for (var index = 0; index < eventTypes.Length; index++)
        {
            var eventType = eventTypes[index];
            var paramKey  = AllocateParamKey();
            var registration = new EventRegistration
            (
                paramKey,
                (nint)addon,
                (nint)node,
                eventType,
                RegistrationTarget.Node,
                simpleCallback,
                callback,
                markHandled
            );

            registrations[paramKey] = registration;
            paramKeys[index]        = paramKey;

            if (autoSetNodeFlags)
                ApplyDefaultNodeFlags(node, eventType);

            node->AddEvent(eventType, paramKey, listener, node, false);
        }

        return new AtkEventHandle(paramKeys);
    }

    private AtkEventHandle? RegisterViewportCore
    (
        ReadOnlySpan<AtkEventType> eventTypes,
        Action?                    simpleCallback,
        AtkEventCallback?          callback,
        AtkResNode*                node,
        bool                       markHandled
    )
    {
        var listener = eventListener;
        var stage    = AtkStage.Instance();
        if (listener == null ||
            stage    == null ||
            eventTypes.IsEmpty)
            return null;

        var target = node != null ?
                         &node->AtkEventTarget :
                         null;
        var paramKeys = new uint[eventTypes.Length];

        for (var index = 0; index < eventTypes.Length; index++)
        {
            var eventType = eventTypes[index];
            var paramKey  = AllocateParamKey();
            var registration = new EventRegistration
            (
                paramKey,
                0,
                (nint)node,
                eventType,
                RegistrationTarget.Viewport,
                simpleCallback,
                callback,
                markHandled
            );

            registrations[paramKey] = registration;
            paramKeys[index]        = paramKey;

            stage->ViewportEventManager.RegisterEvent(eventType, paramKey, node, target, listener, false);
        }

        return new AtkEventHandle(paramKeys);
    }

    private uint AllocateParamKey()
        => Interlocked.Increment(ref nextParamKey);

    private void RemoveRegistrationsOnMainThread(List<EventRegistration> targetRegistrations)
    {
        var listener = eventListener;
        if (listener == null)
            return;

        foreach (var registration in targetRegistrations)
            TryRemoveFromNative(listener, registration);
    }

    private void OnAddonPreFinalize
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        var addonPtr = args.Addon.Address;
        if (addonPtr == 0)
            return;

        var listener = eventListener;

        foreach (var (paramKey, registration) in registrations)
        {
            if (registration.AddonPtr != addonPtr)
                continue;

            if (!registrations.TryRemove(paramKey, out var removed))
                continue;

            if (listener != null)
                TryRemoveFromNative(listener, removed);
        }
    }

    private static void TryRemoveFromNative
    (
        AtkEventListener* listener,
        EventRegistration registration
    )
    {
        if (registration.TargetKind == RegistrationTarget.Viewport)
        {
            var stage = AtkStage.Instance();
            if (stage == null)
                return;

            stage->ViewportEventManager.UnregisterEvent(registration.EventType, registration.ParamKey, listener, false);
            return;
        }

        var targetNode = (AtkResNode*)registration.NodePtr;
        if (targetNode == null)
            return;

        if (registration.AddonPtr != 0)
        {
            var addon = (AtkUnitBase*)registration.AddonPtr;
            if (addon == null ||
                !addon->IsFullyLoaded())
                return;

            if (!ContainsNode(&addon->UldManager, targetNode))
                return;
        }

        if (!HasMatchingEvent(targetNode, listener, registration.EventType, registration.ParamKey))
            return;

        targetNode->AtkEventManager.UnregisterEvent(registration.EventType, registration.ParamKey, listener, false);
    }

    private static bool ContainsNode
    (
        AtkUldManager* uldManager,
        AtkResNode*    targetNode
    )
    {
        if (uldManager == null ||
            targetNode == null)
            return false;

        var nodeList = uldManager->NodeList;
        var count    = uldManager->NodeListCount;
        if (nodeList == null ||
            count    == 0)
            return false;

        for (var index = 0; index < count; index++)
        {
            var current = nodeList[index];
            if (current == null)
                continue;

            if (current == targetNode)
                return true;

            if (current->GetNodeType() != NodeType.Component)
                continue;

            var componentNode = (AtkComponentNode*)current;
            if (componentNode->Component == null)
                continue;

            if (ContainsNode(&componentNode->Component->UldManager, targetNode))
                return true;
        }

        return false;
    }

    private static bool HasMatchingEvent
    (
        AtkResNode*       node,
        AtkEventListener* listener,
        AtkEventType      eventType,
        uint              paramKey
    )
    {
        var current = node->AtkEventManager.Event;

        while (current != null)
        {
            if (current->Listener        == listener &&
                current->Param           == paramKey &&
                current->State.EventType == eventType)
                return true;

            current = current->NextEvent;
        }

        return false;
    }

    private static void ApplyDefaultNodeFlags
    (
        AtkResNode*  node,
        AtkEventType eventType
    )
    {
        switch (eventType)
        {
            case AtkEventType.MouseOver:
            case AtkEventType.MouseOut:
            case AtkEventType.MouseWheel:
                node->NodeFlags |= NodeFlags.EmitsEvents | NodeFlags.RespondToMouse;
                break;

            case AtkEventType.MouseDown:
            case AtkEventType.MouseUp:
            case AtkEventType.MouseMove:
            case AtkEventType.MouseClick:
                node->NodeFlags |= NodeFlags.EmitsEvents | NodeFlags.RespondToMouse | NodeFlags.HasCollision;
                break;
        }
    }

    private static void ScheduleDeferredFree()
    {
        if (IsDeferredFreeScheduled)
            return;

        IsDeferredFreeScheduled      =  true;
        IFramework.Instance().Update += OnFrameworkUpdate;
    }

    private static void OnFrameworkUpdate(IFramework framework)
        => DrainDeferredFreesNow();

    private static void FreeListener(AtkEventListener* listener)
    {
        if (listener == null)
            return;

        IMemorySpace.Free(listener->VirtualTable);
        IMemorySpace.Free(listener);
    }

    [UnmanagedCallersOnly]
    private static void NullSub() { }

    [UnmanagedCallersOnly]
    private static void ReceiveEventUnmanaged
    (
        AtkEventListener* self,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     eventData
    )
    {
        var manager = ActiveInstance;
        if (manager == null ||
            !manager.registrations.TryGetValue((uint)eventParam, out var registration))
            return;

        EnterDispatch();

        try
        {
            if (registration.SimpleCallback != null)
                registration.SimpleCallback();
            else if (registration.Callback != null)
            {
                AtkResNode* node = null;
                if (registration.NodePtr != 0)
                    node = (AtkResNode*)registration.NodePtr;
                else if (atkEvent != null)
                    node = atkEvent->Node;
                var args = new AtkEventArgs
                (
                    eventType,
                    (AtkUnitBase*)registration.AddonPtr,
                    node,
                    atkEvent,
                    eventData
                );
                registration.Callback(args);
            }

            if (registration.MarkHandled &&
                atkEvent != null)
                atkEvent->SetEventIsHandled();
        }
        catch (Exception ex)
        {
            DLog.Error($"触发原生界面事件回调时发生异常，EventType: {eventType}，ParamKey: {(uint)eventParam}", ex);
        }
        finally
        {
            ExitDispatch();
        }
    }

    private enum RegistrationTarget : byte
    {
        Node,
        Viewport
    }

    private sealed class EventRegistration
    (
        uint               paramKey,
        nint               addonPtr,
        nint               nodePtr,
        AtkEventType       eventType,
        RegistrationTarget targetKind,
        Action?            simpleCallback,
        AtkEventCallback?  callback,
        bool               markHandled
    )
    {
        public uint               ParamKey       { get; } = paramKey;
        public nint               AddonPtr       { get; } = addonPtr;
        public nint               NodePtr        { get; } = nodePtr;
        public AtkEventType       EventType      { get; } = eventType;
        public RegistrationTarget TargetKind     { get; } = targetKind;
        public Action?            SimpleCallback { get; } = simpleCallback;
        public AtkEventCallback?  Callback       { get; } = callback;
        public bool               MarkHandled    { get; } = markHandled;
    }
}
