using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using CsUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using ExcelCabinet = Lumina.Excel.Sheets.Cabinet;

namespace StockMate.Inventory;

/// <summary>
/// 当前角色跨全部已知容器的物品持有快照：
/// 覆盖实时优先并支持缓存回退的已装备、兵装库、收藏柜与投影台，
/// 以及实时当前雇员装备栏和缓存的背包、陆行鸟鞍囊、高级陆行鸟鞍囊、雇员仓库与雇员装备栏。
/// 供成就收藏柜、特殊武器与 IPC 查询模块共享。
/// </summary>
public sealed class CharacterItemOwnershipSnapshot
{
    private static readonly IReadOnlyList<string> EmptyLocations = [];

    private readonly Dictionary<uint, List<string>> locationsByItemId;
    private readonly Dictionary<uint, int> quantityByItemId;
    private readonly HashSet<uint> armoireCabinetRowIds;
    private readonly HashSet<uint> armoireItemIds;
    private readonly HashSet<uint> glamourDresserItemIds;

    public CharacterItemOwnershipSnapshot(
        bool cabinetDataLive,
        DateTime cabinetCachedAtUtc,
        bool glamourDresserDataLive,
        DateTime glamourDresserCachedAtUtc,
        int cachedRetainerCount,
        Dictionary<uint, List<string>> locationsByItemId,
        Dictionary<uint, int> quantityByItemId,
        HashSet<uint> armoireCabinetRowIds,
        HashSet<uint> armoireItemIds,
        HashSet<uint> glamourDresserItemIds)
    {
        this.CabinetDataLive = cabinetDataLive;
        this.CabinetCachedAtUtc = cabinetCachedAtUtc;
        this.GlamourDresserDataLive = glamourDresserDataLive;
        this.GlamourDresserCachedAtUtc = glamourDresserCachedAtUtc;
        this.CachedRetainerCount = cachedRetainerCount;
        this.locationsByItemId = locationsByItemId;
        this.quantityByItemId = quantityByItemId;
        this.armoireCabinetRowIds = armoireCabinetRowIds;
        this.armoireItemIds = armoireItemIds;
        this.glamourDresserItemIds = glamourDresserItemIds;
    }

    public bool CabinetDataLive { get; }

    public DateTime CabinetCachedAtUtc { get; }

    public bool HasCabinetData => this.CabinetDataLive || this.CabinetCachedAtUtc != default;

    public bool GlamourDresserDataLive { get; }

    public DateTime GlamourDresserCachedAtUtc { get; }

    public bool HasGlamourDresserData => this.GlamourDresserDataLive || this.GlamourDresserCachedAtUtc != default;

    public int CachedRetainerCount { get; }

    public bool IsInArmoireByCabinetRow(uint cabinetRowId)
        => cabinetRowId != 0 && this.armoireCabinetRowIds.Contains(cabinetRowId);

    public bool IsInArmoire(uint itemId)
        => itemId != 0 && this.armoireItemIds.Contains(itemId);

    public bool IsInGlamourDresser(uint itemId)
        => itemId != 0 && this.glamourDresserItemIds.Contains(itemId);

    public IReadOnlyList<string> GetLocations(uint itemId)
        => itemId != 0 && this.locationsByItemId.TryGetValue(itemId, out var list) ? list : EmptyLocations;

    public int GetQuantity(uint itemId)
        => itemId != 0 && this.quantityByItemId.TryGetValue(itemId, out var qty) ? qty : 0;

    public bool OwnsItem(uint itemId)
        => itemId != 0 && (this.locationsByItemId.ContainsKey(itemId) || this.armoireItemIds.Contains(itemId) || this.glamourDresserItemIds.Contains(itemId));
}

