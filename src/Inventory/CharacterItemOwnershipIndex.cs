using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

/// <summary>
/// 轻量级收藏柜与投影台收录状态快照，供 IPC 高频查询使用，不触发兵装库与仓库全量扫描。
/// </summary>
public sealed class WardrobePresenceSnapshot
{
    public static readonly WardrobePresenceSnapshot Empty = new(
        cabinetDataLive: false,
        cabinetCachedAtUtc: default,
        glamourDresserDataLive: false,
        glamourDresserCachedAtUtc: default,
        armoireCabinetRowIds: new ReadOnlySetView<uint>([]),
        armoireItemIds: new ReadOnlySetView<uint>([]),
        glamourDresserItemIds: new ReadOnlySetView<uint>([]));

    private readonly IReadOnlySet<uint> armoireCabinetRowIds;
    private readonly IReadOnlySet<uint> armoireItemIds;
    private readonly IReadOnlySet<uint> glamourDresserItemIds;

    public WardrobePresenceSnapshot(
        bool cabinetDataLive,
        DateTime cabinetCachedAtUtc,
        bool glamourDresserDataLive,
        DateTime glamourDresserCachedAtUtc,
        IReadOnlySet<uint> armoireCabinetRowIds,
        IReadOnlySet<uint> armoireItemIds,
        IReadOnlySet<uint> glamourDresserItemIds)
    {
        this.CabinetDataLive = cabinetDataLive;
        this.CabinetCachedAtUtc = cabinetCachedAtUtc;
        this.GlamourDresserDataLive = glamourDresserDataLive;
        this.GlamourDresserCachedAtUtc = glamourDresserCachedAtUtc;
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

    internal IReadOnlySet<uint> ArmoireCabinetRowIds => this.armoireCabinetRowIds;

    internal IReadOnlySet<uint> ArmoireItemIds => this.armoireItemIds;

    internal IReadOnlySet<uint> GlamourDresserItemIds => this.glamourDresserItemIds;

    public bool IsInArmoireByCabinetRow(uint cabinetRowId)
        => cabinetRowId != 0 && this.armoireCabinetRowIds.Contains(cabinetRowId);

    public bool IsInArmoire(uint itemId)
        => itemId != 0 && this.armoireItemIds.Contains(itemId);

    public bool IsInGlamourDresser(uint itemId)
        => itemId != 0 && this.glamourDresserItemIds.Contains(itemId);

    public bool IsInArmoireOrGlamourDresser(uint itemId)
        => itemId != 0 && (this.armoireItemIds.Contains(itemId) || this.glamourDresserItemIds.Contains(itemId));
}

/// <summary>
/// 共享持有快照的底层不可变数据，单次全量构建后可同时服务成就收藏柜、特殊武器与库存悬停提示。
/// </summary>
internal sealed class CharacterItemOwnershipData
{
    public CharacterItemOwnershipData(
        long version,
        WardrobePresenceSnapshot wardrobe,
        int cachedRetainerCount,
        Dictionary<uint, List<string>> baseLocationsByItemId,
        Dictionary<uint, int> quantityByItemId)
    {
        this.Version = version;
        this.Wardrobe = wardrobe;
        this.CachedRetainerCount = cachedRetainerCount;
        this.BaseLocationsByItemId = baseLocationsByItemId;
        this.QuantityByItemId = quantityByItemId;
    }

    public long Version { get; }

    public WardrobePresenceSnapshot Wardrobe { get; }

    public int CachedRetainerCount { get; }

    public Dictionary<uint, List<string>> BaseLocationsByItemId { get; }

    public Dictionary<uint, int> QuantityByItemId { get; }

    public CharacterItemOwnershipSnapshot? ViewWithoutArmoireWithDresser { get; set; }

    public CharacterItemOwnershipSnapshot? ViewWithArmoireAndDresser { get; set; }

    public CharacterItemOwnershipSnapshot? ViewWithoutWardrobe { get; set; }

    public CharacterItemOwnershipSnapshot? ViewWithArmoireOnly { get; set; }

