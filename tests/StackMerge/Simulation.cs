using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

internal sealed record Cell(InventoryType InventoryType, int Slot, int Quantity, bool Hq, uint ItemId = 42)
{
    public ulong RetainerId { get; init; } = InventoryType >= RetainerPage1 ? 2ul : 0ul;
    public bool Visible => this.Scope != InventoryScope.Retainer || this.RetainerId == RetainerAddonHelper.Active;
    public InventoryScope Scope => this.InventoryType switch
    {
        >= RetainerPage1 => InventoryScope.Retainer,
        >= PremiumSaddleBag1 => InventoryScope.PremiumSaddleBag,
        >= SaddleBag1 => InventoryScope.SaddleBag,
        _ => InventoryScope.PlayerBag,
    };

    public int Page => this.InventoryType - First(this.Scope) + 1;
    public LiveSlotSpec Spec => new((int)this.InventoryType, this.Page, this.Slot, this.Quantity);
    public static InventoryType First(InventoryScope scope) => scope switch
    {
        InventoryScope.Retainer => RetainerPage1,
        InventoryScope.SaddleBag => SaddleBag1,
        InventoryScope.PremiumSaddleBag => PremiumSaddleBag1,
        InventoryScope.PlayerBag => Inventory1,
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };
}

internal sealed record Command(string Kind, Cell Source, Cell Destination, Cell? RequestedTarget = null);

// 同一 xUnit 测试类串行使用原生操作替身，每个用例重置模拟客户端。
internal static class RetainerAddonHelper
{
    public const string TalkAddon = "Talk", SelectYesnoAddon = "Yesno", RetainerListAddon = "List", SelectStringAddon = "String";
    public static List<Cell> Cells { get; set; } = [];
    public static List<Command> Commands { get; private set; } = [];
    public static Cell? Prompt { get; set; }
    public static bool BellOpen { get; set; }
    public static ulong Active { get; set; }
    public static List<ulong> Visits { get; private set; } = [];
    public static bool IntoNq { get; set; }
    public static int QuantityError { get; set; }
    public static bool ShowPrompt { get; set; }
    public static bool Owned { get; set; }
    public static uint DialogId { get; set; }
    public static nint PromptAddress { get; set; }
    public static bool SaddleOpen { get; set; }
    public static bool Pending { get; set; }
    public static bool ThrowOnRetainerRead { get; set; }
    public static bool Sorting { get; set; }
    public static bool IgnoreLower { get; set; }
    public static Action? DuringLower { get; set; }
    public static Action? BeforeConfirm { get; set; }
    public static Action? DuringMove { get; set; }
    public static bool RejectAction { get; set; }
    public static Cell? AutoStack { get; set; }
    public static InventoryScope? Unreadable { get; set; }
    public static Cell? Collectable { get; set; }

    public static void Reset(Cell[] cells)
    {
        Cells = [.. cells];
        Active = 0;
        QuantityError = 0;
        DialogId = 17;
        PromptAddress = 100;
        IntoNq = false;
        Commands = [];
        Visits = [];
        Prompt = AutoStack = Collectable = null;
        Unreadable = null;
        ThrowOnRetainerRead = false;
        BeforeConfirm = DuringLower = DuringMove = null;
        RejectAction = false;
        ShowPrompt = Owned = Pending = Sorting = IgnoreLower = false;
        BellOpen = cells.Any(c => c.Scope == InventoryScope.Retainer);
        SaddleOpen = !BellOpen && cells.Any(c => c.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag);
    }

    public static bool IsAddonVisible(object gui, string addon) => addon == SelectYesnoAddon
        ? Prompt != null : BellOpen && addon == RetainerListAddon;
    public static bool IsAnyRetainerInventoryOpen(object gui) => Active != 0;
    public static bool IsAnySaddleBagOpen(object gui) => SaddleOpen;
    public static bool IsSaddleBagAgentActive() => SaddleOpen;
    public static bool AreSaddleBagContainersLoaded(bool premium) => SaddleOpen;
    public static bool TryShowSaddleBag() => SaddleOpen = true;
    public static bool TryHideSaddleBag() => !(SaddleOpen = false);
    public static void TryCloseAddon(object gui, string addon) => BellOpen = false;
    public static bool HasPendingInventoryOperations() => Pending;
    public static bool IsActiveRetainerSorting() => Sorting;
    public static bool TryGetSaddleBagSorterProgress(bool premium, out int index, out int percent)
    {
        (index, percent) = Sorting ? (1, 50) : (-1, 100);
        return true;
    }

    public static bool TryGetReadyAddon(object gui, string addon, out nint result)
    {
        result = addon == SelectYesnoAddon ? PromptAddress : 1;
        return IsAddonVisible(gui, addon);
    }

    public static bool IsOwnedLowerQualityPrompt(nint addon, uint dialogId, LiveSlotSpec slot) =>
        addon == PromptAddress && Owned && dialogId == DialogId && Prompt?.Spec == slot;

