using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Inventory;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

internal sealed record Cell(InventoryType Type, int Slot, uint Id = 42, int Quantity = 4, bool Hq = false,
    bool Collectable = false, ulong Owner = 0, string Name = "材料")
{
    public InventoryScope Scope => this.Type switch
    {
        >= InventoryType.RetainerPage1 => InventoryScope.Retainer,
        >= InventoryType.PremiumSaddleBag1 => InventoryScope.PremiumSaddleBag,
        >= InventoryType.SaddleBag1 => InventoryScope.SaddleBag,
        _ => InventoryScope.PlayerBag,
    };
    public int Page => this.Type - Game.First(this.Scope) + 1;
    public BatchDisposalSlotRequest Request => new(this.Scope, this.Owner == 0 ? null : InventoryKeys.AnonymizeId(this.Owner),
        this.Owner == 0 ? "" : this.Owner == 2 ? "甲" : "乙", this.Page, this.Slot, this.Id, this.Name,
        this.Hq, this.Quantity, 5, false, this.Collectable);
}

internal sealed record Command(string Kind, Cell Target, long Task = 1, int Sequence = 1, int Window = 0, int Instance = 0, int Generation = 0);

// 仿真只负责内存、窗口、原生调用及其外部结果。确认、导航、右键菜单选择均编译生产源码。
internal static unsafe partial class Game
{
    private static readonly List<object> Pins = [];
    private static T* Pin<T>(int count = 1) where T : unmanaged
    {
        var buffer = GC.AllocateArray<T>(count, pinned: true);
        Pins.Add(buffer);
        fixed (T* p = buffer) return p;
    }

