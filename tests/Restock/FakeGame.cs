using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum BellPhase { Idle, Searching, Opening, Engaged, Stopped }
public sealed class BellInteractService(ICondition condition)
{
    public BellPhase Phase { get; set; }
    public string StatusMessage => "";
    public bool IsPending => this.Phase is BellPhase.Searching or BellPhase.Opening;
    public bool IsBellEngaged => condition[ConditionFlag.OccupiedSummoningBell]
        || RetainerAddonHelper.Visible.Overlaps(["list", "warehouse"]);
    public void Stop() => this.Phase = BellPhase.Idle;
    public bool TryStartAutoOpen(out string reason, bool overrideEnabled)
    {
        this.Phase = BellPhase.Searching;
        reason = "";
        return true;
    }
}

public sealed record RecipeWithdrawTask(string RetainerKey, string RetainerName, uint ItemId,
    string ItemName, uint StackSize, int QuantityNeeded, bool RequireHq = false);
internal record ActiveSlotMove<T, K>(T Item, string Description);
internal static class SlotTransferExecutor
{
    internal static List<(string Source, uint ItemId, bool Hq)> Transfers { get; } = [];
    internal static bool TryLaunch<T, K>(T item, K kind, uint id, bool hq, uint size, string label,
        InventoryScope src, string from, InventoryScope dst, string to, bool partialSrcOnly,
        int maxTransferQuantity, int emptySlotReserve, object? excludedDstSlots, object? excludedSrcSlots,
        out ActiveSlotMove<T, K>? move, out bool needMoreSpace)
    {
        Transfers.Add((from, id, hq));
        RetainerAddonHelper.Actions.Add("move");
        move = new(item, label);
        needMoreSpace = false;
        return true;
    }

    internal static bool TryVerifyActiveMove<T, K>(ActiveSlotMove<T, K> move, uint id, TimeSpan elapsed,
        bool waitForPending, out bool timedOut, out bool emptied, out int moved)
    {
        RetainerAddonHelper.Actions.Add("verify");
        timedOut = false;
        emptied = true;
        moved = 1;
        return true;
    }
}

internal record struct RetainerListUiEntry(int ListIndex, string Name, bool IsActive);

internal static unsafe class RetainerAddonHelper
{
    public const string RetainerListAddon = "list", SelectStringAddon = "menu", TalkAddon = "talk",
        ContextMenuAddon = "context", SelectYesnoAddon = "yesno", RetainerSellAddon = "sell";
    public static List<string> Actions { get; } = [];
    public static HashSet<string> Visible { get; } = [];
    public static List<RetainerListUiEntry> Entries { get; } = [];
    public static bool CallbackResult { get; set; }
    public static bool MainMenu { get; set; }
    public static ushort WarehouseId { get; set; } = 10;
    public static bool IsAddonVisible(IGameGui gui, string name) => Visible.Contains(name);
    public static ushort MenuId { get; set; } = 20;
    public static ushort TalkId { get; set; }
    public static string Speaker { get; set; } = "";
    public static string Body { get; set; } = "";
    public static Action? OnReadTalk { get; set; }
    public static ushort ListId { get; set; } = 30;
    public static bool TryGetReadyAddon(IGameGui gui, string name, out AtkUnitBase* addon)
    {
        fixed (AtkUnitBase* p = addonMemory)
            addon = p + (name == RetainerListAddon ? 1 : name == TalkAddon ? 3 : 2);
        addon->Id = name == RetainerListAddon ? ListId : name == TalkAddon ? TalkId : MenuId;
        return Visible.Contains(name);
    }

    // 分别模拟原生仓库、雇员列表和菜单的窗口编号。
    internal struct AtkUnitBase { public ushort Id; }
    private static readonly AtkUnitBase[] addonMemory = GC.AllocateArray<AtkUnitBase>(4, pinned: true);
    public static (string Speaker, string Body) ReadRetainerTalk(AtkUnitBase* talk)
    {
        var page = (Speaker, Body);
        OnReadTalk?.Invoke();
        return page;
    }
    public static bool TryGetReadyRetainerInventoryAddon(IGameGui gui, out AtkUnitBase* addon)
    {
        fixed (AtkUnitBase* p = addonMemory)
            addon = p;
        addon->Id = WarehouseId;
        return Visible.Contains("warehouse");
    }

    public static bool IsAnyRetainerInventoryOpen(IGameGui gui) => Visible.Contains("warehouse");
    public static List<RetainerListUiEntry> ReadRetainerListEntries(AtkUnitBase* list) => Entries;
    public static int FindManageItemsEntryIndex(AtkUnitBase* menu, out string text)
    {
        text = MainMenu ? "道具管理" : "派遣";
        return MainMenu ? 1 : -1;
    }
    public static int FindManageItemsEntryIndex(AtkUnitBase* menu) => FindManageItemsEntryIndex(menu, out _);
    private static bool Fire(string action)
    {
        Actions.Add(action);
        return CallbackResult;
    }
    public static bool SelectRetainerInList(AtkUnitBase* list, int index) => Fire($"select {index}");
    public static bool ClickTalk(AtkUnitBase* talk) => Fire("talk");
    public static bool SelectStringIndex(AtkUnitBase* menu, int index) => Fire("open");
    public static bool TryCloseAddon(IGameGui gui, string name) => Fire("close " + name);
    public static bool TryCloseRetainerInventory(IGameGui gui) => Fire("close warehouse");
    public static bool TryExitRetainerSelectString(AtkUnitBase* menu, bool useLastEntryFallback) => Fire("exit");
    public static bool Pending { get; set; }
    public static bool HasPendingInventoryOperations() => Pending;
    public static List<int> FindLiveItemSlots(InventoryScope scope, uint id, bool hq) => [1];
    public static int CountEmptySlotsInScope(InventoryScope scope, out bool ready)
    {
        ready = true;
        return 10;
    }
}
