using Simulation = StockMate.Automation.Game;
using StockMate.Inventory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Dalamud.Plugin.Services;

namespace FFXIVClientStructs.FFXIV.Client.Game
{
    public struct InventoryItem
    {
        public InventoryType Container;
        public int Slot, Quantity;
        public uint ItemId;
        public bool IsSymbolic, Hq, Collectable;
        public bool IsEmpty() => this.ItemId == 0;
        public uint GetBaseItemId() => this.ItemId;
        public bool IsHighQuality() => this.Hq;
        public bool IsCollectable() => this.Collectable;
    }
    public unsafe struct InventoryContainer
    {
        public InventoryItem* Items;
        public InventoryType Type;
        public int Size;
        public bool IsLoaded;
    }
    public unsafe struct InventoryManager
    {
        public static InventoryManager* Instance() => Simulation.Manager;
        public uint GetGil() => Simulation.Gil;
        public uint GetRetainerGil() => Simulation.RetainerGil;
        public InventoryContainer* GetInventoryContainer(InventoryType type) => Simulation.Page(type);
        public InventoryItem* GetInventorySlot(InventoryType type, int slot) => Simulation.Slot(type, slot);
    }
}
namespace FFXIVClientStructs.FFXIV.Client.UI.Misc
{
    public struct Sorter { public int SortFunctionIndex; }
    public unsafe struct ItemOrderModule
    {
        public Sorter* InventorySorter, SaddleBagSorter, PremiumSaddleBagSorter, RetainerSorter;
        public Sorter* GetActiveRetainerSorter() => this.RetainerSorter;
        public static ItemOrderModule* Instance() => Simulation.Order;
    }
}
namespace StockMate.Automation
{
    internal static unsafe partial class Game
    {
        private static readonly InventoryContainer* Container = Pin<InventoryContainer>();
        private static readonly InventoryItem* Contents = Pin<InventoryItem>(35);
        private static readonly ItemOrderModule* Module = Pin<ItemOrderModule>();
        private static readonly Sorter* Sorter = Pin<Sorter>();
        public static readonly InventoryManager* Manager = Pin<InventoryManager>();
        public static InventoryType? MissingPage;
        public static bool MissingSlot, WrongPage, Symbolic, MissingBuffer, WrongSize;
        public static bool Hidden, Activating, Duplicate, RejectOpen, Locked;
        public static Action? OnOpen;
        public static bool OpenSource(string action)
        {
            Navigation.Add(action);
            OnOpen?.Invoke();
            return !RejectOpen;
        }
        public static ItemOrderModule* Order
        {
            get
            {
                Sorter->SortFunctionIndex = Sorting ? 0 : -1;
                Module->InventorySorter = Module->SaddleBagSorter = Module->PremiumSaddleBagSorter = Module->RetainerSorter = Sorter;
                return Module;
            }
        }
        public static InventoryContainer* Page(InventoryType type)
        {
            if (ThrowRead) throw new InvalidOperationException("模拟读取异常");
            Container->Type = WrongPage ? InventoryType.Inventory4 : type;
            Container->Items = MissingBuffer ? null : Contents;
            Container->Size = WrongSize ? 2 : (type >= InventoryType.RetainerPage1 ? 25 : 35);
            Container->IsLoaded = !Unreadable && type != MissingPage;
            return Container;
        }
        public static InventoryItem* Slot(InventoryType type, int slot)
        {
            if (MissingSlot) return null;
            var c = Read(type, slot);
            Contents[slot] = new InventoryItem { Container = type, Slot = slot, ItemId = c?.Id ?? 0,
                Quantity = c?.Quantity ?? 0, Hq = c?.Hq ?? false, Collectable = c?.Collectable ?? false, IsSymbolic = Symbolic };
            return Contents + slot;
        }
        public static void IssueDiscard(InventoryItem* item, InventoryType type, int slot, uint owner)
        {
            var c = Read(type, slot) ?? throw new InvalidOperationException("错误丢弃格位");
            Record("Discard", c, owner);
            if (item->ItemId != c.Id || item->Quantity != c.Quantity || item->Hq != c.Hq || item->Collectable != c.Collectable)
                throw new InvalidOperationException("丢弃目标错误");
            OnRequest?.Invoke();
        }
    }

    internal static class LocalInventoryRuntime
    {
        internal static bool? IsSaddleBagUnlocked() => !Game.Locked;
    }

    public sealed class BellInteractService
    {
        public bool IsPending { get; set; }
        public bool AutoOpenEnabled { get; set; } = true;
        public bool IsBellEngaged { get; set; }
        public long RequestNumber { get; set; }
        public string StatusMessage => "正在寻找传唤铃";
        public bool TryStartAutoOpen(out string reason)
        {
            reason = "传唤铃不可用";
            if (this.IsPending || !this.AutoOpenEnabled || !Game.OpenSource("传唤铃")) return false;
            this.RequestNumber++;
            this.IsPending = true;
            return true;
        }
        public void Stop() { Game.Navigation.Add("取消传唤铃"); this.IsPending = false; }
    }

    internal static unsafe partial class RetainerAddonHelper
    {
        internal readonly record struct FakeWindow(nint Address, ushort Id);
        internal readonly record struct FakeState(FakeWindow Window, bool Visible, bool AgentActive, bool Ready, bool MultipleVisible);
        internal static FakeState GetInventoryWindow(IGameGui gui, bool saddle)
        {
            var ptr = saddle ? Game.Saddle : Game.Bag;
            return new(ptr->IsVisible ? new((nint)ptr, ptr->Id) : default, ptr->IsVisible,
                ptr->IsVisible || Game.Activating, ptr->IsVisible && !ptr->NotReady, Game.Duplicate);
        }
        internal static bool TryShowPlayerBag(IGameGui gui, IPluginLog log) => Game.OpenSource("背包");
        internal static bool CanShowSaddleBag() => !Game.Activating;
        public static bool TryShowSaddleBag() => Game.OpenSource("鞍囊");
        internal static InventoryType[] GetScopeInventoryTypes(InventoryScope scope) => Enumerable.Range(0,
            InventoryValidityEvaluator.GetExpectedPageCount(scope)).Select(i => Game.First(scope) + i).ToArray();
    }
}
