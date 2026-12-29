using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using CsUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using ExcelCabinet = Lumina.Excel.Sheets.Cabinet;

namespace StockMate.Inventory;

/// <summary>
/// 共享全容器持有定位读取器：统一封装实时容器、快照容器、收藏柜与投影台的读取、归并与共享缓存复用。
/// </summary>
public sealed class CharacterItemOwnershipReader
{
    private static readonly (GameInventoryType Type, string Label)[] LiveHeldContainers =
    [
        (GameInventoryType.EquippedItems, "已装备"),
        (GameInventoryType.ArmoryMainHand, "兵装库"),
        (GameInventoryType.ArmoryOffHand, "兵装库"),
        (GameInventoryType.ArmoryHead, "兵装库"),
        (GameInventoryType.ArmoryBody, "兵装库"),
        (GameInventoryType.ArmoryHands, "兵装库"),
        (GameInventoryType.ArmoryWaist, "兵装库"),
        (GameInventoryType.ArmoryLegs, "兵装库"),
        (GameInventoryType.ArmoryFeets, "兵装库"),
        (GameInventoryType.ArmoryEar, "兵装库"),
        (GameInventoryType.ArmoryNeck, "兵装库"),
        (GameInventoryType.ArmoryWrist, "兵装库"),
        (GameInventoryType.ArmoryRings, "兵装库"),
        (GameInventoryType.ArmorySoulCrystal, "兵装库"),
    ];

    private readonly IDataManager dataManager;
    private readonly IGameInventory gameInventory;
    private readonly InventoryScanService inventory;
    private readonly CharacterItemOwnershipCache cache = new();
    private readonly HashSet<uint> armoryScratchSet = [];
    private readonly List<uint> armoryScratchList = [];
    private Dictionary<uint, uint>? cabinetRowToItemId;

    public CharacterItemOwnershipReader(
        IDataManager dataManager,
        IGameInventory gameInventory,
        InventoryScanService inventory)
    {
        this.dataManager = dataManager;
        this.gameInventory = gameInventory;
        this.inventory = inventory;
    }

    /// <summary>
    /// 仅读取并复用收藏柜与投影台的收录状态，供 IPC 查询判断物品是否位于收藏柜或投影台，避免重复扫描兵装库与仓库。
    /// </summary>
    public WardrobePresenceSnapshot CaptureWardrobePresence(DateTime nowUtc, bool forceRefresh = false)
    {
        var snapshot = this.inventory.CurrentSnapshot;
        var wardrobeSync = this.inventory.ReadAndSyncWardrobe(nowUtc, forceTimestampUpdate: forceRefresh);
        return this.BuildOrReuseWardrobePresence(snapshot, wardrobeSync, forceRefresh);
    }

    public CharacterItemOwnershipSnapshot Capture(
        DateTime nowUtc,
        IReadOnlySet<uint>? filterItemIds = null,
        bool includeArmoireInLocations = true,
        bool includeDresserInLocations = true,
        bool forceRefresh = false)
    {
        var snapshot = this.inventory.CurrentSnapshot;
        var wardrobeSync = this.inventory.ReadAndSyncWardrobe(nowUtc, forceTimestampUpdate: forceRefresh);
        var isLoggedIn = this.inventory.IsLoggedIn;
        var liveContext = isLoggedIn ? this.inventory.GetLiveContext(forceRefresh) : null;
        var liveContextHash = liveContext is not null ? InventoryScanService.ComputeLiveContextSignature(liveContext) : 0;
        var activeRetainerKey = isLoggedIn ? this.inventory.ActiveRetainerKey : null;
        var allArmoryLoaded = isLoggedIn && InventoryScanService.AreAllArmoryAndEquippedLoaded();

        var cacheKey = new OwnershipCacheKey(
            isLoggedIn,
            snapshot?.CharacterKey,
            this.inventory.SnapshotRevision,
            liveContextHash,
            activeRetainerKey,
            wardrobeSync.CabinetLive,
            snapshot?.ArmoireScannedAtUtc ?? default,
            wardrobeSync.LiveDresserItems is not null,
            snapshot?.GlamourDresserScannedAtUtc ?? default,
            this.inventory.ArmoryChangeVersion,
            this.inventory.RetainerEquippedChangeVersion,
            allArmoryLoaded);

        return this.cache.GetOrBuildOwnership(
            cacheKey,
            includeArmoireInLocations,
            includeDresserInLocations,
            forceRefresh,
            version => this.BuildSharedOwnershipData(
                version,
                nowUtc,
                isLoggedIn,
                snapshot,
                liveContext,
                activeRetainerKey,
                wardrobeSync,
                forceRefresh),
            () => this.inventory.SnapshotRevision);
    }