    public static readonly AgentInventoryContext.ContextCallbackInfo* Info = Pin<AgentInventoryContext.ContextCallbackInfo>(32);
    public static readonly Dalamud.Plugin.Services.IGameInventory Events = new();
    public static Func<uint, string> Resolve = _ => "委托雇员出售";
    public static Action<string, bool>? WindowChanged;
    public static bool Sorting, ThrowRead;
    public static uint Gil;
    public static uint RetainerGil;
    public static GameInventoryItem Item(Cell c) => new(c.Type, (uint)c.Slot, c.Id, c.Quantity, c.Hq, c.Collectable);
    public static void Remove(Cell c, bool paid = false)
    {
        if (!Cells.Remove(c)) throw new InvalidOperationException("测试格位不存在");
        Events.Notify(new InventoryItemRemovedArgs(Item(c)));
        if (paid) RetainerGil += (uint)c.Quantity * 5;
    }
    public static readonly AgentInventoryContext* Agent = Pin<AgentInventoryContext>();
    public static readonly AgentRetainer* Retainer = Pin<AgentRetainer>();
    public static readonly Renderer* Renderer = Pin<Renderer>();
    public static readonly MenuList* List = Pin<MenuList>();
    private static readonly CheckBox* Box = Pin<CheckBox>();
    private static readonly AtkResNode* Node = Pin<AtkResNode>();
    private static readonly AddonSelectYesno* Dialogs = Pin<AddonSelectYesno>(2);
    private static readonly AtkUnitBase* Windows = Pin<AtkUnitBase>(9);
    private static readonly AtkValue* Values = Pin<AtkValue>(64);
    private static readonly Shop* Store = Pin<Shop>();
    public static readonly Dictionary<nint, string> Text = [];
    public static readonly List<Command> Commands = [];
    public static readonly List<string> Messages = [];
    public static readonly List<string> Navigation = [];
    public static readonly List<Cell> Cells = [];
    public static ulong Active;
    public static int Instance, Generation;
    public static Func<(long Task, int Sequence, bool Issued, uint Owner)> Observe = null!;
    public static Action<AtkEventType>? OnTalk;
    public static bool IgnoreClose;
    public static Action? OnClose;
    public static AtkUnitBase* LargeWarehouse => Windows;
    private static readonly AddonSelectString* MainMenu = Pin<AddonSelectString>();
    private static readonly nint?* MainName = (nint?*)Pin<byte>(8 * sizeof(nint?));
    private static readonly AtkUnitBase* OtherTalk = Pin<AtkUnitBase>();
    public static bool AnotherTalk, MenuIgnored, ClosePending;
    public static Action? OnSelect;
    public static void Choices(params string?[] labels)
    {
        if (labels.Length > 8) throw new ArgumentOutOfRangeException(nameof(labels));
        for (var i = 0; i < labels.Length; i++)
        {
            MainName[i] = labels[i] == null ? null : 7 + i;
            Text[7 + i] = labels[i] ?? "";
        }
        MainMenu->PopupMenu.PopupMenu = new() { EntryCount = labels.Length, EntryNames = MainName, Owner = Select, List = List };
    }
    public static void WrongMenuOwner() => MainMenu->PopupMenu.PopupMenu.Owner = Bell;
    public static int ListSize => Select->IsVisible ? MainMenu->PopupMenu.PopupMenu.EntryCount : 1;
    public static readonly AtkStage* Stage = Pin<AtkStage>();
    public static AtkUnitBase* Talk => AnotherTalk ? OtherTalk : Windows + 8;
    public static void Receive(AtkEventType type)
    {
        Navigation.Add(type.ToString());
        OnTalk?.Invoke(type);
    }
    private static void Record(string kind, Cell cell, uint owner, int window = 0, int instance = 0, int generation = 0)
    {
        var request = Observe();
        if (request.Issued != (kind != "Menu") || request.Owner != owner) kind = "Invalid:" + kind;
        Commands.Add(new(kind, cell, request.Task, request.Sequence, window, instance, generation));
    }
    public static bool ContextActive, Disabled, Pending, Reject, KeepDialog, Unreadable;
    public static bool SellPending { get => Store->WaitingForTransactionToFinish; set => Store->WaitingForTransactionToFinish = value; }
    public static Action? OnRequest, OnChecked, OnYes, OnMenu, OnExit;
    public static Cell? PromptTarget;
    public static Cell? MenuTarget;
    public static AtkUnitBase* Warehouse => Windows + 1;
    public static AtkUnitBase* Saddle => Windows + 2;
    public static AtkUnitBase* Context => Windows + 3;
    public static AtkUnitBase* Market => Windows + 4;
    public static AtkUnitBase* Bell => Windows + 5;
    public static AtkUnitBase* Bag => Windows + 6;
    public static AtkUnitBase* Select => &MainMenu->Base;
    public static AtkUnitBase* Prompt => &Dialogs[Instance - 1].Base;
    public static string MenuText { get => Text[3]; set => Text[3] = value; }
    public static InventoryType First(InventoryScope s) => s switch
    {
        InventoryScope.PlayerBag => InventoryType.Inventory1,
        InventoryScope.SaddleBag => InventoryType.SaddleBag1,
        InventoryScope.PremiumSaddleBag => InventoryType.PremiumSaddleBag1,
        _ => InventoryType.RetainerPage1,
    };
    public static void Reset()
    {
        Cells.Clear(); Commands.Clear(); Navigation.Clear(); Messages.Clear(); Text.Clear();
        Pending = Unreadable = Disabled = Reject = ContextActive = KeepDialog = SellPending = false;
        OnRequest = OnChecked = OnYes = OnMenu = OnExit = null;
        PromptTarget = MenuTarget = null;
        Instance = 1;
        Generation = 0;
        OnClose = null;
        OnTalk = null;
        IgnoreClose = false;
        Hidden = Activating = Duplicate = RejectOpen = Locked = false;
        OnOpen = null;
        MissingPage = null;
        *MainMenu = default;
        Select->Id = 17;
        Select->Index = 7;
        Choices("道具管理");
        AnotherTalk = MenuIgnored = ClosePending = false;
        OnSelect = null;
        *OtherTalk = new() { Id = 18, Index = 8, IsVisible = true };
        Active = 0;
        *Box = default; Box->AtkResNode = Node;
        *Agent = default; *Store = default; Retainer->ShopEventHandler = Store;
        Agent->ContextCallbackInfos = Info;
        *Info = new() { Handler = &Retainer->InventoryContextEvent, LabelId = 17, CallbackParam = 5, IsCustomItemContextMenu = true };
        Gil = 100; RetainerGil = 300; Sorting = ThrowRead = false;
        MissingSlot = WrongPage = Symbolic = MissingBuffer = WrongSize = false;
        Resolve = _ => "委托雇员出售";
        WindowChanged = null;
        for (var i = 0; i < 9; i++) Windows[i] = new() { Id = (ushort)(10 + i), Index = i };
        Dialogs[0] = Dialogs[1] = default;
        Context->AtkValues = Values;
        Context->AtkValuesCount = 9;
        Values[0] = new() { Type = AtkValueType.UInt, UInt = 1 };
        Values[8] = new() { Type = AtkValueType.String, String = 3 };
        Bell->AtkValues = Values + 12;
        Bell->AtkValuesCount = 23;
        for (var i = 0; i < 2; i++)
        {
            Text[4 + i] = i == 0 ? "甲" : "乙";
            Bell->AtkValues[3 + 10 * i] = new() { Type = AtkValueType.String, String = 4 + i };
            Bell->AtkValues[11 + 10 * i] = new() { Type = AtkValueType.Bool, Byte = 1 };
        }
        MenuText = "委托雇员出售";
    }

    public static void Load(params Cell[] cells)
    {
        Cells.AddRange(cells);
        var scope = cells[0].Scope;
        if (scope == InventoryScope.Retainer) { Active = cells[0].Owner; Warehouse->IsVisible = true; }
        else if (scope == InventoryScope.PlayerBag) Bag->IsVisible = true;
        else Saddle->IsVisible = true;
    }

