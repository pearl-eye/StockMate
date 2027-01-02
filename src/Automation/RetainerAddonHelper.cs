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

namespace StockMate.Automation;

internal readonly record struct RetainerListUiEntry(int ListIndex, string Name, bool IsActive);

/// <summary>
/// 与雇员界面、陆行鸟鞍囊、右键菜单、确认弹窗及原生库存交互的底层 Addon 与内存工具。
/// 所有方法必须在游戏主线程（Framework 线程）调用。
/// </summary>
internal static unsafe partial class RetainerAddonHelper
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

    internal static (string Speaker, string Body) ReadRetainerTalk(AtkUnitBase* talk)
    {
        if (!IsAddonReady(talk) || talk->Id == 0 || talk->NumBlockingAddons != 0
            || talk->AtkValues == null || talk->AtkValuesCount < 2)
            return (string.Empty, string.Empty);

        return (ReadAtkString(talk->AtkValues[1]).Trim(), ReadAtkString(talk->AtkValues[0]).Trim());
    }

    /// <summary>
    /// 点击推进雇员对话窗（Talk）。
    /// </summary>
    public static bool ClickTalk(AtkUnitBase* talkAddon, IGameGui? gui = null, Func<bool>? mayContinue = null)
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

        var address = (nint)talkAddon;
        var id = talkAddon->Id;
        talkAddon->ReceiveEvent(AtkEventType.MouseDown, 0, evt, data);
        if (gui != null && (mayContinue?.Invoke() != true || !TryGetReadyAddon(gui, TalkAddon, out talkAddon)
            || (nint)talkAddon != address || talkAddon->Id != id || AtkStage.Instance() != stage)) return false;
        talkAddon->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        if (gui != null && (mayContinue?.Invoke() != true || !TryGetReadyAddon(gui, TalkAddon, out talkAddon)
            || (nint)talkAddon != address || talkAddon->Id != id || AtkStage.Instance() != stage)) return false;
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
    /// 退出雇员主菜单：默认发送 -1（等价按 ESC 告别），启用备用方式时点击菜单最后一项（退出）。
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
                if (text.Contains("出售", StringComparison.Ordinal)
                    || text.Contains("售卖", StringComparison.Ordinal)
                    || text.Contains("市场", StringComparison.Ordinal))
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
        }

        return -1;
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
        if (agent is null || slot < 0 || ownerAddonId == 0 || agent->IsAgentActive() || agent->BlockingAddonId != 0)
        {
            return false;
        }

        agent->OpenForItemSlot(inventoryType, slot, 0, ownerAddonId);
        return true;
    }

    /// <summary>
    /// 只接受本次同步打开且仍绑定原格的菜单。选择前重新取得窗口，不跨回调使用旧指针。
    /// </summary>
    internal static bool TrySelectNpcSellInContextMenu(IGameGui gui, DisposalWindow menu, DisposalCell item,
        uint owner, Func<uint, string> label, Func<bool> beforeSend)
    {
        if (!TryReadSaleEntry(gui, menu, item, owner, out var index, out var row, out var text)) return false;
        var nativeText = label(row).Trim();
        if (nativeText != text || !IsNpcSaleLabel(text)) return false;
        if (!TryReadSaleEntry(gui, menu, item, owner, out var current, out var currentRow, out var currentText)
            || (current, currentRow, currentText) != (index, row, text) || !beforeSend()) return false;
        if (!TryGetReadyAddon(gui, ContextMenuAddon, out var fresh) || (nint)fresh != menu.Address || fresh->Id != menu.Id)
            return false;
        var values = stackalloc AtkValue[3];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        values[1] = new AtkValue { Type = AtkValueType.Int, Int = index };
        values[2] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        return fresh->FireCallback(3, values, true);
    }

    private static bool IsNpcSaleLabel(string text) => text is "委托雇员出售" or "让雇员出售" or "委托雇员出售道具"
        or "让雇员出售道具" or "交给雇员出售" or "委托雇员卖给商店" or "委托雇员出售给商店";

    internal static bool ValidSaleMenu(IGameGui gui, DisposalWindow menu, DisposalCell item, uint owner) =>
        TryReadSaleEntry(gui, menu, item, owner, out _, out _, out _);

    private static bool TryReadSaleEntry(IGameGui gui, DisposalWindow menu, DisposalCell item, uint owner,
        out int index, out uint row, out string text)
    {
        index = -1;
        row = 0;
        text = string.Empty;
        if (!TryGetReadyAddon(gui, ContextMenuAddon, out var addon) || (nint)addon != menu.Address || addon->Id != menu.Id
            || addon->AtkValues is null || addon->AtkValuesCount <= 8 || owner == 0) return false;
        var agent = AgentInventoryContext.Instance();
        var retainer = AgentRetainer.Instance();
        if (agent is null || retainer is null || !agent->IsAgentActive() || agent->ContextCallbackInfos is null
            || agent->TargetInventoryId != item.Container || agent->TargetInventorySlotId != item.Slot
            || agent->OwnerAddonId != owner || agent->BlockingAddonId != 0) return false;
        // Agent 持有的地址只参与比较，重新从游戏取得当前格，不解引用旧地址。
        var manager = InventoryManager.Instance();
        if (manager is null || agent->TargetInventorySlot is null) return false;
        var page = manager->GetInventoryContainer(item.Container);
        if (page is not null && page->IsLoaded && page->Type == item.Container && page->Items is not null
            && item.Slot >= 0 && item.Slot < page->Size && manager->GetInventorySlot(item.Container, item.Slot) != agent->TargetInventorySlot)
            return false;
        var count = agent->ContextItemCount;
        var size = addon->AtkValues[0];
        if (count is <= 0 or > 32 || size.Type is not (AtkValueType.UInt or AtkValueType.Int)
            || (size.Type == AtkValueType.UInt ? (long)size.UInt : size.Int) != count || addon->AtkValuesCount < 8 + count) return false;
        var list = addon->GetComponentListById(2);
        if (list is null || list->GetItemCount() != count) return false;
        for (var i = 0; i < count; i++)
        {
            var title = ReadAtkString(addon->AtkValues[8 + i]).Trim();
            if (!IsNpcSaleLabel(title)) continue;
            var renderer = list->GetItemRenderer(i);
            if (index >= 0 || renderer is null || !renderer->IsEnabled || agent->IsContextItemDisabled(i)
                || (agent->ContextItemSubmenuMask & (1u << i)) != 0) return false;
            // API 15 的 InventoryContextEvent.HandleCallback 文档：仅 AgentRetainer 的参数 5 是商店售卖，2 是市场上架。
            const ulong npcSale = 5;
            var info = agent->ContextCallbackInfos[i];
            if (info.Handler != &retainer->InventoryContextEvent || info.CallbackParam != npcSale
                || !info.IsCustomItemContextMenu || info.LabelId == 0) return false;
            (index, row, text) = (i, info.LabelId, title);
        }
        return index >= 0;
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
    /// 严格判断当前 SelectYesno 弹窗是否为“降低品质”确认窗（绝不误点丢弃、退回雇员回购或其他无关弹窗）。
    /// </summary>
    public static bool IsLowerQualityYesnoPrompt(AtkUnitBase* selectYesnoAddon)
    {
        if (!IsAddonReady(selectYesnoAddon))
        {
            return false;
        }

        var prompt = ReadSelectYesnoPrompt(selectYesnoAddon);
        if (prompt.Contains("市场", StringComparison.Ordinal)
            || prompt.Contains("丢弃", StringComparison.Ordinal)
            || prompt.Contains("扔", StringComparison.Ordinal)
            || prompt.Contains("出售", StringComparison.Ordinal)
            || prompt.Contains("售卖", StringComparison.Ordinal)
            || prompt.Contains("回购", StringComparison.Ordinal)
            || prompt.Contains("分解", StringComparison.Ordinal))
        {
            return false;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent is not null
            && agent->DialogType == 2
            && agent->BlockingAddonId == selectYesnoAddon->Id
            && !string.IsNullOrWhiteSpace(prompt))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(prompt))
        {
            return false;
        }

        return prompt.Contains("降低品质", StringComparison.Ordinal)
            || (prompt.Contains("品质", StringComparison.Ordinal)
                && (prompt.Contains("降低", StringComparison.Ordinal) || prompt.Contains("普通", StringComparison.Ordinal)));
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
