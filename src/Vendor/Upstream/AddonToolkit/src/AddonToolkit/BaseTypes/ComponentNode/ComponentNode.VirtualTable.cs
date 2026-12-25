using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class ComponentNode
{
    private static readonly Dictionary<nint, ComponentNode> ActiveComponentsByPtr        = [];
    private static readonly Dictionary<nint, nint>          SharedVirtualTables          = [];
    private static readonly Dictionary<nint, nint>          OriginalBySharedVirtualTable = [];

    private AtkComponentBase.AtkComponentBaseVirtualTable* modifiedVirtualTable;
    private AtkComponentBase.AtkComponentBaseVirtualTable* originalVirtualTable;

    /// <summary>
    ///     将当前组件的虚表切换为按原生类型共享的自定义虚表，以拦截组件生命周期与事件回调。
    /// </summary>
    protected void RegisterVirtualTable()
    {
        originalVirtualTable        = ComponentBase->VirtualTable;
        modifiedVirtualTable        = GetOrCreateSharedVirtualTable(originalVirtualTable);
        ComponentBase->VirtualTable = modifiedVirtualTable;

        ActiveComponentsByPtr[(nint)ComponentBase] = this;
    }

    internal void RestoreComponentVirtualTable()
    {
        if (modifiedVirtualTable is null) return;

        if (ResNode is not null)
        {
            try
            {
                if (ComponentBase is not null)
                {
                    if (ComponentBase->VirtualTable == modifiedVirtualTable)
                        ComponentBase->VirtualTable = originalVirtualTable;

                    ActiveComponentsByPtr.Remove((nint)ComponentBase);
                }
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }

        modifiedVirtualTable = null;
    }

    internal override void RestoreNodeVirtualTable()
    {
        base.RestoreNodeVirtualTable();
        RestoreComponentVirtualTable();
    }

    internal new static void ReleaseSharedVirtualTables()
    {
        ActiveComponentsByPtr.Clear();

        foreach (var sharedPtr in SharedVirtualTables.Values)
            IMemorySpace.Free((void*)sharedPtr, COMPONENT_VIRTUAL_TABLE_BYTE_SIZE);

        SharedVirtualTables.Clear();
        OriginalBySharedVirtualTable.Clear();
    }

    /// <summary>
    ///     原生组件全局事件回调。
    /// </summary>
    protected virtual void OnReceiveGlobalEvent
    (
        AtkComponentBase* thisPtr,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     atkEventData
    )
    {
        AtkEventManager.EnterDispatch();

        try
        {
            originalVirtualTable->ReceiveGlobalEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
        }
        finally
        {
            AtkEventManager.ExitDispatch();
        }
    }

    /// <summary>
    ///     原生组件事件回调。
    /// </summary>
    protected virtual void OnReceiveEvent
    (
        AtkComponentBase* thisPtr,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     atkEventData
    )
    {
        AtkEventManager.EnterDispatch();

        try
        {
            originalVirtualTable->ReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);

            if (eventType is AtkEventType.FocusStart)
                ScrollAncestorsIntoView();
        }
        finally
        {
            AtkEventManager.ExitDispatch();
        }
    }

    /// <summary>
    ///     原生组件初始化回调。
    /// </summary>
    protected virtual void OnInitialize
    (
        AtkComponentBase* thisPtr
    ) =>
        originalVirtualTable->Initialize(thisPtr);

    /// <summary>
    ///     原生组件反初始化回调。
    /// </summary>
    protected virtual void OnDeinitialize
    (
        AtkComponentBase* thisPtr
    ) =>
        originalVirtualTable->Deinitialize(thisPtr);

    /// <summary>
    ///     原生组件每帧更新回调。
    /// </summary>
    protected virtual void OnUpdate
    (
        AtkComponentBase* thisPtr,
        float             delta
    ) =>
        originalVirtualTable->Update(thisPtr, delta);

    /// <summary>
    ///     原生组件绘制回调。
    /// </summary>
    protected virtual void OnDraw
    (
        AtkComponentBase* thisPtr
    ) =>
        originalVirtualTable->Draw(thisPtr);

    /// <summary>
    ///     原生组件设置回调。
    /// </summary>
    protected virtual void OnSetup
    (
        AtkComponentBase* thisPtr
    ) =>
        originalVirtualTable->Setup(thisPtr);

    /// <summary>
    ///     原生组件启用状态变更回调。
    /// </summary>
    protected virtual void OnSetEnabledState
    (
        AtkComponentBase* thisPtr,
        bool              enabled
    )
    {
        originalVirtualTable->SetEnabledState(thisPtr, enabled);
        NotifyNavigationDirty();
    }

    /// <summary>
    ///     原生组件音效播放回调。
    /// </summary>
    protected virtual void OnPlaySoundEffect
    (
        AtkComponentBase* thisPtr
    ) =>
        originalVirtualTable->PlaySoundEffect(thisPtr);

    /// <summary>
    ///     获取原生组件关联的节点指针。
    /// </summary>
    protected virtual AtkResNode* OnGetAtkResNode
    (
        AtkComponentBase* thisPtr
    ) =>
        originalVirtualTable->GetAtkResNode(thisPtr);

    /// <summary>
    ///     获取原生组件的焦点节点，默认返回 <see cref="FocusNode" />。
    /// </summary>
    protected virtual AtkResNode* OnGetFocusNode
    (
        AtkComponentBase* thisPtr
    ) =>
        FocusNode;

    /// <summary>
    ///     使用组件 ULD 数据初始化组件的回调。
    /// </summary>
    protected virtual void OnInitializeFromComponentData
    (
        AtkComponentBase* thisPtr,
        void*             data
    ) =>
        originalVirtualTable->InitializeFromComponentData(thisPtr, data);

    /// <summary>
    ///     获取指定屏幕坐标命中的节点，默认使用组件原生的碰撞检测。
    /// </summary>
    /// <param name="thisPtr">接受碰撞检测的原生组件。</param>
    /// <param name="x">鼠标的屏幕横坐标。</param>
    /// <param name="y">鼠标的屏幕纵坐标。</param>
    /// <returns>命中的节点；没有命中时返回空指针。</returns>
    protected virtual AtkResNode* OnGetCollisionNodeAtCoords
    (
        AtkComponentBase* thisPtr,
        short             x,
        short             y
    ) =>
        originalVirtualTable->GetCollisionNodeAtCoords(thisPtr, x, y);

    private AtkEventListener* Destructor
    (
        AtkComponentBase* thisPtr,
        byte              freeFlags
    )
    {
        ActiveComponentsByPtr.Remove((nint)thisPtr);
        thisPtr->VirtualTable = originalVirtualTable;

        if (Node is not null)
            Node->Component = null;

        try
        {
            return originalVirtualTable->Dtor(thisPtr, freeFlags);
        }
        finally
        {
            modifiedVirtualTable = null;
        }
    }

    private static AtkComponentBase.AtkComponentBaseVirtualTable* GetOrCreateSharedVirtualTable
    (
        AtkComponentBase.AtkComponentBaseVirtualTable* original
    )
    {
        var key = (nint)original;

        if (SharedVirtualTables.TryGetValue(key, out var existing))
            return (AtkComponentBase.AtkComponentBaseVirtualTable*)existing;

        var shared = (AtkComponentBase.AtkComponentBaseVirtualTable*)IMemorySpace.GetUISpace()->MallocChecked(COMPONENT_VIRTUAL_TABLE_BYTE_SIZE);
        NativeMemory.Copy(original, shared, COMPONENT_VIRTUAL_TABLE_BYTE_SIZE);

        shared->Dtor = &DtorTrampoline;
        shared->ReceiveGlobalEvent = &ReceiveGlobalEventTrampoline;
        shared->ReceiveEvent = &ReceiveEventTrampoline;
        shared->Initialize = &InitializeTrampoline;
        shared->Deinitialize = &DeinitializeTrampoline;
        shared->Update = &UpdateTrampoline;
        shared->Draw = &DrawTrampoline;
        shared->Setup = &SetupTrampoline;
        shared->SetEnabledState = (delegate* unmanaged<AtkComponentBase*, bool, void>)(delegate* unmanaged<AtkComponentBase*, byte, void>)&SetEnabledStateTrampoline;
        shared->PlaySoundEffect = &PlaySoundEffectTrampoline;
        shared->GetAtkResNode = &GetAtkResNodeTrampoline;
        shared->GetFocusNode = &GetFocusNodeTrampoline;
        shared->InitializeFromComponentData = &InitializeFromComponentDataTrampoline;
        shared->GetCollisionNodeAtCoords = &GetCollisionNodeAtCoordsTrampoline;

        var sharedPtr = (nint)shared;
        SharedVirtualTables[key]                = sharedPtr;
        OriginalBySharedVirtualTable[sharedPtr] = key;

        return shared;
    }

    private static AtkComponentBase.AtkComponentBaseVirtualTable* ResolveOriginalVirtualTable
    (
        AtkComponentBase* thisPtr
    )
    {
        if (thisPtr is null)
            return null;

        return OriginalBySharedVirtualTable.TryGetValue((nint)thisPtr->VirtualTable, out var originalPtr) ?
                   (AtkComponentBase.AtkComponentBaseVirtualTable*)originalPtr :
                   null;
    }

    [UnmanagedCallersOnly]
    private static AtkEventListener* DtorTrampoline
    (
        AtkComponentBase* thisPtr,
        byte              freeFlags
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
                return component.Destructor(thisPtr, freeFlags);

            var original = ResolveOriginalVirtualTable(thisPtr);

            if (original is not null)
            {
                thisPtr->VirtualTable = original;
                return original->Dtor(thisPtr, freeFlags);
            }
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return (AtkEventListener*)thisPtr;
    }

    [UnmanagedCallersOnly]
    private static void ReceiveGlobalEventTrampoline
    (
        AtkComponentBase* thisPtr,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     atkEventData
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnReceiveGlobalEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->ReceiveGlobalEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ReceiveEventTrampoline
    (
        AtkComponentBase* thisPtr,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     atkEventData
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->ReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void InitializeTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnInitialize(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Initialize(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void DeinitializeTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnDeinitialize(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Deinitialize(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void UpdateTrampoline
    (
        AtkComponentBase* thisPtr,
        float             delta
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnUpdate(thisPtr, delta);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Update(thisPtr, delta);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void DrawTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnDraw(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Draw(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void SetupTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnSetup(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Setup(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void SetEnabledStateTrampoline
    (
        AtkComponentBase* thisPtr,
        byte              enabled
    )
    {
        try
        {
            var enabledFlag = enabled != 0;

            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnSetEnabledState(thisPtr, enabledFlag);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->SetEnabledState(thisPtr, enabledFlag);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void PlaySoundEffectTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnPlaySoundEffect(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->PlaySoundEffect(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static AtkResNode* GetAtkResNodeTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
                return component.OnGetAtkResNode(thisPtr);

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                return original->GetAtkResNode(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return null;
    }

    [UnmanagedCallersOnly]
    private static AtkResNode* GetFocusNodeTrampoline
    (
        AtkComponentBase* thisPtr
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
                return component.OnGetFocusNode(thisPtr);

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                return original->GetFocusNode(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return null;
    }

    [UnmanagedCallersOnly]
    private static void InitializeFromComponentDataTrampoline
    (
        AtkComponentBase* thisPtr,
        void*             data
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
            {
                component.OnInitializeFromComponentData(thisPtr, data);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->InitializeFromComponentData(thisPtr, data);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static AtkResNode* GetCollisionNodeAtCoordsTrampoline
    (
        AtkComponentBase* thisPtr,
        short             x,
        short             y
    )
    {
        try
        {
            if (ActiveComponentsByPtr.TryGetValue((nint)thisPtr, out var component))
                return component.OnGetCollisionNodeAtCoords(thisPtr, x, y);

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                return original->GetCollisionNodeAtCoords(thisPtr, x, y);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return null;
    }

    #region 常量

    private const int COMPONENT_VIRTUAL_TABLE_ENTRY_COUNT = 100;
    private const int COMPONENT_VIRTUAL_TABLE_BYTE_SIZE   = 8 * COMPONENT_VIRTUAL_TABLE_ENTRY_COUNT;

    #endregion
}
