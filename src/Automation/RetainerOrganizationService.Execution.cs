using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using StockMate.Rules;
using static StockMate.Automation.OrganizationTransfer;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

public sealed partial class RetainerOrganizationService
{
    private sealed class Runtime(RetainerOrganizationService owner, OrganizationAccess initialAccess,
        IReadOnlyList<OrganizationMoveEntry> selected) : IOrganizationRuntime
    {
        private readonly InventoryScanService inventory = owner.inventory;
        private readonly RetainerNavigationDriver navigation = owner.navigation;
        private readonly OrganizationWindows windows = owner.windows;
        private readonly RestockWindow original = owner.navigation.CurrentRestockWindow();
        private readonly LocalInventorySession session = new(owner.playerState.ContentId,
            owner.clientState.TerritoryType, owner.inventory.SessionStartedAtUtc);
        private readonly Dictionary<string, string> names = owner.inventory.GetOrganizationStorageTargets()
            .ToDictionary(t => t.StorageKey, t => t.Name);
        private readonly HashSet<string> uniqueTargets = selected.Where(e => e.IsUnique)
            .SelectMany(e => e.RuleCandidateRetainerKeys).ToHashSet(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<uint>> equipment = [];
        private readonly HashSet<string> mutatedRetainers = [];
        private OrganizationAccess access = initialAccess;
        private AutoScanRetainerTarget? active;
        private bool opening;
        private bool closing;
        private bool restoringRetainer;
        private DateTime readySince;
        private string? lastRead;
        private bool dirty;

        public bool Pending => RetainerAddonHelper.HasPendingInventoryOperations();
        public string Name(string key) => key == Bag ? "玩家背包" : this.names.GetValueOrDefault(key, "目标仓库");

        public bool Check(out string reason)
        {
            if (!this.windows.Check(out reason))
            {
                return false;
            }

            if (this.active is { } target && !this.closing)
            {
                var current = this.navigation.CurrentRestockWindow();
                if ((!this.opening && !this.navigation.IsRestockWarehouseReady(target.RetainerId))
                    || (current != default && current.RetainerId != target.RetainerId)
                    || (this.opening && this.navigation.RestockWarehouseRequested && this.navigation.IsListReady()))
                {
                    reason = "雇员窗口已关闭或切换，已停止整理。";
                    return false;
                }
            }

            return true;
        }

        public bool CanWithdrawTo(string target, bool fromSaddle, out string reason)
        {
            reason = string.Empty;
            if (IsAnySaddleBagKey(target))
            {
                return this.windows.Check(out reason);
            }

            if (!this.inventory.GetRetainerTargetsForAutoScan().Any(t => t.RetainerKey == target && t.IsAvailable))
            {
                reason = "目标雇员当前不可用，请核对雇员列表。";
                return false;
            }

            return !fromSaddle || this.windows.CanReachBell(out reason);
        }

        public bool Extend(string key, out string reason)
        {
            var node = this.inventory.GetOrganizationStorageTargets().FirstOrDefault(t => t.StorageKey == key);
            if (node?.CanExecute != true)
            {
                reason = node?.UnavailableReason ?? "候选仓库不可用";
                return false;
            }

            var next = this.access.With(key);
            if (next != this.access && !this.windows.CanExtend(next.Bell, next.Saddle, next.Premium, out reason))
            {
                return false;
            }

            this.access = next;
            reason = string.Empty;
            return true;
        }

        public bool CanCarryUnique(uint itemId, out string reason)
        {
            if (!InventoryScanService.AreAllArmoryAndEquippedLoaded())
            {
                reason = "尚未确认已装备物品和兵装库";
                return false;
            }

            var held = RetainerAddonHelper.ReadPlayerHeldUniqueItemLocations(this.inventory.GetItemMetadata);
            reason = held.TryGetValue(itemId, out var where) && where is "玩家背包" or "已装备" or "兵装库"
                ? $"{where}已有同款珍稀物品" : string.Empty;
            return reason.Length == 0;
        }

        public bool CanReceiveUnique(string key, uint itemId, out string reason)
        {
            reason = IsAnySaddleBagKey(key) ? string.Empty
                : !this.equipment.TryGetValue(key, out var equipped) ? "无法确认目标雇员的装备"
                : equipped.Contains(itemId) ? "目标雇员已装备同款珍稀物品" : string.Empty;
            return reason.Length == 0;
        }

        public bool Ensure(string key, DateTime now, out string step, out string error)
        {
            step = "正在返回雇员列表";
            error = string.Empty;
            if (this.closing || (this.active != null && this.active.RetainerKey != key))
            {
                this.ReturnToList(now, out error);
                return false;
            }

            var saddle = IsAnySaddleBagKey(key);
            if (!this.windows.Ensure(saddle, now, out step, out error))
            {
                return false;
            }

            if (saddle)
            {
                return true;
            }

            if (this.active == null)
            {
                var target = this.inventory.GetRetainerTargetsForAutoScan().FirstOrDefault(t => t.RetainerKey == key);
                if (target?.IsAvailable != true)
                {
                    error = $"{this.Name(key)}当前不可用。";
                    return false;
                }

                var current = this.navigation.CurrentRestockWindow();
                if (current != default && current != this.original)
                {
                    error = "检测到其他雇员操作，请返回列表后重试。";
                    return false;
                }

                this.active = current != default && current.RetainerId != target.RetainerId
                    ? this.inventory.GetRetainerTargetsForAutoScan().FirstOrDefault(t => t.RetainerId == current.RetainerId)
                    : target;
                if (this.active == null)
                {
                    error = "无法确认当前雇员，请返回列表后重试。";
                    return false;
                }

                if (this.active != target)
                {
                    this.ReturnToList(now, out error);
                    return false;
                }

                this.navigation.BeginRestock(target, current);
                this.opening = true;
            }

            if (this.opening)
            {
                var outcome = this.navigation.TickRestockOpen(now, out step, out error);
                if (outcome != NavOpenOutcome.Ready)
                {
                    return false;
                }

                this.opening = false;
                this.readySince = now;
            }

            step = $"正在确认{this.active.Name}的仓库";
            if ((now - this.readySince).TotalSeconds < AutomationTimings.RetainerMutationSettleSeconds
                || !this.navigation.IsRestockWarehouseReady(this.active.RetainerId))
            {
                return false;
            }

            if (this.uniqueTargets.Contains(key))
            {
                var items = this.inventory.ReadConfirmedRetainerEquipment(key);
                if (items == null && this.Read(key, out _) && this.Capture(key))
                {
                    items = this.inventory.ReadConfirmedRetainerEquipment(key);
                }

                if (items == null)
                {
                    this.equipment.Remove(key);
                }
                else
                {
                    this.equipment[key] = items.Where(s => !s.IsEmpty).Select(s => s.BaseItemId).ToHashSet();
                }
            }

            return true;
        }

        private bool ReturnToList(DateTime now, out string error)
        {
            error = string.Empty;
            if (this.active == null)
            {
                return true;
            }

            if (!this.closing)
            {
                if (this.opening && this.navigation.IsListReady() && this.inventory.ActiveRetainerId == 0)
                {
                    this.active = null;
                    this.opening = false;
                    return true;
                }

                if (!this.navigation.BeginScanClose(this.active.RetainerId, this.active.Name, now))
                {
                    if (!this.opening)
                    {
                        error = "雇员界面发生变化，无法安全返回列表。";
                    }

                    return false;
                }

                this.closing = true;
            }

            if (!this.navigation.TickRestockClose(now, out var conflict))
            {
                if (conflict)
                {
                    error = "检测到其他雇员操作，已停止整理。";
                }

                return false;
            }

            this.active = null;
            this.opening = this.closing = false;
            return true;
        }

        public bool Restore(DateTime now, out string step, out string error)
        {
            step = "正在恢复原有窗口";
            error = string.Empty;
            if (!this.restoringRetainer)
            {
                if (this.original != default && !this.closing && (!this.opening || !this.navigation.RestockWarehouseRequested)
                    && this.navigation.CurrentRestockWindow() == this.original)
                {
                    return true;
                }

                if (!this.ReturnToList(now, out error) || !this.windows.Restore(now, out step, out error))
                {
                    return false;
                }

                if (this.original == default)
                {
                    return true;
                }

                var target = this.inventory.GetRetainerTargetsForAutoScan()
                    .FirstOrDefault(t => t.RetainerId == this.original.RetainerId);
                if (target?.IsAvailable != true || !this.navigation.IsListReady())
                {
                    error = "无法恢复原雇员窗口，请手动确认。";
                    return false;
                }

                if (this.inventory.ActiveRetainerId != 0)
                {
                    return false;
                }

                this.navigation.BeginOpen(target.RetainerId, target.Name, target.SortOrder, true,
                    this.original.IsWarehouse, "正在恢复雇员界面", now);
                this.restoringRetainer = true;
            }

            if (this.navigation.CurrentRestockWindow() is { RetainerId: > 0 } other
                && other.RetainerId != this.original.RetainerId)
            {
                error = "雇员界面已由玩家接管。";
                return false;
            }

            return this.navigation.TickOpen(now, out step, out error) == NavOpenOutcome.Ready;
        }

        public unsafe bool Read(string key, out OrganizationSlot[] slots)
        {
            slots = [];
            var scope = key == Bag ? InventoryScope.PlayerBag : ResolveScope(key);
            if (scope == InventoryScope.Retainer && (this.active?.RetainerKey != key
                || !this.navigation.IsRestockWarehouseReady(this.active.RetainerId)
                || RetainerAddonHelper.IsActiveRetainerSorting()))
            {
                return false;
            }

            if (IsAnySaddleBagKey(key)
                && RetainerAddonHelper.TryGetSaddleBagSorterProgress(IsPremiumSaddleBagKey(key), out var sortIndex, out _)
                && sortIndex != -1)
            {
                return false;
            }

            var manager = InventoryManager.Instance();
            if (manager == null || this.Pending)
            {
                return false;
            }

            var types = RetainerAddonHelper.GetScopeInventoryTypes(scope);
            var expected = scope == InventoryScope.PlayerBag ? 4 * InventoryValidityEvaluator.LocalPageSize : GetMaxSlots(scope);
            var live = new OrganizationSlot[expected];
            var index = 0;
            for (var page = 0; page < types.Length; page++)
            {
                var type = types[page];
                var container = manager->GetInventoryContainer(type);
                if (container == null || container->Type != type || !container->IsLoaded || container->Items == null
                    || container->Size != expected / types.Length)
                {
                    return false;
                }

                for (var i = 0; i < container->Size; i++)
                {
                    var item = manager->GetInventorySlot(type, i);
                    if (item == null)
                    {
                        return false;
                    }

                    var empty = item->IsEmpty();
                    var id = empty ? 0u : item->GetBaseItemId();
                    var quantity = empty ? 0 : item->Quantity;
                    if (!empty && (id == 0 || quantity <= 0))
                    {
                        return false;
                    }

                    live[index++] = new(new((int)type, page + 1, i, quantity), id,
                        !empty && item->IsHighQuality(), !empty && item->IsCollectable());
                }
            }

            // 首次打开时，若雇员列表仍显示有物品，等待七页内容到齐。搬运后列表计数可能滞后。
            if (scope == InventoryScope.Retainer && this.active!.ExpectedItemCount > 0
                && !this.mutatedRetainers.Contains(key) && live.All(s => s.ItemId == 0))
            {
                return false;
            }

            slots = live;
            if (key != Bag)
            {
                this.lastRead = key;
            }

            return true;
        }

        public bool Capture(string key)
        {
            if (!this.inventory.IsCurrentCharacterReady || this.Pending)
            {
                return false;
            }

            if (key == Bag)
            {
                return this.inventory.TryCapturePlayerBag(out _);
            }

            if (IsAnySaddleBagKey(key))
            {
                return this.inventory.TryCaptureSaddleBag(IsPremiumSaddleBagKey(key), out _);
            }

            return this.active?.RetainerKey == key && this.navigation.IsRestockWarehouseReady(this.active.RetainerId)
                && this.inventory.TryRefreshActiveRetainerAfterMutation(this.active.RetainerId);
        }

        public bool Move(OrganizationMoveEntry item, LiveSlotSpec source, LiveSlotSpec destination, out int code)
        {
            code = -1;
            if (!owner.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(item.ItemId, out var row)
                || row.AlwaysCollectable || row.IsUnique != item.IsUnique || Math.Max(1u, row.StackSize) != item.StackSize
                || RetainerOrganizationRule.IsNonMovableUiCategory(item.ItemId, row.ItemUICategory.RowId))
            {
                return false;
            }

            if (!SlotTransferExecutor.TryLaunchChecked(item.ItemId, item.IsHq, source, destination, out code))
            {
                return false;
            }

            this.dirty = true;
            if (this.active != null)
            {
                this.mutatedRetainers.Add(this.active.RetainerKey);
            }

            return true;
        }

        public bool Sort(string key) => IsAnySaddleBagKey(key)
            ? RetainerAddonHelper.TryExecuteNativeSaddleBagSort(owner.gameGui, owner.dataManager, IsPremiumSaddleBagKey(key), out _)
            : RetainerAddonHelper.TryExecuteNativeRetainerSort(owner.gameGui, owner.dataManager, out _);

        public bool SortFinished(string key)
        {
            var available = IsAnySaddleBagKey(key)
                ? RetainerAddonHelper.TryGetSaddleBagSorterProgress(IsPremiumSaddleBagKey(key), out var index, out var percent)
                : RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out index, out percent);
            return available && index == -1 && percent == 100;
        }

        internal void Reconcile()
        {
            if (!this.dirty || !this.inventory.IsCurrentCharacterReady || this.Pending
                || this.session != new LocalInventorySession(owner.playerState.ContentId,
                    owner.clientState.TerritoryType, this.inventory.SessionStartedAtUtc))
            {
                return;
            }

            this.Capture(Bag);
            if (this.lastRead != null && !IsAnySaddleBagKey(this.lastRead) && this.Read(this.lastRead, out _))
            {
                this.Capture(this.lastRead);
            }

            if (this.access.Saddle && RetainerAddonHelper.IsAnySaddleBagOpen(owner.gameGui)
                && RetainerAddonHelper.AreSaddleBagContainersLoaded(this.access.Premium))
            {
                this.inventory.TryCaptureSaddleBags(this.access.Premium, allowCache: false);
            }
        }
    }
}