/// <summary>
/// 共享全容器持有定位读取器：统一封装实时容器、快照容器、收藏柜与投影台的读取与归并。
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

    public unsafe CharacterItemOwnershipSnapshot Capture(
        DateTime nowUtc,
        IReadOnlySet<uint>? filterItemIds = null,
        bool includeArmoireInLocations = true,
        bool includeDresserInLocations = true)
    {
        var snapshot = this.inventory.CurrentSnapshot;
        var (cabinetLive, cabinetSynced, liveDresserItems) = this.inventory.ReadAndSyncWardrobe(nowUtc);
        var dresserLive = liveDresserItems is not null;

        var cabinetCachedAtUtc = snapshot?.ArmoireScannedAtUtc ?? default;
        var dresserCachedAtUtc = snapshot?.GlamourDresserScannedAtUtc ?? default;

        var armoireRowIds = new HashSet<uint>();
        var armoireItemIds = new HashSet<uint>();
        var cabinetMap = this.EnsureCabinetRowToItemMap();

        if (cabinetLive && !cabinetSynced)
        {
            var uiState = CsUIState.Instance();
            if (uiState is not null)
            {
                foreach (var (rowId, itemId) in cabinetMap)
                {
                    if (uiState->Cabinet.IsItemInCabinet(rowId))
                    {
                        armoireRowIds.Add(rowId);
                        if (itemId != 0 && (filterItemIds is null || filterItemIds.Contains(itemId)))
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
                if (cabinetMap.TryGetValue(rowId, out var itemId)
                    && itemId != 0
                    && (filterItemIds is null || filterItemIds.Contains(itemId)))
                {
                    armoireItemIds.Add(itemId);
                }
            }
        }

        var dresserItemIds = new HashSet<uint>();
        if (liveDresserItems is not null)
        {
            foreach (var itemId in liveDresserItems)
            {
                if (itemId != 0 && (filterItemIds is null || filterItemIds.Contains(itemId)))
                {
                    dresserItemIds.Add(itemId);
                }
            }
        }
        else if (snapshot is not null && dresserCachedAtUtc != default)
        {
            foreach (var itemId in snapshot.GlamourDresserItemIds)
            {
                if (itemId != 0 && (filterItemIds is null || filterItemIds.Contains(itemId)))
                {
                    dresserItemIds.Add(itemId);
                }
            }
        }

        var locations = new Dictionary<uint, List<string>>();
        var quantities = new Dictionary<uint, int>();

        if (this.inventory.IsLoggedIn)
        {
            var liveContext = this.inventory.GetLiveContext();

            // 1) 实时已装备 + 兵装库（全部容器均已加载时才写回缓存，任一容器未就绪时结合缓存避免覆盖）
            var allLiveArmoryIds = new HashSet<uint>();
            var allArmoryLoaded = true;
            var loadedLiveItemIds = new HashSet<uint>();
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

                    allLiveArmoryIds.Add(itemId);
                    loadedLiveItemIds.Add(itemId);
                    if (filterItemIds is null || filterItemIds.Contains(itemId))
                    {
                        AddLocation(locations, itemId, label);
                        AddQuantity(quantities, itemId, item.Quantity);
                    }
                }
            }

            if (snapshot is not null)
            {
                if (allArmoryLoaded)
                {
                    var sortedArmory = allLiveArmoryIds.ToList();
                    sortedArmory.Sort();
                    if (snapshot.ArmoryScannedAtUtc == default
                        || snapshot.ArmoryScannedAtUtc < this.inventory.SessionStartedAtUtc
                        || !snapshot.ArmoryAndEquippedItemIds.SequenceEqual(sortedArmory))
                    {
                        var effectiveNow = nowUtc >= this.inventory.SessionStartedAtUtc ? nowUtc : this.inventory.SessionStartedAtUtc;
                        snapshot.ArmoryAndEquippedItemIds = sortedArmory;
                        snapshot.ArmoryScannedAtUtc = effectiveNow;
                        snapshot.UpdatedAtUtc = effectiveNow;
                        this.inventory.MarkSnapshotModified(effectiveNow);
                    }
                }
                else if (snapshot.ArmoryScannedAtUtc != default && snapshot.ArmoryAndEquippedItemIds.Count > 0)
                {
                    foreach (var cachedId in snapshot.ArmoryAndEquippedItemIds)
                    {
                        if (cachedId != 0
                            && !loadedLiveItemIds.Contains(cachedId)
                            && (filterItemIds is null || filterItemIds.Contains(cachedId)))
                        {
                            AddLocation(locations, cachedId, "兵装库(缓存)");
                            AddQuantity(quantities, cachedId, 1);
                        }
                    }
                }
            }

            // 2) 实时当前打开雇员的装备栏（实时已加载时优先于本地缓存并同步写回）
            string? liveRetainerEquippedKey = null;
            if (this.inventory.ActiveRetainerId != 0)
            {
                var invManager = InventoryManager.Instance();
                var retEqContainer = invManager != null
                    ? invManager->GetInventoryContainer((InventoryType)GameInventoryType.RetainerEquippedItems)
                    : null;
                var retEqLoaded = retEqContainer != null && retEqContainer->IsLoaded;
                var retEqAvailable = retEqLoaded || (retEqContainer != null && retEqContainer->Items != null && retEqContainer->Size > 0);
                if (retEqAvailable)
                {
                    var activeRetKey = this.inventory.ActiveRetainerKey;
                    var activeRetName = this.inventory.ActiveRetainerName;
                    var eqLabel = string.IsNullOrWhiteSpace(activeRetName)
                        ? "当前雇员装备中"
                        : $"雇员「{activeRetName}」装备中";
                    var eqIds = new List<uint>();
                    var eqItems = this.gameInventory.GetInventoryItems(GameInventoryType.RetainerEquippedItems);
                    foreach (var item in eqItems)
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

                        eqIds.Add(itemId);
                        if (filterItemIds is null || filterItemIds.Contains(itemId))
                        {
                            AddLocation(locations, itemId, eqLabel);
                            AddQuantity(quantities, itemId, item.Quantity);
                        }
                    }

                    if (retEqLoaded || eqIds.Count > 0)
                    {
                        liveRetainerEquippedKey = activeRetKey;
                    }

                    if (!string.IsNullOrEmpty(activeRetKey))
                    {
                        this.inventory.UpdateActiveRetainerEquipped(
                            activeRetKey,
                            activeRetName ?? activeRetKey,
                            new RetainerEquippedCapture(retEqLoaded, eqIds),
                            nowUtc);
                    }
                }
            }

            // 3) 背包 / 陆行鸟包 / 已缓存雇员仓库与雇员装备栏（排除已解雇雇员，停用容器附加标记）
            var retainerKeys = new HashSet<string>(StringComparer.Ordinal);
            if (snapshot is not null)
            {
                foreach (var container in snapshot.Containers)
                {
                    var availability = InventoryValidityEvaluator.EvaluateAvailability(
                        container.Scope,
                        container.RetainerKey,
                        liveContext);
                    if (!InventoryValidityEvaluator.CanIncludeInOwnership(availability))
                    {
                        continue;
                    }

                    if (container.Scope == InventoryScope.Retainer && !string.IsNullOrEmpty(container.RetainerKey))
                    {
                        retainerKeys.Add(container.RetainerKey);
                    }

                    var label = FormatContainerLocation(container);
                    if (availability == InventoryContainerAvailability.Unavailable)
                    {
                        label += "(已停用)";
                    }

                    foreach (var stack in container.Items)
                    {
                        if (stack.Quantity <= 0 || stack.ItemId == 0)
                        {
                            continue;
                        }

                        if (filterItemIds is null || filterItemIds.Contains(stack.ItemId))
                        {
                            AddLocation(locations, stack.ItemId, label);
                            AddQuantity(quantities, stack.ItemId, stack.Quantity);
                        }
                    }
                }

                foreach (var (retKey, equippedSnap) in snapshot.RetainerEquippedByKey)
                {
                    var availability = InventoryValidityEvaluator.EvaluateAvailability(
                        InventoryScope.Retainer,
                        retKey,
                        liveContext);
                    if (!InventoryValidityEvaluator.CanIncludeInOwnership(availability))
                    {
                        continue;
                    }

                    retainerKeys.Add(retKey);
                    if (string.Equals(retKey, liveRetainerEquippedKey, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var eqLabel = string.IsNullOrWhiteSpace(equippedSnap.RetainerName)
                        ? "雇员装备中"
                        : $"雇员「{equippedSnap.RetainerName}」装备中";
                    if (availability == InventoryContainerAvailability.Unavailable)
                    {
                        eqLabel += "(已停用)";
                    }

                    foreach (var itemId in equippedSnap.ItemIds)
                    {
                        if (itemId != 0 && (filterItemIds is null || filterItemIds.Contains(itemId)))
                        {
                            AddLocation(locations, itemId, eqLabel);
                            AddQuantity(quantities, itemId, 1);
                        }
                    }
                }
            }

            // 4) 收藏柜与投影台位置标签
            if (includeArmoireInLocations)
            {
                var armoireLabel = cabinetLive ? "收藏柜" : "收藏柜(缓存)";
                foreach (var itemId in armoireItemIds)
                {
                    AddLocation(locations, itemId, armoireLabel);
                }
            }

            if (includeDresserInLocations)
            {
                var dresserLabel = dresserLive ? "投影台" : "投影台(缓存)";
                foreach (var itemId in dresserItemIds)
                {
                    AddLocation(locations, itemId, dresserLabel);
                }
            }

            return new CharacterItemOwnershipSnapshot(
                cabinetLive,
                cabinetCachedAtUtc,
                dresserLive,
                dresserCachedAtUtc,
                retainerKeys.Count,
                locations,
                quantities,
                armoireRowIds,
                armoireItemIds,
                dresserItemIds);
        }

        return new CharacterItemOwnershipSnapshot(
            cabinetLive,
            cabinetCachedAtUtc,
            dresserLive,
            dresserCachedAtUtc,
            cachedRetainerCount: 0,
            locations,
            quantities,
            armoireRowIds,
            armoireItemIds,
            dresserItemIds);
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

    private static string FormatContainerLocation(ContainerSnapshot container) => container.Scope switch
    {
        InventoryScope.PlayerBag or InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag =>
            $"{InventoryKeys.GetScopeTitle(container.Scope)}第{container.Page}页",
        InventoryScope.Retainer => string.IsNullOrWhiteSpace(container.RetainerName)
            ? "雇员仓库"
            : $"雇员「{container.RetainerName}」",
        _ => "库存",
    };

    private static void AddLocation(Dictionary<uint, List<string>> map, uint itemId, string label)
    {
        if (!map.TryGetValue(itemId, out var labels))
        {
            labels = [];
            map[itemId] = labels;
        }

        if (!labels.Contains(label))
        {
            labels.Add(label);
        }
    }

    private static void AddQuantity(Dictionary<uint, int> map, uint itemId, int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        map.TryGetValue(itemId, out var existing);
        map[itemId] = existing + amount;
    }
}