    private CharacterItemOwnershipData BuildSharedOwnershipData(
        long version,
        DateTime nowUtc,
        bool isLoggedIn,
        CharacterInventorySnapshot? snapshot,
        InventoryLiveContext? liveContext,
        string? activeRetainerKey,
        WardrobeSyncResult wardrobeSync,
        bool forceRefresh)
    {
        var wardrobe = this.BuildOrReuseWardrobePresence(snapshot, wardrobeSync, forceRefresh);
        var locations = new Dictionary<uint, List<string>>();
        var quantities = new Dictionary<uint, int>();

        if (!isLoggedIn || liveContext is null)
        {
            return new CharacterItemOwnershipData(version, wardrobe, cachedRetainerCount: 0, locations, quantities);
        }

        // 1) 实时已装备 + 兵装库（全部容器均已加载时才写回缓存，任一容器未就绪时结合缓存避免覆盖）
        this.armoryScratchSet.Clear();
        this.armoryScratchList.Clear();
        var allArmoryLoaded = true;
        foreach (var (type, label) in LiveHeldContainers)
        {
            if (!InventoryScanService.IsContainerLoaded(type))
            {
                allArmoryLoaded = false;
                continue;
            }

            var items = this.gameInventory.GetInventoryItems(type);
            foreach (var item in items)
            {
                if (item.IsEmpty || item.Quantity <= 0)
                {
                    continue;
                }

                var itemId = item.BaseItemId;
                if (itemId == 0)
                {
                    continue;
                }

                if (this.armoryScratchSet.Add(itemId))
                {
                    this.armoryScratchList.Add(itemId);
                }

                CharacterItemOwnershipCache.AddLocation(locations, itemId, label);
                CharacterItemOwnershipCache.AddQuantity(quantities, itemId, item.Quantity);
            }
        }

        if (snapshot is not null)
        {
            if (allArmoryLoaded)
            {
                this.armoryScratchList.Sort();
                if (snapshot.ArmoryScannedAtUtc == default
                    || snapshot.ArmoryScannedAtUtc < this.inventory.SessionStartedAtUtc
                    || !CollectionsMarshal.AsSpan(snapshot.ArmoryAndEquippedItemIds).SequenceEqual(CollectionsMarshal.AsSpan(this.armoryScratchList)))
                {
                    var effectiveNow = nowUtc >= this.inventory.SessionStartedAtUtc ? nowUtc : this.inventory.SessionStartedAtUtc;
                    snapshot.ArmoryAndEquippedItemIds = new List<uint>(this.armoryScratchList);
                    snapshot.ArmoryScannedAtUtc = effectiveNow;
                    snapshot.UpdatedAtUtc = effectiveNow;
                    this.inventory.MarkSnapshotModified(effectiveNow);
                }
            }
            else if (snapshot.ArmoryScannedAtUtc != default && snapshot.ArmoryAndEquippedItemIds.Count > 0)
            {
                foreach (var cachedId in snapshot.ArmoryAndEquippedItemIds)
                {
                    if (cachedId != 0 && !this.armoryScratchSet.Contains(cachedId))
                    {
                        CharacterItemOwnershipCache.AddLocation(locations, cachedId, "兵装库(缓存)");
                        CharacterItemOwnershipCache.AddQuantity(quantities, cachedId, 1);
                    }
                }
            }
        }

        // 2) 实时当前打开雇员的装备栏（实时已加载时优先于本地缓存并同步写回）
        string? liveRetainerEquippedKey = null;
        if (activeRetainerKey is not null
            && this.inventory.TryReadConfirmedRetainerEquipment(activeRetainerKey, out var eqItems))
        {
            liveRetainerEquippedKey = activeRetainerKey;
            var activeRetName = this.inventory.ActiveRetainerName;
            var eqLabel = string.IsNullOrWhiteSpace(activeRetName)
                ? "当前雇员装备中"
                : $"雇员「{activeRetName}」装备中";
            var eqIds = new List<uint>();
            foreach (var item in eqItems)
            {
                if (item.IsEmpty || item.Quantity <= 0 || item.BaseItemId == 0)
                {
                    continue;
                }

                var itemId = item.BaseItemId;
                eqIds.Add(itemId);
                CharacterItemOwnershipCache.AddLocation(locations, itemId, eqLabel);
                CharacterItemOwnershipCache.AddQuantity(quantities, itemId, item.Quantity);
            }

            this.inventory.UpdateActiveRetainerEquipped(
                activeRetainerKey,
                activeRetName ?? activeRetainerKey,
                new RetainerEquippedCapture(true, eqIds),
                nowUtc);
        }

        // 3) 背包 / 陆行鸟包 / 已缓存雇员仓库与雇员装备栏（排除已解雇雇员，停用容器附加标记）
        var cachedRetainerCount = 0;
        if (snapshot is not null)
        {
            CharacterItemOwnershipCache.PopulateFromSnapshot(
                snapshot,
                liveContext,
                liveRetainerEquippedKey,
                locations,
                quantities,
                out cachedRetainerCount);
        }

        return new CharacterItemOwnershipData(version, wardrobe, cachedRetainerCount, locations, quantities);
    }

