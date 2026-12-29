using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class OrganizationPoolTests
{
    private const string CharKey = "char0001";
    private const string RetainerKeyA = "0123456789abcdef";
    private const string RetainerKeyB = "fedcba9876543210";

    [Fact]
    public void StorageKeys_ResolveScopeCapacityAndNonCollision()
    {
        Assert.Equal(InventoryScope.SaddleBag, OrganizationStorageKeys.ResolveScope(OrganizationStorageKeys.SaddleBagKey));
        Assert.Equal(InventoryScope.PremiumSaddleBag, OrganizationStorageKeys.ResolveScope(OrganizationStorageKeys.PremiumSaddleBagKey));
        Assert.Equal(InventoryScope.Retainer, OrganizationStorageKeys.ResolveScope(RetainerKeyA));

        Assert.Equal(70, OrganizationStorageKeys.GetMaxSlots(OrganizationStorageKeys.SaddleBagKey));
        Assert.Equal(70, OrganizationStorageKeys.GetMaxSlots(OrganizationStorageKeys.PremiumSaddleBagKey));
        Assert.Equal(175, OrganizationStorageKeys.GetMaxSlots(RetainerKeyA));

        Assert.Equal("陆行鸟鞍囊", OrganizationStorageKeys.GetDisplayName(OrganizationStorageKeys.SaddleBagKey));
        Assert.Equal("高级陆行鸟鞍囊", OrganizationStorageKeys.GetDisplayName(OrganizationStorageKeys.PremiumSaddleBagKey));
        Assert.False(OrganizationStorageKeys.IsAnySaddleBagKey(InventoryKeys.AnonymizeId(123456789UL)));
    }

    [Fact]
    public void OrganizationStore_SupportsSharedAndMovedSaddleBagAssignmentsAcrossRules()
    {
        var store = new RetainerOrganizationStore();
        var r1 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则一" });
        var r2 = store.AddRule(CharKey, new RetainerOrganizationRule { Name = "规则二" });

        Assert.True(store.AssignRetainerToRule(CharKey, OrganizationStorageKeys.SaddleBagKey, r1.RuleId));
        Assert.True(store.AssignRetainerToRule(CharKey, RetainerKeyA, r1.RuleId));
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey, RetainerKeyA], r1.AssignedRetainerKeys);

        // 共享加入规则二时保留规则一中的关联。
        Assert.True(store.AssignRetainerToRule(CharKey, OrganizationStorageKeys.SaddleBagKey, r2.RuleId));
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey, RetainerKeyA], r1.AssignedRetainerKeys);
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey], r2.AssignedRetainerKeys);

        var exportedShared = store.ExportDictionary();
        var reloadedShared = new RetainerOrganizationStore(exportedShared);
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey, RetainerKeyA], reloadedShared.GetRules(CharKey)[0].AssignedRetainerKeys);
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey], reloadedShared.GetRules(CharKey)[1].AssignedRetainerKeys);

        // 显式规则间移动时从规则一移出并归入规则二（且不重复）。
        Assert.True(store.MoveRetainerBetweenRules(CharKey, OrganizationStorageKeys.SaddleBagKey, r1.RuleId, r2.RuleId));
        Assert.Equal([RetainerKeyA], r1.AssignedRetainerKeys);
        Assert.Equal([OrganizationStorageKeys.SaddleBagKey], r2.AssignedRetainerKeys);
    }

    [Fact]
    public void BuildPlan_BagToSaddleBag_Respects70SlotLimitAndOverflowsToNextRetainer()
    {
        // 陆行鸟鞍囊已有 69 格非制作材料，只剩 1 格空位；背包有 2 种制作材料，规则顺序为 [陆行鸟鞍囊, 雇员A]
        var saddleItems = Enumerable.Range(0, 69)
            .Select(i => new ItemStackSnapshot { ItemId = (uint)(9000 + i), Quantity = 1, Slot = i })
            .ToList();
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1),
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    Items = saddleItems.Take(35).ToList(),
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 2),
                    Scope = InventoryScope.SaddleBag,
                    Page = 2,
                    Items = saddleItems.Skip(35).ToList(),
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 1001, Quantity = 50, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 1002, Quantity = 20, Slot = 1 },
                    ],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 10),
            CreateSaddleTarget(false, 69, isAvailable: true),
        };
        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "常用材料",
            AssignedRetainerKeys = [OrganizationStorageKeys.SaddleBagKey, RetainerKeyA],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationPlanMode.BagToRetainers,
            [rule],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: id is 1001 or 1002));

        Assert.Equal(2, plan.TotalActionableMoves);
        Assert.Equal(0, plan.TotalOverflowMoves);

        var move1001 = Assert.Single(plan.Moves, m => m.ItemId == 1001);
        var move1002 = Assert.Single(plan.Moves, m => m.ItemId == 1002);
        Assert.Equal(OrganizationStorageKeys.SaddleBagKey, move1001.TargetRetainerKey);
        Assert.Equal(InventoryScope.SaddleBag, move1001.TargetScope);
        Assert.Equal(RetainerKeyA, move1002.TargetRetainerKey);
        Assert.Equal(InventoryScope.Retainer, move1002.TargetScope);

        var saddleProj = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == OrganizationStorageKeys.SaddleBagKey);
        Assert.Equal(InventoryScope.SaddleBag, saddleProj.Scope);
        Assert.Equal(70, saddleProj.MaxSlots);
        Assert.Equal(69, saddleProj.CurrentUsedSlots);
        Assert.Equal(70, saddleProj.ProjectedUsedSlots);
        Assert.False(saddleProj.IsOverCapacity);

        var retProj = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == RetainerKeyA);
        Assert.Equal(175, retProj.MaxSlots);
        Assert.Equal(1, retProj.InboundNewSlots);
    }

    [Fact]
    public void BuildPlan_BagToSaddleBag_StacksIntoExistingPartialStackAtZeroNewSlots()
    {
        // 陆行鸟鞍囊 70/70 满格，但包含一组未满堆叠（1001 × 10）；背包的 1001 × 20 应直接合并而不触发满仓
        var saddleItems = Enumerable.Range(0, 69)
            .Select(i => new ItemStackSnapshot { ItemId = (uint)(9000 + i), Quantity = 1, Slot = i })
            .ToList();
        saddleItems.Add(new ItemStackSnapshot { ItemId = 1001, Quantity = 10, Slot = 69 });

        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1),
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    Items = saddleItems,
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items = [new ItemStackSnapshot { ItemId = 1001, Quantity = 20, Slot = 0 }],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget> { CreateSaddleTarget(false, 70, isAvailable: true) };
        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "鸟包暂存",
            AssignedRetainerKeys = [OrganizationStorageKeys.SaddleBagKey],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationPlanMode.BagToRetainers,
            [rule],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: id == 1001));

        var move = Assert.Single(plan.Moves);
        Assert.True(move.CanExecute);
        Assert.Equal(OrganizationMoveEffect.StackIntoExisting, move.Effect);
        Assert.Equal(0, move.EstimatedNewTargetSlots);
        Assert.Equal(InventoryScope.SaddleBag, move.TargetScope);

        var saddleProj = Assert.Single(plan.RetainerProjections);
        Assert.Equal(70, saddleProj.ProjectedUsedSlots);
        Assert.Equal(1, saddleProj.InboundStackedGroups);
        Assert.Equal(0, saddleProj.OverflowSlotCount);
    }

    [Fact]
    public void BuildPlan_CrossStorageReorganize_MovesBetweenSaddleBagAndRetainerAndKeepsSamePoolInPlace()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1),
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    Items =
                    [
                        // 1001 属于规则一（雇员A），在陆行鸟鞍囊中应迁往雇员A
                        new ItemStackSnapshot { ItemId = 1001, Quantity = 10, Slot = 0 },
                        // 1002 属于规则二（陆行鸟鞍囊 + 雇员B 共享），已在正确池中不动
                        new ItemStackSnapshot { ItemId = 1002, Quantity = 10, Slot = 1 },
                    ],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(RetainerKeyA, 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = RetainerKeyA,
                    RetainerName = "雇员A",
                    Items =
                    [
                        // 1002 属于规则二（陆行鸟鞍囊优先），在雇员A中应迁往陆行鸟鞍囊
                        new ItemStackSnapshot { ItemId = 1002, Quantity = 15, Slot = 0 },
                    ],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 1),
            CreateRetainerTarget(RetainerKeyB, "雇员B", 1, 0),
            CreateSaddleTarget(false, 2, isAvailable: true),
        };

        var rule1 = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "金属石材",
            MaterialCategories = [MaterialCategoryGroup.MetalStone],
            AssignedRetainerKeys = [RetainerKeyA],
        };
        var rule2 = new RetainerOrganizationRule
        {
            RuleId = "r2",
            Name = "木材",
            MaterialCategories = [MaterialCategoryGroup.Lumber],
            AssignedRetainerKeys = [OrganizationStorageKeys.SaddleBagKey, RetainerKeyB],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationPlanMode.CrossRetainerReorganize,
            [rule1, rule2],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: true, uiCategoryId: id == 1001 ? 48u : 50u));

        Assert.Equal(1, plan.AlreadyInPlaceCount);
        Assert.Equal(2, plan.TotalActionableMoves);

        var saddleToRetainer = Assert.Single(plan.Moves, m => m.ItemId == 1001);
        Assert.Equal(InventoryScope.SaddleBag, saddleToRetainer.SourceScope);
        Assert.Equal(OrganizationStorageKeys.SaddleBagKey, saddleToRetainer.SourceRetainerKey);
        Assert.Equal(InventoryScope.Retainer, saddleToRetainer.TargetScope);
        Assert.Equal(RetainerKeyA, saddleToRetainer.TargetRetainerKey);

        var retainerToSaddle = Assert.Single(plan.Moves, m => m.ItemId == 1002);
        Assert.Equal(InventoryScope.Retainer, retainerToSaddle.SourceScope);
        Assert.Equal(RetainerKeyA, retainerToSaddle.SourceRetainerKey);
        Assert.Equal(InventoryScope.SaddleBag, retainerToSaddle.TargetScope);
        Assert.Equal(OrganizationStorageKeys.SaddleBagKey, retainerToSaddle.TargetRetainerKey);
        Assert.Equal(OrganizationMoveEffect.StackIntoExisting, retainerToSaddle.Effect);

        var saddleProj = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == OrganizationStorageKeys.SaddleBagKey);
        Assert.Equal(2, saddleProj.CurrentUsedSlots);
        Assert.Equal(1, saddleProj.OutboundSlots);
        Assert.Equal(0, saddleProj.InboundNewSlots);
        Assert.Equal(1, saddleProj.InboundStackedGroups);
        Assert.Equal(1, saddleProj.ProjectedUsedSlots);
    }

    [Fact]
    public void BuildPlan_TargetPoolFull_RollsBackSaddleBagOutboundSlots()
    {
        // 雇员A 已满 175 格；陆行鸟鞍囊中有 1 格应迁往雇员A的材料，满仓时应回滚陆行鸟鞍囊的迁出计数
        var fullRetainerItems = Enumerable.Range(0, 175)
            .Select(i => new ItemStackSnapshot { ItemId = (uint)(8000 + i), Quantity = 1, Slot = i })
            .ToList();
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(RetainerKeyA, 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = RetainerKeyA,
                    RetainerName = "雇员A",
                    Items = fullRetainerItems,
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1),
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    Items = [new ItemStackSnapshot { ItemId = 1001, Quantity = 5, Slot = 0 }],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 175),
            CreateSaddleTarget(false, 1, isAvailable: true),
        };
        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "雇员A规则",
            AssignedRetainerKeys = [RetainerKeyA],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationPlanMode.CrossRetainerReorganize,
            [rule],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: id == 1001));

        var overflowMove = Assert.Single(plan.Moves);
        Assert.False(overflowMove.CanExecute);
        Assert.Equal(OrganizationMoveEffect.TargetPoolFull, overflowMove.Effect);

        var saddleProj = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == OrganizationStorageKeys.SaddleBagKey);
        Assert.Equal(1, saddleProj.CurrentUsedSlots);
        Assert.Equal(0, saddleProj.OutboundSlots);
        Assert.Equal(1, saddleProj.ProjectedUsedSlots);
    }

    [Fact]
    public void BuildPlan_UnavailablePremiumSaddleBag_NeitherReceivesNorOutputsItems()
    {
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(true, 1),
                    Scope = InventoryScope.PremiumSaddleBag,
                    Page = 1,
                    Items = [new ItemStackSnapshot { ItemId = 1001, Quantity = 5, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items = [new ItemStackSnapshot { ItemId = 1002, Quantity = 5, Slot = 0 }],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 0),
            CreateSaddleTarget(true, 1, isAvailable: false),
        };
        var ruleForPremium = new RetainerOrganizationRule
        {
            RuleId = "rPrem",
            Name = "高级鞍囊规则",
            MaterialCategories = [MaterialCategoryGroup.Lumber],
            AssignedRetainerKeys = [OrganizationStorageKeys.PremiumSaddleBagKey],
        };
        var ruleForRetainer = new RetainerOrganizationRule
        {
            RuleId = "rRet",
            Name = "雇员规则",
            MaterialCategories = [MaterialCategoryGroup.MetalStone],
            AssignedRetainerKeys = [RetainerKeyA],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationPlanMode.CrossRetainerReorganize,
            [ruleForPremium, ruleForRetainer],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: true, uiCategoryId: id == 1001 ? 48u : 50u));

        // 1001 在不可用的高级陆行鸟鞍囊里不迁出；1002 仅匹配不可用的高级陆行鸟鞍囊规则不产生移动
        Assert.Empty(plan.Moves);

        var premProj = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == OrganizationStorageKeys.PremiumSaddleBagKey);
        Assert.False(premProj.IsAvailable);
        Assert.Equal(70, premProj.MaxSlots);
        Assert.Equal(1, premProj.CurrentUsedSlots);
        Assert.Equal(1, premProj.ProjectedUsedSlots);
    }

    [Fact]
    public void BuildPlan_SourceScopes_SaddleBagOnly_MovesOnlySaddleBagAndStacksIntoRetainer()
    {
        var snapshot = CreateFourScopeSnapshot();
        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 1),
            CreateRetainerTarget(RetainerKeyB, "雇员B", 1, 1),
            CreateSaddleTarget(false, 1, isAvailable: true),
            CreateSaddleTarget(true, 1, isAvailable: true),
        };
        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "集中存入雇员A",
            AssignedRetainerKeys = [RetainerKeyA],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.SaddleBag,
            [rule],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: true));

        var move = Assert.Single(plan.Moves);
        Assert.Equal(1002u, move.ItemId);
        Assert.Equal(InventoryScope.SaddleBag, move.SourceScope);
        Assert.Equal(RetainerKeyA, move.TargetRetainerKey);
        Assert.Equal(OrganizationMoveEffect.StackIntoExisting, move.Effect);
        Assert.Equal(0, move.EstimatedNewTargetSlots);

        var retBProj = Assert.Single(plan.RetainerProjections, p => p.RetainerKey == RetainerKeyB);
        Assert.Equal(0, retBProj.OutboundSlots);
        Assert.Equal(1, retBProj.ProjectedUsedSlots);
    }

    [Fact]
    public void BuildPlan_SourceScopes_BagAndSaddleBag_LeavesRetainersAndPremiumUntouched()
    {
        var snapshot = CreateFourScopeSnapshot();
        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 1),
            CreateRetainerTarget(RetainerKeyB, "雇员B", 1, 1),
            CreateSaddleTarget(false, 1, isAvailable: true),
            CreateSaddleTarget(true, 1, isAvailable: true),
        };
        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "集中存入雇员A",
            AssignedRetainerKeys = [RetainerKeyA],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.PlayerBag | OrganizationSourceScopes.SaddleBag,
            [rule],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: true));

        Assert.Equal(2, plan.TotalActionableMoves);
        Assert.Contains(plan.Moves, m => m.ItemId == 1001u && m.SourceScope == InventoryScope.PlayerBag);
        Assert.Contains(plan.Moves, m => m.ItemId == 1002u && m.SourceScope == InventoryScope.SaddleBag);
        Assert.DoesNotContain(plan.Moves, m => m.SourceScope is InventoryScope.PremiumSaddleBag or InventoryScope.Retainer);
    }

    [Fact]
    public void BuildPlan_SourceScopes_None_ProducesEmptyMovesWithAccurateCurrentSlots()
    {
        var snapshot = CreateFourScopeSnapshot();
        var targets = new List<OrganizationStorageTarget>
        {
            CreateRetainerTarget(RetainerKeyA, "雇员A", 0, 1),
            CreateRetainerTarget(RetainerKeyB, "雇员B", 1, 1),
            CreateSaddleTarget(false, 1, isAvailable: true),
            CreateSaddleTarget(true, 1, isAvailable: true),
        };
        var rule = new RetainerOrganizationRule
        {
            RuleId = "r1",
            Name = "集中存入雇员A",
            AssignedRetainerKeys = [RetainerKeyA],
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.None,
            [rule],
            snapshot,
            targets,
            id => CreateFact(id, isMaterial: true));

        Assert.Empty(plan.Moves);
        Assert.Equal(0, plan.AlreadyInPlaceCount);
        Assert.Equal(0, plan.UnmatchedMaterialCount);
        Assert.All(plan.RetainerProjections, p =>
        {
            Assert.Equal(1, p.CurrentUsedSlots);
            Assert.Equal(1, p.ProjectedUsedSlots);
            Assert.Equal(0, p.OutboundSlots);
            Assert.Equal(0, p.InboundNewSlots);
        });
    }

    [Fact]
    public void SourceScopesHelper_FormatsLabelsAndMapsPlanModes()
    {
        Assert.Equal("未选择来源", OrganizationSourceScopesHelper.FormatLabel(OrganizationSourceScopes.None));
        Assert.Equal("玩家背包、陆行鸟鞍囊", OrganizationSourceScopesHelper.FormatLabel(
            OrganizationSourceScopes.PlayerBag | OrganizationSourceScopes.SaddleBag));
        Assert.Equal("玩家背包、陆行鸟鞍囊、高级陆行鸟鞍囊、雇员仓库", OrganizationSourceScopesHelper.FormatLabel(OrganizationSourceScopes.All));

        Assert.Equal(OrganizationPlanMode.BagToRetainers, OrganizationSourceScopesHelper.ToPlanMode(OrganizationSourceScopes.PlayerBag));
        Assert.Equal(OrganizationPlanMode.CrossRetainerReorganize, OrganizationSourceScopesHelper.ToPlanMode(OrganizationSourceScopes.SaddleBag));
        Assert.Equal(OrganizationSourceScopes.PlayerBag, OrganizationSourceScopesHelper.FromPlanMode(OrganizationPlanMode.BagToRetainers, true));
        Assert.Equal(OrganizationSourceScopes.All, OrganizationSourceScopesHelper.FromPlanMode(OrganizationPlanMode.CrossRetainerReorganize, true));
        Assert.Equal(
            OrganizationSourceScopes.SaddleBag | OrganizationSourceScopes.PremiumSaddleBag | OrganizationSourceScopes.Retainer,
            OrganizationSourceScopesHelper.FromPlanMode(OrganizationPlanMode.CrossRetainerReorganize, false));
    }

    private static CharacterInventorySnapshot CreateFourScopeSnapshot() => new()
    {
        CharacterKey = CharKey,
        Containers =
        [
            new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.PlayerBag(1),
                Scope = InventoryScope.PlayerBag,
                Page = 1,
                Items = [new ItemStackSnapshot { ItemId = 1001, Quantity = 10, Slot = 0 }],
            },
            new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.SaddleBag(false, 1),
                Scope = InventoryScope.SaddleBag,
                Page = 1,
                Items = [new ItemStackSnapshot { ItemId = 1002, Quantity = 10, Slot = 0 }],
            },
            new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.SaddleBag(true, 1),
                Scope = InventoryScope.PremiumSaddleBag,
                Page = 1,
                Items = [new ItemStackSnapshot { ItemId = 1003, Quantity = 10, Slot = 0 }],
            },
            new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.RetainerPage(RetainerKeyA, 1),
                Scope = InventoryScope.Retainer,
                Page = 1,
                RetainerKey = RetainerKeyA,
                RetainerName = "雇员A",
                Items = [new ItemStackSnapshot { ItemId = 1002, Quantity = 5, Slot = 0 }],
            },
            new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.RetainerPage(RetainerKeyB, 1),
                Scope = InventoryScope.Retainer,
                Page = 1,
                RetainerKey = RetainerKeyB,
                RetainerName = "雇员B",
                Items = [new ItemStackSnapshot { ItemId = 1004, Quantity = 10, Slot = 0 }],
            },
        ],
    };

    private static OrganizationStorageTarget CreateRetainerTarget(string key, string name, int order, int used, bool isAvailable = true) =>
        new(key, InventoryScope.Retainer, name, order, isAvailable, OrganizationStorageKeys.RetainerMaxSlots, used, IsScannedThisSession: true);

    private static OrganizationStorageTarget CreateSaddleTarget(bool premium, int used, bool isAvailable) =>
        new(
            premium ? OrganizationStorageKeys.PremiumSaddleBagKey : OrganizationStorageKeys.SaddleBagKey,
            premium ? InventoryScope.PremiumSaddleBag : InventoryScope.SaddleBag,
            premium ? "高级陆行鸟鞍囊" : "陆行鸟鞍囊",
            premium ? 1001 : 1000,
            isAvailable,
            OrganizationStorageKeys.SaddleBagMaxSlots,
            used,
            IsScannedThisSession: true);

    private static OrganizationItemFact CreateFact(uint itemId, bool isMaterial, uint uiCategoryId = 48u) =>
        new(
            itemId,
            $"材料#{itemId}",
            0u,
            999u,
            uiCategoryId,
            isMaterial,
            MaterialUsageSummary.Empty,
            [],
            RuleVerdict.HighDifficulty,
            false,
            string.Empty,
            1.0d);
}
