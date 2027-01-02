using System;
using System.Collections.Generic;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Inventory;
using TextCommandParam = Lumina.Excel.Sheets.TextCommandParam;

namespace StockMate.Automation;

internal readonly record struct LiveInventorySlot(
    InventoryType InventoryType,
    int Page,
    int Slot,
    int Quantity);

internal static unsafe partial class RetainerAddonHelper
{
    private static AgentInterface* GetSaddleBagAgent()
    {
        var module = AgentModule.Instance();
        return module == null ? null : module->GetAgentByInternalId(AgentId.InventoryBuddy);
    }

    public static bool IsSaddleBagAgentActive()
    {
        var agent = GetSaddleBagAgent();
        return agent != null && agent->IsAgentActive();
    }

    public static bool TryShowSaddleBag()
    {
        var agent = GetSaddleBagAgent();
        if (agent == null)
        {
            return false;
        }

        agent->Show();
        return true;
    }

    public static bool TryHideSaddleBag()
    {
        var agent = GetSaddleBagAgent();
        if (agent == null)
        {
            return false;
        }

        agent->Hide();
        return true;
    }

    public static bool AreSaddleBagContainersLoaded(bool includePremium)
    {
        CountEmptySlotsInScope(InventoryScope.SaddleBag, out var normalLoaded);
        if (!normalLoaded || !includePremium)
        {
            return normalLoaded;
        }

        CountEmptySlotsInScope(InventoryScope.PremiumSaddleBag, out var premiumLoaded);
        return premiumLoaded;
    }

    private static readonly (InventoryType Type, string Label)[] PlayerUniqueInventoryTypes =
    [
        (InventoryType.Inventory1, "玩家背包"),
        (InventoryType.Inventory2, "玩家背包"),
        (InventoryType.Inventory3, "玩家背包"),
        (InventoryType.Inventory4, "玩家背包"),
        (InventoryType.EquippedItems, "已装备"),
        (InventoryType.ArmoryMainHand, "兵装库"),
        (InventoryType.ArmoryOffHand, "兵装库"),
        (InventoryType.ArmoryHead, "兵装库"),
        (InventoryType.ArmoryBody, "兵装库"),
        (InventoryType.ArmoryHands, "兵装库"),
        (InventoryType.ArmoryWaist, "兵装库"),
        (InventoryType.ArmoryLegs, "兵装库"),
        (InventoryType.ArmoryFeets, "兵装库"),
        (InventoryType.ArmoryEar, "兵装库"),
        (InventoryType.ArmoryNeck, "兵装库"),
        (InventoryType.ArmoryWrist, "兵装库"),
        (InventoryType.ArmoryRings, "兵装库"),
        (InventoryType.ArmorySoulCrystal, "兵装库"),
        (InventoryType.SaddleBag1, "陆行鸟鞍囊"),
        (InventoryType.SaddleBag2, "陆行鸟鞍囊"),
        (InventoryType.PremiumSaddleBag1, "高级陆行鸟鞍囊"),
        (InventoryType.PremiumSaddleBag2, "高级陆行鸟鞍囊"),
    ];

    /// <summary>读取游戏原生雇员备注。</summary>
    public static string ReadRetainerComment(ulong retainerId) => InventoryScanService.ReadRetainerComment(retainerId);

    /// <summary>设置并核验游戏原生雇员备注。</summary>
    public static bool TrySetRetainerComment(ulong retainerId, string comment)
    {
        var module = RetainerCommentModule.Instance();
        if (module is null || retainerId == 0)
        {
            return false;
        }

        var text = comment ?? string.Empty;
        module->SetComment(retainerId, text);
        return string.Equals(ReadRetainerComment(retainerId), text, StringComparison.Ordinal);
    }

    public static InventoryType[] GetScopeInventoryTypes(InventoryScope scope) => scope switch
    {
        InventoryScope.PlayerBag =>
        [
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4,
        ],
        InventoryScope.SaddleBag =>
        [
            InventoryType.SaddleBag1,
            InventoryType.SaddleBag2,
        ],
        InventoryScope.PremiumSaddleBag =>
        [
            InventoryType.PremiumSaddleBag1,
            InventoryType.PremiumSaddleBag2,
        ],
        InventoryScope.Retainer =>
        [
            InventoryType.RetainerPage1,
            InventoryType.RetainerPage2,
            InventoryType.RetainerPage3,
            InventoryType.RetainerPage4,
            InventoryType.RetainerPage5,
            InventoryType.RetainerPage6,
            InventoryType.RetainerPage7,
        ],
        _ => [],
    };

