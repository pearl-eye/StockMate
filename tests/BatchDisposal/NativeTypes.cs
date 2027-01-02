using Simulation = StockMate.Automation.Game;
using StockMate.Automation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Dalamud.Memory
{
    public static class MemoryHelper
    {
        public record Text(string TextValue);
        public static Text ReadSeStringNullTerminated(nint value) => new(Simulation.Text[value]);
    }
}
namespace FFXIVClientStructs.FFXIV.Client.System.String { }
namespace FFXIVClientStructs.FFXIV.Client.UI.Misc { }
namespace FFXIVClientStructs.FFXIV.Client.UI.Shell { }
namespace FFXIVClientStructs.FFXIV.Client.Game
{
    public enum InventoryType
    {
        Inventory1, Inventory2, Inventory3, Inventory4, SaddleBag1 = 4000, SaddleBag2,
        PremiumSaddleBag1 = 4100, PremiumSaddleBag2, RetainerPage1 = 10000, RetainerPage2,
        RetainerPage3, RetainerPage4, RetainerPage5, RetainerPage6, RetainerPage7,
    }
}
namespace FFXIVClientStructs.FFXIV.Component.GUI
{
    public enum AtkLoadState { Loaded }
    public enum AtkValueType { Undefined, Null, Bool, String, ManagedString, ConstString, WideString, Int, UInt }
    public enum AtkEventType { MouseDown, MouseClick, MouseUp }
    public enum AtkEventStateFlags { None }
    public struct AtkEventListener;
    public struct AtkEventData;
    public struct AtkEventState { public AtkEventStateFlags StateFlags; }
    public unsafe struct AtkEvent { public AtkEventListener* Listener; public int* Target; public AtkEventState State; }
    public unsafe struct AtkStage { public int AtkEventTarget; public static AtkStage* Instance() => Simulation.Stage; }
    public struct AtkUldManager { public AtkLoadState LoadedState; }
    public struct AtkValue
    {
        public AtkValueType Type;
        public int Int;
        public uint UInt;
        public byte Byte;
        public nint? String;
    }
    public struct AtkResNode { public bool IsVisible() => true; }
    public unsafe struct CheckBox
    {
        public AtkResNode* AtkResNode;
        public bool IsChecked;
        public void SetChecked(bool value) { this.IsChecked = value; Simulation.Check(); }
    }
    public readonly record struct TextPointer(nint Value) { public bool HasValue => this.Value != 0; }
    public struct NodeText { public TextPointer StringPtr; }
    public struct TextNode { public NodeText NodeText; }
    public struct Renderer { public bool IsEnabled => !Simulation.Disabled; }
    public unsafe struct MenuList
    {
        public int GetItemCount() => Simulation.ListSize;
        public Renderer* GetItemRenderer(int index) => Simulation.Renderer;
    }
    public unsafe struct AtkUnitBase
    {
        public ushort Id;
        public byte NumBlockingAddons;
        public bool IsVisible;
        public bool NotReady;
        public AtkUldManager UldManager;
        public AtkValue* AtkValues;
        public int AtkValuesCount;
        public int Index;
        public bool IsFullyLoaded() => !this.NotReady;
        public MenuList* GetComponentListById(int id) => Simulation.List;
        public bool FireCallback(int count, AtkValue* values, bool close) => Simulation.Fire(this.Index, count, values);
        public bool Close(bool close) => Simulation.Close(this.Index);
        public void ReceiveEvent(AtkEventType type, int index, AtkEvent* evt, AtkEventData* data) => Simulation.Receive(type);
    }
}
namespace FFXIVClientStructs.FFXIV.Client.UI
{
    public unsafe struct AddonSelectYesno
    {
        public AtkUnitBase Base;
        public CheckBox* ConfirmCheckBox;
        public TextNode* PromptText;
    }
    public unsafe struct Popup { public int EntryCount; public nint?* EntryNames; public AtkUnitBase* Owner; public MenuList* List; }
    public struct PopupWrapper { public Popup PopupMenu; }
    public struct AddonSelectString { public AtkUnitBase Base; public PopupWrapper PopupMenu; }
}
namespace FFXIVClientStructs.FFXIV.Client.UI.Agent
{
    public unsafe struct AgentInventoryContext
    {
        public struct InventoryContextEvent { public int Value; }
        public struct ContextCallbackInfo
        {
            public uint LabelId;
            public InventoryContextEvent* Handler;
            public ulong CallbackParam;
            public bool IsCustomItemContextMenu;
        }
        public ContextCallbackInfo* ContextCallbackInfos;
        public uint ContextItemSubmenuMask;
        public int DialogType, TargetInventorySlotId, ContextItemCount;
        public InventoryType TargetInventoryId;
        public InventoryItem* TargetInventorySlot;
        public uint OwnerAddonId, BlockingAddonId;
        public static AgentInventoryContext* Instance() => Simulation.Agent;
        public bool IsAgentActive() => Simulation.ContextActive;
        public bool IsContextItemDisabled(int i) => Simulation.Disabled;
        public void DiscardItem(InventoryItem* item, InventoryType type, int slot, uint owner) => Simulation.IssueDiscard(item, type, slot, owner);
        public void OpenForItemSlot(InventoryType type, int slot, int arg, uint owner) => Simulation.Open(type, slot, owner);
    }
    public struct Shop { public bool WaitingForTransactionToFinish, StartingSell, StartingBuy, WaitingForSellConfirm, UpdatingBuybackItems, BuybackTabActive; }
    public unsafe struct AgentRetainer
    {
        public AgentInventoryContext.InventoryContextEvent InventoryContextEvent;
        public Shop* ShopEventHandler;
        public static AgentRetainer* Instance() => Simulation.Retainer;
    }
}

namespace Dalamud.Game.Inventory
{
    public readonly record struct GameInventoryItem(InventoryType ContainerType, uint InventorySlot, uint BaseItemId,
        int Quantity, bool IsHq, bool IsCollectable);
}
namespace Dalamud.Game.Inventory.InventoryEventArgTypes
{
    public class InventoryEventArgs(GameInventoryItem item)
    {
        private readonly GameInventoryItem item = item;
        public ref readonly GameInventoryItem Item => ref this.item;
    }
    public sealed class InventoryItemAddedArgs(GameInventoryItem item) : InventoryEventArgs(item);
    public sealed class InventoryItemRemovedArgs(GameInventoryItem item) : InventoryEventArgs(item);
    public sealed class InventoryItemChangedArgs(GameInventoryItem old, GameInventoryItem item) : InventoryEventArgs(item)
    {
        public GameInventoryItem OldItemState => old;
    }
    public sealed class InventoryComplexEventArgs(InventoryEventArgs source, GameInventoryItem item) : InventoryEventArgs(item)
    {
        public InventoryEventArgs SourceEvent => source;
    }
}
namespace Dalamud.Plugin.Services
{
    using Dalamud.Game.Inventory.InventoryEventArgTypes;
    public sealed class IGameInventory
    {
        public bool ThrowOnAdd { get; set; }
        public int ListenerCount => this.inventoryChanged?.GetInvocationList().Length ?? 0;
        private Action<IReadOnlyCollection<InventoryEventArgs>>? inventoryChanged;
        public event Action<IReadOnlyCollection<InventoryEventArgs>>? InventoryChanged
        {
            add { if (this.ThrowOnAdd) throw new InvalidOperationException("库存事件订阅失败"); this.inventoryChanged += value; }
            remove => this.inventoryChanged -= value;
        }
        public void Notify(params InventoryEventArgs[] changes) => this.inventoryChanged?.Invoke(changes);
    }
}
