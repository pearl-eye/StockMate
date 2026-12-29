using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Ipc;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed partial class InventoryScanningTests
{
    [Fact]
    public void QueryItems_UsesLatestEquipmentAfterClosingRetainerAndLeavingZone()
    {
        var now = DateTime.UtcNow;
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, now);
        coordinator.SwitchCharacter("a", "角色甲", now);
        coordinator.CommitArmoryAndEquipped([701u, 702u], now);
        Assert.True(coordinator.UpdateRetainerEquippedIfNeeded("r", "雇员", new(true, [801u, 802u]), now));

        var revision = coordinator.SnapshotRevision;
        coordinator.CommitArmoryAndEquipped([702u, 701u], now.AddSeconds(1));
        Assert.Equal(revision, coordinator.SnapshotRevision);
        Assert.Equal(now, coordinator.CurrentSnapshot!.ArmoryScannedAtUtc);

        // 查询 701 和 801 时已卸下这两件装备，另两件未查询的装备也要保留。
        coordinator.CommitArmoryAndEquipped([702u], now.AddSeconds(2));
        Assert.True(coordinator.UpdateRetainerEquippedIfNeeded("r", "雇员", new(true, [802u]), now.AddSeconds(2)));
        var response = StockMateIpcPlanner.BuildQueryItemsResponse(
            true, false, [701u, 702u, 801u, 802u], coordinator.CurrentSnapshot,
            _ => new IpcLiveContainerCounts(0, 0, false, 0, 0, 0, false, false, false, false, HasLiveArmory: false),
            liveRetainerMap: null, liveActiveRetainer: null);
        Assert.Equal(0, response.Items[0].Armory);
        Assert.Equal(1, response.Items[1].Armory);
        Assert.False(response.Items[2].RetainerEquipped);
        Assert.True(response.Items[3].RetainerEquipped);

        coordinator.CommitArmoryAndEquipped([], now.AddSeconds(3));
        Assert.True(coordinator.UpdateRetainerEquippedIfNeeded("r", "雇员", new(true, []), now.AddSeconds(3)));
        Assert.Empty(coordinator.CurrentSnapshot.ArmoryAndEquippedItemIds);
        Assert.Empty(coordinator.CurrentSnapshot.RetainerEquippedByKey["r"].ItemIds);
    }

    // 11. 玩家装备与兵装库变化 & 12. 多仓库物品持有位置更新
    [Fact]
    public void OwnershipCache_SharesSingleBuildAcrossViewsAndInvalidatesOnArmoryOrInventoryChanges()
    {
        var t0 = new DateTime(2026, 12, 29, 13, 30, 0, DateTimeKind.Utc);
        var ret1Key = InventoryKeys.AnonymizeId(101UL);
        var ret2Key = InventoryKeys.AnonymizeId(102UL);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            ArmoireScannedAtUtc = t0,
            ArmoireCabinetRowIds = [10u],
            GlamourDresserScannedAtUtc = t0,
            GlamourDresserItemIds = [8001u],
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1), Scope = InventoryScope.PlayerBag, Page = 1,
                    LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 1, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1), Scope = InventoryScope.SaddleBag, Page = 1,
                    LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 2, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(ret1Key, 1), Scope = InventoryScope.Retainer, Page = 1,
                    RetainerKey = ret1Key, RetainerName = "一号", LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 3, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(ret2Key, 1), Scope = InventoryScope.Retainer, Page = 1,
                    RetainerKey = ret2Key, RetainerName = "二号", LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 4, Slot = 0 }],
                },
            ],
            RetainerEquippedByKey = new Dictionary<string, RetainerEquippedSnapshot>(StringComparer.Ordinal)
            {
                [ret1Key] = new RetainerEquippedSnapshot { RetainerName = "一号", ScannedAtUtc = t0, ItemIds = [8002u] },
            },
        };

        var liveCtx = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            PremiumSaddleBagAvailable = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                [ret1Key] = new(ret1Key, "一号", 0, IsAvailable: true),
                [ret2Key] = new(ret2Key, "二号", 1, IsAvailable: false), // 停用雇员保留并标记(已停用)
            },
        };

        var ownershipCache = new CharacterItemOwnershipCache();
        var wardrobe = new WardrobePresenceSnapshot(
            cabinetDataLive: true,
            cabinetCachedAtUtc: t0,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: t0,
            armoireCabinetRowIds: new ReadOnlySetView<uint>([10u]),
            armoireItemIds: new ReadOnlySetView<uint>([8001u]),
            glamourDresserItemIds: new ReadOnlySetView<uint>([8001u]));

        CharacterItemOwnershipData Build(long version, bool equippedItem8003)
        {
            var locs = new Dictionary<uint, List<string>>();
            var qtys = new Dictionary<uint, int>();
            if (equippedItem8003)
            {
                CharacterItemOwnershipCache.AddLocation(locs, 8003u, "已装备");
                CharacterItemOwnershipCache.AddQuantity(qtys, 8003u, 1);
            }
            else
            {
                CharacterItemOwnershipCache.AddLocation(locs, 8003u, "兵装库");
                CharacterItemOwnershipCache.AddQuantity(qtys, 8003u, 1);
            }

            CharacterItemOwnershipCache.PopulateFromSnapshot(snapshot, liveCtx, null, locs, qtys, out var retCount);
            return new CharacterItemOwnershipData(version, wardrobe, retCount, locs, qtys);
        }

        var key1 = new OwnershipCacheKey(true, "charA", 1, InventoryLiveContextCache.ComputeSignature(liveCtx), null, true, t0, true, t0, ArmoryChangeVersion: 1, RetainerEquippedChangeVersion: 1, AllArmoryLoaded: true);

        // 成就页视图（不含收藏柜位置标签，含投影台）与特殊武器页视图（同时含收藏柜与投影台）共享同一次构建！
        var achView = ownershipCache.GetOrBuildOwnership(key1, includeArmoireInLocations: false, includeDresserInLocations: true, forceRefresh: false, v => Build(v, equippedItem8003: false));
        var swView = ownershipCache.GetOrBuildOwnership(key1, includeArmoireInLocations: true, includeDresserInLocations: true, forceRefresh: false, v => Build(v, equippedItem8003: false));

        Assert.Equal(1, ownershipCache.OwnershipBuilds);
        Assert.Equal(1, ownershipCache.OwnershipHits);
        Assert.Equal(achView.Version, swView.Version);

        var achLocs = achView.GetLocations(8001u);
        var swLocs = swView.GetLocations(8001u);
        Assert.DoesNotContain("收藏柜", achLocs);
        Assert.Contains("投影台", achLocs);
        Assert.Contains("收藏柜", swLocs);
        Assert.Contains("投影台", swLocs);
        Assert.Contains("背包第1页", swLocs);
        Assert.Contains("陆行鸟鞍囊第1页", swLocs);
        Assert.Contains("雇员「一号」", swLocs);
        Assert.Contains("雇员「二号」(已停用)", swLocs);
        Assert.Equal(10, swView.GetQuantity(8001u));
        Assert.Contains("雇员「一号」装备中", swView.GetLocations(8002u));
        Assert.Contains("兵装库", swView.GetLocations(8003u));

        // 玩家穿戴兵装库装备 -> ArmoryChangeVersion 递增 -> 缓存立即失效并反映新位置「已装备」。
        var key2 = key1 with { ArmoryChangeVersion = 2 };
        var afterEquip = ownershipCache.GetOrBuildOwnership(key2, true, true, forceRefresh: false, v => Build(v, equippedItem8003: true));
        Assert.Equal(2, ownershipCache.OwnershipBuilds);
        Assert.NotEqual(swView.Version, afterEquip.Version);
        Assert.Contains("已装备", afterEquip.GetLocations(8003u));
        Assert.DoesNotContain("兵装库", afterEquip.GetLocations(8003u));
    }

    [Fact]
    public void OwnershipCache_RetainerEquipmentLoadsAfterWarehouseWithoutInventoryEvent()
    {
        var cache = new CharacterItemOwnershipCache();
        var key = new OwnershipCacheKey(true, "charA", 1, 123, "ret1", false, default, false, default, 1, 1, true);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            RetainerEquippedByKey = new()
            {
                ["ret1"] = new RetainerEquippedSnapshot { RetainerName = "一号", ItemIds = [8002u] },
            },
        };

        CharacterItemOwnershipSnapshot Capture(OwnershipCacheKey current) =>
            cache.GetOrBuildOwnership(current, true, true, false, version =>
            {
                var locations = new Dictionary<uint, List<string>>();
                var quantities = new Dictionary<uint, int>();
                var liveKey = current.LiveRetainerEquippedKey;
                if (liveKey is not null)
                {
                    CharacterItemOwnershipCache.AddLocation(locations, 8003u, "雇员「一号」装备中");
                    CharacterItemOwnershipCache.AddQuantity(quantities, 8003u, 1);
                }

                CharacterItemOwnershipCache.PopulateFromSnapshot(snapshot, new InventoryLiveContext(), liveKey,
                    locations, quantities, out var count);
                return new CharacterItemOwnershipData(version, WardrobePresenceSnapshot.Empty, count, locations, quantities);
            });

        var cached = Capture(key);
        Assert.True(cached.OwnsItem(8002u));
        var ready = key with { RetainerEquipmentReadable = true };
        var live = Capture(ready);
        Assert.NotEqual(cached.Version, live.Version);
        Assert.False(live.OwnsItem(8002u));
        Assert.Contains("雇员「一号」装备中", live.GetLocations(8003u));
        Assert.Same(live, Capture(ready));
    }
}