    public static bool TryMapInventoryType(InventoryScope scope, int page, out InventoryType inventoryType)
    {
        switch (scope)
        {
            case InventoryScope.PlayerBag when page is >= 1 and <= 4:
                inventoryType = (InventoryType)((int)InventoryType.Inventory1 + (page - 1));
                return true;

            case InventoryScope.SaddleBag when page is >= 1 and <= 2:
                inventoryType = page == 1 ? InventoryType.SaddleBag1 : InventoryType.SaddleBag2;
                return true;

            case InventoryScope.PremiumSaddleBag when page is >= 1 and <= 2:
                inventoryType = page == 1 ? InventoryType.PremiumSaddleBag1 : InventoryType.PremiumSaddleBag2;
                return true;

            case InventoryScope.Retainer when page is >= 1 and <= 7:
                inventoryType = (InventoryType)((int)InventoryType.RetainerPage1 + (page - 1));
                return true;

            default:
                inventoryType = default;
                return false;
        }
    }

    /// <summary>
    /// 读取游戏内存里指定槽位的实时状态，用于执行前后的槽位核验。
    /// </summary>
    public static bool TryReadLiveSlot(
        InventoryType inventoryType,
        int slot,
        out uint baseItemId,
        out bool isHq,
        out int quantity,
        out bool isContainerLoaded)
    {
        return TryReadLiveSlotDetailed(
            inventoryType,
            slot,
            out baseItemId,
            out isHq,
            out quantity,
            out _,
            out isContainerLoaded);
    }

    /// <summary>
    /// 读取游戏内存里指定槽位的完整实时状态（含收藏品标志）。
    /// </summary>
    public static bool TryReadLiveSlotDetailed(
        InventoryType inventoryType,
        int slot,
        out uint baseItemId,
        out bool isHq,
        out int quantity,
        out bool isCollectable,
        out bool isContainerLoaded)
    {
        baseItemId = 0;
        isHq = false;
        quantity = 0;
        isCollectable = false;
        isContainerLoaded = false;

        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null || slot < 0)
        {
            return false;
        }

        var container = inventoryManager->GetInventoryContainer(inventoryType);
        if (container is null)
        {
            return false;
        }

        isContainerLoaded = container->IsLoaded;
        if (slot >= container->Size)
        {
            return false;
        }

        var item = inventoryManager->GetInventorySlot(inventoryType, slot);
        if (item is null || item->IsEmpty())
        {
            return true;
        }