    public CharacterItemOwnershipSnapshot GetView(bool includeArmoireInLocations, bool includeDresserInLocations)
    {
        if (!includeArmoireInLocations && includeDresserInLocations)
        {
            return this.ViewWithoutArmoireWithDresser ??= new CharacterItemOwnershipSnapshot(this, false, true);
        }

        if (includeArmoireInLocations && includeDresserInLocations)
        {
            return this.ViewWithArmoireAndDresser ??= new CharacterItemOwnershipSnapshot(this, true, true);
        }

        if (!includeArmoireInLocations && !includeDresserInLocations)
        {
            return this.ViewWithoutWardrobe ??= new CharacterItemOwnershipSnapshot(this, false, false);
        }

        return this.ViewWithArmoireOnly ??= new CharacterItemOwnershipSnapshot(this, true, false);
    }
}

/// <summary>
/// 当前角色跨全部已知容器的物品持有快照：
/// 覆盖实时优先并支持缓存回退的已装备、兵装库、收藏柜与投影台，
/// 以及实时当前雇员装备栏和缓存的背包、陆行鸟鞍囊、高级陆行鸟鞍囊、雇员仓库与雇员装备栏。
/// 供成就收藏柜、特殊武器与 IPC 查询模块共享。
/// </summary>
public sealed class CharacterItemOwnershipSnapshot
{
    private static readonly IReadOnlyList<string> EmptyLocations = Array.Empty<string>();

    private readonly CharacterItemOwnershipData? sharedData;
    private readonly bool includeArmoireInLocations;
    private readonly bool includeDresserInLocations;
    private readonly Dictionary<uint, IReadOnlyList<string>>? combinedLocationCache;

    private readonly Dictionary<uint, List<string>>? directLocationsByItemId;
    private readonly Dictionary<uint, int>? directQuantityByItemId;
    private readonly IReadOnlySet<uint> armoireCabinetRowIds;
    private readonly IReadOnlySet<uint> armoireItemIds;
    private readonly IReadOnlySet<uint> glamourDresserItemIds;

    internal CharacterItemOwnershipSnapshot(
        CharacterItemOwnershipData sharedData,
        bool includeArmoireInLocations,
        bool includeDresserInLocations)
    {
        this.sharedData = sharedData;
        this.includeArmoireInLocations = includeArmoireInLocations;
        this.includeDresserInLocations = includeDresserInLocations;
        this.combinedLocationCache = includeArmoireInLocations || includeDresserInLocations
            ? new Dictionary<uint, IReadOnlyList<string>>()
            : null;
        this.Version = sharedData.Version;
        this.CabinetDataLive = sharedData.Wardrobe.CabinetDataLive;
        this.CabinetCachedAtUtc = sharedData.Wardrobe.CabinetCachedAtUtc;
        this.GlamourDresserDataLive = sharedData.Wardrobe.GlamourDresserDataLive;
        this.GlamourDresserCachedAtUtc = sharedData.Wardrobe.GlamourDresserCachedAtUtc;
        this.CachedRetainerCount = sharedData.CachedRetainerCount;
        this.armoireCabinetRowIds = sharedData.Wardrobe.ArmoireCabinetRowIds;
        this.armoireItemIds = sharedData.Wardrobe.ArmoireItemIds;
        this.glamourDresserItemIds = sharedData.Wardrobe.GlamourDresserItemIds;
    }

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
        this.Version = 0;
        this.CabinetDataLive = cabinetDataLive;
        this.CabinetCachedAtUtc = cabinetCachedAtUtc;
        this.GlamourDresserDataLive = glamourDresserDataLive;
        this.GlamourDresserCachedAtUtc = glamourDresserCachedAtUtc;
        this.CachedRetainerCount = cachedRetainerCount;
        this.directLocationsByItemId = locationsByItemId;
        this.directQuantityByItemId = quantityByItemId;
        this.armoireCabinetRowIds = armoireCabinetRowIds;
        this.armoireItemIds = armoireItemIds;
        this.glamourDresserItemIds = glamourDresserItemIds;
    }

