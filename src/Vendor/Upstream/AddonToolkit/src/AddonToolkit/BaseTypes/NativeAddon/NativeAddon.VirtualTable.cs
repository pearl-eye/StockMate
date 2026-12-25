using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using AddonToolkit.Internal.Navigation;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ExpandedAtkUnitBase = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitBase;

namespace AddonToolkit.BaseTypes;

public unsafe partial class NativeAddon
{
    private static readonly Dictionary<nint, NativeAddon>  ActiveAddonsByPtr            = [];
    private static readonly Dictionary<(nint, bool), nint> SharedVirtualTables          = [];
    private static readonly Dictionary<nint, nint>         OriginalBySharedVirtualTable = [];

    private readonly List<LayoutNode> dirtyLayoutNodes  = [];
    private readonly List<LayoutNode> layoutFlushBuffer = [];

    private AtkUnitBase.AtkUnitBaseVirtualTable* modifiedVirtualTable;
    private AtkUnitBase.AtkUnitBaseVirtualTable* originalVirtualTable;

    private bool isFinalized;
    private bool isFlushingLayouts;
    private bool drawNodeListDirty;
    private bool collisionNodeListDirty;

    internal bool IsSetup { get; private set; }

    internal bool IsAlive => disposeState is AddonDisposeState.Alive && !isFinalized;

    internal static bool TryGetByPointer
    (
        AtkUnitBase*                         ptr,
        [NotNullWhen(true)] out NativeAddon? addon
    ) =>
        ActiveAddonsByPtr.TryGetValue((nint)ptr, out addon);

    internal void EnqueueDirtyLayout(LayoutNode layoutNode) =>
        dirtyLayoutNodes.Add(layoutNode);

    internal void FlushDirtyLayouts()
    {
        if (isFlushingLayouts ||
            dirtyLayoutNodes.Count is 0)
            return;

        isFlushingLayouts = true;

        try
        {
            for (var pass = 0; pass < MAX_LAYOUT_FLUSH_PASSES && dirtyLayoutNodes.Count > 0; pass++)
            {
                layoutFlushBuffer.Clear();
                layoutFlushBuffer.AddRange(dirtyLayoutNodes);
                dirtyLayoutNodes.Clear();

                if (layoutFlushBuffer.Count > 1)
                    layoutFlushBuffer.Sort(static (left, right) => left.GetTreeDepth().CompareTo(right.GetTreeDepth()));

                foreach (var layoutNode in layoutFlushBuffer)
                {
                    if (layoutNode.IsDisposed ||
                        !layoutNode.ConsumeQueuedLayout())
                        continue;

                    layoutNode.RecalculateLayout();
                }
            }
        }
        finally
        {
            layoutFlushBuffer.Clear();
            dirtyLayoutNodes.Clear();
            isFlushingLayouts = false;
        }
    }

    internal void MarkNativeNodeListsDirty
    (
        bool drawListDirty      = true,
        bool collisionListDirty = true
    )
    {
        if (drawListDirty)
            drawNodeListDirty = true;

        if (collisionListDirty)
            collisionNodeListDirty = true;
    }

    internal void FlushNativeNodeLists()
    {
        if (InternalAddon is null ||
            (!drawNodeListDirty && !collisionNodeListDirty))
            return;

        var needDraw      = drawNodeListDirty;
        var needCollision = collisionNodeListDirty;

        drawNodeListDirty      = false;
        collisionNodeListDirty = false;

        if (needDraw)
            InternalAddon->UldManager.UpdateDrawNodeList();

        if (needCollision)
            InternalAddon->UpdateCollisionNodeList(false);
    }

    private static void ClearTimelineManager
    (
        AtkUnitBase* addon
    ) =>
        addon->UldManager.TimelineManager = null;

