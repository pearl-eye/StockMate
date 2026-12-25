using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkAddonControl = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkAddonControl;
using ExpansionAtkResNode = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkResNode;
using ExpansionAtkUnitBase = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitBase;

namespace AddonToolkit.BaseTypes;

/// <summary>
///     承载 AddonToolkit 父界面的原生子界面控制器。
/// </summary>
/// <remarks>
///     每个父界面实例对应一个控制器。原生操作必须在游戏线程执行。
///     数据刷新与焦点切换由父界面显式控制。
/// </remarks>
public class NativeAddonController : IDisposable, IAsyncDisposable
{
    private readonly List<NativeChildAddon> children          = [];
    private readonly Queue<Action>          pendingOperations = [];

    private bool isDisposed;
    private bool disposeWhenEmpty;
    private bool parentClosing;
    private int  dispatchDepth;

    private byte originalParentGroupFlag;
    private uint originalParentControlFlag;

    /// <summary>
    ///     获取父界面的内部名称。
    /// </summary>
    public string ParentAddonName => Parent.InternalName;

    /// <summary>
    ///     获取由本控制器驱动生命周期的 AddonToolkit 界面。
    /// </summary>
    public NativeAddon Parent { get; }

    /// <summary>
    ///     获取当前父界面分配实例，父界面不可用时为 <see langword="null" />。
    /// </summary>
    public unsafe AtkUnitBase* ParentAddon { get; private set; }

    /// <summary>
    ///     获取当前原生控制器分配实例，父界面不可用时为 <see langword="null" />。
    /// </summary>
    public unsafe AtkAddonControl* NativeControl { get; private set; }

    /// <summary>
    ///     获取本控制器托管的子界面。
    /// </summary>
    public IReadOnlyList<NativeChildAddon> Children => children;

    /// <summary>
    ///     当原生控制器绑定到就绪的父界面分配实例时触发。
    /// </summary>
    public event Action? ParentReady;

    /// <summary>
    ///     获取指定父界面的控制器，不存在时创建。
    /// </summary>
    /// <remarks>
    ///     由此方法创建的控制器会在最后一个子界面注销后自行释放。显式构造的既有控制器保持原有生命周期。
    /// </remarks>
    public static NativeAddonController GetOrCreate
    (
        NativeAddon parent
    )
    {
        ArgumentNullException.ThrowIfNull((object)parent, nameof(parent));

        var controller = AddonToolkitLibrary.AddonControllers.FirstOrDefault
            (existing => existing.Parent == parent);

        return controller ??
               new NativeAddonController(parent)
               {
                   disposeWhenEmpty = true
               };
    }

    /// <summary>
    ///     为指定的 AddonToolkit 父界面构造控制器。
    /// </summary>
    /// <remarks>
    ///     若该父界面已有其他控制器则抛出异常。释放本控制器同时会释放其注册的子界面。
    /// </remarks>
    public unsafe NativeAddonController
    (
        NativeAddon parent
    )
    {
        ArgumentNullException.ThrowIfNull((object)parent, nameof(parent));
        ArgumentException.ThrowIfNullOrEmpty(parent.InternalName);

        if (parent.IsOverlayAddon)
            throw new ArgumentException("覆盖层界面不能拥有原生子界面控制器。", nameof(parent));

        Parent = parent;

        var controllers = AddonToolkitLibrary.AddonControllers;

        if (controllers.Any(controller => controller.Parent == parent))
            throw new InvalidOperationException("该父界面已存在 NativeAddonController。");

        foreach (var addonEvent in ParentEvents)
            IAddonLifecycle.Instance().RegisterListener(addonEvent, ParentAddonName, OnParentEvent);

        controllers.Add(this);

        if (parent.InternalAddon is not null && parent.InternalAddon->IsReady)
            Bind(parent.InternalAddon);
    }