        baseItemId = item->GetBaseItemId();
        isHq = item->IsHighQuality();
        quantity = item->Quantity;
        isCollectable = item->IsCollectable();
        return true;
    }

    /// <summary>读取指定范围内所有非空槽位，包含装备和收藏品。</summary>
    public static List<SwapItemSnapshot> ReadAllLiveNonEmptySlots(InventoryScope scope, Func<uint, ItemMetadata> resolveMetadata)
    {
        var result = new List<SwapItemSnapshot>();
        var manager = InventoryManager.Instance();
        if (manager is null)
        {
            return result;
        }

        var types = GetScopeInventoryTypes(scope);
        for (var pageIndex = 0; pageIndex < types.Length; pageIndex++)
        {
            var type = types[pageIndex];
            var container = manager->GetInventoryContainer(type);
            if (container is null)
            {
                continue;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = manager->GetInventorySlot(type, slot);
                if (item is null || item->IsEmpty() || item->Quantity <= 0)
                {
                    continue;
                }

                var baseItemId = item->GetBaseItemId();
                var meta = resolveMetadata(baseItemId);
                var name = string.IsNullOrEmpty(meta.Name) ? $"物品 #{baseItemId}" : meta.Name;
                result.Add(new SwapItemSnapshot((int)type, pageIndex + 1, slot, baseItemId, name,
                    item->IsHighQuality(), item->Quantity, meta.IsUnique));
            }
        }

        return result;
    }

    /// <summary>读取玩家当前持有的唯一物品及其首个可见位置。</summary>
    public static Dictionary<uint, string> ReadPlayerHeldUniqueItemLocations(Func<uint, ItemMetadata> resolveMetadata)
    {
        var result = new Dictionary<uint, string>();
        var manager = InventoryManager.Instance();
        if (manager is null)
        {
            return result;
        }

        foreach (var (type, label) in PlayerUniqueInventoryTypes)
        {
            var container = manager->GetInventoryContainer(type);
            if (container is null)
            {
                continue;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = manager->GetInventorySlot(type, slot);
                if (item is null || item->IsEmpty())
                {
                    continue;
                }

                var baseItemId = item->GetBaseItemId();
                if (resolveMetadata(baseItemId).IsUnique)
                {
                    result.TryAdd(baseItemId, label);
                }
            }
        }

        return result;
    }

    /// <summary>读取当前打开雇员在装备栏与市场出售栏中持有的唯一物品 ID 集合。</summary>
    public static HashSet<uint> ReadActiveRetainerExternalUniqueItemIds(Func<uint, ItemMetadata> resolveMetadata)
    {
        var result = new HashSet<uint>();
        var manager = InventoryManager.Instance();
        if (manager is null)
        {
            return result;
        }

        InventoryType[] externalTypes =
        [
            InventoryType.RetainerEquippedItems,
            InventoryType.RetainerMarket,
        ];
        foreach (var type in externalTypes)
        {
            var container = manager->GetInventoryContainer(type);
            if (container is null || !container->IsLoaded)
            {
                continue;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = manager->GetInventorySlot(type, slot);
                if (item is null || item->IsEmpty() || item->Quantity <= 0)
                {
                    continue;
                }

                var baseItemId = item->GetBaseItemId();
                if (resolveMetadata(baseItemId).IsUnique)
                {
                    result.Add(baseItemId);
                }
            }
        }

        return result;
    }

    /// <summary>检查指定范围每页是否已分配槽位，并返回可读容量。</summary>
    public static int GetAvailableSlotCount(InventoryScope scope)
    {
        var manager = InventoryManager.Instance();
        if (manager is null)
        {
            return 0;
        }

        var count = 0;
        foreach (var type in GetScopeInventoryTypes(scope))
        {
            var container = manager->GetInventoryContainer(type);
            if (container is null || container->Size <= 0)
            {
                return 0;
            }

            count += container->Size;
        }

        return count;
    }

    public static int CountEmptySlotsInScope(InventoryScope scope, out bool allLoaded)
    {
        allLoaded = false;
        var inventoryManager = InventoryManager.Instance();
        var types = GetScopeInventoryTypes(scope);
        if (inventoryManager is null || types.Length == 0)
        {
            return 0;
        }

        var loaded = true;
        var emptyCount = 0;
        for (var i = 0; i < types.Length; i++)
        {
            var container = inventoryManager->GetInventoryContainer(types[i]);
            if (container is null || container->Size <= 0)
            {
                loaded = false;
                continue;
            }

            if (!container->IsLoaded)
            {
                loaded = false;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = inventoryManager->GetInventorySlot(types[i], slot);
                if (item is null || item->IsEmpty())
                {
                    emptyCount++;
                }
            }
        }

        allLoaded = loaded;
        return emptyCount;
    }

    public static List<LiveInventorySlot> FindLiveItemSlots(InventoryScope scope, uint itemId, bool isHq)
    {
        var result = new List<LiveInventorySlot>();
        var inventoryManager = InventoryManager.Instance();
        var types = GetScopeInventoryTypes(scope);
        if (inventoryManager is null || types.Length == 0 || itemId == 0)
        {
            return result;
        }

        for (var pageIndex = 0; pageIndex < types.Length; pageIndex++)
        {
            var invType = types[pageIndex];
            var container = inventoryManager->GetInventoryContainer(invType);
            if (container is null || container->Size <= 0)
            {
                continue;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = inventoryManager->GetInventorySlot(invType, slot);
                if (item is null || item->IsEmpty() || item->IsCollectable())
                {
                    continue;
                }

                if (item->GetBaseItemId() == itemId
                    && item->IsHighQuality() == isHq
                    && item->Quantity > 0)
                {
                    result.Add(new LiveInventorySlot(invType, pageIndex + 1, slot, item->Quantity));
                }
            }
        }

        return result;
    }

    public static bool TryFindFirstEmptySlot(InventoryScope scope, out LiveInventorySlot emptySlot)
    {
        emptySlot = default;
        var inventoryManager = InventoryManager.Instance();
        var types = GetScopeInventoryTypes(scope);
        if (inventoryManager is null || types.Length == 0)
        {
            return false;
        }

        for (var pageIndex = 0; pageIndex < types.Length; pageIndex++)
        {
            var invType = types[pageIndex];
            var container = inventoryManager->GetInventoryContainer(invType);
            if (container is null || container->Size <= 0)
            {
                continue;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = inventoryManager->GetInventorySlot(invType, slot);
                if (item is null || item->IsEmpty())
                {
                    emptySlot = new LiveInventorySlot(invType, pageIndex + 1, slot, 0);
                    return true;
                }
            }
        }

        return false;
    }

    public static bool TryMoveLiveSlot(InventoryType srcContainer, int srcSlot, InventoryType dstContainer, int dstSlot)
        => TryMoveLiveSlot(srcContainer, srcSlot, dstContainer, dstSlot, out _);

    /// <summary>发起原生库存移动，并返回原生函数的结果码。</summary>
    public static bool TryMoveLiveSlot(InventoryType srcContainer, int srcSlot, InventoryType dstContainer, int dstSlot, out int returnCode)
    {
        returnCode = default;
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null
            || srcSlot < 0 || srcSlot > ushort.MaxValue
            || dstSlot < 0 || dstSlot > ushort.MaxValue)
        {
            return false;
        }

        if (srcContainer == dstContainer && srcSlot == dstSlot)
        {
            return false;
        }

        returnCode = inventoryManager->MoveItemSlot(srcContainer, (ushort)srcSlot, dstContainer, (ushort)dstSlot, true);
        return true;
    }

    /// <summary>检查是否仍有待处理的原生库存操作。</summary>
    public static bool HasPendingInventoryOperations()
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null)
        {
            return false;
        }

        foreach (ref readonly var operation in inventoryManager->PendingOperations)
        {
            if (!operation.IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>通过游戏命令按默认优先级整理已打开的雇员仓库。</summary>
    public static bool TryExecuteNativeRetainerSort(IGameGui gameGui, IDataManager dataManager, out string executedSummary)
    {
        executedSummary = string.Empty;
        return TryGetReadyRetainerInventoryAddon(gameGui, out _)
            && TryExecuteNativeStorageSort(dataManager, 261, "retainer", out executedSummary);
    }

    internal static bool TryExecuteNativeSaddleBagSort(
        IGameGui gameGui, IDataManager dataManager, bool premium, out string executedSummary)
    {
        executedSummary = string.Empty;
        if (!GetInventoryWindow(gameGui, true).CanHide || HasPendingInventoryOperations()
            || LocalInventoryRuntime.IsSaddleBagUnlocked() != true
            || (premium && !InventoryScanService.IsPremiumSaddleBagAvailable())
            || !AreSaddleBagContainersLoaded(premium)
            || !TryGetSaddleBagSorterProgress(premium, out var index, out _) || index != -1)
        {
            return false;
        }

        // 国服 TextCommand[210] 的 /itemsort 对象，分别为“陆行鸟鞍囊”和“陆行鸟鞍囊2”。
        return TryExecuteNativeStorageSort(dataManager, premium ? 469u : 467u,
            premium ? "rightsaddlebag" : "saddlebag", out executedSummary);
    }

    private static bool TryExecuteNativeStorageSort(
        IDataManager dataManager, uint storageRowId, string fallback, out string executedSummary)
    {
        executedSummary = string.Empty;
        var uiModule = UIModule.Instance();
        var shell = RaptureShellModule.Instance();
        if (uiModule is null || shell is null || shell->IsTextCommandUnavailable)
        {
            return false;
        }

        var parameters = dataManager.GetExcelSheet<TextCommandParam>();
        var storage = ResolveToken(storageRowId, fallback);
        var category = ResolveToken(263, "category");
        var lv = ResolveToken(265, "level");
        var ilv = ResolveToken(267, "itemlevel");
        var stack = ResolveToken(269, "stack");
        var id = ResolveToken(271, "id");
        var hq = ResolveToken(277, "hq");
        var asc = ResolveToken(281, "asc");
        var des = ResolveToken(283, "des");

        // 原生整理条件按优先级从低到高追加；不按页分隔，让物品从第一页开始紧凑排列。
        string[] commands =
        [
            $"/itemsort clear {storage}",
            $"/itemsort condition {storage} {stack} {des}",
            $"/itemsort condition {storage} {hq} {des}",
            $"/itemsort condition {storage} {id} {asc}",
            $"/itemsort condition {storage} {ilv} {des}",
            $"/itemsort condition {storage} {lv} {des}",
            $"/itemsort condition {storage} {category} {asc}",
            $"/itemsort execute {storage}",
        ];
        foreach (var line in commands)
        {
            var cmd = Utf8String.FromString(line);
            if (cmd is null)
            {
                executedSummary = $"无法分配命令：{line}";
                return false;
            }

            try
            {
                shell->ExecuteCommandInner(cmd, uiModule);
            }
            finally
            {
                cmd->Dtor(true);
            }
        }

        executedSummary = $"{commands[^1]} (cond={category}/{lv}/{ilv}/{id}/{hq}/{stack}, order={asc}/{des})";
        return true;

        string ResolveToken(uint rowId, string fallback)
        {
            var token = parameters is not null && parameters.TryGetRow(rowId, out var row)
                ? row.Param.ToString().Trim().ToLowerInvariant()
                : string.Empty;
            return token.Length == 0 ? fallback : token;
        }
    }

    public static bool IsActiveRetainerSorting()
        => TryGetActiveRetainerSorterProgress(out var sortFunctionIndex, out _) && sortFunctionIndex != -1;

    internal static bool TryGetSaddleBagSorterProgress(bool premium, out int sortFunctionIndex, out int percentComplete)
    {
        var module = ItemOrderModule.Instance();
        var sorter = module is null ? null : premium ? module->PremiumSaddleBagSorter : module->SaddleBagSorter;
        sortFunctionIndex = sorter is null ? -1 : sorter->SortFunctionIndex;
        percentComplete = sorter is null ? -1 : sorter->PercentComplete;
        return sorter is not null;
    }

    public static bool TryGetActiveRetainerSorterProgress(out int sortFunctionIndex, out int percentComplete)
    {
        var module = ItemOrderModule.Instance();
        var sorter = module is null ? null : module->GetActiveRetainerSorter();
        sortFunctionIndex = sorter is null ? -1 : sorter->SortFunctionIndex;
        percentComplete = sorter is null ? -1 : sorter->PercentComplete;
        return sorter is not null;
    }

    // 降质作用于整格。保留本次调用同步创建的弹窗编号，无法关联的窗口不自动确认。
    internal static bool TryLowerPlayerBagItemQuality(IGameGui gameGui, uint itemId, LiveSlotSpec slot, out uint dialogId)
    {
        dialogId = 0;
        if (!TryMapInventoryType(InventoryScope.PlayerBag, slot.Page, out var type) || (int)type != slot.ContainerKey
            || slot.Slot < 0 || slot.Quantity <= 0 || HasPendingInventoryOperations() || IsAddonVisible(gameGui, SelectYesnoAddon))
            return false;
        var manager = InventoryManager.Instance();
        var agent = AgentInventoryContext.Instance();
        if (manager is null || agent is null || agent->BlockingAddonId != 0) return false;
        var container = manager->GetInventoryContainer(type);
        if (container is null || !container->IsLoaded || container->Type != type || container->Items is null
            || slot.Slot >= container->Size) return false;
        var owner = GetVisiblePlayerInventoryAddonId(gameGui);
        var item = manager->GetInventorySlot(type, slot.Slot);
        if (item is null || item->IsEmpty() || item->GetBaseItemId() != itemId || item->Quantity != slot.Quantity
            || !item->IsHighQuality() || item->IsCollectable()) return false;

        agent->LowerItemQuality(item, type, slot.Slot, owner);
        if (agent->DialogType == 2 && agent->BlockedInventoryId == type && agent->BlockedInventorySlotId == slot.Slot)
            dialogId = agent->BlockingAddonId;
        return true;
    }

    internal static bool IsOwnedLowerQualityPrompt(AtkUnitBase* addon, uint dialogId, LiveSlotSpec slot)
    {
        var agent = AgentInventoryContext.Instance();
        return IsAddonReady(addon) && agent is not null && StackMergeGuard.MatchesPrompt(dialogId, slot,
            addon->Id, agent->BlockingAddonId, agent->DialogType, (int)agent->BlockedInventoryId,
            agent->BlockedInventorySlotId, ReadSelectYesnoPrompt(addon));
    }

    private static uint GetVisiblePlayerInventoryAddonId(IGameGui gameGui)
    {
        if (TryGetReadyAddon(gameGui, InventoryExpansionAddon, out var expansion))
        {
            return expansion->Id;
        }

        if (TryGetReadyAddon(gameGui, InventoryLargeAddon, out var large))
        {
            return large->Id;
        }

        if (TryGetReadyAddon(gameGui, InventoryAddon, out var normal))
        {
            return normal->Id;
        }

        return 0u;
    }
}