    public long Version { get; }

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
    {
        if (itemId == 0)
        {
            return EmptyLocations;
        }

        if (this.sharedData is null)
        {
            return this.directLocationsByItemId is not null
                && this.directLocationsByItemId.TryGetValue(itemId, out var directList)
                    ? directList
                    : EmptyLocations;
        }

        var addArmoire = this.includeArmoireInLocations && this.armoireItemIds.Contains(itemId);
        var addDresser = this.includeDresserInLocations && this.glamourDresserItemIds.Contains(itemId);
        if (!addArmoire && !addDresser)
        {
            return this.sharedData.BaseLocationsByItemId.TryGetValue(itemId, out var baseOnly)
                ? baseOnly
                : EmptyLocations;
        }

        if (this.combinedLocationCache!.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        this.sharedData.BaseLocationsByItemId.TryGetValue(itemId, out var existing);
        var extra = (addArmoire ? 1 : 0) + (addDresser ? 1 : 0);
        var combined = new List<string>((existing?.Count ?? 0) + extra);
        if (existing is not null)
        {
            combined.AddRange(existing);
        }

        if (addArmoire)
        {
            var armoireLabel = this.CabinetDataLive ? "收藏柜" : "收藏柜(缓存)";
            if (!combined.Contains(armoireLabel))
            {
                combined.Add(armoireLabel);
            }
        }

        if (addDresser)
        {
            var dresserLabel = this.GlamourDresserDataLive ? "投影台" : "投影台(缓存)";
            if (!combined.Contains(dresserLabel))
            {
                combined.Add(dresserLabel);
            }
        }

        this.combinedLocationCache[itemId] = combined;
        return combined;
    }

    public int GetQuantity(uint itemId)
    {
        if (itemId == 0)
        {
            return 0;
        }

        var map = this.sharedData is not null ? this.sharedData.QuantityByItemId : this.directQuantityByItemId;
        return map is not null && map.TryGetValue(itemId, out var qty) ? qty : 0;
    }

    public bool OwnsItem(uint itemId)
    {
        if (itemId == 0)
        {
            return false;
        }

        var locMap = this.sharedData is not null ? this.sharedData.BaseLocationsByItemId : this.directLocationsByItemId;
        return (locMap is not null && locMap.ContainsKey(itemId))
            || this.armoireItemIds.Contains(itemId)
            || this.glamourDresserItemIds.Contains(itemId);
    }
}

internal readonly record struct OwnershipCacheKey(
    bool IsLoggedIn,
    string? CharacterKey,
    long SnapshotRevision,
    int LiveContextSignature,
    string? ActiveRetainerKey,
    bool CabinetLive,
    DateTime CabinetCachedAtUtc,
    bool GlamourDresserLive,
    DateTime GlamourDresserCachedAtUtc,
    long ArmoryChangeVersion,
    long RetainerEquippedChangeVersion,
    bool AllArmoryLoaded,
    bool RetainerEquipmentReadable = false,
    bool CabinetMapReady = true)
{
    public string? LiveRetainerEquippedKey => this.RetainerEquipmentReadable ? this.ActiveRetainerKey : null;
}

internal readonly record struct WardrobePresenceCacheKey(
    string? CharacterKey,
    bool CabinetLive,
    bool CabinetSynced,
    DateTime CabinetCachedAtUtc,
    List<uint>? CabinetCachedListRef,
    bool GlamourDresserLive,
    DateTime GlamourDresserCachedAtUtc,
    List<uint>? GlamourDresserCachedListRef,
    IReadOnlySet<uint>? LiveDresserRef);

/// <summary>
/// 全容器持有定位共享缓存（纯 C#）：
/// 按快照版本、实时上下文签名、兵装库/雇员装备变更版本与收藏柜/投影台状态键复用全量持有索引与轻量级幻化收藏状态。
/// </summary>
internal sealed class CharacterItemOwnershipCache
{
    private long nextVersion = 1;
    private OwnershipCacheKey cachedKey;
    private CharacterItemOwnershipData? cachedData;