    /// <summary>
    ///     释放原生控制器并释放所有已注册的子界面。
    /// </summary>
    public void Dispose()
    {
        if (isDisposed)
            return;

        EnsureAccess();
        isDisposed = true;
        IAddonLifecycle.Instance().UnregisterListener(OnParentEvent);
        AddonToolkitLibrary.AddonControllers.Remove(this);

        if (dispatchDepth != 0)
        {
            pendingOperations.Enqueue(ReleaseOwnedAddons);
            return;
        }

        ReleaseOwnedAddons();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///     在游戏线程释放控制器，并等待其子界面关闭。
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        NativeChildAddon[] ownedAddons = [];
        await IFramework.Instance().Run
        (() =>
            {
                ownedAddons = [.. children];
                Dispose();
            }
        );

        foreach (var child in ownedAddons)
            await child.CloseAsync();

        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///     选择标签页索引，并激活、聚焦其所属分组。
    /// </summary>
    /// <remarks>
    ///     无匹配子界面时返回 <see cref="uint.MaxValue" />。否则高字为标签页索引，低字在分组已激活时为子界面 ID，未激活时为零。
    /// </remarks>
    public unsafe uint SelectTab
    (
        int tabIndex
    )
    {
        EnsureAccess();

        if (NativeControl is null)
            throw new InvalidOperationException("父界面尚未分配。");

        using var _ = EnterDispatch();
        return NativeControl->SelectTab(tabIndex);
    }

    /// <summary>
    ///     激活指定分组，可选地停用其他已附加分组并请求焦点。
    /// </summary>
    public unsafe void ActivateGroup
    (
        int  groupID,
        bool deactivateOtherGroups = true,
        bool focus                 = true
    )
    {
        EnsureAccess();

        if (NativeControl is null)
            throw new InvalidOperationException("父界面尚未分配。");

        using var _ = EnterDispatch();
        NativeControl->ActivateGroup
        (
            groupID,
            deactivateOtherGroups,
            focus
        );
    }

    /// <summary>
    ///     设置托管子界面的大小，可选地一并处理已分离的子界面。
    /// </summary>
    public void ResizeChildren
    (
        Vector2 size,
        bool    includeDetached = false
    )
    {
        EnsureAccess();
        var windowSize = new Vector2(checked((ushort)size.X), checked((ushort)size.Y));

        foreach (var child in children)
        {
            if (includeDetached || child.IsAttached)
                child.Size = windowSize;
        }
    }

    /// <summary>
    ///     在当前原生控制器上注册事件监听器。
    /// </summary>
    public unsafe AtkEvent* RegisterEvent
    (
        AtkEventType      eventType,
        uint              eventParam,
        AtkEventListener* listener,
        AtkResNode*       nodeParam = null
    )
    {
        EnsureAccess();

        return NativeControl is null ?
                   throw new InvalidOperationException("父界面尚未分配。") :
                   NativeControl->RegisterEvent(eventType, eventParam, listener, nodeParam);
    }

    /// <summary>
    ///     从当前原生控制器移除匹配的事件监听器。
    /// </summary>
    public unsafe bool UnregisterEvent
    (
        AtkEventType      eventType,
        uint              eventParam,
        AtkEventListener* listener
    )
    {
        EnsureAccess();

        return NativeControl is not null && NativeControl->UnregisterEvent(eventType, eventParam, listener);
    }

    /// <summary>
    ///     检查当前控制器是否已注册指定类型的事件监听器。
    /// </summary>
    public unsafe bool IsEventRegistered
    (
        AtkEventType eventType
    )
    {
        EnsureAccess();

        return NativeControl is not null && NativeControl->IsEventRegistered(eventType);
    }

    /// <summary>
    ///     通过原生控制器派发事件，并报告是否已被处理。
    /// </summary>
    public unsafe bool DispatchEvent
    (
        ref AtkEventDispatcher.Event addonEvent
    )
    {
        EnsureAccess();

        if (NativeControl is null)
            return false;

        fixed (AtkEventDispatcher.Event* eventPointer = &addonEvent)
        {
            using var _ = EnterDispatch();
            return NativeControl->DispatchEvent(eventPointer);
        }
    }

    internal void EnsureAccess() =>
        ObjectDisposedException.ThrowIf(isDisposed, this);

    internal void Register
    (
        NativeChildAddon child
    )
    {
        EnsureAccess();

        if (dispatchDepth != 0)
            pendingOperations.Enqueue(() => children.Add(child));
        else
            children.Add(child);
    }

    internal unsafe void OpenChild
    (
        NativeChildAddon child
    )
    {
        if (isDisposed             ||
            !child.IsRequestedOpen ||
            NativeControl is null  ||
            parentClosing)
            return;

        if (child.Info is not null)
        {
            child.SynchronizeState();

            return;
        }

        if (child.IsAllocated)
            return;

        if (dispatchDepth != 0)
        {
            pendingOperations.Enqueue(() => OpenChild(child));

            return;
        }

        try
        {
            ArgumentException.ThrowIfNullOrEmpty(child.InternalName);

            if (children.Any(existing => existing != child && existing.InternalName == child.InternalName))
                throw new InvalidOperationException("同一控制器内的子界面名称必须唯一。");

            if (child.InternalName == ParentAddonName)
                throw new InvalidOperationException("界面不能作为自身的父界面。");

            using (EnterDispatch())
            {
                var position = child.LocalPosition;
                child.IsClosing = false;
                child.AllocateAddon();

                var addon = child.InternalAddon;

                if (addon is null)
                    throw new InvalidOperationException("无法分配子界面。");

                addon->DisableUnfocusedCloseOnEsc  = true;
                addon->DisableFocusOnShow          = true;
                addon->DisableCloseOnLoadScreen    = true;
                addon->DisableShowHideSoundEffects = true;
                addon->Open(ParentAddon->DepthLayer);

                child.Info = NativeControl->RegisterChildAddon
                (
                    addon->Id,
                    child.InitiallyActive,
                    child.AllowDetach,
                    child.TabIndex,
                    child.GroupID,
                    0,
                    child.IsAttached,
                    false,
                    0
                );

                if (child.Info is null)
                {
                    child.CloseAllocatedAddon();
                    throw new InvalidOperationException("原生控制器拒绝了该子界面。");
                }

                child.Info->PositionX = checked((short)position.X);
                child.Info->PositionY = checked((short)position.Y);

                if (!child.IsAttached)
                {
                    ((ExpansionAtkUnitBase*)addon)->SetScaleWithoutConfiguration(ParentAddon->Scale / AtkUnitBase.GetGlobalUIScale());
                    addon->SetPosition(checked((short)child.DetachedPosition.X), checked((short)child.DetachedPosition.Y));
                }

                UpdateDragHandle(child);
                UpdateAttachmentHiddenNode(child);
                UpdateVisibility(child);
            }
        }
        catch
        {
            child.CancelOpening();
            CloseChild(child);
            throw;
        }
    }

    internal unsafe void CloseChild
    (
        NativeChildAddon child
    )
    {
        if (dispatchDepth != 0)
        {
            pendingOperations.Enqueue(() => CloseChild(child));

            return;
        }

        if (child.Info is null || NativeControl is null)
        {
            child.CloseAllocatedAddon();

            return;
        }

        var addon = child.InternalAddon;
        child.SynchronizeState();
        var info = child.Info;
        child.Info      = null;
        child.IsClosing = true;
        CancelDrag(info);

        using var _ = EnterDispatch();
        NativeControl->RemoveChildAddon((ExpansionAtkUnitBase*)addon);
    }

    internal void Forget
    (
        NativeChildAddon child
    )
    {
        if (dispatchDepth != 0)
        {
            pendingOperations.Enqueue(() => Forget(child));

            return;
        }

        children.Remove(child);
        child.Close();

        if (disposeWhenEmpty && children.Count == 0)
            Dispose();
    }

    internal unsafe void ChildFinalizing
    (
        NativeChildAddon child
    )
    {
        var info = child.Info;

        if (info is not null && NativeControl is not null)
        {
            var addon            = info->AtkUnitBase;
            var allocatedControl = NativeControl;
            info->AddonID   = 0;
            child.IsClosing = true;
            child.CancelOpening();
            child.Released();
            CancelDrag(info);

            if (dispatchDepth != 0)
            {
                pendingOperations.Enqueue
                (() =>
                    {
                        if (NativeControl == allocatedControl)
                            NativeControl->RemoveChildAddon(addon);
                    }
                );
            }
            else
            {
                using var _ = EnterDispatch();
                NativeControl->RemoveChildAddon(addon);
            }
        }
        else
            child.Released();
    }

    internal unsafe void SetAttached
    (
        NativeChildAddon child,
        bool             attached
    )
    {
        if (child.Info is null || NativeControl is null)
        {
            child.RememberAttachment(attached);

            return;
        }

        if (dispatchDepth != 0)
        {
            pendingOperations.Enqueue(() => SetAttached(child, attached));

            return;
        }

        using var _ = EnterDispatch();
        CancelDrag(child.Info);

        if (attached)
            NativeControl->AttachChildAddon(child.Info);
        else
            NativeControl->DetachChildAddon(child.Info);

        UpdateVisibility(child);
        child.SynchronizeState();
    }

    internal unsafe void UpdateDragHandle
    (
        NativeChildAddon child
    )
    {
        if (child.Info is null    ||
            NativeControl is null ||
            !child.Info->IsSetupComplete)
            return;

        var addon = child.InternalAddon;
        child.CaptureHeaderCollisionNode();
        var header = child.DragHandle is null ?
                         child.OriginalHeaderCollisionNode :
                         (AtkCollisionNode*)child.DragHandle.ResNode;
        var handle = (ExpansionAtkResNode*)header;

        if (child.Info->DragHandle == handle)
            return;

        CancelDrag(child.Info);

        if (child.Info->DragHandle is not null)
            child.Info->DragHandle->AtkEventManager.UnregisterEvent(AtkEventType.ButtonPress, addon->Id, (AtkEventListener*)((byte*)NativeControl + 8), false);

        child.Info->DragHandle           = null;
        addon->WindowHeaderCollisionNode = header;
        child.Info->CollisionNode        = addon->WindowHeaderCollisionNode;

        if (handle is not null)
            NativeControl->BindDragHandle(child.Info, handle);
    }

    internal unsafe void UpdateAttachmentHiddenNode
    (
        NativeChildAddon child
    )
    {
        if (child.Info is null)
            return;

        if (child.Info->AttachmentHiddenNode is not null)
        {
            child.Info->AttachmentHiddenNode->NodeFlags |= NodeFlags.Visible;
            child.Info->AttachmentHiddenNode->DrawFlags |= 0x100;
        }

        child.Info->AttachmentHiddenNode = child.AttachmentHiddenNode is null ?
                                               null :
                                               (ExpansionAtkResNode*)child.AttachmentHiddenNode.ResNode;
        var node = child.Info->AttachmentHiddenNode;

        if (node is not null)
        {
            if (child.IsAttached)
                node->NodeFlags &= ~NodeFlags.Visible;
            else
                node->NodeFlags |= NodeFlags.Visible;

            node->DrawFlags |= 0x100;
        }
    }

    internal unsafe void UpdateVisibility
    (
        NativeChildAddon child
    )
    {
        if (child.InternalAddon is null || child.Info is null || ParentAddon is null)
            return;

        using var _ = EnterDispatch();

        if (!child.IsShown)
            child.InternalAddon->Hide(true, false, CHILD_HIDE_FLAG);
        else if (ParentAddon->IsVisible)
            child.InternalAddon->Show(true, CHILD_HIDE_FLAG);
        else
            child.InternalAddon->Hide(true, false, 1);
    }

    private unsafe void Bind
    (
        AtkUnitBase* parent
    )
    {
        if (ParentAddon == parent && NativeControl is not null)
        {
            NativeControl->WindowHeaderCollisionNode = parent->WindowHeaderCollisionNode;

            return;
        }

        ReleaseControl();
        ParentAddon               = parent;
        parentClosing             = false;
        originalParentGroupFlag   = (byte)(parent->Flags1A3 & 1);
        originalParentControlFlag = parent->Flags1C8 & 8;
        NativeControl             = IMemorySpace.GetUISpace()->CreateChecked<AtkAddonControl>();
        NativeControl->Initialize((ExpansionAtkUnitBase*)parent);

        using var _ = EnterDispatch();
        ParentReady?.Invoke();
    }

    private unsafe void OnParentEvent
    (
        AddonEvent addonEvent,
        AddonArgs  args
    )
    {
        var parent = (AtkUnitBase*)args.Addon.Address;

        if (isDisposed || parent is null)
            return;

        if (Parent.InternalAddon != parent)
            return;

        if (addonEvent is AddonEvent.PostSetup or AddonEvent.PostOpen)
            Bind(parent);

        if (ParentAddon != parent || NativeControl is null)
            return;

        switch (addonEvent)
        {
            case AddonEvent.PostUpdate:
                using (EnterDispatch())
                    UpdateChildren();

                break;

            case AddonEvent.PostDraw:
                using (EnterDispatch())
                    NativeControl->Draw();

                break;

            case AddonEvent.PostShow when args is AddonShowArgs showArgs:
                using (EnterDispatch())
                    NativeControl->ShowAllChildren(showArgs.UnsetShowHideFlags);

                foreach (var child in children.ToArray())
                {
                    if (!child.IsShown)
                        UpdateVisibility(child);
                }

                break;

            case AddonEvent.PostHide when args is AddonHideArgs hideArgs:
                using (EnterDispatch())
                    NativeControl->HideAllChildren
                    (
                        hideArgs.CallHideCallback,
                        (parent->VisibilityState & AtkUnitBaseVisibilityState.TransitionComplete) != 0,
                        hideArgs.SetShowHideFlags
                    );

                break;

            case AddonEvent.PostClose:
            case AddonEvent.PreFinalize:
                parentClosing = true;

                if (dispatchDepth != 0)
                    pendingOperations.Enqueue(ReleaseControl);
                else
                    ReleaseControl();

                break;
        }
    }

    private unsafe void UpdateChildren()
    {
        if (parentClosing)
            return;

        foreach (var child in children)
            OpenChild(child);

        NativeControl->Update(Framework.Instance()->FrameDeltaTime);

        foreach (var child in children)
        {
            UpdateDragHandle(child);
            child.SynchronizeState();
        }
    }

    private DispatchScope EnterDispatch()
    {
        dispatchDepth++;
        return new DispatchScope(this);
    }

    private void ExitDispatch()
    {
        dispatchDepth--;

        if (dispatchDepth != 0)
            return;

        while (pendingOperations.TryDequeue(out var operation))
            operation();
    }

    private unsafe void CancelDrag
    (
        AtkAddonControl.ChildAddonInfo* child = null
    )
    {
        if (NativeControl is null)
            return;

        if (child is not null && NativeControl->DraggingChildAddon != child && NativeControl->AttachingChildAddon != child)
            return;

        NativeControl->CancelDragListeners();
        NativeControl->DraggingChildAddon  = null;
        NativeControl->AttachingChildAddon = null;
    }

    private unsafe void ReleaseControl()
    {
        if (NativeControl is null)
            return;

        CancelDrag();
        var releasedControl = NativeControl;
        var parent          = ParentAddon;
        NativeControl    = null;
        ParentAddon      = null;
        parent->Flags1A3 = (byte)((parent->Flags1A3 & ~1) | originalParentGroupFlag);
        parent->Flags1C8 = (parent->Flags1C8 & ~8u) | originalParentControlFlag;

        using (EnterDispatch())
        {
            foreach (var child in children.ToArray())
            {
                if (child.Info is null)
                    continue;

                child.ParentClosing();
            }

            releasedControl->Destructor();
            IMemorySpace.Free(releasedControl);
        }
    }

    private void ReleaseOwnedAddons()
    {
        ReleaseControl();

        foreach (var child in children.ToArray())
            child.Dispose();

        children.Clear();
    }

    private readonly struct DispatchScope
    (
        NativeAddonController owner
    ) : IDisposable
    {
        public void Dispose() =>
            owner.ExitDispatch();
    }

    #region 常量

    private const uint CHILD_HIDE_FLAG = 8;

    private static readonly AddonEvent[] ParentEvents =
    [
        AddonEvent.PostSetup,
        AddonEvent.PostOpen,
        AddonEvent.PostUpdate,
        AddonEvent.PostDraw,
        AddonEvent.PostShow,
        AddonEvent.PostHide,
        AddonEvent.PostClose,
        AddonEvent.PreFinalize
    ];

    #endregion
}