    public static nint Address(string name, int index)
    {
        if (index == 2 && name == SelectYesnoAddon) return (nint)(&Dialogs[2 - Instance].Base);
        if (index != 1) return 0;
        var address = name switch
        {
            InventoryRetainerAddon => Warehouse, InventoryRetainerLargeAddon => LargeWarehouse,
            InventoryBuddyAddon => Saddle, ContextMenuAddon => Context,
            RetainerSellAddon => Market, RetainerListAddon => Bell, InventoryAddon => Bag, SelectStringAddon => Select,
            SelectYesnoAddon => Prompt, TalkAddon => Talk, _ => null,
        };
        return (nint)address;
    }

    public static Cell? Read(InventoryType type, int slot) => Cells.SingleOrDefault(c => c.Type == type && c.Slot == slot
        && (c.Owner == 0 || c.Owner == Active));

    public static void Show(Cell target, string text = "确定要丢弃材料吗？", int instance = 1, ushort id = 27, bool box = true)
    {
        Prompt->IsVisible = false;
        WindowChanged?.Invoke(SelectYesnoAddon, false);
        PromptTarget = target;
        Instance = instance;
        Generation++;
        *Prompt = new() { Index = 10 + instance, Id = id, AtkValues = Values + 36, AtkValuesCount = 1, IsVisible = true };
        Text[1] = text;
        Prompt->AtkValues[0] = new() { Type = AtkValueType.String, String = 1 };
        Dialogs[instance - 1].ConfirmCheckBox = box ? Box : null;
        Box->IsChecked = false;
    }
    public static void Check()
    {
        Record("Check", PromptTarget!, Observe().Owner, Prompt->Id, Instance, Generation);
        OnChecked?.Invoke();
    }
    public static bool Fire(int index, int count, AtkValue* values)
    {
        if (index == 5)
        {
            Active = 2 + values[1].UInt;
            Navigation.Add("选择" + Active);
            Bell->IsVisible = false; Warehouse->IsVisible = true;
            OnSelect?.Invoke();
            return true;
        }
        if (index == 7)
        {
            if (count == 1 && values[0].Type == AtkValueType.Int && values[0].Int >= 0)
            {
                Navigation.Add($"菜单{Active}:{values[0].Int}");
                if (MenuIgnored) return false;
                Select->IsVisible = false;
                Warehouse->IsVisible = true;
                return true;
            }
            Navigation.Add(count == 1 && values[0].Int == -1 ? "返回" : "其他菜单指令");
            Select->IsVisible = false;
            OnExit?.Invoke();
            Active = 0; Bell->IsVisible = true;
            return true;
        }
        if (index == 3)
        {
            var target = Read(Agent->TargetInventoryId, Agent->TargetInventorySlotId)
                ?? new Cell(Agent->TargetInventoryId, Agent->TargetInventorySlotId, 0, 0, Owner: Active);
            var valid = count == 3 && values[0].Type == AtkValueType.Int && values[0].Int == 0
                && values[1].Type == AtkValueType.Int && values[1].Int == 0 && values[2].Type == AtkValueType.Int && values[2].Int == 0;
            Record(!valid ? "UnexpectedMenu" : Info->CallbackParam == 5 ? "Sell" : "OtherTrade", target, Agent->OwnerAddonId);
            ContextActive = Context->IsVisible = false;
            OnRequest?.Invoke();
            return !Reject;
        }
        if (index is 11 or 12 && (count != 1 || values[0].Int != 0))
        {
            Record("CancelOrUnknown", PromptTarget!, Observe().Owner, Prompt->Id, index - 10, Generation);
            return false;
        }
        if (index is not (11 or 12)) throw new InvalidOperationException("意外回调");
        Record("Yes", PromptTarget!, Observe().Owner, Prompt->Id, index - 10, Generation);
        OnYes?.Invoke();
        if (!KeepDialog && !Reject) Prompt->IsVisible = false;
        return !Reject;
    }
    public static bool Close(int index)
    {
        Navigation.Add("关闭" + index);
        if (index is 11 or 12 || IgnoreClose) return false;
        if (ClosePending) return true;
        Windows[index].IsVisible = false;
        if (index is 0 or 1) Select->IsVisible = true;
        OnClose?.Invoke();
        return true;
    }
    public static void Open(InventoryType type, int slot, uint owner)
    {
        WindowChanged?.Invoke(ContextMenuAddon, false);
        MenuTarget = Read(type, slot)!;
        Record("Menu", MenuTarget, owner);
        Agent->TargetInventoryId = type; Agent->TargetInventorySlotId = slot; Agent->OwnerAddonId = owner;
        Agent->TargetInventorySlot = Slot(type, slot);
        Agent->ContextItemCount = 1;
        ContextActive = Context->IsVisible = true;
        OnMenu?.Invoke();
    }
}

internal static unsafe partial class RetainerAddonHelper
{
    public static bool TryMapInventoryType(InventoryScope scope, int page, out InventoryType type)
    {
        type = Game.First(scope) + page - 1;
        return page > 0 && page <= InventoryValidityEvaluator.GetExpectedPageCount(scope);
    }
    public static bool HasPendingInventoryOperations() => Game.Pending;
    public static int CountEmptySlotsInScope(InventoryScope scope, out bool loaded) { loaded = !Game.Unreadable; return 1; }
}
