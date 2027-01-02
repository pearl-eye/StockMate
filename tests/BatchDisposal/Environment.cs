using Simulation = StockMate.Automation.Game;
using Dalamud.Game.ClientState.Conditions;
using StockMate.Automation;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Dalamud.Game.ClientState.Conditions
{
    public enum ConditionFlag { LoggingOut, BetweenAreas, BetweenAreas51, InCombat, OccupiedSummoningBell }
}

namespace Dalamud.Plugin.Services
{
    public sealed class IFramework
    {
        private Action<IFramework>? updated;
        public bool ThrowOnRemove { get; set; }
        public int ListenerCount => this.updated?.GetInvocationList().Length ?? 0;
        public event Action<IFramework>? Update
        {
            add => this.updated += value;
            remove { this.updated -= value; if (this.ThrowOnRemove) throw new InvalidOperationException("取消监听时异常"); }
        }
        public bool IsFrameworkUnloading { get; set; }
        public void Tick() => this.updated?.Invoke(this);
    }
    public sealed class ICondition
    {
        public ConditionFlag? Current { get; set; }
        public bool this[ConditionFlag flag] => this.Current == flag;
    }
    public sealed class IClientState
    {
        public bool IsLoggedIn { get; set; } = true;
        public uint TerritoryType { get; set; } = 1;
    }
    public sealed class IPlayerState
    {
        public bool IsLoaded { get; set; } = true;
        public ulong ContentId { get; set; } = 133701;
    }
    public sealed class IGameGui
    {
        public bool GameUiHidden => Simulation.Hidden;
        public readonly unsafe record struct Addon(nint Address)
        {
            public bool IsNull => this.Address == 0;
            public bool IsVisible => !this.IsNull && ((AtkUnitBase*)this.Address)->IsVisible;
            public ushort Id => ((AtkUnitBase*)this.Address)->Id;
        }
        public Addon GetAddonByName(string name, int index) => new(Simulation.Address(name, index));
    }
    public sealed class IChatGui { public void Print(string message) => Simulation.Messages.Add(message); }
    public sealed class IPluginLog
    {
        public void Information(string message) => Simulation.Messages.Add(message);
        public void Warning(string message) => Simulation.Messages.Add(message);
        public void Debug(string message) => Simulation.Messages.Add(message);
        public void Error(Exception ex, string message) => Simulation.Messages.Add(message + ex.Message);
    }
}

namespace Dalamud.Bindings.ImGui
{
    public enum ImGuiWindowFlags { AlwaysAutoResize }
    public static class ImGui
    {
        public static int Frame;
        public static bool CloseButton;
        public static int GetFrameCount() => Frame;
        public static void OpenPopup(string name) { }
        public static bool BeginPopupModal(string name, ref bool open, ImGuiWindowFlags flags)
        {
            if (CloseButton) open = false;
            return open;
        }
    }
}

namespace StockMate.Windows
{
    internal sealed partial class DisposalConfirmModal
    {
        private BatchDisposalService Disposal { get; }
        internal DisposalConfirmModal(BatchDisposalService service)
        {
            this.Disposal = service;
            this.isOpen = this.requestOpen = true;
        }
        internal bool DrawFrame() => this.BeginPopup();
        private void ClearRows() { }
    }
}

namespace StockMate.Inventory
{
    public sealed class InventoryScanService
    {
        public bool SuspendPassiveRetainerScan { get; set; }
        public bool IsCurrentCharacterReady { get; set; } = true;
        public string ActiveCharacterKey { get; set; } = InventoryKeys.AnonymizeId(133701);
        public DateTime SessionStartedAtUtc { get; set; } = DateTime.UtcNow.AddHours(-1);
        public CharacterInventorySnapshot CurrentSnapshot { get; } = new() { CharacterKey = InventoryKeys.AnonymizeId(133701) };
        public ulong ActiveRetainerId => Simulation.Active;
        public bool Available { get; set; } = true;
        public bool Premium { get; set; } = true;
        public bool Complete { get; set; } = true;
        public Dictionary<uint, ItemMetadata> Metadata { get; } = [];
        public ItemMetadata GetItemMetadata(uint id) => this.Metadata.GetValueOrDefault(id, new(id, "材料", 1, 5, false, 999));
        internal AutoScanRetainerTarget[] GetRetainerTargetsForAutoScan() => [Target(2), Target(3)];
        private AutoScanRetainerTarget Target(ulong id) => new((int)id - 2, id, InventoryKeys.AnonymizeId(id),
            id == 2 ? "甲" : "乙", this.Available, Simulation.Cells.Count(c => c.Owner == id));
        public InventoryLiveContext GetLiveContext(bool forceRefresh = false) => new()
        {
            RetainerListComplete = this.Complete, RetainerListReady = true, PremiumSaddleBagAvailable = this.Premium,
            SessionStartedAtUtc = this.SessionStartedAtUtc,
            LiveRetainers = this.GetRetainerTargetsForAutoScan().ToDictionary(t => t.RetainerKey,
                t => new LiveRetainerState(t.RetainerKey, t.Name, t.SortOrder, t.IsAvailable, t.ExpectedItemCount)),
        };
        public bool TryRefreshActiveRetainerAfterMutation(ulong id) => id == Simulation.Active;
        public void RequestImmediateRefresh() { }
        public void FlushSaveNow() { }
    }
}
