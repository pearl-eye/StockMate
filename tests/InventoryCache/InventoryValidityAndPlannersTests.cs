using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Ipc;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryValidityAndPlannersTests
{
    private static readonly DateTime SessionStart = new(2026, 12, 29, 2, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OldTime = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime FreshTime = new(2026, 12, 29, 2, 5, 0, DateTimeKind.Utc);

    [Fact]
    public void IpcRetainerScan_OnlySkipsEmptyRosterWhenConfirmed()
    {
        var snapshot = new CharacterInventorySnapshot { CharacterKey = "charA" };
        var unavailable = new RetainerScanInfo(0, "ret1", "雇员甲", false, false, false, null, 0);
        var available = unavailable with { IsAvailable = true };
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(null, [], SessionStart, true));
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [], SessionStart, false));
        Assert.True(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [], SessionStart, true));
        Assert.True(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [unavailable], SessionStart, true));
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [available], SessionStart, true));
    }

    [Fact]
    public void IpcRetainerScan_RequiresAllAvailableRetainersInCurrentSession()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers = Enumerable.Range(1, InventoryValidityEvaluator.RetainerPageCount)
                .Select(page => new ContainerSnapshot
                {
                    Scope = InventoryScope.Retainer,
                    ContainerKey = InventoryKeys.RetainerPage("ret1", page),
                    RetainerKey = "ret1",
                    Page = page,
                    LastScannedAtUtc = FreshTime,
                    HasCollectableMetadata = true,
                }).ToList(),
        };
        var scanned = new RetainerScanInfo(0, "ret1", "雇员甲", true, false, true, FreshTime, 0);
        var other = new RetainerScanInfo(1, "ret2", "雇员乙", true, false, false, null, 0);
        Assert.True(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [scanned], SessionStart, true));
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [scanned, other], SessionStart, true));
        Assert.True(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [scanned, other with { IsAvailable = false }], SessionStart, true));
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [scanned], FreshTime.AddSeconds(1), true));
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [], SessionStart, false));
    }

    [Fact]
    public void PartialPageRefresh_IsNeverMarkedCurrentAcrossValidityRestockAndIpc()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                // 背包第 1 页已刷新，第 2 页仍是上次登录记录，第 3、4 页缺失。
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = FreshTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铁矿", Quantity = 10, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(2),
                    Scope = InventoryScope.PlayerBag,
                    Page = 2,
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铁矿", Quantity = 5, Slot = 0 }],
                },
                // 雇员仅第 1 页刷新，其余 6 页仍是历史记录。
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage("ret1", 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = "ret1",
                    RetainerName = "一号雇员",
                    LastScannedAtUtc = FreshTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铁矿", Quantity = 20, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage("ret1", 2),
                    Scope = InventoryScope.Retainer,
                    Page = 2,
                    RetainerKey = "ret1",
                    RetainerName = "一号雇员",
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = true,
                    Items = [],
                },
            ],
        };

        var liveContext = new InventoryLiveContext
        {
            SessionStartedAtUtc = SessionStart,
            RetainerListReady = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["ret1"] = new("ret1", "一号雇员", 0, IsAvailable: true),
            },
            PremiumSaddleBagAvailable = false,
        };

        var bagStatus = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.PlayerBag, null, liveContext);
        Assert.Equal(InventoryDataFreshness.Partial, bagStatus.Freshness);
        Assert.False(bagStatus.IsScannedThisSession);

        var retStatus = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.Retainer, "ret1", liveContext);
        Assert.Equal(InventoryDataFreshness.Partial, retStatus.Freshness);
        Assert.False(retStatus.IsScannedThisSession);

        var restock = RecipeRestockPlanner.Evaluate(
            recipeId: 1,
            resultItemId: 2000,
            resultName: "铁锭",
            resultIconId: 0,
            yieldPerCraft: 1,
            craftCount: 10,
            [new RecipeIngredientSpec(1001, 4, IsCrystal: false)],
            snapshot,
            new Dictionary<uint, int>(),
            DefaultMeta,
            liveContext: liveContext);

        var line = Assert.Single(restock.Materials);
        Assert.All(line.Sources, source =>
        {
            Assert.False(source.IsFreshThisSession);
            Assert.Equal(InventoryDataFreshness.Partial, source.Freshness);
        });

        var liveRetainerInfo = new RetainerScanInfo(0, "ret1", "一号雇员", true, false, true, FreshTime, 1);
        Assert.False(StockMateIpcPlanner.ComputeHasFreshRetainerScan(snapshot, [liveRetainerInfo], SessionStart, retainerListReady: true));
    }

    [Fact]
    public void DismissedRetainerUnavailableRetainerAndDisabledPremiumSaddleBag_AreExcludedFromRestockIpcAndStackAudit()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            ArmoryScannedAtUtc = FreshTime,
            ArmoryAndEquippedItemIds = [7777],
            RetainerEquippedByKey = new Dictionary<string, RetainerEquippedSnapshot>(StringComparer.Ordinal)
            {
                ["retActive"] = new() { RetainerName = "可用雇员", ScannedAtUtc = FreshTime, ItemIds = [8881] },
                ["retDismissed"] = new() { RetainerName = "已解雇雇员", ScannedAtUtc = OldTime, ItemIds = [8882] },
            },
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = FreshTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 5, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1),
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    LastScannedAtUtc = FreshTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 3, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(true, 1),
                    Scope = InventoryScope.PremiumSaddleBag,
                    Page = 1,
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 100, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage("retActive", 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = "retActive",
                    RetainerName = "可用雇员",
                    LastScannedAtUtc = FreshTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 10, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage("retExpired", 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = "retExpired",
                    RetainerName = "停用雇员",
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 200, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage("retDismissed", 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = "retDismissed",
                    RetainerName = "已解雇雇员",
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 300, Slot = 0 }],
                },
            ],
        };

        var liveContext = new InventoryLiveContext
        {
            SessionStartedAtUtc = SessionStart,
            RetainerListReady = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["retActive"] = new("retActive", "可用雇员", 0, IsAvailable: true),
                ["retExpired"] = new("retExpired", "停用雇员", 1, IsAvailable: false),
            },
            PremiumSaddleBagAvailable = false,
        };

        // 1) 配方备料：只统计背包(5) + 普通鞍囊(3) + 可用雇员(10) = 18，排除已解雇(300)、停用雇员(200)和停用高级鞍囊(100)。
        var restock = RecipeRestockPlanner.Evaluate(
            recipeId: 10,
            resultItemId: 2001,
            resultName: "铜锭",
            resultIconId: 0,
            yieldPerCraft: 1,
            craftCount: 10,
            [new RecipeIngredientSpec(1001, 2, IsCrystal: false)],
            snapshot,
            new Dictionary<uint, int>(),
            DefaultMeta,
            liveContext: liveContext);

        var mat = Assert.Single(restock.Materials);
        Assert.Equal(5, mat.BagQuantity);
        Assert.Equal(3, mat.SaddleBagQuantity);
        Assert.Equal(10, mat.RetainerQuantity);
        Assert.Equal(2, mat.Shortage);
        Assert.Equal(9, restock.TotalCraftableWithAllStock);
        var withdrawTasks = RecipeRestockPlanner.BuildWithdrawTasks(restock, DefaultMeta);
        var onlyTask = Assert.Single(withdrawTasks);
        Assert.Equal("retActive", onlyTask.RetainerKey);

        // 2) IPC 查询与提取规划：排除已解雇/停用雇员与停用高级鞍囊，且兵装库未加载时回退缓存。
        var ipcResp = StockMateIpcPlanner.BuildQueryItemsResponse(
            characterReady: true,
            hasFreshRetainerScan: false,
            [1001, 7777, 8881, 8882],
            snapshot,
            _ => new IpcLiveContainerCounts(
                BagNq: 0, BagHq: 0, HasLiveBag: false,
                Armory: 0, SaddleBagNq: 0, SaddleBagHq: 0,
                HasLiveSaddleBag: false, HasLivePremiumSaddleBag: false,
                LiveRetainerEquipped: false, GlamourOrArmoire: false,
                HasLiveArmory: false),
            liveContext: liveContext);

        var ipc1001 = Assert.Single(ipcResp.Items, x => x.ItemId == 1001);
        Assert.Equal(5, ipc1001.BagNq);
        Assert.Equal(3, ipc1001.SaddleBagNq);
        Assert.Equal(10, ipc1001.RetainerNq);
        Assert.Single(ipc1001.Retainers);
        Assert.Equal("可用雇员", ipc1001.Retainers[0].Name);

        var ipcArmory = Assert.Single(ipcResp.Items, x => x.ItemId == 7777);
        Assert.Equal(1, ipcArmory.Armory);
        Assert.True(Assert.Single(ipcResp.Items, x => x.ItemId == 8881).RetainerEquipped);
        Assert.False(Assert.Single(ipcResp.Items, x => x.ItemId == 8882).RetainerEquipped);

        var ipcSaddleTasks = StockMateIpcPlanner.BuildSaddleBagTasks(
            [new IpcWithdrawItemRequest { ItemId = 1001, Quantity = 50, IncludeSaddleBag = true }],
            snapshot,
            DefaultMeta,
            liveContext: liveContext);
        var saddleTask = Assert.Single(ipcSaddleTasks);
        Assert.Equal(InventoryScope.SaddleBag, saddleTask.Scope);
        Assert.Equal(3, saddleTask.QuantityNeeded);

        var ipcRetTasks = StockMateIpcPlanner.BuildRetainerTasks(
            [new IpcWithdrawItemRequest { ItemId = 1001, Quantity = 50 }],
            snapshot,
            DefaultMeta,
            liveContext: liveContext);
        var ipcRetTask = Assert.Single(ipcRetTasks);
        Assert.Equal("retActive", ipcRetTask.RetainerKey);
        Assert.Equal(10, ipcRetTask.QuantityNeeded);

        // 3) 分散堆叠体检：仅包含可用容器，排除已解雇/停用雇员与停用高级鞍囊。
        var audit = StackFragmentationAnalyzer.Analyze(snapshot, DefaultMeta, liveContext: liveContext);
        var mergeGroup = Assert.Single(audit.MergeableGroups);
        Assert.Equal(18, mergeGroup.TotalQuantity);
        Assert.DoesNotContain(mergeGroup.Locations, loc => loc.RetainerKey is "retExpired" or "retDismissed");
        Assert.DoesNotContain(mergeGroup.Locations, loc => loc.Scope == InventoryScope.PremiumSaddleBag);
    }

    [Fact]
    public void UnreadyRetainerManager_TreatsCachedRetainersAsUnconfirmedRatherThanDismissed()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage("ret1", 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = "ret1",
                    RetainerName = "缓存雇员",
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 15, Slot = 0 }],
                },
            ],
        };

        var unreadyContext = new InventoryLiveContext
        {
            SessionStartedAtUtc = SessionStart,
            RetainerListReady = false,
            LiveRetainers = null,
            PremiumSaddleBagAvailable = false,
        };

        var status = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.Retainer, "ret1", unreadyContext);
        Assert.Equal(InventoryContainerAvailability.Unconfirmed, status.Availability);
        Assert.Equal(InventoryDataFreshness.Unconfirmed, status.Freshness);

        var restock = RecipeRestockPlanner.Evaluate(
            1, 2001, "铜锭", 0, 1, 5,
            [new RecipeIngredientSpec(1001, 2, false)],
            snapshot,
            new Dictionary<uint, int>(),
            DefaultMeta,
            liveContext: unreadyContext);

        var line = Assert.Single(restock.Materials);
        Assert.Equal(15, line.RetainerQuantity);
        Assert.Equal(InventoryDataFreshness.Unconfirmed, line.Sources[0].Freshness);
        Assert.False(line.Sources[0].IsFreshThisSession);
    }

    [Fact]
    public void LegacyUnconfirmedCollectableItem_IsSafelySkippedInOrganizationAndCollectablesExcludedFromRestock()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = OldTime,
                    HasCollectableMetadata = false,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 5010, ItemName = "可选收藏品", Quantity = 1, IsCollectable = false, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 5011, ItemName = "普通材料", Quantity = 10, IsCollectable = false, Slot = 1 },
                        new ItemStackSnapshot { ItemId = 5012, ItemName = "已标收藏品", Quantity = 1, IsCollectable = true, Slot = 2 },
                    ],
                },
            ],
        };

        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "材料",
            AssignedRetainerKeys = ["ret1"],
        };
        var target = new OrganizationStorageTarget("ret1", InventoryScope.Retainer, "雇员甲", 0, true, 175, 0, IsScannedThisSession: true);

        OrganizationItemFact ResolveFact(uint id) => new(
            id,
            $"物品{id}",
            0,
            999,
            51,
            IsMaterialInScope: true,
            MaterialUsageSummary.Empty,
            [],
            RuleVerdict.HighDifficulty,
            false,
            string.Empty,
            CanBeCollectable: id == 5010);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.PlayerBag,
            [rule],
            snapshot,
            [target],
            ResolveFact);

        // 旧版未确认容器中的可选收藏品 5010 与已标记收藏品 5012 不应规划搬运，普通材料 5011 正常搬运。
        var move = Assert.Single(plan.Moves);
        Assert.Equal(5011u, move.ItemId);

        // 收藏品也不应计入配方备料可用数量。
        var restock = RecipeRestockPlanner.Evaluate(
            1, 9000, "成品", 0, 1, 1,
            [new RecipeIngredientSpec(5012, 1, false)],
            snapshot,
            new Dictionary<uint, int>(),
            DefaultMeta);
        Assert.Equal(0, restock.Materials[0].BagQuantity);
        Assert.Equal(1, restock.Materials[0].Shortage);
    }

    [Fact]
    public void IpcQueryItems_LiveActiveRetainerEquippedOverridesCachedEquippedWhilePreservingOtherRetainers()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            RetainerEquippedByKey = new Dictionary<string, RetainerEquippedSnapshot>(StringComparer.Ordinal)
            {
                ["retActive"] = new() { RetainerName = "当前雇员", ScannedAtUtc = OldTime, ItemIds = [9101] },
                ["retOther"] = new() { RetainerName = "其他雇员", ScannedAtUtc = OldTime, ItemIds = [9102] },
            },
        };

        var liveContext = new InventoryLiveContext
        {
            SessionStartedAtUtc = SessionStart,
            RetainerListReady = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["retActive"] = new("retActive", "当前雇员", 0, IsAvailable: true),
                ["retOther"] = new("retOther", "其他雇员", 1, IsAvailable: true),
            },
        };

        // 当前雇员已实时读取装备栏并确认已卸下 9101；其他雇员的缓存装备 9102 保持有效。
        var resp = StockMateIpcPlanner.BuildQueryItemsResponse(
            characterReady: true,
            hasFreshRetainerScan: false,
            [9101, 9102],
            snapshot,
            _ => new IpcLiveContainerCounts(
                BagNq: 0, BagHq: 0, HasLiveBag: true,
                Armory: 0, SaddleBagNq: 0, SaddleBagHq: 0,
                HasLiveSaddleBag: false, HasLivePremiumSaddleBag: false,
                LiveRetainerEquipped: false, GlamourOrArmoire: false,
                HasLiveArmory: true,
                HasLiveRetainerEquipped: true,
                LiveRetainerEquippedKey: "retActive"),
            liveContext: liveContext);

        Assert.False(Assert.Single(resp.Items, x => x.ItemId == 9101).RetainerEquipped);
        Assert.True(Assert.Single(resp.Items, x => x.ItemId == 9102).RetainerEquipped);
    }

    private static ItemMetadata DefaultMeta(uint id) => new(id, $"物品{id}", 0, 10, false, 999);
}
