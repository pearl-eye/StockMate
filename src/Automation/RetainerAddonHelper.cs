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

internal readonly record struct RetainerListUiEntry(int ListIndex, string Name, bool IsActive);

internal readonly record struct LiveInventorySlot(
    InventoryType InventoryType,
    int Page,
    int Slot,
    int Quantity);

/// <summary>
/// 与传唤铃雇员列表、对话窗、雇员主菜单交互的底层 Addon 工具。
/// 所有方法必须在游戏主线程（Framework 线程）调用。
/// </summary>
internal static unsafe class RetainerAddonHelper
{
    public const string RetainerListAddon = "RetainerList";
    public const string TalkAddon = "Talk";
    public const string SelectStringAddon = "SelectString";
    public const string SelectYesnoAddon = "SelectYesno";
    public const string ContextMenuAddon = "ContextMenu";
    public const string RetainerSellAddon = "RetainerSell";
    public const string InventoryRetainerAddon = "InventoryRetainer";
    public const string InventoryRetainerLargeAddon = "InventoryRetainerLarge";
    public const string InventoryAddon = "Inventory";
    public const string InventoryLargeAddon = "InventoryLarge";
    public const string InventoryExpansionAddon = "InventoryExpansion";
    public const string InventoryBuddyAddon = "InventoryBuddy";
    public const string InventoryBuddy2Addon = "InventoryBuddy2";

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
        (InventoryType.SaddleBag1, "陆行鸟包"),
        (InventoryType.SaddleBag2, "陆行鸟包"),
        (InventoryType.PremiumSaddleBag1, "高级陆行鸟包"),
        (InventoryType.PremiumSaddleBag2, "高级陆行鸟包"),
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

    public static bool TryGetReadyAddon(IGameGui gameGui, string name, out AtkUnitBase* addon)
    {
        addon = null;
        var ptr = gameGui.GetAddonByName(name, 1);
        if (ptr.IsNull)
        {
            return false;
        }

        var raw = (AtkUnitBase*)ptr.Address;
        if (raw is null || !IsAddonReady(raw))
        {
            return false;
        }

        addon = raw;
        return true;
    }

    public static bool IsAddonVisible(IGameGui gameGui, string name)
    {
        var ptr = gameGui.GetAddonByName(name, 1);
        return !ptr.IsNull && ptr.IsVisible;
    }

    public static bool IsAddonReady(AtkUnitBase* addon)
    {
        return addon is not null
            && addon->IsVisible
            && addon->UldManager.LoadedState == AtkLoadState.Loaded
            && addon->IsFullyLoaded();
    }

    /// <summary>
    /// 读取 RetainerList UI 中当前显示的雇员条目（起始 AtkValue 偏移 3，步长 10，最多 10 名）。
    /// </summary>
    public static List<RetainerListUiEntry> ReadRetainerListEntries(AtkUnitBase* retainerList)
    {
        var entries = new List<RetainerListUiEntry>();
        if (retainerList is null || retainerList->AtkValues is null || retainerList->AtkValuesCount == 0)
        {
            return entries;
        }

        const int baseOffset = 3;
        const int stride = 10;
        const int maxRetainers = 10;

        for (var i = 0; i < maxRetainers; i++)
        {
            var start = baseOffset + (i * stride);
            if (start + 8 >= retainerList->AtkValuesCount)
            {
                break;
            }

            var nameVal = retainerList->AtkValues[start];
            if (nameVal.Type == AtkValueType.Undefined || nameVal.Type == AtkValueType.Null)
            {
                break;
            }

            var name = ReadAtkString(nameVal);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var activeVal = retainerList->AtkValues[start + 8];
            var isActive = activeVal.Type == AtkValueType.Bool && activeVal.Byte != 0;
            entries.Add(new RetainerListUiEntry(i, name, isActive));
        }

        return entries;
    }