    private void RegisterVirtualTable()
    {
        originalVirtualTable        = InternalAddon->VirtualTable;
        modifiedVirtualTable        = GetOrCreateSharedVirtualTable(originalVirtualTable, this is NativeChildAddon);
        InternalAddon->VirtualTable = modifiedVirtualTable;

        ActiveAddonsByPtr[(nint)InternalAddon] = this;
    }

    internal void RestoreVirtualTable()
    {
        if (InternalAddon is null) return;
        if (modifiedVirtualTable is null) return;

        if (RootNode.ResNode is not null)
        {
            var timeline = RootNode.Timeline;
            RootNode.Timeline          = null;
            RootNode.ResNode->Timeline = null;

            try
            {
                timeline?.Dispose();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }

        ClearTimelineManager(InternalAddon);

        try
        {
            RootNode.RestoreNodeVirtualTable();
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        ActiveAddonsByPtr.Remove((nint)InternalAddon);

        if (InternalAddon->VirtualTable == modifiedVirtualTable)
            InternalAddon->VirtualTable = originalVirtualTable;

        modifiedVirtualTable   = null;
        drawNodeListDirty      = false;
        collisionNodeListDirty = false;
        dirtyLayoutNodes.Clear();
        layoutFlushBuffer.Clear();

        disposeHandle?.Dispose();
        disposeHandle = null;

        InternalAddon = null;
    }

    internal static void ReleaseSharedVirtualTables()
    {
        ActiveAddonsByPtr.Clear();

        foreach (var ((originalPtr, _), sharedPtr) in SharedVirtualTables)
            NativeMemory.Copy((void*)originalPtr, (void*)sharedPtr, VIRTUAL_TABLE_BYTE_SIZE);

        SharedVirtualTables.Clear();
        OriginalBySharedVirtualTable.Clear();
    }

    /// <summary>
    ///     窗口原生焦点状态变化时触发（对应 AtkUnitBase.OnFocusChange）。
    /// </summary>
    protected virtual void OnFocusChange
    (
        AtkUnitBase* addon,
        bool         isFocused
    )
    {
    }

    private void FocusChange
    (
        AtkUnitBase* thisPtr,
        bool         isFocused
    )
    {
        originalVirtualTable->OnFocusChange(thisPtr, isFocused);
        OnFocusChange(thisPtr, isFocused);
    }

    /// <summary>
    ///     处理组件事件处理后路由至当前界面的原生全局事件。
    /// </summary>
    protected virtual void OnReceiveGlobalEvent
    (
        AtkUnitBase*  addon,
        AtkEventType  eventType,
        int           eventParam,
        AtkEvent*     atkEvent,
        AtkEventData* atkEventData
    ) =>
        originalVirtualTable->ReceiveGlobalEvent(addon, eventType, eventParam, atkEvent, atkEventData);

    /// <summary>
    ///     界面初始化设置回调，用于向界面附加节点并保存引用。
    /// </summary>
    protected virtual void OnSetup
    (
        AtkUnitBase*   addon,
        Span<AtkValue> atkValueSpan
    )
    {
    }

    /// <summary>
    ///     界面显示时触发的回调。
    /// </summary>
    protected virtual void OnShow
    (
        AtkUnitBase* addon
    )
    {
    }

    /// <summary>
    ///     界面隐藏时触发的回调。
    /// </summary>
    protected virtual void OnHide
    (
        AtkUnitBase* addon
    )
    {
    }

    /// <summary>
    ///     界面可见期间每帧绘制时触发的回调。
    /// </summary>
    protected virtual void OnDraw
    (
        AtkUnitBase* addon
    )
    {
    }

    /// <summary>
    ///     界面存活期间每帧更新时触发的回调。
    /// </summary>
    protected virtual void OnUpdate
    (
        AtkUnitBase* addon
    )
    {
    }

    /// <summary>
    ///     界面终结、即将完全关闭释放前触发的回调。
    /// </summary>
    protected virtual void OnFinalize
    (
        AtkUnitBase* addon
    )
    {
    }

    /// <summary>
    ///     订阅的数值或字符串数组数据变更时触发的回调。
    /// </summary>
    protected virtual void OnRequestedUpdate
    (
        AtkUnitBase*      addon,
        NumberArrayData** numberArrayData,
        StringArrayData** stringArrayData
    )
    {
    }

    /// <summary>
    ///     界面刷新时触发的回调。
    /// </summary>
    protected virtual void OnRefresh
    (
        AtkUnitBase*   addon,
        Span<AtkValue> atkValues
    )
    {
    }

    private void ReceiveGlobalEvent
    (
        AtkUnitBase*  thisPtr,
        AtkEventType  eventType,
        int           eventParam,
        AtkEvent*     atkEvent,
        AtkEventData* atkEventData
    )
    {
        if (TryHandleGlobalEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData))
            return;

        OnReceiveGlobalEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
    }

    internal virtual bool TryHandleGlobalEvent
    (
        AtkUnitBase*  addon,
        AtkEventType  eventType,
        int           eventParam,
        AtkEvent*     atkEvent,
        AtkEventData* atkEventData
    ) =>
        false;

    internal virtual bool OnShouldIgnoreInputs
    (
        AtkUnitBase* addon
    ) =>
        originalVirtualTable->ShouldIgnoreInputs(addon);

    internal virtual bool OnHandleBackButtonInput
    (
        AtkUnitBase* addon,
        int          inputID,
        bool         repeat
    ) =>
        originalVirtualTable->HandleBackButtonInput(addon, inputID, repeat);

    internal virtual bool OnFireCloseCallback
    (
        uint      valueCount,
        AtkValue* values
    )
    {
        Close();
        return true;
    }

    internal virtual void OnInternalSetupComplete
    (
        AtkUnitBase* addon
    )
    {
    }

    internal virtual void OnInternalUpdate
    (
        AtkUnitBase* addon
    )
    {
    }

    internal virtual void OnInternalFinalizing()
    {
    }

    internal virtual void OnInternalFinalize
    (
        AtkUnitBase* addon
    )
    {
    }

    private void Initialize
    (
        AtkUnitBase* thisPtr
    )
    {
        DLog.Verbose($"[{InternalName}] 初始化。");

        originalVirtualTable->Initialize(thisPtr);

        var widgetInfo = IMemorySpace.GetUISpace()->MallocZeroed<AtkUldWidgetInfo>();
        widgetInfo->Id        = 1;
        widgetInfo->NodeCount = 0;
        widgetInfo->NodeList  = null;
        widgetInfo->WidgetAlignment = new AtkWidgetAlignment
        {
            AlignmentType = AlignmentType.Center,
            X             = 50.0f,
            Y             = 50.0f
        };

        thisPtr->UldManager.InitializeResourceRendererManager();
        InternalAddon->UldManager.ResourceFlags |= AtkUldManagerResourceFlag.Initialized;

        InternalAddon->UldManager.Objects       =  (AtkUldObjectInfo*)widgetInfo;
        InternalAddon->UldManager.ObjectCount   =  1;
        InternalAddon->UldManager.ResourceFlags |= AtkUldManagerResourceFlag.ArraysAllocated;

        RootNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 89)
                .AddLabel(1,  101, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(10, 102, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(20, 103, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(30, 104, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(40, 105, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(50, 106, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(60, 107, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(70, 108, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(80, 109, AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .Build()
        );

        InternalAddon->RootNode = RootNode;
        RootNode.AddToObjectList(ref InternalAddon->UldManager);

        if (!IsOverlayAddon && WindowNode is not null)
        {
            if (DisableInteraction)
            {
                WindowNode.RemoveNodeFlags(NodeFlags.HasCollision, NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.Focusable);
                WindowNode.CollisionNode.RemoveNodeFlags(NodeFlags.HasCollision, NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.Focusable);
                WindowNode.HeaderCollisionNode.RemoveNodeFlags(NodeFlags.HasCollision, NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.Focusable);
            }

            WindowNode.AttachNode(this, NodePosition.AsFirstChild);
            InternalAddon->WindowNode = WindowNode;
            WindowNode.AddToObjectList(ref InternalAddon->UldManager);
        }

        if (DisableInteraction)
            InternalAddon->FocusNode = null;
        else
        {
            WindowNode?.WindowHeaderFocusNode.AddNodeFlags(NodeFlags.Focusable);
            InternalAddon->FocusNode = WindowNode is not null ?
                                           WindowNode.WindowHeaderFocusNode :
                                           RootNode;
        }

        drawNodeListDirty      = false;
        collisionNodeListDirty = false;
        InternalAddon->UldManager.UpdateDrawNodeList();
        InternalAddon->UldManager.LoadedState = AtkLoadState.Loaded;

        InternalAddon->LoadState              = AtkUnitBaseLoadState.LoadingUldResource;
        InternalAddon->WasLoadUldByNameCalled = true;
        InternalAddon->UpdateCollisionNodeList(false);

        CreatedAddons.Add(this);
    }

    private void Setup
    (
        AtkUnitBase* addon,
        uint         valueCount,
        AtkValue*    values
    )
    {
        DLog.Verbose($"[{InternalName}] 设置。");

        if (!IsOverlayAddon)
            SetInitialState();
        else
        {
            ref var screenSize = ref AtkStage.Instance()->ScreenSize;

            addon->Scale = 1.0f;
            if (addon->RootNode is not null)
                addon->RootNode->SetScale(1.0f, 1.0f);

            addon->SetSize((ushort)screenSize.Width, (ushort)screenSize.Height);
            addon->SetPosition(0, 0);
        }

        originalVirtualTable->OnSetup(addon, valueCount, values);

        try
        {
            OnSetup(addon, new Span<AtkValue>(values, (int)valueCount));
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        FlushDirtyLayouts();
        FlushNativeNodeLists();
        RootNode.SetupTextAndNotifyLayout(&addon->UldManager, true);
        FlushDirtyLayouts();
        FlushNativeNodeLists();

        if (!IsOverlayAddon     &&
            !DisableInteraction &&
            AutoNavigation)
            RebuildNavigation();

        IsSetup = true;
        openCompletion?.TrySetResult();
    }

    /// <summary>
    ///     在原生界面完成初始化定位后、开始显示过渡前执行一次。
    /// </summary>
    /// <param name="addon">已完成初始化的原生界面。</param>
    protected virtual void OnSetupComplete
    (
        AtkUnitBase* addon
    )
    {
    }

    private void SetupComplete
    (
        ExpandedAtkUnitBase* addon,
        uint                 valueCount,
        AtkValue*            values
    )
    {
        ((ExpandedAtkUnitBase.AtkUnitBaseVirtualTable*)originalVirtualTable)->OnSetupComplete(addon, valueCount, values);

        try
        {
            OnInternalSetupComplete((AtkUnitBase*)addon);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        try
        {
            OnSetupComplete((AtkUnitBase*)addon);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    private void Show
    (
        AtkUnitBase* addon,
        bool         silenceOpenSoundEffect,
        uint         unsetShowHideFlags
    )
    {
        DLog.Verbose($"[{InternalName}] 显示。");

        try
        {
            OnShow(addon);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        FlushDirtyLayouts();
        FlushNativeNodeLists();
        originalVirtualTable->Show(addon, silenceOpenSoundEffect, unsetShowHideFlags);
    }

    private void Update
    (
        AtkUnitBase* addon,
        float        delta
    )
    {
        try
        {
            if (disposeState is AddonDisposeState.Alive)
            {
                OnUpdate(addon);
                OnInternalUpdate(addon);
                FlushDirtyLayouts();
                FlushNativeNodeLists();

                if (!IsOverlayAddon     &&
                    !DisableInteraction &&
                    AutoNavigation      &&
                    ConsumeNavigationDirty())
                    ControllerNavigationSolver.Rebuild(this);
            }
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        originalVirtualTable->Update(addon, delta);
    }

    private void Draw
    (
        AtkUnitBase* addon
    )
    {
        try
        {
            FlushDirtyLayouts();
            FlushNativeNodeLists();
            OnDraw(addon);
            FlushDirtyLayouts();
            FlushNativeNodeLists();
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        originalVirtualTable->Draw(addon);
    }

    private void Hide
    (
        AtkUnitBase* addon,
        bool         unkBool,
        bool         callHideCallback,
        uint         setShowHideFlags
    )
    {
        DLog.Verbose($"[{InternalName}] 隐藏。");

        try
        {
            OnHide(addon);
            if (UsesWindowConfiguration)
                SaveAddonConfig();
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        originalVirtualTable->Hide(addon, unkBool, callHideCallback, setShowHideFlags);
        if (CloseOnHide && (setShowHideFlags & ~1u) == 0)
            originalVirtualTable->Close(addon, false);
    }

    private void Hide2
    (
        AtkUnitBase* addon
    )
    {
        DLog.Verbose($"[{InternalName}] 隐藏（Hide2）。");

        originalVirtualTable->Hide2(addon);
    }

    private void Finalizer
    (
        AtkUnitBase* addon
    )
    {
        if (isFinalized) return;
        isFinalized = true;

        OnInternalFinalizing();

        DLog.Verbose($"[{InternalName}] 终结。");

        try
        {
            OnFinalize(addon);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        try
        {
            OnInternalFinalize(addon);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        if (RememberClosePosition && InternalAddon is not null)
            LastClosePosition = new Vector2(InternalAddon->X, InternalAddon->Y);

        if (RootNode.ResNode is not null)
        {
            var timeline = RootNode.Timeline;
            RootNode.Timeline          = null;
            RootNode.ResNode->Timeline = null;

            try
            {
                timeline?.Dispose();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }

        ClearTimelineManager(addon);

        originalVirtualTable->Finalizer(addon);
        IsSetup = false;
    }

    private AtkEventListener* Destructor
    (
        AtkUnitBase* addon,
        byte         flags
    )
    {
        DLog.Verbose($"[{InternalName}] 析构。");

        ActiveAddonsByPtr.Remove((nint)addon);
        addon->VirtualTable = originalVirtualTable;
        var result = originalVirtualTable->Dtor(addon, flags);

        if ((flags & 1) == 1)
        {
            InternalAddon          = null;
            modifiedVirtualTable   = null;
            drawNodeListDirty      = false;
            collisionNodeListDirty = false;
            dirtyLayoutNodes.Clear();
            layoutFlushBuffer.Clear();
            disposeHandle?.Dispose();
            disposeHandle = null;
            CreatedAddons.Remove(this);

            if (disposeState is AddonDisposeState.Disposing)
                disposeState = AddonDisposeState.Disposed;

            openCompletion?.TrySetCanceled();
            openCompletion = null;
            closeCompletion?.TrySetResult();
            closeCompletion = null;
            disposeCompletion?.TrySetResult();
        }

        return result;
    }

    private void RequestedUpdate
    (
        AtkUnitBase*      thisPtr,
        NumberArrayData** numberArrayData,
        StringArrayData** stringArrayData
    )
    {
        DLog.Verbose($"[{InternalName}] 响应更新请求。");

        if (IsSetup)
        {
            try
            {
                OnRequestedUpdate(thisPtr, numberArrayData, stringArrayData);
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }

        originalVirtualTable->OnRequestedUpdate(thisPtr, numberArrayData, stringArrayData);
    }

    private bool Refresh
    (
        AtkUnitBase* thisPtr,
        uint         valueCount,
        AtkValue*    values
    )
    {
        DLog.Verbose($"[{InternalName}] 刷新。");

        try
        {
            OnRefresh(thisPtr, new Span<AtkValue>(values, (int)valueCount));
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return originalVirtualTable->OnRefresh(thisPtr, valueCount, values);
    }

    /// <summary>
    ///     当屏幕尺寸或全局界面缩放发生变化时触发（对应 AtkUnitBase.OnScreenSizeChange）。
    /// </summary>
    /// <param name="addon">发生尺寸变化的原生界面。</param>
    /// <param name="width">新的屏幕宽度。</param>
    /// <param name="height">新的屏幕高度。</param>
    protected virtual void OnScreenSizeChange
    (
        AtkUnitBase* addon,
        int          width,
        int          height
    )
    {
    }

    /// <summary>
    ///     当客户端全局界面缩放倍率发生变化时触发（对应 AtkUnitBase.OnGlobalUIScaleChange）。
    /// </summary>
    /// <param name="addon">收到缩放变化通知的原生界面。</param>
    protected virtual void OnGlobalUIScaleChange
    (
        AtkUnitBase* addon
    )
    {
    }

    private void GlobalUIScaleChange
    (
        ExpandedAtkUnitBase* thisPtr
    )
    {
        ((ExpandedAtkUnitBase.AtkUnitBaseVirtualTable*)originalVirtualTable)->OnGlobalUIScaleChange(thisPtr);

        try
        {
            OnGlobalUIScaleChange((AtkUnitBase*)thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    private void ScreenSizeChange
    (
        AtkUnitBase* thisPtr,
        int          width,
        int          height
    )
    {
        DLog.Verbose($"[{InternalName}] 屏幕尺寸发生了变化。");

        originalVirtualTable->OnScreenSizeChange(thisPtr, width, height);

        if (IsOverlayAddon)
        {
            thisPtr->SetSize((ushort)width, (ushort)height);
            thisPtr->SetPosition(0, 0);
        }
        else if (IgnoreGlobalScale)
            thisPtr->SetScale(1.0f / AtkUnitBase.GetGlobalUIScale(), true);

        try
        {
            OnScreenSizeChange(thisPtr, width, height);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    private static AtkUnitBase.AtkUnitBaseVirtualTable* GetOrCreateSharedVirtualTable
    (
        AtkUnitBase.AtkUnitBaseVirtualTable* original,
        bool                                 overrideChildInputSlots
    )
    {
        var key = ((nint)original, overrideChildInputSlots);

        if (SharedVirtualTables.TryGetValue(key, out var existing))
            return (AtkUnitBase.AtkUnitBaseVirtualTable*)existing;

        var shared = (AtkUnitBase.AtkUnitBaseVirtualTable*)IMemorySpace.GetUISpace()->MallocChecked(VIRTUAL_TABLE_BYTE_SIZE);
        NativeMemory.Copy(original, shared, VIRTUAL_TABLE_BYTE_SIZE);

        shared->Initialize = &InitializeTrampoline;
        shared->OnSetup = &OnSetupTrampoline;
        shared->Show = (delegate* unmanaged<AtkUnitBase*, bool, uint, void>)(delegate* unmanaged<AtkUnitBase*, byte, uint, void>)&ShowTrampoline;
        shared->Update = &UpdateTrampoline;
        shared->Draw = &DrawTrampoline;
        shared->Hide = (delegate* unmanaged<AtkUnitBase*, bool, bool, uint, void>)(delegate* unmanaged<AtkUnitBase*, byte, byte, uint, void>)&HideTrampoline;
        shared->Hide2 = &Hide2Trampoline;
        shared->Finalizer = &FinalizerTrampoline;
        shared->Dtor = &DtorTrampoline;
        shared->OnRequestedUpdate = &OnRequestedUpdateTrampoline;
        shared->OnRefresh = (delegate* unmanaged<AtkUnitBase*, uint, AtkValue*, bool>)(delegate* unmanaged<AtkUnitBase*, uint, AtkValue*, byte>)&OnRefreshTrampoline;
        shared->OnScreenSizeChange = &OnScreenSizeChangeTrampoline;
        shared->OnFocusChange = (delegate* unmanaged<AtkUnitBase*, bool, void>)(delegate* unmanaged<AtkUnitBase*, byte, void>)&OnFocusChangeTrampoline;
        shared->ReceiveGlobalEvent = &ReceiveGlobalEventTrampoline;

        if (overrideChildInputSlots)
        {
            shared->ShouldIgnoreInputs = (delegate* unmanaged<AtkUnitBase*, bool>)(delegate* unmanaged<AtkUnitBase*, byte>)&ShouldIgnoreInputsTrampoline;
            shared->HandleBackButtonInput =
                (delegate* unmanaged<AtkUnitBase*, int, bool, bool>)(delegate* unmanaged<AtkUnitBase*, int, byte, byte>)&HandleBackButtonInputTrampoline;
        }

        var expandedShared = (ExpandedAtkUnitBase.AtkUnitBaseVirtualTable*)shared;
        expandedShared->OnSetupComplete       = &OnSetupCompleteTrampoline;
        expandedShared->OnGlobalUIScaleChange = &OnGlobalUIScaleChangeTrampoline;

        var sharedPtr = (nint)shared;
        SharedVirtualTables[key]                = sharedPtr;
        OriginalBySharedVirtualTable[sharedPtr] = (nint)original;

        return shared;
    }

    private static AtkUnitBase.AtkUnitBaseVirtualTable* ResolveOriginalVirtualTable
    (
        AtkUnitBase* thisPtr
    )
    {
        if (thisPtr is null)
            return null;

        return OriginalBySharedVirtualTable.TryGetValue((nint)thisPtr->VirtualTable, out var originalPtr) ?
                   (AtkUnitBase.AtkUnitBaseVirtualTable*)originalPtr :
                   null;
    }

    [UnmanagedCallersOnly]
    private static void InitializeTrampoline
    (
        AtkUnitBase* thisPtr
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Initialize(thisPtr);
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
    private static void OnSetupTrampoline
    (
        AtkUnitBase* thisPtr,
        uint         valueCount,
        AtkValue*    values
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Setup(thisPtr, valueCount, values);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->OnSetup(thisPtr, valueCount, values);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnSetupCompleteTrampoline
    (
        ExpandedAtkUnitBase* thisPtr,
        uint                 valueCount,
        AtkValue*            values
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.SetupComplete(thisPtr, valueCount, values);
                return;
            }

            var original = ResolveOriginalVirtualTable((AtkUnitBase*)thisPtr);
            if (original is not null)
                ((ExpandedAtkUnitBase.AtkUnitBaseVirtualTable*)original)->OnSetupComplete(thisPtr, valueCount, values);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ShowTrampoline
    (
        AtkUnitBase* thisPtr,
        byte         silenceOpenSoundEffect,
        uint         unsetShowHideFlags
    )
    {
        try
        {
            var silenceFlag = silenceOpenSoundEffect != 0;

            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Show(thisPtr, silenceFlag, unsetShowHideFlags);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Show(thisPtr, silenceFlag, unsetShowHideFlags);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void UpdateTrampoline
    (
        AtkUnitBase* thisPtr,
        float        delta
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Update(thisPtr, delta);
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
        AtkUnitBase* thisPtr
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Draw(thisPtr);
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
    private static void HideTrampoline
    (
        AtkUnitBase* thisPtr,
        byte         unkBool,
        byte         callHideCallback,
        uint         setShowHideFlags
    )
    {
        try
        {
            var unkFlag      = unkBool          != 0;
            var callbackFlag = callHideCallback != 0;

            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Hide(thisPtr, unkFlag, callbackFlag, setShowHideFlags);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Hide(thisPtr, unkFlag, callbackFlag, setShowHideFlags);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void Hide2Trampoline
    (
        AtkUnitBase* thisPtr
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Hide2(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Hide2(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void FinalizerTrampoline
    (
        AtkUnitBase* thisPtr
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.Finalizer(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->Finalizer(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static AtkEventListener* DtorTrampoline
    (
        AtkUnitBase* thisPtr,
        byte         flags
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
                return addon.Destructor(thisPtr, flags);

            var original = ResolveOriginalVirtualTable(thisPtr);

            if (original is not null)
            {
                thisPtr->VirtualTable = original;
                return original->Dtor(thisPtr, flags);
            }
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return (AtkEventListener*)thisPtr;
    }

    [UnmanagedCallersOnly]
    private static void OnRequestedUpdateTrampoline
    (
        AtkUnitBase*      thisPtr,
        NumberArrayData** numberArrayData,
        StringArrayData** stringArrayData
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.RequestedUpdate(thisPtr, numberArrayData, stringArrayData);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->OnRequestedUpdate(thisPtr, numberArrayData, stringArrayData);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static byte OnRefreshTrampoline
    (
        AtkUnitBase* thisPtr,
        uint         valueCount,
        AtkValue*    values
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
                return addon.Refresh(thisPtr, valueCount, values) ?
                           (byte)1 :
                           (byte)0;

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                return original->OnRefresh(thisPtr, valueCount, values) ?
                           (byte)1 :
                           (byte)0;
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static void OnScreenSizeChangeTrampoline
    (
        AtkUnitBase* thisPtr,
        int          width,
        int          height
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.ScreenSizeChange(thisPtr, width, height);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->OnScreenSizeChange(thisPtr, width, height);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnGlobalUIScaleChangeTrampoline
    (
        ExpandedAtkUnitBase* thisPtr
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.GlobalUIScaleChange(thisPtr);
                return;
            }

            var original = ResolveOriginalVirtualTable((AtkUnitBase*)thisPtr);
            if (original is not null)
                ((ExpandedAtkUnitBase.AtkUnitBaseVirtualTable*)original)->OnGlobalUIScaleChange(thisPtr);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFocusChangeTrampoline
    (
        AtkUnitBase* thisPtr,
        byte         isFocused
    )
    {
        try
        {
            var focusedFlag = isFocused != 0;

            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.FocusChange(thisPtr, focusedFlag);
                return;
            }

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                original->OnFocusChange(thisPtr, focusedFlag);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ReceiveGlobalEventTrampoline
    (
        AtkUnitBase*  thisPtr,
        AtkEventType  eventType,
        int           eventParam,
        AtkEvent*     atkEvent,
        AtkEventData* atkEventData
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
            {
                addon.ReceiveGlobalEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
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
    private static byte ShouldIgnoreInputsTrampoline
    (
        AtkUnitBase* thisPtr
    )
    {
        try
        {
            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
                return addon.OnShouldIgnoreInputs(thisPtr) ?
                           (byte)1 :
                           (byte)0;

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                return original->ShouldIgnoreInputs(thisPtr) ?
                           (byte)1 :
                           (byte)0;
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static byte HandleBackButtonInputTrampoline
    (
        AtkUnitBase* thisPtr,
        int          inputID,
        byte         repeat
    )
    {
        try
        {
            var repeatFlag = repeat != 0;

            if (ActiveAddonsByPtr.TryGetValue((nint)thisPtr, out var addon))
                return addon.OnHandleBackButtonInput(thisPtr, inputID, repeatFlag) ?
                           (byte)1 :
                           (byte)0;

            var original = ResolveOriginalVirtualTable(thisPtr);
            if (original is not null)
                return original->HandleBackButtonInput(thisPtr, inputID, repeatFlag) ?
                           (byte)1 :
                           (byte)0;
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return 0;
    }

    #region 常量

    private const int VIRTUAL_TABLE_ENTRY_COUNT = 200;
    private const int VIRTUAL_TABLE_BYTE_SIZE   = 8 * VIRTUAL_TABLE_ENTRY_COUNT;
    private const int MAX_LAYOUT_FLUSH_PASSES   = 3;

    #endregion
}
