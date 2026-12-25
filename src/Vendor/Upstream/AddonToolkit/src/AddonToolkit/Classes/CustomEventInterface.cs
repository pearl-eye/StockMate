using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using static FFXIVClientStructs.FFXIV.Component.GUI.AtkModuleInterface;

namespace AddonToolkit.Classes;

/// <summary>
///     原生 <see cref="AtkEventInterface" /> 的托管包装，用于将上下文菜单等原生事件接口桥接到托管回调。
/// </summary>
public sealed unsafe class CustomEventInterface : IDisposable
{
    private static readonly Dictionary<nint, CustomEventInterface> ActiveInterfacesByPtr = [];

    private static AtkEventInterface.AtkEventInterfaceVirtualTable* SharedVirtualTable;

    private AtkEventInterface*                                  eventInterface;
    private AtkEventInterface.Delegates.ReceiveEvent?           receiveEventDelegate;
    private AtkEventInterface.Delegates.ReceiveEventWithResult? receiveEventWithResultDelegate;

    /// <summary>
    ///     创建新的 <see cref="CustomEventInterface" /> 实例。
    /// </summary>
    /// <param name="eventHandler">处理 <c>ReceiveEvent</c> 的托管回调。</param>
    /// <param name="receiveEventWithResult">处理 <c>ReceiveEventWithResult</c> 的托管回调。</param>
    public CustomEventInterface
    (
        AtkEventInterface.Delegates.ReceiveEvent            eventHandler,
        AtkEventInterface.Delegates.ReceiveEventWithResult? receiveEventWithResult = null
    )
    {
        receiveEventDelegate           = eventHandler;
        receiveEventWithResultDelegate = receiveEventWithResult;

        eventInterface               = IMemorySpace.GetUISpace()->MallocZeroed<AtkEventInterface>();
        eventInterface->VirtualTable = GetOrCreateSharedVirtualTable();

        ActiveInterfacesByPtr[(nint)eventInterface] = this;
    }

    /// <summary>
    ///     幂等释放原生事件接口并解除托管回调注册。
    /// </summary>
    public void Dispose()
    {
        var current = eventInterface;
        if (current is null)
            return;

        eventInterface                 = null;
        receiveEventDelegate           = null;
        receiveEventWithResultDelegate = null;

        ActiveInterfacesByPtr.Remove((nint)current);
        IMemorySpace.Free(current);
    }

    /// <summary>
    ///     隐式转换为原生 <see cref="AtkEventInterface" /> 指针。
    /// </summary>
    public static implicit operator AtkEventInterface*
    (
        CustomEventInterface listener
    ) => listener.eventInterface;

    internal static void ReleaseSharedVirtualTable()
    {
        foreach (var ptr in ActiveInterfacesByPtr.Keys.ToArray())
            IMemorySpace.Free((AtkEventInterface*)ptr);

        ActiveInterfacesByPtr.Clear();

        if (SharedVirtualTable is null)
            return;

        IMemorySpace.Free(SharedVirtualTable);
        SharedVirtualTable = null;
    }

    private static AtkEventInterface.AtkEventInterfaceVirtualTable* GetOrCreateSharedVirtualTable()
    {
        if (SharedVirtualTable is not null)
            return SharedVirtualTable;

        var vtable = IMemorySpace.GetUISpace()->MallocZeroed<AtkEventInterface.AtkEventInterfaceVirtualTable>();
        vtable->ReceiveEvent           = &ReceiveEventTrampoline;
        vtable->ReceiveEventWithResult = &ReceiveEventWithResultTrampoline;

        SharedVirtualTable = vtable;
        return SharedVirtualTable;
    }

    [UnmanagedCallersOnly]
    private static AtkValue* ReceiveEventTrampoline
    (
        AtkEventInterface* thisPtr,
        AtkValue*          returnValue,
        AtkValue*          values,
        uint               valueCount,
        ulong              eventKind
    )
    {
        try
        {
            if (ActiveInterfacesByPtr.TryGetValue((nint)thisPtr, out var instance) &&
                instance.receiveEventDelegate is not null)
                return instance.receiveEventDelegate.Invoke(thisPtr, returnValue, values, valueCount, eventKind);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return returnValue;
    }

    [UnmanagedCallersOnly]
    private static AtkValue* ReceiveEventWithResultTrampoline
    (
        AtkEventInterface* thisPtr,
        AtkValue*          returnValue,
        AtkValue*          values,
        uint               valueCount,
        ulong              eventKind
    )
    {
        try
        {
            if (ActiveInterfacesByPtr.TryGetValue((nint)thisPtr, out var instance) &&
                instance.receiveEventWithResultDelegate is not null)
                return instance.receiveEventWithResultDelegate.Invoke(thisPtr, returnValue, values, valueCount, eventKind);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return returnValue;
    }
}