    private WardrobePresenceCacheKey cachedWardrobeKey;
    private WardrobePresenceSnapshot? cachedWardrobe;

    public long OwnershipHits { get; private set; }

    public long OwnershipBuilds { get; private set; }

    public long WardrobeHits { get; private set; }

    public long WardrobeBuilds { get; private set; }

    public void Clear()
    {
        this.cachedData = null;
        this.cachedKey = default;
        this.cachedWardrobe = null;
        this.cachedWardrobeKey = default;
    }

    public WardrobePresenceSnapshot GetOrBuildWardrobe(
        WardrobePresenceCacheKey key,
        bool forceRefresh,
        Func<WardrobePresenceSnapshot> builder)
    {
        if (!forceRefresh
            && this.cachedWardrobe is not null
            && key.CabinetSynced
            && this.cachedWardrobeKey == key)
        {
            this.WardrobeHits++;
            return this.cachedWardrobe;
        }

        this.WardrobeBuilds++;
        var built = builder();
        if (key.CabinetSynced)
        {
            this.cachedWardrobeKey = key;
            this.cachedWardrobe = built;
        }
        else
        {
            this.cachedWardrobe = null;
        }

        return built;
    }

    public CharacterItemOwnershipSnapshot GetOrBuildOwnership(
        OwnershipCacheKey key,
        bool includeArmoireInLocations,
        bool includeDresserInLocations,
        bool forceRefresh,
        Func<long, CharacterItemOwnershipData> builder,
        Func<long>? getPostBuildSnapshotRevision = null)
    {
        if (!forceRefresh
            && this.cachedData is not null
            && this.cachedKey == key)
        {
            this.OwnershipHits++;
            return this.cachedData.GetView(includeArmoireInLocations, includeDresserInLocations);
        }

        this.OwnershipBuilds++;
        var version = this.nextVersion++;
        var built = builder(version);
        this.cachedKey = getPostBuildSnapshotRevision is not null
            ? key with { SnapshotRevision = getPostBuildSnapshotRevision() }
            : key;
        this.cachedData = built;
        return built.GetView(includeArmoireInLocations, includeDresserInLocations);
    }

    public static void PopulateFromSnapshot(
        CharacterInventorySnapshot snapshot,
        InventoryLiveContext liveContext,
        string? liveRetainerEquippedKey,
        Dictionary<uint, List<string>> locations,
        Dictionary<uint, int> quantities,
        out int cachedRetainerCount)
    {
        var retainerKeys = new HashSet<string>(StringComparer.Ordinal);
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

            if (container.Items.Count == 0)
            {
                continue;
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

                AddLocation(locations, stack.ItemId, label);
                AddQuantity(quantities, stack.ItemId, stack.Quantity);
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
            if (string.Equals(retKey, liveRetainerEquippedKey, StringComparison.Ordinal)
                || equippedSnap.ItemIds.Count == 0)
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
                if (itemId != 0)
                {
                    AddLocation(locations, itemId, eqLabel);
                    AddQuantity(quantities, itemId, 1);
                }
            }
        }

        cachedRetainerCount = retainerKeys.Count;
    }

    public static string FormatContainerLocation(ContainerSnapshot container) => container.Scope switch
    {
        InventoryScope.PlayerBag or InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag =>
            $"{InventoryKeys.GetScopeTitle(container.Scope)}第{container.Page}页",
        InventoryScope.Retainer => string.IsNullOrWhiteSpace(container.RetainerName)
            ? "雇员仓库"
            : $"雇员「{container.RetainerName}」",
        _ => "库存",
    };

    public static void AddLocation(Dictionary<uint, List<string>> map, uint itemId, string label)
    {
        if (!map.TryGetValue(itemId, out var labels))
        {
            labels = [label];
            map[itemId] = labels;
            return;
        }

        if (!labels.Contains(label))
        {
            labels.Add(label);
        }
    }

    public static void AddQuantity(Dictionary<uint, int> map, uint itemId, int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        map.TryGetValue(itemId, out var existing);
        map[itemId] = existing + amount;
    }
}