    /// <summary>
    /// 选中传唤铃雇员列表中的第 listIndex 行。
    /// </summary>
    public static bool SelectRetainerInList(AtkUnitBase* retainerList, int listIndex)
    {
        if (!IsAddonReady(retainerList) || listIndex < 0)
        {
            return false;
        }

        var values = stackalloc AtkValue[4];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = 2 };
        values[1] = new AtkValue { Type = AtkValueType.UInt, UInt = (uint)listIndex };
        values[2] = new AtkValue { Type = 0, Int = 0 };
        values[3] = new AtkValue { Type = 0, Int = 0 };
        return retainerList->FireCallback(4, values, true);
    }

    /// <summary>
    /// 点击推进雇员对话窗（Talk）。
    /// </summary>
    public static bool ClickTalk(AtkUnitBase* talkAddon)
    {
        if (!IsAddonReady(talkAddon))
        {
            return false;
        }

        var stage = AtkStage.Instance();
        if (stage is null)
        {
            return false;
        }

        var evt = stackalloc AtkEvent[1];
        evt[0] = new AtkEvent
        {
            Listener = (AtkEventListener*)talkAddon,
            Target = &stage->AtkEventTarget,
            State = new AtkEventState
            {
                StateFlags = (AtkEventStateFlags)132,
            },
        };

        var data = stackalloc AtkEventData[1];
        var bytes = (byte*)data;
        for (var i = 0; i < sizeof(AtkEventData); i++)
        {
            bytes[i] = 0;
        }

        talkAddon->ReceiveEvent(AtkEventType.MouseDown, 0, evt, data);
        talkAddon->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        talkAddon->ReceiveEvent(AtkEventType.MouseUp, 0, evt, data);
        return true;
    }

    public static bool SelectStringIndex(AtkUnitBase* selectStringAddon, int index)
    {
        if (!IsAddonReady(selectStringAddon))
        {
            return false;
        }

        var values = stackalloc AtkValue[1];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = index };
        return selectStringAddon->FireCallback(1, values, true);
    }

    /// <summary>
    /// 退出雇员主菜单：默认发送 -1（等价按 ESC 告别），兜底时点击菜单最后一项（退出）。
    /// </summary>
    public static bool TryExitRetainerSelectString(AtkUnitBase* selectStringAddon, bool useLastEntryFallback)
    {
        if (!IsAddonReady(selectStringAddon))
        {
            return false;
        }

        if (!useLastEntryFallback)
        {
            return SelectStringIndex(selectStringAddon, -1);
        }

        var typed = (AddonSelectString*)selectStringAddon;
        var count = typed->PopupMenu.PopupMenu.EntryCount;
        return count > 0
            ? SelectStringIndex(selectStringAddon, count - 1)
            : SelectStringIndex(selectStringAddon, -1);
    }

    /// <summary>
    /// 在雇员主菜单中查找“道具管理”（进入雇员 7 页仓库）选项索引。
    /// 严格排除含“出售”“市场”的条目（国服菜单中“出售（玩家所持物品）”含“物品”字样，不可误点）。
    /// </summary>
    public static int FindManageItemsEntryIndex(AtkUnitBase* selectStringAddon, out string matchedText)
    {
        matchedText = string.Empty;
        if (selectStringAddon is null)
        {
            return -1;
        }

        var typed = (AddonSelectString*)selectStringAddon;
        var count = typed->PopupMenu.PopupMenu.EntryCount;
        if (count <= 0)
        {
            return -1;
        }

        var names = typed->PopupMenu.PopupMenu.EntryNames;
        if (names is not null)
        {
            for (var i = 0; i < count; i++)
            {
                var ptr = names[i];
                if (!ptr.HasValue)
                {
                    continue;
                }

                var text = MemoryHelper.ReadSeStringNullTerminated((nint)ptr.Value).TextValue.Trim();
                if (text.Contains("出售", StringComparison.Ordinal) || text.Contains("市场", StringComparison.Ordinal))
                {
                    continue;
                }

                if (text.Contains("道具管理", StringComparison.Ordinal)
                    || text.Contains("管理道具", StringComparison.Ordinal)
                    || text.Contains("管理物品", StringComparison.Ordinal)
                    || text.Contains("仓库", StringComparison.Ordinal))
                {
                    matchedText = text;
                    return i;
                }
            }

            if (names[0].HasValue)
            {
                matchedText = MemoryHelper.ReadSeStringNullTerminated((nint)names[0].Value).TextValue.Trim();
            }
        }

        return 0;
    }

    public static int FindManageItemsEntryIndex(AtkUnitBase* selectStringAddon)
    {
        return FindManageItemsEntryIndex(selectStringAddon, out _);
    }

    public static bool IsAnyRetainerInventoryOpen(IGameGui gameGui)
    {
        return IsAddonVisible(gameGui, InventoryRetainerAddon)
            || IsAddonVisible(gameGui, InventoryRetainerLargeAddon);
    }

    public static bool TryGetReadyRetainerInventoryAddon(IGameGui gameGui, out AtkUnitBase* addon)
    {
        if (TryGetReadyAddon(gameGui, InventoryRetainerAddon, out addon))
        {
            return true;
        }

        return TryGetReadyAddon(gameGui, InventoryRetainerLargeAddon, out addon);
    }

    public static bool IsAnySaddleBagOpen(IGameGui gameGui)
    {
        return IsAddonVisible(gameGui, InventoryBuddyAddon)
            || IsAddonVisible(gameGui, InventoryBuddy2Addon);
    }

    public static bool TryCloseRetainerInventory(IGameGui gameGui)
    {
        var closed = false;
        if (TryGetReadyAddon(gameGui, InventoryRetainerAddon, out var standard))
        {
            closed |= standard->Close(true);
        }

        if (TryGetReadyAddon(gameGui, InventoryRetainerLargeAddon, out var large))
        {
            closed |= large->Close(true);
        }

        return closed;
    }

    public static bool TryCloseAddon(IGameGui gameGui, string addonName)
    {
        if (TryGetReadyAddon(gameGui, addonName, out var addon))
        {
            return addon->Close(true);
        }

        var ptr = gameGui.GetAddonByName(addonName, 1);
        if (!ptr.IsNull && ptr.IsVisible)
        {
            var raw = (AtkUnitBase*)ptr.Address;
            if (raw is not null)
            {
                return raw->Close(true);
            }
        }

        return false;
    }

    /// <summary>
    /// 通过 AgentInventoryContext 为指定容器与槽位打开游戏原生右键菜单（ContextMenu）。
    /// </summary>
    public static bool TryOpenItemContextMenu(InventoryType inventoryType, int slot, uint ownerAddonId)
    {
        var agent = AgentInventoryContext.Instance();
        if (agent is null || slot < 0)
        {
            return false;
        }

        agent->OpenForItemSlot(inventoryType, slot, 0, ownerAddonId);
        return true;
    }

    /// <summary>
    /// 在 ContextMenu 中定位并点击“委托雇员出售 / 让雇员出售”（卖店换金币）条目。
    /// 严格排除任何含“市场”字样的菜单项，且只匹配原生可用条目。
    /// </summary>
    public static bool TrySelectNpcSellInContextMenu(
        AtkUnitBase* contextMenuAddon,
        out string matchedText,
        out string diagnostic)
    {
        matchedText = string.Empty;
        diagnostic = string.Empty;

        if (!IsAddonReady(contextMenuAddon) || contextMenuAddon->AtkValues is null || contextMenuAddon->AtkValuesCount <= 8)
        {
            diagnostic = "右键菜单尚未就绪。";
            return false;
        }

        var countVal = contextMenuAddon->AtkValues[0];
        var entryCount = countVal.Type switch
        {
            AtkValueType.UInt => (int)countVal.UInt,
            AtkValueType.Int => countVal.Int,
            _ => 0,
        };
        if (entryCount <= 0)
        {
            diagnostic = "右键菜单没有任何条目。";
            return false;
        }

        const int textOffset = 8;
        var agent = AgentInventoryContext.Instance();
        var nativeLimit = agent is not null && agent->ContextItemCount > 0
            ? Math.Min(entryCount, agent->ContextItemCount)
            : entryCount;

        var listComponent = contextMenuAddon->GetComponentListById(2);
        var listItemCount = listComponent is not null ? listComponent->GetItemCount() : 0;

        var preferredIndex = -1;
        var preferredText = string.Empty;
        var fallbackIndex = -1;
        var fallbackText = string.Empty;
        var seenEntries = new List<string>();

        for (var i = 0; i < nativeLimit; i++)
        {
            var valueIndex = textOffset + i;
            if (valueIndex >= contextMenuAddon->AtkValuesCount)
            {
                break;
            }

            var text = ReadAtkString(contextMenuAddon->AtkValues[valueIndex]).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var disabledByAgent = agent is not null && agent->IsContextItemDisabled(i);
            var disabledByRenderer = false;
            if (listComponent is not null && i < listItemCount)
            {
                var renderer = listComponent->GetItemRenderer(i);
                if (renderer is not null && !renderer->IsEnabled)
                {
                    disabledByRenderer = true;
                }
            }

            var disabled = disabledByAgent || disabledByRenderer;
            seenEntries.Add(disabled ? $"{i}:{text}(禁用)" : $"{i}:{text}");
            if (disabled)
            {
                continue;
            }

            // 严格排除市场板上架条目（例如“到市场出售”“在市场上出售”）。
            if (text.Contains("市场", StringComparison.Ordinal))
            {
                continue;
            }

            if ((text.Contains("雇员", StringComparison.Ordinal) || text.Contains("商店", StringComparison.Ordinal))
                && text.Contains("出售", StringComparison.Ordinal))
            {
                preferredIndex = i;
                preferredText = text;
                break;
            }

            if ((string.Equals(text, "出售", StringComparison.Ordinal)
                    || string.Equals(text, "出售道具", StringComparison.Ordinal))
                && fallbackIndex < 0)
            {
                fallbackIndex = i;
                fallbackText = text;
            }
        }

        var chosenIndex = preferredIndex >= 0 ? preferredIndex : fallbackIndex;
        var chosenText = preferredIndex >= 0 ? preferredText : fallbackText;
        if (chosenIndex < 0)
        {
            var joined = seenEntries.Count > 0 ? string.Join("、", seenEntries) : "空";
            diagnostic = $"右键菜单中未找到可用的商店出售项（当前菜单：{joined}）。";
            return false;
        }

        var values = stackalloc AtkValue[3];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        values[1] = new AtkValue { Type = AtkValueType.Int, Int = chosenIndex };
        values[2] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        if (!contextMenuAddon->FireCallback(3, values, true))
        {
            diagnostic = $"触发右键菜单条目“{chosenText}”失败。";
            return false;
        }

        matchedText = chosenText;
        return true;
    }

    public static string ReadSelectYesnoPrompt(AtkUnitBase* selectYesnoAddon)
    {
        if (selectYesnoAddon is null)
        {
            return string.Empty;
        }

        if (selectYesnoAddon->AtkValues is not null && selectYesnoAddon->AtkValuesCount > 0)
        {
            var text = ReadAtkString(selectYesnoAddon->AtkValues[0]);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        var typed = (AddonSelectYesno*)selectYesnoAddon;
        if (typed->PromptText is not null && typed->PromptText->NodeText.StringPtr.HasValue)
        {
            return MemoryHelper.ReadSeStringNullTerminated((nint)typed->PromptText->NodeText.StringPtr.Value).TextValue;
        }

        return string.Empty;
    }

    /// <summary>
    /// 确认 SelectYesno 弹窗（先勾上可能出现的确认复选框，再触发 0=确定）。
    /// </summary>
    public static bool ConfirmSelectYesno(AtkUnitBase* selectYesnoAddon)
    {
        if (!IsAddonReady(selectYesnoAddon))
        {
            return false;
        }

        var typed = (AddonSelectYesno*)selectYesnoAddon;
        if (typed->ConfirmCheckBox is not null
            && typed->ConfirmCheckBox->AtkResNode is not null
            && typed->ConfirmCheckBox->AtkResNode->IsVisible()
            && !typed->ConfirmCheckBox->IsChecked)
        {
            typed->ConfirmCheckBox->SetChecked(true);
        }

        var values = stackalloc AtkValue[1];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        return selectYesnoAddon->FireCallback(1, values, true);
    }

    public static bool IsShopTransactionPending()
    {
        var agentRetainer = AgentRetainer.Instance();
        return agentRetainer is not null
            && agentRetainer->ShopEventHandler is not null
            && (agentRetainer->ShopEventHandler->WaitingForTransactionToFinish
                || agentRetainer->ShopEventHandler->StartingSell);
    }

    /// <summary>
    /// 读取游戏内存里当前槽位的实时状态，用于执行前核验及执行后确认槽位已清空。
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
    /// 读取游戏内存里当前槽位的完整实时状态（含是否收藏品标志），用于安全合并移动前后的严格核验。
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
        if (!TryGetReadyRetainerInventoryAddon(gameGui, out _))
        {
            return false;
        }

        var uiModule = UIModule.Instance();
        var shell = RaptureShellModule.Instance();
        if (uiModule is null || shell is null || shell->IsTextCommandUnavailable)
        {
            return false;
        }

        var parameters = dataManager.GetExcelSheet<TextCommandParam>();
        var retainer = ResolveToken(261, "retainer");
        var category = ResolveToken(263, "category");
        var lv = ResolveToken(265, "lv");
        var ilv = ResolveToken(267, "ilv");
        var stack = ResolveToken(269, "stack");
        var id = ResolveToken(271, "id");
        var hq = ResolveToken(277, "hq");
        var asc = ResolveToken(281, "asc");
        var des = ResolveToken(283, "des");

        // 原生整理条件按优先级从低到高追加；不按页分隔，让物品从第一页开始紧凑排列。
        string[] commands =
        [
            $"/itemsort clear {retainer}",
            $"/itemsort condition {retainer} {stack} {des}",
            $"/itemsort condition {retainer} {hq} {des}",
            $"/itemsort condition {retainer} {id} {asc}",
            $"/itemsort condition {retainer} {ilv} {des}",
            $"/itemsort condition {retainer} {lv} {des}",
            $"/itemsort condition {retainer} {category} {asc}",
            $"/itemsort execute {retainer}",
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

    public static bool TryGetActiveRetainerSorterProgress(out int sortFunctionIndex, out int percentComplete)
    {
        var module = ItemOrderModule.Instance();
        var sorter = module is null ? null : module->GetActiveRetainerSorter();
        sortFunctionIndex = sorter is null ? -1 : sorter->SortFunctionIndex;
        percentComplete = sorter is null ? -1 : sorter->PercentComplete;
        return sorter is not null;
    }

    public static bool TryDiscardLiveSlot(InventoryType inventoryType, int slot)
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null || slot < 0 || slot > ushort.MaxValue)
        {
            return false;
        }

        _ = inventoryManager->DiscardItem(inventoryType, (ushort)slot);
        return true;
    }

    /// <summary>
    /// 调用游戏原生 AgentInventoryContext.LowerItemQuality 将玩家背包（Inventory1..4）中的指定 HQ 槽位降低为 NQ。
    /// 游戏仅允许对玩家背包内的非收藏品 HQ 槽位降质；若玩家开启了降质确认弹窗，后续由 IsLowerQualityYesnoPrompt 识别并确认。
    /// </summary>
    public static bool TryLowerPlayerBagItemQuality(IGameGui gameGui, InventoryType inventoryType, int slot)
    {
        if (inventoryType is not (InventoryType.Inventory1
            or InventoryType.Inventory2
            or InventoryType.Inventory3
            or InventoryType.Inventory4))
        {
            return false;
        }

        var inventoryManager = InventoryManager.Instance();
        var agent = AgentInventoryContext.Instance();
        if (inventoryManager is null || agent is null || slot < 0)
        {
            return false;
        }

        var container = inventoryManager->GetInventoryContainer(inventoryType);
        if (container is null || slot >= container->Size)
        {
            return false;
        }

        var item = inventoryManager->GetInventorySlot(inventoryType, slot);
        if (item is null || item->IsEmpty() || item->Quantity <= 0 || !item->IsHighQuality() || item->IsCollectable())
        {
            return false;
        }

        var ownerAddonId = GetVisiblePlayerInventoryAddonId(gameGui);
        agent->LowerItemQuality(item, inventoryType, slot, ownerAddonId);
        return true;
    }

    /// <summary>
    /// 严格判断当前 SelectYesno 弹窗是否为“降低品质”确认窗（绝不误点丢弃、退回雇员回购或其他无关弹窗）。
    /// </summary>
    public static bool IsLowerQualityYesnoPrompt(AtkUnitBase* selectYesnoAddon)
    {
        if (!IsAddonReady(selectYesnoAddon))
        {
            return false;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent is not null && agent->DialogType == 2)
        {
            return true;
        }

        var prompt = ReadSelectYesnoPrompt(selectYesnoAddon);
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return false;
        }

        return prompt.Contains("降低品质", StringComparison.Ordinal)
            || (prompt.Contains("品质", StringComparison.Ordinal)
                && (prompt.Contains("降低", StringComparison.Ordinal) || prompt.Contains("普通", StringComparison.Ordinal)));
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

    private static string ReadAtkString(AtkValue value)
    {
        var isStringType = value.Type is AtkValueType.String
            or AtkValueType.ManagedString
            or AtkValueType.ConstString
            or AtkValueType.WideString;
        if (!isStringType || !value.String.HasValue)
        {
            return string.Empty;
        }

        return MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue;
    }
}
