using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class OrganizationMultiRuleStorageTests
{
    private const string CharKey = "char_multi_01";
    private const string RetainerA = "aaaaaaaaaaaaaaaa";
    private const string RetainerB = "bbbbbbbbbbbbbbbb";
    private const string RetainerC = "cccccccccccccccc";

    [Fact]
    public void AssignRetainerToRule_AllowsSameStorageInMultipleRulesAndDeduplicatesWithinSingleRule()
    {
        var store = new RetainerOrganizationStore();
        var r1 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则一" });
        var r2 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则二" });

        Assert.True(store.AssignRetainerToRule(CharKey, RetainerA, r1.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, OrganizationStorageKeys.SaddleBagKey, r1.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, RetainerA, r2.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, OrganizationStorageKeys.SaddleBagKey, r2.RuleId));

        // 同一雇员和陆行鸟鞍囊可同时存在于两条规则，且各自保持单规则内唯一。
        Assert.Equal([RetainerA, OrganizationStorageKeys.SaddleBagKey], r1.AssignedRetainerKeys);
        Assert.Equal([RetainerA, OrganizationStorageKeys.SaddleBagKey], r2.AssignedRetainerKeys);

        // 重复追加到同一规则末尾不产生重复项且不触发变更。
        Assert.False(store.AssignRetainerToRule(CharKey, OrganizationStorageKeys.SaddleBagKey, r1.RuleId));
        Assert.Equal([RetainerA, OrganizationStorageKeys.SaddleBagKey], r1.AssignedRetainerKeys);

        // 在同一规则内调序仍正常工作。
        Assert.True(store.AssignRetainerToRule(CharKey, OrganizationStorageKeys.SaddleBagKey, r1.RuleId, insertIndex: 0));
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey, RetainerA], r1.AssignedRetainerKeys);

        var assignedRules = store.FindAssignedRules(CharKey, RetainerA);
        Assert.Equal([r1.RuleId, r2.RuleId], assignedRules.Select(static r => r.RuleId).ToArray());
    }

    [Fact]
    public void MoveRetainerBetweenRules_MovesFromSourceAndAvoidsDuplicateWhenTargetAlreadyHasStorage()
    {
        var store = new RetainerOrganizationStore();
        var r1 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则一" });
        var r2 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则二" });
        var r3 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则三" });

        Assert.True(store.AssignRetainerToRule(CharKey, RetainerA, r1.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, RetainerB, r2.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, RetainerA, r3.RuleId));

        // 从规则一移到规则二：仅从规则一移除并插入规则二，不影响规则三中的共享配置。
        Assert.True(store.MoveRetainerBetweenRules(CharKey, RetainerA, r1.RuleId, r2.RuleId, insertIndex: 0));
        Assert.Empty(r1.AssignedRetainerKeys);
        Assert.Equal([RetainerA, RetainerB], r2.AssignedRetainerKeys);
        Assert.Equal([RetainerA], r3.AssignedRetainerKeys);

        // 源规则与目标规则都已有雇员 A 时：从规则三移到规则二索引 1，移出规则三并在规则二调序，不重复。
        Assert.True(store.MoveRetainerBetweenRules(CharKey, RetainerA, r3.RuleId, r2.RuleId, insertIndex: 1));
        Assert.Empty(r3.AssignedRetainerKeys);
        Assert.Equal([RetainerB, RetainerA], r2.AssignedRetainerKeys);

        // 规则内拖拽调序（源规则等于目标规则）。
        Assert.True(store.MoveRetainerBetweenRules(CharKey, RetainerA, r2.RuleId, r2.RuleId, insertIndex: 0));
        Assert.Equal([RetainerA, RetainerB], r2.AssignedRetainerKeys);

        // 源规则与目标规则相同时，移动不在该规则内的仓库键应返回 false 且不得新增。
        Assert.False(store.MoveRetainerBetweenRules(CharKey, RetainerC, r2.RuleId, r2.RuleId, insertIndex: 0));
        Assert.Equal([RetainerA, RetainerB], r2.AssignedRetainerKeys);
    }

    [Fact]
    public void UnassignRetainerFromRule_OnlyRemovesFromSpecifiedRule()
    {
        var store = new RetainerOrganizationStore();
        var r1 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则一" });
        var r2 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则二" });

        Assert.True(store.AssignRetainerToRule(CharKey, RetainerA, r1.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, RetainerA, r2.RuleId));

        Assert.True(store.UnassignRetainerFromRule(CharKey, RetainerA, r1.RuleId));
        Assert.Empty(r1.AssignedRetainerKeys);
        Assert.Equal([RetainerA], r2.AssignedRetainerKeys);

        Assert.False(store.UnassignRetainerFromRule(CharKey, RetainerA, r1.RuleId));
        Assert.True(store.UnassignRetainer(CharKey, RetainerA));
        Assert.Empty(r2.AssignedRetainerKeys);
    }

    [Fact]
    public void NormalizeDictionary_PreservesSharedStorageAcrossRulesWhileDeduplicatingWithinEachRule()
    {
        var raw = new Dictionary<string, List<RetainerOrganizationRule>>(StringComparer.Ordinal)
        {
            [CharKey] =
            [
                new RetainerOrganizationRule
                {
                    RuleId = "r1",
                    Name = "规则一",
                    RuleVersion = RetainerOrganizationRule.CurrentRuleVersion,
                    IncludeCraftingMaterials = true,
                    AssignedRetainerKeys = [RetainerA, RetainerA, RetainerB],
                },
                new RetainerOrganizationRule
                {
                    RuleId = "r2",
                    Name = "规则二",
                    RuleVersion = RetainerOrganizationRule.CurrentRuleVersion,
                    IncludeCraftingMaterials = true,
                    AssignedRetainerKeys = [RetainerA, RetainerC, RetainerC],
                },
            ],
        };

        var normalized = RetainerOrganizationStore.NormalizeDictionary(raw);
        var rules = normalized[CharKey];
        Assert.Equal(2, rules.Count);
        Assert.Equal([RetainerA, RetainerB], rules[0].AssignedRetainerKeys);
        Assert.Equal([RetainerA, RetainerC], rules[1].AssignedRetainerKeys);

        // 通过 AddRule 加入带有已用仓库的模板时同样保留共享配置并仅在单规则内去重。
        var store = new RetainerOrganizationStore(normalized);
        var r3 = store.AddRule(CharKey, new RetainerOrganizationRule
        {
            Name = "规则三",
            AssignedRetainerKeys = [RetainerA, RetainerB, RetainerA],
        });
        Assert.Equal([RetainerA, RetainerB], r3.AssignedRetainerKeys);
    }

    [Fact]
    public void SwapRetainerAssignments_SwapsAcrossMultipleRulesAndExchangesPositionsWithinSharedRule()
    {
        var store = new RetainerOrganizationStore();
        var r1 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则一", AssignedRetainerKeys = [RetainerA, RetainerC] });
        var r2 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则二", AssignedRetainerKeys = [RetainerA, RetainerC, RetainerB] });
        var r3 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则三", AssignedRetainerKeys = [RetainerB] });

        Assert.True(store.SwapRetainerAssignments(CharKey, RetainerA, RetainerB));

        Assert.Equal([RetainerB, RetainerC], r1.AssignedRetainerKeys);
        Assert.Equal([RetainerB, RetainerC, RetainerA], r2.AssignedRetainerKeys);
        Assert.Equal([RetainerA], r3.AssignedRetainerKeys);
    }

    [Fact]
    public void BuildPlan_SharedRetainerAtCapacity_HigherPriorityRuleFillsFirstEvenOverLowerRuleBagItems()
    {
        var filler = CreateFillerStacks(174, startItemId: 50000u);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                .. BuildRetainerPages(RetainerA, "雇员A", 0, filler),
                MakeRetainerPage(RetainerB, "雇员B", 1, 1, [MakeStack(1001, "高优先矿石", 10, 0)]),
                MakeBagPage(1, [MakeStack(1002, "低优先鱼饵", 99, 0)]),
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            MakeTarget(RetainerA, "雇员A", 0, 174),
            MakeTarget(RetainerB, "雇员B", 1, 1),
        };
        var r1 = MakePinnedRule("r1", "矿石", [1001u], [RetainerA]);
        var r2 = MakePinnedRule("r2", "鱼饵", [1002u], [RetainerA]);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.All,
            [r1, r2],
            snapshot,
            targets,
            MakeFact);

        var move1 = Assert.Single(plan.Moves, m => m.ItemId == 1001u);
        Assert.True(move1.CanExecute);
        Assert.Equal(RetainerA, move1.TargetRetainerKey);
        Assert.Equal("r1", move1.MatchedRuleId);

        var move2 = Assert.Single(plan.Moves, m => m.ItemId == 1002u);
        Assert.False(move2.CanExecute);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, move2.Effect);
        Assert.Equal("r2", move2.MatchedRuleId);
    }

    [Fact]
    public void BuildPlan_SharedRetainer_ItemsMatchingLowerRuleAlreadyInPlaceStayUntouched()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                MakeRetainerPage(RetainerA, "雇员A", 1, 0, [MakeStack(1002, "鱼饵", 25, 0)]),
                MakeBagPage(1, [MakeStack(1001, "矿石", 10, 0)]),
            ],
        };

        var targets = new List<OrganizationStorageTarget> { MakeTarget(RetainerA, "雇员A", 0, 1) };
        var r1 = MakePinnedRule("r1", "矿石", [1001u], [RetainerA]);
        var r2 = MakePinnedRule("r2", "鱼饵", [1002u], [RetainerA]);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.All,
            [r1, r2],
            snapshot,
            targets,
            MakeFact);

        Assert.Equal(1, plan.AlreadyInPlaceCount);
        var move = Assert.Single(plan.Moves);
        Assert.Equal(1001u, move.ItemId);
        Assert.Equal(RetainerA, move.TargetRetainerKey);
    }

    [Fact]
    public void BuildPlan_SharedRetainer_MultiRoundDepartureFreedSlotsGoToHigherPriorityRuleFirst()
    {
        var filler = CreateFillerStacks(174, startItemId: 51000u);
        filler.Add(MakeStack(1003, "迁出物品", 10, 174));
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                .. BuildRetainerPages(RetainerA, "雇员A", 0, filler),
                MakeRetainerPage(RetainerB, "雇员B", 1, 1, [MakeStack(1001, "高优先矿石", 5, 0)]),
                MakeRetainerPage(RetainerC, "雇员C", 1, 2, []),
                MakeBagPage(1, [MakeStack(1002, "低优先鱼饵", 50, 0)]),
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            MakeTarget(RetainerA, "雇员A", 0, 175),
            MakeTarget(RetainerB, "雇员B", 1, 1),
            MakeTarget(RetainerC, "雇员C", 2, 0),
        };
        var r1 = MakePinnedRule("r1", "矿石", [1001u], [RetainerA]);
        var r2 = MakePinnedRule("r2", "鱼饵", [1002u], [RetainerA]);
        var r3 = MakePinnedRule("r3", "迁出仓", [1003u], [RetainerC]);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.All,
            [r1, r2, r3],
            snapshot,
            targets,
            MakeFact);

        var move3 = Assert.Single(plan.Moves, m => m.ItemId == 1003u);
        Assert.True(move3.CanExecute);
        Assert.Equal(0, move3.ExecutionOrder);
        Assert.Equal(RetainerC, move3.TargetRetainerKey);

        var move1 = Assert.Single(plan.Moves, m => m.ItemId == 1001u);
        Assert.True(move1.CanExecute);
        Assert.Equal(1, move1.ExecutionOrder);
        Assert.Equal(RetainerA, move1.TargetRetainerKey);

        var move2 = Assert.Single(plan.Moves, m => m.ItemId == 1002u);
        Assert.False(move2.CanExecute);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, move2.Effect);
    }

    [Fact]
    public void BuildPlan_SharedRetainer_OverflowAccountingSeparatesByRuleAndProjectsAllAssignedRules()
    {
        var filler = CreateFillerStacks(174, startItemId: 52000u);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                .. BuildRetainerPages(RetainerA, "雇员A", 0, filler),
                MakeRetainerPage(RetainerB, "雇员B", 1, 1, []),
                MakeBagPage(1,
                [
                    MakeStack(1001, "矿石", 999, 0),
                    MakeStack(1001, "矿石", 500, 1),
                    MakeStack(1002, "鱼饵", 30, 2),
                    MakeStack(1003, "杂货", 10, 3),
                ]),
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            MakeTarget(RetainerA, "雇员A", 0, 174),
            MakeTarget(RetainerB, "雇员B", 1, 0),
        };
        var r1 = MakePinnedRule("r1", "矿石", [1001u], [RetainerA]);
        var r2 = MakePinnedRule("r2", "鱼饵", [1002u], [RetainerA, RetainerB]);
        var r3 = MakePinnedRule("r3", "杂货", [1003u], [RetainerA]);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.PlayerBag,
            [r1, r2, r3],
            snapshot,
            targets,
            MakeFact);

        // 规则 2 的鱼饵自动顺延至雇员 B
        var move2 = Assert.Single(plan.Moves, m => m.ItemId == 1002u);
        Assert.True(move2.CanExecute);
        Assert.Equal(RetainerB, move2.TargetRetainerKey);

        // 规则 1 与规则 3 在雇员 A 上各自计 1 格缺口
        Assert.Equal(1, plan.OverflowByRuleId["r1"]);
        Assert.Equal(1, plan.OverflowByRuleId["r3"]);
        Assert.False(plan.OverflowByRuleId.ContainsKey("r2"));

        // 雇员 A 的容量投影列出全部 3 条所属规则
        var projA = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == RetainerA);
        Assert.True(projA.IsAssigned);
        Assert.Equal("r1", projA.AssignedRuleId);
        Assert.Equal("矿石、鱼饵、杂货", projA.AssignedRuleName);
        Assert.Equal(["r1", "r2", "r3"], projA.AssignedRuleIds);
        Assert.Equal(["矿石", "鱼饵", "杂货"], projA.AssignedRuleNames);
        Assert.Equal(2, projA.OverflowSlotCount);
    }

    [Fact]
    public void BuildPlan_SharedRetainerWithFullBag_UncontestedBagDepartureFreesTransitForHigherPriorityRule()
    {
        // 背包已占 139/140 格（仅剩 1 格，不足中转所需的 2 格），含规则 2 的鱼饵（目标共享雇员 A）与规则 3 的杂货（目标雇员 C）。
        // 雇员 B 含规则 1 的矿石（目标共享雇员 A，雇员 A 仅剩 1 格）。应先迁出杂货腾出背包，再由规则 1 占领雇员 A。
        var bagStacks = CreateFillerStacks(137, startItemId: 53000u);
        bagStacks.Add(MakeStack(1002, "低优先鱼饵", 50, 137));
        bagStacks.Add(MakeStack(1003, "不冲突杂货", 10, 138));
        var retainerAFiller = CreateFillerStacks(174, startItemId: 54000u);

        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                .. BuildBagPages(bagStacks),
                .. BuildRetainerPages(RetainerA, "雇员A", 0, retainerAFiller),
                MakeRetainerPage(RetainerB, "雇员B", 1, 1, [MakeStack(1001, "高优先矿石", 10, 0)]),
                MakeRetainerPage(RetainerC, "雇员C", 1, 2, []),
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            MakeTarget(RetainerA, "雇员A", 0, 174),
            MakeTarget(RetainerB, "雇员B", 1, 1),
            MakeTarget(RetainerC, "雇员C", 2, 0),
        };
        var r1 = MakePinnedRule("r1", "矿石", [1001u], [RetainerA]);
        var r2 = MakePinnedRule("r2", "鱼饵", [1002u], [RetainerA]);
        var r3 = MakePinnedRule("r3", "杂货", [1003u], [RetainerC]);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.All,
            [r1, r2, r3],
            snapshot,
            targets,
            MakeFact);

        var move3 = Assert.Single(plan.Moves, m => m.ItemId == 1003u);
        Assert.True(move3.CanExecute);
        Assert.Equal(0, move3.ExecutionOrder);

        var move1 = Assert.Single(plan.Moves, m => m.ItemId == 1001u);
        Assert.True(move1.CanExecute);
        Assert.Equal(1, move1.ExecutionOrder);
        Assert.Equal(RetainerA, move1.TargetRetainerKey);

        var move2 = Assert.Single(plan.Moves, m => m.ItemId == 1002u);
        Assert.False(move2.CanExecute);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, move2.Effect);
    }

    [Fact]
    public void BuildPlan_SharedRetainerWithFullBag_OnlyContestedBagItemStillDepartsWithoutDeadlock()
    {
        // 背包 139/140 且只有规则 2 的鱼饵可从背包迁出；若死锁拦截则两端均无法移动，允许鱼饵先迁出避免死锁。
        var bagStacks = CreateFillerStacks(138, startItemId: 55000u);
        bagStacks.Add(MakeStack(1002, "唯一可迁出鱼饵", 50, 138));
        var retainerAFiller = CreateFillerStacks(174, startItemId: 56000u);

        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                .. BuildBagPages(bagStacks),
                .. BuildRetainerPages(RetainerA, "雇员A", 0, retainerAFiller),
                MakeRetainerPage(RetainerB, "雇员B", 1, 1, [MakeStack(1001, "高优先矿石", 10, 0)]),
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            MakeTarget(RetainerA, "雇员A", 0, 174),
            MakeTarget(RetainerB, "雇员B", 1, 1),
        };
        var r1 = MakePinnedRule("r1", "矿石", [1001u], [RetainerA]);
        var r2 = MakePinnedRule("r2", "鱼饵", [1002u], [RetainerA]);

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.All,
            [r1, r2],
            snapshot,
            targets,
            MakeFact);

        var move2 = Assert.Single(plan.Moves, m => m.ItemId == 1002u);
        Assert.True(move2.CanExecute);
        Assert.Equal(RetainerA, move2.TargetRetainerKey);

        var move1 = Assert.Single(plan.Moves, m => m.ItemId == 1001u);
        Assert.False(move1.CanExecute);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, move1.Effect);
    }

    private static List<ContainerSnapshot> BuildBagPages(List<ItemStackSnapshot> allStacks)
    {
        var pages = new List<ContainerSnapshot>(4);
        for (var page = 1; page <= 4; page++)
        {
            var start = (page - 1) * 35;
            var slice = start < allStacks.Count
                ? allStacks.Skip(start).Take(35).Select((s, idx) => new ItemStackSnapshot
                {
                    ItemId = s.ItemId,
                    ItemName = s.ItemName,
                    Quantity = s.Quantity,
                    Slot = idx,
                }).ToList()
                : [];
            pages.Add(MakeBagPage(page, slice));
        }

        return pages;
    }

    private static RetainerOrganizationRule MakePinnedRule(string id, string name, List<uint> items, List<string> storages) =>
        new()
        {
            RuleId = id,
            Name = name,
            Enabled = true,
            RuleVersion = RetainerOrganizationRule.CurrentRuleVersion,
            ItemScope = RuleItemScope.AllItems,
            TargetItemIds = items,
            AssignedRetainerKeys = storages,
        };

    private static OrganizationStorageTarget MakeTarget(string key, string name, int order, int used) =>
        new(
            key,
            InventoryScope.Retainer,
            name,
            order,
            IsAvailable: true,
            MaxSlots: OrganizationStorageKeys.RetainerMaxSlots,
            CachedItemCount: used,
            LastScannedAtUtc: DateTime.UtcNow,
            IsScannedThisSession: true);

    private static OrganizationItemFact MakeFact(uint itemId) =>
        new(
            itemId,
            $"物品{itemId}",
            0u,
            999u,
            61u,
            IsMaterialInScope: false,
            MaterialUsageSummary.Empty,
            [],
            RuleVerdict.PendingReview,
            IsWhitelisted: false,
            WhitelistNote: string.Empty,
            DifficultyScore: 0d);

    private static ItemStackSnapshot MakeStack(uint itemId, string name, int qty, int slot) =>
        new() { ItemId = itemId, ItemName = name, Quantity = qty, Slot = slot };

    private static List<ItemStackSnapshot> CreateFillerStacks(int count, uint startItemId)
    {
        var list = new List<ItemStackSnapshot>(count);
        for (var i = 0; i < count; i++)
        {
            list.Add(MakeStack(startItemId + (uint)i, $"占位{i}", 1, i));
        }

        return list;
    }

    private static List<ContainerSnapshot> BuildRetainerPages(string key, string name, int order, List<ItemStackSnapshot> allStacks)
    {
        var pages = new List<ContainerSnapshot>(7);
        for (var page = 1; page <= 7; page++)
        {
            var start = (page - 1) * 25;
            var slice = start < allStacks.Count
                ? allStacks.Skip(start).Take(25).Select((s, idx) => new ItemStackSnapshot
                {
                    ItemId = s.ItemId,
                    ItemName = s.ItemName,
                    Quantity = s.Quantity,
                    Slot = idx,
                }).ToList()
                : [];
            pages.Add(MakeRetainerPage(key, name, page, order, slice));
        }

        return pages;
    }

    private static ContainerSnapshot MakeRetainerPage(string key, string name, int page, int order, List<ItemStackSnapshot> items) =>
        new()
        {
            ContainerKey = InventoryKeys.RetainerPage(key, page),
            Scope = InventoryScope.Retainer,
            Page = page,
            RetainerKey = key,
            RetainerName = name,
            RetainerOrder = order,
            LastScannedAtUtc = DateTime.UtcNow,
            HasCollectableMetadata = true,
            Items = items,
        };

    private static ContainerSnapshot MakeBagPage(int page, List<ItemStackSnapshot> items) =>
        new()
        {
            ContainerKey = InventoryKeys.PlayerBag(page),
            Scope = InventoryScope.PlayerBag,
            Page = page,
            LastScannedAtUtc = DateTime.UtcNow,
            HasCollectableMetadata = true,
            Items = items,
        };
}
