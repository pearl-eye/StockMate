using Dalamud.Game.ClientState.Conditions;
using StockMate.Inventory;

namespace Dalamud.Game.ClientState.Conditions
{
    public enum ConditionFlag { LoggingOut, BetweenAreas, BetweenAreas51, InCombat, OccupiedSummoningBell }
}

namespace FFXIVClientStructs.FFXIV.Client.Game
{
    public enum InventoryType
    {
        Inventory1, Inventory2, Inventory3, Inventory4,
        SaddleBag1 = 4000, SaddleBag2, PremiumSaddleBag1 = 4100, PremiumSaddleBag2,
        RetainerPage1 = 10000, RetainerPage2, RetainerPage3, RetainerPage4, RetainerPage5, RetainerPage6, RetainerPage7,
    }
}

namespace Dalamud.Plugin.Services
{
    public sealed class IFramework
    {
        public bool IsFrameworkUnloading { get; set; }
        public event Action<IFramework>? Update;
        public void Tick() => this.Update?.Invoke(this);
    }
    public sealed class IGameGui;
    public sealed class ICondition { public bool this[ConditionFlag flag] => false; }
    public sealed class IClientState { public bool IsLoggedIn { get; set; } = true; public uint TerritoryType { get; set; } = 1; }
    public sealed class IPlayerState
    {
        public bool IsLoaded => true;
        public bool ThrowOnContentId { get; set; }
        public ulong ContentId
        {
            get => this.ThrowOnContentId ? throw new InvalidOperationException("角色读取失败") : field;
            set;
        } = 1;
    }
    public sealed class IChatGui { public void Print(string message) { } }
    public sealed class IPluginLog
    {
        public void Warning(string message) { }
        public void Information(string message) { }
        public void Error(Exception ex, string message)
        {
            if (ex.Message is not ("仓库读取失败" or "角色读取失败")) throw new InvalidOperationException(message, ex);
        }
    }
}

namespace StockMate.Inventory
{
    public sealed class InventoryScanService
    {
        public bool SuspendPassiveRetainerScan { get; set; }
        public bool Throttled { get; set; }
        public bool Available { get; set; } = true;
        public bool Identified { get; set; } = true;
        public uint WarehouseId { get; set; } = 20;
        public ulong ActiveRetainerId { get; set; }
        public CharacterInventorySnapshot CurrentSnapshot { get; set; } = new();
        internal static string Key => InventoryKeys.AnonymizeId(2);
        public string ActiveCharacterKey { get; set; } = InventoryKeys.AnonymizeId(1);
        public DateTime SessionStartedAtUtc { get; set; } = DateTime.UtcNow.AddMinutes(-5);
        public bool IsCurrentCharacterReady { get; set; } = true;
        public long SnapshotRevision { get; set; } = 1;
        internal bool HasVerifiedLocalScan(InventoryScope scope) => true;
        internal bool RetainerVerified { get; set; } = true;
        internal bool HasVerifiedRetainerScan(string key) => this.RetainerVerified && (key == Key || key == InventoryKeys.AnonymizeId(3));
        private int Occupied(string key) => this.CurrentSnapshot.Containers
            .Where(c => c.RetainerKey == key).Sum(c => c.Items.Count);
        internal AutoScanRetainerTarget[] GetRetainerTargetsForAutoScan() =>
            [new(1, 2, Key, "甲", this.Available, this.Occupied(Key)),
             new(2, 3, InventoryKeys.AnonymizeId(3), "乙", true, this.Occupied(InventoryKeys.AnonymizeId(3)))];
        public ItemMetadata GetItemMetadata(uint itemId) => new(itemId, "材料", 1, 1, false, 999);
        public InventoryLiveContext GetLiveContext(bool forceRefresh = false) => new()
        {
            SessionStartedAtUtc = this.SessionStartedAtUtc,
            RetainerListReady = this.Identified,
            LiveRetainers = this.GetRetainerTargetsForAutoScan().ToDictionary(t => t.RetainerKey,
                t => new LiveRetainerState(t.RetainerKey, t.Name, t.SortOrder, t.IsAvailable, t.ExpectedItemCount)),
            PremiumSaddleBagAvailable = true,
        };
        public void RequestImmediateRefresh() { }
        public void FlushSaveNow() { }
        public bool TryRefreshActiveRetainerAfterMutation(ulong id) => this.ActiveRetainerId == id;
    }
}

namespace StockMate.Automation
{
    public enum BellPhase { Engaged }
    public sealed class BellInteractService
    {
        public bool IsPending => false;
        public bool IsBellEngaged => false;
        public BellPhase Phase => default;
        public void Stop() { }
        public bool TryStartAutoOpen(out string reason, bool allowWhenAutomationRunning)
        {
            reason = "";
            RetainerAddonHelper.BellOpen = true;
            return true;
        }
    }
    internal enum NavOpenOutcome { Ready, Failed, Unavailable }
    internal enum ListSelectionPolicy { PreferName }
    internal sealed class RetainerNavigationDriver
    {
        private readonly InventoryScanService inventory;
        internal RetainerNavigationDriver(object gui, InventoryScanService inventory, object log, ListSelectionPolicy policy)
            => this.inventory = inventory;
        public DateTime LastActionAtUtc { get; set; }
        public DateTime PhaseEnteredAtUtc => DateTime.UtcNow;
        public bool IsBellInterfaceAvailable() => RetainerAddonHelper.BellOpen;
        public bool CanFireAction(DateTime now) => !this.inventory.Throttled;
        public bool TryGetWarehouseAddonId(ulong id, out uint addonId)
        {
            addonId = this.inventory.WarehouseId;
            return this.IsWarehouseReady(id);
        }
        public bool IsWarehouseReady(ulong id) => this.inventory.ActiveRetainerId == id;
        public void BeginOpen(ulong id, string name, int sort, bool available, bool openWarehouse, string step, DateTime now)
        {
            RetainerAddonHelper.Visits.Add(id);
            RetainerAddonHelper.Active = this.inventory.ActiveRetainerId = id;
        }
        public NavOpenOutcome TickOpen(DateTime now, out string step, out string error)
        {
            step = error = "";
            return NavOpenOutcome.Ready;
        }
        public void BeginClose(string name, DateTime now) => RetainerAddonHelper.Active = this.inventory.ActiveRetainerId = 0;
        public bool TickClose(DateTime now, out string step)
        {
            step = "";
            return true;
        }
    }
}
