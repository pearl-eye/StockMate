using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.BaseTypes;

/// <summary>
///     AddonToolkit 中所有原生界面节点的抽象基类。
/// </summary>
public abstract unsafe partial class NodeBase : IDisposable
{
    private static readonly Dictionary<nint, NodeBase> ActiveNodesByPtr             = [];
    private static readonly Dictionary<nint, nint>     SharedVirtualTables          = [];
    private static readonly Dictionary<nint, nint>     OriginalBySharedVirtualTable = [];
    private static readonly List<DeferredDisposeEntry> DeferredDisposeNodes         = [];

    private static bool IsDeferredDisposeScheduled;
    private static int  LogIndent = -1;

    internal static uint CurrentOffset;

    internal bool IsAddonRootNode;

    private DisposeState                       disposeState;
    private AtkResNode.AtkResNodeVirtualTable* modifiedVirtualTable;
    private AtkResNode.AtkResNodeVirtualTable* originalVirtualTable;

    /// <summary>
    ///     获取当前 AddonToolkit 实例已分配的全部节点集合。
    /// </summary>
    internal static HashSet<NodeBase> CreatedNodes { get; } = [];

    /// <summary>
    ///     获取当前节点是否已释放或正处于释放流程中。
    /// </summary>
    protected internal bool IsDisposed => disposeState is not DisposeState.Alive;

    /// <summary>
    ///     获取底层游戏原生节点指针。
    /// </summary>
    public abstract AtkResNode* ResNode { get; }

    private static bool EnableFullLogging => false;

    /// <summary>
    ///     释放当前节点及其持有的非托管资源，具备防重入与事件派发期延迟释放保护。
    /// </summary>
    /// <remarks>
    ///     必须在游戏主线程调用。
    /// </remarks>
    public void Dispose()
    {
        if (disposeState is DisposeState.Disposing or DisposeState.Disposed)
            return;

        GC.SuppressFinalize(this);

        if (AtkEventManager.IsDispatchingEvent)
        {
            EnqueueDeferredDispose(true);
            return;
        }

        DisposeNow();
    }

    /// <summary>
    ///     作为父节点子树的一部分执行释放，跳过仅独立节点需要的原生归属清理。
    /// </summary>
    internal void DisposeFromParent()
    {
        if (disposeState is DisposeState.Disposing or DisposeState.Disposed)
            return;

        if (AtkEventManager.IsDispatchingEvent)
        {
            EnqueueDeferredDispose(false);
            return;
        }

        DisposeNow(false);
    }

    /// <summary>
    ///     立即回收全部在事件回调途中入队的节点，循环排空直至无新增待释放节点。
    /// </summary>
    internal static void DrainDeferredDisposalsNow()
    {
        if (IsDeferredDisposeScheduled)
        {
            IsDeferredDisposeScheduled   =  false;
            IFramework.Instance().Update -= OnDeferredDisposeUpdate;
        }

        while (DeferredDisposeNodes.Count is not 0)
        {
            var entries = DeferredDisposeNodes.ToArray();
            DeferredDisposeNodes.Clear();

            foreach (var entry in entries)
                entry.Node.DisposeNow(entry.IsRootDisposal);
        }
    }

    private void EnqueueDeferredDispose
    (
        bool isRootDisposal
    )
    {
        IsVisible = false;

        if (disposeState is DisposeState.PendingDispose)
            return;

        disposeState = DisposeState.PendingDispose;
        DeferredDisposeNodes.Add(new DeferredDisposeEntry(this, isRootDisposal));

        if (IsDeferredDisposeScheduled)
            return;

        IsDeferredDisposeScheduled   =  true;
        IFramework.Instance().Update += OnDeferredDisposeUpdate;
    }

    private static void OnDeferredDisposeUpdate
    (
        IFramework framework
    ) =>
        DrainDeferredDisposalsNow();