    public static bool TryLowerPlayerBagItemQuality(object gui, uint itemId, LiveSlotSpec slot, out uint dialogId)
    {
        var source = Read((InventoryType)slot.ContainerKey, slot.Slot);
        Commands.Add(new("Lower", source, source with { Hq = false }));
        dialogId = ShowPrompt && Owned ? DialogId : 0;
        if (RejectAction && !ShowPrompt) return false;
        if (ShowPrompt) Prompt = source;
        else if (!IgnoreLower) Lower(source);
        DuringLower?.Invoke();
        return true;
    }

    private static void Lower(Cell source)
    {
        Cells.Remove(source);
        if (IntoNq)
        {
            var target = Cells.Single(c => c.Scope == InventoryScope.PlayerBag && !c.Hq && c.ItemId == source.ItemId);
            Cells[Cells.IndexOf(target)] = target with { Quantity = target.Quantity + source.Quantity };
        }
        else Cells.Add(source with { Hq = false });
    }

    public static bool ConfirmSelectYesno(nint addon, Func<bool>? lastCheck = null)
    {
        BeforeConfirm?.Invoke();
        if (lastCheck != null && !lastCheck()) return false;
        var source = Prompt!;
        Commands.Add(new("Confirm", source, source with { Hq = false }));
        if (RejectAction) return false;
        if (IgnoreLower) return true;
        Lower(source);
        Prompt = null;
        return true;
    }

    public static bool TryMapInventoryType(InventoryScope scope, int page, out InventoryType type)
    {
        type = Cell.First(scope) + (page - 1);
        return page > 0 && page <= InventoryValidityEvaluator.GetExpectedPageCount(scope);
    }

    public static List<Cell> FindLiveItemSlots(InventoryScope scope, uint id, bool isHq) =>
        Cells.Where(c => c.Visible && c.Scope == scope && c.ItemId == id && c.Hq == isHq && c != Collectable).ToList();

    private static IEnumerable<Cell> All(InventoryScope scope)
    {
        var capacity = scope == InventoryScope.Retainer ? 25 : 35;
        var data = Cells.Where(c => c.Visible && c.Scope == scope).ToDictionary(c => (c.Page, c.Slot));
        for (var page = 1; page <= InventoryValidityEvaluator.GetExpectedPageCount(scope); page++)
        for (var slot = 0; slot < capacity; slot++)
            yield return data.GetValueOrDefault((page, slot)) ?? new(Cell.First(scope) + (page - 1), slot, 0, false, 0);
    }

    public static bool TryReadCompleteScope(InventoryScope scope, out OrganizationSlot[] slots)
    {
        if (ThrowOnRetainerRead && scope == InventoryScope.Retainer) throw new InvalidOperationException("仓库读取失败");
        slots = scope == Unreadable ? [] : All(scope).Select(c => new OrganizationSlot(c.Spec, c.ItemId, c.Hq, c == Collectable)).ToArray();
        return scope != Unreadable;
    }

    public static int CountEmptySlotsInScope(InventoryScope scope, out bool loaded)
    {
        loaded = scope != Unreadable;
        return loaded ? All(scope).Count(c => c.Quantity == 0) : 0;
    }

    public static bool TryFindFirstEmptySlot(InventoryScope scope, out Cell empty)
    {
        empty = All(scope).FirstOrDefault(c => c.Quantity == 0)!;
        return empty != null;
    }

    private static Cell Read(InventoryType type, int slot) =>
        Cells.SingleOrDefault(c => c.Visible && c.InventoryType == type && c.Slot == slot) ?? new(type, slot, 0, false, 0);

    public static bool TryReadLiveSlotDetailed(InventoryType type, int slot, out uint id, out bool hq, out int qty,
        out bool collectable, out bool loaded)
    {
        var cell = Read(type, slot);
        (id, hq, qty, collectable, loaded) = (cell.ItemId, cell.Hq, cell.Quantity, cell == Collectable, cell.Scope != Unreadable);
        return true;
    }

    public static bool TryMoveLiveSlot(InventoryType from, int slot, InventoryType to, int dest) =>
        TryMoveLiveSlot(from, slot, to, dest, out _);

    public static bool TryMoveLiveSlot(InventoryType from, int slot, InventoryType to, int dest, out int code)
    {
        var source = Read(from, slot);
        var requested = Read(to, dest);
        // 服务端可能把物品叠入已有堆，而非客户端指定的空位。
        var target = AutoStack ?? requested;
        var quantity = Math.Min(source.Quantity, 999 - target.Quantity);
        var after = source with
        {
            InventoryType = target.InventoryType, Slot = target.Slot,
            RetainerId = target.Scope == InventoryScope.Retainer ? Active : 0,
            Quantity = quantity + target.Quantity + QuantityError,
        };
        Commands.Add(new("Move", source, after, requested));
        Cells.Remove(source);
        Cells.Remove(target);
        if (quantity < source.Quantity) Cells.Add(source with { Quantity = source.Quantity - quantity });
        Cells.Add(after);
        AutoStack = null;
        DuringMove?.Invoke();
        code = 0;
        return true;
    }
}