    private unsafe WardrobePresenceSnapshot BuildOrReuseWardrobePresence(
        CharacterInventorySnapshot? snapshot,
        WardrobeSyncResult wardrobeSync,
        bool forceRefresh)
    {
        var cabinetCachedAtUtc = snapshot?.ArmoireScannedAtUtc ?? default;
        var dresserCachedAtUtc = snapshot?.GlamourDresserScannedAtUtc ?? default;
        var dresserLive = wardrobeSync.LiveDresserItems is not null;

        var key = new WardrobePresenceCacheKey(
            snapshot?.CharacterKey,
            wardrobeSync.CabinetLive,
            wardrobeSync.CabinetSynced || !wardrobeSync.CabinetLive,
            cabinetCachedAtUtc,
            snapshot?.ArmoireCabinetRowIds,
            dresserLive,
            dresserCachedAtUtc,
            snapshot?.GlamourDresserItemIds,
            wardrobeSync.LiveDresserItems);

        return this.cache.GetOrBuildWardrobe(key, forceRefresh, () =>
        {
            var armoireRowIds = new HashSet<uint>();
            var armoireItemIds = new HashSet<uint>();
            var cabinetMap = this.EnsureCabinetRowToItemMap();

            if (wardrobeSync.CabinetLive && !wardrobeSync.CabinetSynced)
            {
                var uiState = CsUIState.Instance();
                if (uiState is not null)
                {
                    foreach (var (rowId, itemId) in cabinetMap)
                    {
                        if (uiState->Cabinet.IsItemInCabinet(rowId))
                        {
                            armoireRowIds.Add(rowId);
                            if (itemId != 0)
                            {
                                armoireItemIds.Add(itemId);
                            }
                        }
                    }
                }
            }
            else if (snapshot is not null && cabinetCachedAtUtc != default)
            {
                foreach (var rowId in snapshot.ArmoireCabinetRowIds)
                {
                    armoireRowIds.Add(rowId);
                    if (cabinetMap.TryGetValue(rowId, out var itemId) && itemId != 0)
                    {
                        armoireItemIds.Add(itemId);
                    }
                }
            }

            IReadOnlySet<uint> dresserItemIds;
            if (wardrobeSync.LiveDresserItems is not null)
            {
                dresserItemIds = wardrobeSync.LiveDresserItems;
            }
            else if (snapshot is not null && dresserCachedAtUtc != default && snapshot.GlamourDresserItemIds.Count > 0)
            {
                var set = new HashSet<uint>(snapshot.GlamourDresserItemIds.Count);
                foreach (var itemId in snapshot.GlamourDresserItemIds)
                {
                    if (itemId != 0)
                    {
                        set.Add(itemId);
                    }
                }

                dresserItemIds = new ReadOnlySetView<uint>(set);
            }
            else
            {
                dresserItemIds = WardrobePresenceSnapshot.Empty.GlamourDresserItemIds;
            }

            return new WardrobePresenceSnapshot(
                wardrobeSync.CabinetLive,
                cabinetCachedAtUtc,
                dresserLive,
                dresserCachedAtUtc,
                new ReadOnlySetView<uint>(armoireRowIds),
                new ReadOnlySetView<uint>(armoireItemIds),
                dresserItemIds);
        });
    }

    private Dictionary<uint, uint> EnsureCabinetRowToItemMap()
    {
        if (this.cabinetRowToItemId is not null)
        {
            return this.cabinetRowToItemId;
        }

        var map = new Dictionary<uint, uint>();
        var sheet = this.dataManager.GetExcelSheet<ExcelCabinet>();
        if (sheet is not null)
        {
            foreach (var row in sheet)
            {
                if (row.RowId != 0 && row.Item.RowId != 0)
                {
                    map[row.RowId] = row.Item.RowId;
                }
            }
        }

        this.cabinetRowToItemId = map;
        return map;
    }
}