    private void DisposeNow
    (
        bool isRootDisposal = true
    )
    {
        if (disposeState is DisposeState.Disposing or DisposeState.Disposed)
            return;

        try
        {
            LogIndent++;
            LogIndented($"开始释放节点“{GetType()}”。", true);
            LogIndent++;

            if (IFramework.Instance().IsFrameworkUnloading)
            {
                LogIndented("游戏正在关闭，跳过手动销毁并还原虚表。", EnableFullLogging);
                RestoreNodeVirtualTable();
                disposeState = DisposeState.Disposed;
                return;
            }

            disposeState = DisposeState.Disposing;

            if (!IsNodeValid())
            {
                DLog.Warning("节点无效，中止了释放。");
                return;
            }

            LogIndented("释放悬浮提示事件。", EnableFullLogging);
            UnregisterTooltipEvents();

            LogIndented("清除原生焦点。", EnableFullLogging);
            AtkStage.Instance()->ClearNodeFocus(ResNode);

            LogIndented("从界面分离节点。", EnableFullLogging);

            if (isRootDisposal)
                DetachNode();
            else
                UnlinkFromNative();

            LogIndented("释放时间轴。", EnableFullLogging);
            var timeline = Timeline;
            Timeline          = null;
            ResNode->Timeline = null;

            try
            {
                timeline?.Dispose();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }

            LogIndented("调用原生释放方法。", EnableFullLogging);
            Dispose(true, false);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
        finally
        {
            if (disposeState is DisposeState.Disposing)
                disposeState = DisposeState.Disposed;

            LogIndent--;
            LogIndented("释放完成。", true);
            LogIndent--;
        }
    }

    /// <summary>
    ///     将当前节点隐式转换为原生 <see cref="AtkResNode" /> 指针。
    /// </summary>
    public static implicit operator AtkResNode*
    (
        NodeBase node
    ) => node.ResNode;

    /// <summary>
    ///     将当前节点隐式转换为原生 <see cref="AtkEventTarget" /> 指针。
    /// </summary>
    public static implicit operator AtkEventTarget*
    (
        NodeBase node
    ) => &node.ResNode->AtkEventTarget;

    /// <summary>
    ///     将当前节点隐式转换为原生节点地址。
    /// </summary>
    public static implicit operator nint
    (
        NodeBase node
    ) => (nint)node.ResNode;

    private static void LogIndented
    (
        string message,
        bool   enableLogging
    )
    {
        if (!enableLogging) return;

        DLog.Verbose(new string(' ', LogIndent * 2) + message);
    }

    internal static void WarnLeakedNodes()
    {
        var leakedNodeCount = CreatedNodes.Count(node => !node.IsAddonRootNode && node.ResNode is not null && node.ResNode->ParentNode is null);

        if (leakedNodeCount is not 0)
            DLog.Warning($"有 {leakedNodeCount} 个节点未安全释放。");

        foreach (var node in CreatedNodes.ToArray())
        {
            if (node.ResNode is null) continue;
            if (node.ResNode->ParentNode is not null) continue;
            if (node.IsAddonRootNode) continue;

            DLog.Warning($"强制释放节点“{node.GetType()}”。");
        }
    }

    internal static void DisposeNodes()
    {
        foreach (var node in CreatedNodes.ToArray())
        {
            if (node.ResNode is null) continue;
            if (node.ResNode->ParentNode is not null) continue;
            if (node.IsAddonRootNode) continue;

            try
            {
                node.Dispose();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }
    }

    internal static void RestoreAllNodeVirtualTables()
    {
        foreach (var node in CreatedNodes.ToArray())
        {
            try
            {
                node.RestoreNodeVirtualTable();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }
        }
    }

    internal static void ReleaseSharedVirtualTables()
    {
        ActiveNodesByPtr.Clear();

        foreach (var sharedPtr in SharedVirtualTables.Values)
            IMemorySpace.Free((void*)sharedPtr, NODE_VIRTUAL_TABLE_BYTE_SIZE);

        SharedVirtualTables.Clear();
        OriginalBySharedVirtualTable.Clear();
        CreatedNodes.Clear();
        CurrentOffset = 0;
    }

    /// <summary>
    ///     释放本节点持有的资源，并清除托管归属关系。
    /// </summary>
    /// <param name="disposing">是否释放节点资源。</param>
    /// <param name="isNativeDestructor">
    ///     是否由原生节点析构回调触发。为真时，原生 ULD 正在遍历所属节点表，不得摘除节点、修改节点表或递归销毁子节点；
    ///     本节点自行分配的资源仍由本节点释放。组件内部节点由组件反初始化时的 ULD 最终释放流程销毁。
    /// </param>
    protected virtual void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        UnregisterTooltipEvents();
        DisposeEvents();
        DisposeEditMode(isNativeDestructor);

        if (!isNativeDestructor)
        {
            foreach (var child in ChildNodes.ToArray())
            {
                child.SuppressNativeUpdate = true;
                child.DisposeFromParent();
            }
        }

        ChildNodes.Clear();
        RemoveParentNodeReferences();
        ParentULDManager = null;
        ParentAddon      = null;
    }

    private bool IsNodeValid()
    {
        if (ResNode is null) return false;
        if (ResNode->VirtualTable is null) return false;
        return ResNode->VirtualTable != AtkEventTarget.StaticVirtualTablePointer;
    }

    /// <summary>
    ///     将当前节点的虚表切换为按原生类型共享的自定义虚表，以拦截原生析构流程。
    /// </summary>
    protected void BuildVirtualTable()
    {
        originalVirtualTable  = ResNode->VirtualTable;
        modifiedVirtualTable  = GetOrCreateSharedVirtualTable(originalVirtualTable);
        ResNode->VirtualTable = modifiedVirtualTable;

        ActiveNodesByPtr[(nint)ResNode] = this;
    }

    internal virtual void RestoreNodeVirtualTable()
    {
        if (modifiedVirtualTable is null) return;

        if (ResNode is not null)
        {
            var timeline = Timeline;
            Timeline          = null;
            ResNode->Timeline = null;

            try
            {
                timeline?.Dispose();
            }
            catch (Exception e)
            {
                DLog.Error(e);
            }

            if (ResNode->VirtualTable == modifiedVirtualTable)
                ResNode->VirtualTable = originalVirtualTable;

            ActiveNodesByPtr.Remove((nint)ResNode);
        }

        modifiedVirtualTable = null;
        CreatedNodes.Remove(this);
    }

    /// <summary>
    ///     原生节点销毁时由共享虚表跳板转入的托管析构逻辑。
    /// </summary>
    protected void Destroy
    (
        AtkResNode* thisPtr,
        bool        free
    )
    {
        if (disposeState is DisposeState.Disposing or DisposeState.Disposed)
            return;

        disposeState = DisposeState.Disposing;

        AtkStage.Instance()->ClearNodeFocus(thisPtr);

        var timeline = Timeline;
        Timeline          = null;
        thisPtr->Timeline = null;

        try
        {
            timeline?.Dispose();
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        try
        {
            Dispose(true, true);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
        finally
        {
            OriginalDestroy(thisPtr, free);
            disposeState = DisposeState.Disposed;
        }

        DLog.Verbose($"原生代码释放了节点“{GetType()}”。");
    }

    /// <summary>
    ///     还原原始虚表并调用游戏原生节点销毁函数。
    /// </summary>
    protected void OriginalDestroy
    (
        AtkResNode* thisPtr,
        bool        free
    )
    {
        ActiveNodesByPtr.Remove((nint)thisPtr);
        thisPtr->VirtualTable = originalVirtualTable;

        originalVirtualTable->Destroy(thisPtr, free);

        modifiedVirtualTable = null;
        CreatedNodes.Remove(this);
    }

    private static AtkResNode.AtkResNodeVirtualTable* GetOrCreateSharedVirtualTable
    (
        AtkResNode.AtkResNodeVirtualTable* original
    )
    {
        var key = (nint)original;

        if (SharedVirtualTables.TryGetValue(key, out var existing))
            return (AtkResNode.AtkResNodeVirtualTable*)existing;

        var shared = (AtkResNode.AtkResNodeVirtualTable*)IMemorySpace.GetUISpace()->MallocChecked(NODE_VIRTUAL_TABLE_BYTE_SIZE);
        NativeMemory.Copy(original, shared, NODE_VIRTUAL_TABLE_BYTE_SIZE);
        shared->Destroy = (delegate* unmanaged<AtkResNode*, bool, void>)(delegate* unmanaged<AtkResNode*, byte, void>)&DestroyTrampoline;

        var sharedPtr = (nint)shared;
        SharedVirtualTables[key]                = sharedPtr;
        OriginalBySharedVirtualTable[sharedPtr] = key;

        return shared;
    }

    [UnmanagedCallersOnly]
    private static void DestroyTrampoline
    (
        AtkResNode* thisPtr,
        byte        free
    )
    {
        try
        {
            var freeFlag = free != 0;

            if (ActiveNodesByPtr.TryGetValue((nint)thisPtr, out var node))
            {
                node.Destroy(thisPtr, freeFlag);
                return;
            }

            if (thisPtr is not null &&
                OriginalBySharedVirtualTable.TryGetValue((nint)thisPtr->VirtualTable, out var originalPtr))
            {
                var original = (AtkResNode.AtkResNodeVirtualTable*)originalPtr;
                thisPtr->VirtualTable = original;
                original->Destroy(thisPtr, freeFlag);
            }
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    private readonly record struct DeferredDisposeEntry
    (
        NodeBase Node,
        bool     IsRootDisposal
    );

    private enum DisposeState : byte
    {
        Alive          = 0,
        PendingDispose = 1,
        Disposing      = 2,
        Disposed       = 3
    }

    #region 常量

    internal const uint NODE_ID_BASE = 100_000_000;

    private const int NODE_VIRTUAL_TABLE_ENTRY_COUNT = 4;
    private const int NODE_VIRTUAL_TABLE_BYTE_SIZE   = 8 * NODE_VIRTUAL_TABLE_ENTRY_COUNT;

    #endregion
}
