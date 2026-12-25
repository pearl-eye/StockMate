using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ExpansionRenderer = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkComponentListItemRenderer;
using ExpansionTreeList = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkComponentTreeList;

namespace AddonToolkit.NativeList;

/// <summary>
///     将客户端统一的列表填充入口分发到已注册的原生列表控制器。
/// </summary>
internal static unsafe class NativeListDispatcher
{
    private static BindingGroup[] BindingGroups = [];

    private static Hook<ExpansionRenderer.Delegates.Populate>?     PopulateListItemHook;
    private static Hook<ExpansionTreeList.Delegates.PopulateItem>? PopulateTreeItemHook;

    private static bool IsDisposed;

    /// <summary>
    ///     挂钩客户端的列表填充入口。
    /// </summary>
    internal static void Initialize() =>
        IsDisposed = false;

    /// <summary>
    ///     释放列表填充挂钩并清空注册表。
    /// </summary>
    internal static void Dispose()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;

        PopulateListItemHook?.Dispose();
        PopulateListItemHook = null;

        PopulateTreeItemHook?.Dispose();
        PopulateTreeItemHook = null;

        BindingGroups = [];
    }

    /// <summary>
    ///     注册一个原生列表控制器。
    /// </summary>
    /// <param name="binding">要注册的控制器。</param>
    internal static void Register
    (
        INativeListBinding binding
    )
    {
        if (IsDisposed)
            return;

        EnsureHooks();

        var groups   = BindingGroups;
        var existing = FindGroup(groups, binding.AddonName);

        var nextBindings = existing is null ?
                               new INativeListBinding[1] :
                               new INativeListBinding[existing.Bindings.Length + 1];

        if (existing is null)
            nextBindings[0] = binding;
        else
        {
            if (existing.Bindings.Contains(binding))
                return;

            Array.Copy(existing.Bindings, nextBindings, existing.Bindings.Length);
            nextBindings[existing.Bindings.Length] = binding;
        }

        var nextGroups = new BindingGroup[existing is null ?
                                              groups.Length + 1 :
                                              groups.Length];

        var written = 0;

        foreach (var group in groups)
        {
            if (group == existing)
                continue;

            nextGroups[written++] = group;
        }

        nextGroups[written] = new(binding.AddonName, nextBindings);
        BindingGroups       = nextGroups;
    }

    /// <summary>
    ///     取消注册一个原生列表控制器。
    /// </summary>
    /// <param name="binding">要取消注册的控制器。</param>
    internal static void Unregister
    (
        INativeListBinding binding
    )
    {
        var groups   = BindingGroups;
        var existing = FindGroup(groups, binding.AddonName);

        if (existing is null)
            return;

        var index = Array.IndexOf(existing.Bindings, binding);

        if (index < 0)
            return;

        if (existing.Bindings.Length is 1)
        {
            var nextGroups = new BindingGroup[groups.Length - 1];
            var written    = 0;

            foreach (var group in groups)
            {
                if (group == existing)
                    continue;

                nextGroups[written++] = group;
            }

            BindingGroups = nextGroups;

            if (nextGroups.Length is 0)
                DisableHooks();

            return;
        }

        var nextBindings = new INativeListBinding[existing.Bindings.Length - 1];
        Array.Copy(existing.Bindings, nextBindings, index);
        Array.Copy(existing.Bindings, index + 1,    nextBindings, index, nextBindings.Length - index);

        var replaced = new BindingGroup[groups.Length];

        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
            replaced[groupIndex] = groups[groupIndex] == existing ?
                                       new(binding.AddonName, nextBindings) :
                                       groups[groupIndex];

        BindingGroups = replaced;
    }

    private static void EnsureHooks()
    {
        if (PopulateListItemHook is null)
        {
            PopulateListItemHook = IGameInteropProvider.Instance().HookFromAddress<ExpansionRenderer.Delegates.Populate>
            (
                (nint)ExpansionRenderer.MemberFunctionPointers.Populate,
                PopulateListItemDetour
            );
            PopulateTreeItemHook = IGameInteropProvider.Instance().HookFromAddress<ExpansionTreeList.Delegates.PopulateItem>
            (
                (nint)ExpansionTreeList.MemberFunctionPointers.PopulateItem,
                PopulateTreeItemDetour
            );
        }

        if (!PopulateListItemHook.IsEnabled)
            PopulateListItemHook.Enable();

        if (PopulateTreeItemHook is { IsEnabled: false })
            PopulateTreeItemHook.Enable();
    }

    private static void DisableHooks()
    {
        if (PopulateListItemHook is { IsEnabled: true })
            PopulateListItemHook.Disable();

        if (PopulateTreeItemHook is { IsEnabled: true })
            PopulateTreeItemHook.Disable();
    }

    private static void PopulateListItemDetour
    (
        ExpansionRenderer* renderer,
        void*              itemData,
        ushort             itemIndex,
        bool               skipPopulation
    )
    {
        var hook = PopulateListItemHook;

        if (hook is null)
            return;

        hook.Original(renderer, itemData, itemIndex, skipPopulation);

        var groups = BindingGroups;
        if (groups.Length is 0 ||
            renderer is null   ||
            renderer->OwnerNode is null)
            return;

        var addon = RaptureAtkUnitManager.Instance()->GetAddonByNode((AtkResNode*)renderer->OwnerNode);

        if (addon is null)
            return;

        var bindings = FindBindings(addon, groups);

        if (bindings is null)
            return;

        foreach (var binding in bindings)
            binding.HandleListPopulate(addon, (AtkComponentListItemRenderer*)renderer, itemIndex, skipPopulation);
    }

    private static byte PopulateTreeItemDetour
    (
        ExpansionTreeList*            treeList,
        uint                          itemIndex,
        AtkComponentTreeListItem*     item,
        AtkComponentListItemRenderer* renderer,
        bool                          isHighlighted,
        bool                          isDragging
    )
    {
        var hook = PopulateTreeItemHook;

        if (hook is null)
            return 0;

        var result = hook.Original(treeList, itemIndex, item, renderer, isHighlighted, isDragging);

        var groups = BindingGroups;
        if (groups.Length is 0 ||
            treeList is null   ||
            renderer is null   ||
            treeList->OwnerNode is null)
            return result;

        var addon = RaptureAtkUnitManager.Instance()->GetAddonByNode((AtkResNode*)treeList->OwnerNode);

        if (addon is null)
            return result;

        var bindings = FindBindings(addon, groups);

        if (bindings is null)
            return result;

        foreach (var binding in bindings)
            binding.HandleTreePopulate(addon, (AtkComponentTreeList*)treeList, (int)itemIndex, item, renderer, isDragging);

        return result;
    }

    private static INativeListBinding[]? FindBindings
    (
        AtkUnitBase*   addon,
        BindingGroup[] groups
    )
    {
        foreach (var group in groups)
        {
            if (NameEquals(addon, group.AddonName))
                return group.Bindings;
        }

        return null;
    }

    private static BindingGroup? FindGroup
    (
        BindingGroup[] groups,
        string         addonName
    )
    {
        foreach (var group in groups)
        {
            if (group.AddonName == addonName)
                return group;
        }

        return null;
    }

    private static bool NameEquals
    (
        AtkUnitBase* addon,
        string       addonName
    )
    {
        var name = addon->Name;

        for (var index = 0; index < addonName.Length; index++)
            if (index       >= name.Length ||
                name[index] != (byte)addonName[index])
                return false;

        return name.Length == addonName.Length ||
               name[addonName.Length] is 0;
    }

    private sealed class BindingGroup
    (
        string               addonName,
        INativeListBinding[] bindings
    )
    {
        public readonly string AddonName = addonName;

        public readonly INativeListBinding[] Bindings = bindings;
    }
}
