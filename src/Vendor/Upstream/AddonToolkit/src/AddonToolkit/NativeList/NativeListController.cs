using System.Diagnostics.CodeAnalysis;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.NativeList;

/// <summary>
///     用于修改游戏原生列表的控制器，按渲染器槽位托管附加节点与修改状态。
/// </summary>
/// <typeparam name="TAddon">目标界面的结构类型。</typeparam>
/// <typeparam name="TData">解析出的行数据类型。</typeparam>
/// <typeparam name="TRow">每个渲染器槽位的视图状态类型。</typeparam>
public unsafe class NativeListController<TAddon, TData, TRow> : IDisposable, INativeListBinding
    where TAddon : unmanaged
    where TRow : class
{
    /// <summary>
    ///     从目标界面解析出要绑定的列表。
    /// </summary>
    public unsafe delegate AtkComponentList* ResolveListHandler
    (
        TAddon* addon
    );

    /// <summary>
    ///     判断该行是否需要增强，并提取绑定所需的数据。
    /// </summary>
    /// <returns>该行需要增强时返回 <c>true</c>。</returns>
    public delegate bool ResolveDataHandler
    (
        in  NativeListItemContext<TAddon> context,
        out TData                         data
    );

    /// <summary>
    ///     首次需要增强某个渲染器槽位时创建其视图状态。
    /// </summary>
    public delegate TRow CreateRowHandler
    (
        in NativeListItemContext<TAddon> context,
        NativeListSlot                   slot
    );

    /// <summary>
    ///     将已解析的数据绑定到槽位视图。
    /// </summary>
    public delegate void BindRowHandler
    (
        in NativeListItemContext<TAddon> context,
        NativeListSlot                   slot,
        TRow                             row,
        in TData                         data
    );

    /// <summary>
    ///     还原某个槽位对原生列表项的修改。调用方保证 <paramref name="renderer" /> 非空。
    /// </summary>
    public unsafe delegate void ResetRowHandler
    (
        TAddon*                       addon,
        AtkComponentListItemRenderer* renderer,
        TRow                          row
    );

    private readonly Dictionary<uint, SlotEntry> slots = [];

    private bool isEnabled;

    private bool isDisposed;

    /// <summary>
    ///     获取或设置要绑定的界面名称。
    /// </summary>
    public required string AddonName { get; init; }

    /// <summary>
    ///     获取或设置目标列表组件的节点 ID。
    /// </summary>
    /// <remarks>
    ///     指定 <see cref="GetList" /> 时忽略该值。
    /// </remarks>
    public uint ListNodeID { get; init; }

    /// <summary>
    ///     获取或设置用于从界面解析目标列表的函数。
    /// </summary>
    /// <remarks>
    ///     未指定时按 <see cref="ListNodeID" /> 查找。
    /// </remarks>
    public ResolveListHandler? GetList { get; init; }

    /// <summary>
    ///     获取或设置判断该行是否需要增强并提取数据的函数。
    /// </summary>
    public required ResolveDataHandler OnResolve { get; init; }

    /// <summary>
    ///     获取或设置首次需要增强渲染器槽位时创建视图状态的函数。
    /// </summary>
    public required CreateRowHandler OnCreateRow { get; init; }

    /// <summary>
    ///     获取或设置原生填充完成后绑定槽位视图的函数。
    /// </summary>
    public required BindRowHandler OnBind { get; init; }

    /// <summary>
    ///     获取或设置还原槽位原生修改的函数。
    /// </summary>
    public ResetRowHandler? OnReset { get; init; }

    /// <summary>
    ///     获取或设置是否处理拖动中的预览渲染器。
    /// </summary>
    public bool IncludeDraggingRenderer { get; init; }

    /// <summary>
    ///     获取或设置是否处理跳过了界面数据填充回调的填充事件。
    /// </summary>
    public bool IncludeSkippedPopulation { get; init; }

    /// <summary>
    ///     启用该原生列表控制器。
    /// </summary>
    /// <remarks>
    ///     若启用时目标界面已经打开，会立即同步当前可见的列表项。该方法必须在游戏主线程调用。
    /// </remarks>
    public void Enable()
    {
        if (isEnabled ||
            isDisposed)
            return;

        if (GetList is null &&
            ListNodeID is 0)
            throw new InvalidOperationException("必须指定 ListNodeID 或 GetList。");

        isEnabled = true;

        IAddonLifecycle.Instance().RegisterListener(AddonEvent.PreFinalize, AddonName, OnPreFinalize);
        NativeListDispatcher.Register(this);

        Refresh();
    }

    /// <summary>
    ///     停用该原生列表控制器，还原并释放全部槽位。
    /// </summary>
    /// <remarks>
    ///     该方法必须在游戏主线程调用。
    /// </remarks>
    public void Disable()
    {
        if (!isEnabled)
            return;

        isEnabled = false;

        IAddonLifecycle.Instance().UnregisterListener(OnPreFinalize);
        NativeListDispatcher.Unregister(this);

        ClearSlots((TAddon*)RaptureAtkUnitManager.Instance()->GetAddonByName(AddonName), true);
    }

    /// <summary>
    ///     释放该原生列表控制器及其持有的全部槽位。
    /// </summary>
    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        Disable();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///     按当前可见的列表项重新执行绑定。
    /// </summary>
    /// <remarks>
    ///     该方法必须在游戏主线程调用。
    /// </remarks>
    public void Refresh()
    {
        var addon = (TAddon*)RaptureAtkUnitManager.Instance()->GetAddonByName(AddonName);

        if (addon is null ||
            !((AtkUnitBase*)addon)->IsReady)
            return;

        var list = ResolveList(addon);

        if (list is null)
            return;

        var seen = new HashSet<uint>();

        if (list->GetComponentType() is ComponentType.TreeList)
        {
            var treeList = (AtkComponentTreeList*)list;

            foreach (var item in treeList->Items)
            {
                if (item.Value is null                      ||
                    item.Value->IsHidden                    ||
                    item.Value->Renderer is null            ||
                    item.Value->Renderer->OwnerNode is null ||
                    item.Value->Renderer->ListItemIndex < 0)
                    continue;

                seen.Add(item.Value->Renderer->OwnerNode->NodeId);

                BindRenderer
                (
                    addon,
                    list,
                    treeList,
                    item.Value->Renderer,
                    item.Value,
                    item.Value->Renderer->ListItemIndex,
                    false,
                    false
                );
            }
        }
        else
        {
            for (var index = 0; index < list->ListLength; index++)
            {
                var renderer = list->GetItemRenderer(index);

                if (renderer is null            ||
                    renderer->ListItemIndex < 0 ||
                    renderer->OwnerNode is null ||
                    !renderer->OwnerNode->IsVisible())
                    continue;

                if (!seen.Add(renderer->OwnerNode->NodeId))
                    continue;

                BindRenderer
                (
                    addon,
                    list,
                    null,
                    renderer,
                    null,
                    renderer->ListItemIndex,
                    false,
                    false
                );
            }
        }

        foreach (var entry in slots.Values)
        {
            if (!entry.IsActive ||
                seen.Contains(entry.Slot.NodeID))
                continue;

            DeactivateSlot(addon, FindRenderer(list, entry.Slot.NodeID), entry);
        }
    }

    /// <summary>
    ///     遍历当前处于激活状态的槽位视图。
    /// </summary>
    /// <param name="action">对每个激活槽位视图执行的操作。</param>
    public void ForEachRow
    (
        Action<TRow> action
    )
    {
        foreach (var entry in slots.Values)
        {
            if (!entry.IsActive)
                continue;

            action(entry.Row);
        }
    }

    void INativeListBinding.HandleListPopulate
    (
        AtkUnitBase*                  addon,
        AtkComponentListItemRenderer* renderer,
        int                           itemIndex,
        bool                          skipPopulation
    )
    {
        if (skipPopulation &&
            !IncludeSkippedPopulation)
            return;

        var typedAddon = (TAddon*)addon;
        var list       = ResolveList(typedAddon);

        if (list is null                                       ||
            list->GetComponentType() is ComponentType.TreeList ||
            !BelongsToList(list, renderer))
            return;

        BindRenderer(typedAddon, list, null, renderer, null, itemIndex, false, skipPopulation);
    }

    void INativeListBinding.HandleTreePopulate
    (
        AtkUnitBase*                  addon,
        AtkComponentTreeList*         treeList,
        int                           itemIndex,
        AtkComponentTreeListItem*     item,
        AtkComponentListItemRenderer* renderer,
        bool                          isDragging
    )
    {
        if (isDragging &&
            !IncludeDraggingRenderer)
            return;

        var typedAddon = (TAddon*)addon;
        var list       = ResolveList(typedAddon);

        if (list is null ||
            (AtkComponentList*)treeList != list)
            return;

        BindRenderer(typedAddon, list, treeList, renderer, item, itemIndex, isDragging, false);
    }

    private void OnPreFinalize
    (
        AddonEvent type,
        AddonArgs  args
    )
        => ClearSlots((TAddon*)args.Addon.Address, false);

    private void BindRenderer
    (
        TAddon*                       addon,
        AtkComponentList*             list,
        AtkComponentTreeList*         treeList,
        AtkComponentListItemRenderer* renderer,
        AtkComponentTreeListItem*     treeItem,
        int                           itemIndex,
        bool                          isDragging,
        bool                          isSkippedPopulation
    )
    {
        if (renderer is null ||
            renderer->OwnerNode is null)
            return;

        var slotNodeID = renderer->OwnerNode->NodeId;

        var context = new NativeListItemContext<TAddon>
        (
            addon,
            list,
            treeList,
            renderer,
            treeItem,
            itemIndex,
            isDragging,
            isSkippedPopulation
        );

        if (!TryResolve(in context, out var data))
        {
            if (!slots.TryGetValue(slotNodeID, out var existing) ||
                !existing.IsActive)
                return;

            DeactivateSlot(addon, renderer, existing);
            return;
        }

        if (!slots.TryGetValue(slotNodeID, out var entry))
        {
            var   slot = new NativeListSlot(slotNodeID);
            TRow? row;

            try
            {
                row = OnCreateRow(in context, slot);
            }
            catch (Exception exception)
            {
                DLog.Error(exception);
                row = null;
            }

            if (row is null)
            {
                slot.DetachAndDispose(renderer);
                return;
            }

            entry = new(slot, row);
            slots.Add(slotNodeID, entry);
        }

        entry.Slot.SetVisible(true);

        try
        {
            OnBind(in context, entry.Slot, entry.Row, data);
        }
        catch (Exception exception)
        {
            DLog.Error(exception);
            DeactivateSlot(addon, renderer, entry);
            return;
        }

        entry.IsActive = true;
    }

    private void ClearSlots
    (
        TAddon* addon,
        bool    resetNative
    )
    {
        var list = addon is null ?
                       null :
                       ResolveList(addon);

        foreach (var entry in slots.Values)
        {
            var renderer = FindRenderer(list, entry.Slot.NodeID);

            if (resetNative    &&
                entry.IsActive &&
                renderer is not null)
            {
                try
                {
                    OnReset?.Invoke(addon, renderer, entry.Row);
                }
                catch (Exception exception)
                {
                    DLog.Error(exception);
                }
            }

            entry.IsActive = false;
            entry.Slot.DetachAndDispose(renderer);
        }

        slots.Clear();
    }

    private bool TryResolve
    (
        in                         NativeListItemContext<TAddon> context,
        [MaybeNullWhen(false)] out TData                         data
    )
    {
        try
        {
            return OnResolve(in context, out data);
        }
        catch (Exception exception)
        {
            DLog.Error(exception);
            data = default;
            return false;
        }
    }

    private void DeactivateSlot
    (
        TAddon*                       addon,
        AtkComponentListItemRenderer* renderer,
        SlotEntry                     entry
    )
    {
        entry.IsActive = false;
        entry.Slot.SetVisible(false);

        if (renderer is null)
            return;

        try
        {
            OnReset?.Invoke(addon, renderer, entry.Row);
        }
        catch (Exception exception)
        {
            DLog.Error(exception);
        }
    }

    private AtkComponentList* ResolveList
    (
        TAddon* addon
    )
    {
        if (GetList is not null)
            return GetList(addon);

        return ListNodeID is 0 ?
                   null :
                   ((AtkUnitBase*)addon)->GetComponentListById(ListNodeID);
    }

    private static bool BelongsToList
    (
        AtkComponentList*             list,
        AtkComponentListItemRenderer* renderer
    )
    {
        if (renderer is null ||
            renderer->OwnerNode is null)
            return false;

        return list->IsOwnerNodeAncestorOf((AtkResNode*)renderer->OwnerNode);
    }

    private static AtkComponentListItemRenderer* FindRenderer
    (
        AtkComponentList* list,
        uint              nodeID
    )
    {
        if (list is null)
            return null;

        var found = list->GetComponentItemRendererById(nodeID);

        if (found is not null)
            return found;

        if (list->GetComponentType() is ComponentType.TreeList)
        {
            foreach (var item in ((AtkComponentTreeList*)list)->Items)
            {
                var renderer = item.Value is null ?
                                   null :
                                   item.Value->Renderer;

                if (renderer is not null            &&
                    renderer->OwnerNode is not null &&
                    renderer->OwnerNode->NodeId == nodeID)
                    return renderer;
            }

            return null;
        }

        for (var index = 0; index < list->ListLength; index++)
        {
            var renderer = list->GetItemRenderer(index);

            if (renderer is not null            &&
                renderer->OwnerNode is not null &&
                renderer->OwnerNode->NodeId == nodeID)
                return renderer;
        }

        return null;
    }

    private sealed class SlotEntry
    (
        NativeListSlot slot,
        TRow           row
    )
    {
        public readonly NativeListSlot Slot = slot;

        public readonly TRow Row = row;

        public bool IsActive;
    }
}
