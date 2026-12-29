using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class OrganizationRuleScopeTests
{
    private const string CharKey = "char_scope_01";
    private const string RetainerA = "aaaa1111bbbb2222";
    private const string RetainerB = "cccc3333dddd4444";

    [Fact]
    public void LegacyRuleJsonAutoMigratesToUnifiedV2WithCraftingMaterialsEnabledAndUnchangedBehavior()
    {
        const string legacyCatchAllJson = """
        {
          "RuleId": "legacy01",
          "Name": "老规则兜底",
          "Enabled": true,
          "AssignedRetainerKeys": ["aaaa1111bbbb2222"]
        }
        """;

        const string legacyFilteredJson = """
        {
          "RuleId": "legacy02",
          "Name": "7.x 限时金属",
          "Enabled": true,
          "AssignedRetainerKeys": ["cccc3333dddd4444"],
          "ExpansionBands": [7],
          "ExpansionMode": 0,
          "Sources": [2],
          "MaterialCategories": [1]
        }
        """;

        var used = new HashSet<string>(StringComparer.Ordinal);
        var migratedCatchAll = RetainerOrganizationRule.Normalize(
            JsonSerializer.Deserialize<RetainerOrganizationRule>(legacyCatchAllJson)!, used);
        var migratedFiltered = RetainerOrganizationRule.Normalize(
            JsonSerializer.Deserialize<RetainerOrganizationRule>(legacyFilteredJson)!, used);

        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, migratedCatchAll.RuleVersion);
        Assert.True(migratedCatchAll.IncludeCraftingMaterials);
        Assert.True(migratedCatchAll.HasAnyCondition);
        Assert.False(migratedCatchAll.MatchesNonMaterials);

        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, migratedFiltered.RuleVersion);
        Assert.True(migratedFiltered.IncludeCraftingMaterials);
        Assert.Equal([UsageExpansionBand.Dt7x], migratedFiltered.ExpansionBands);
        Assert.Equal([48u, 49u], migratedFiltered.CraftingSubCategoryIds);
        Assert.DoesNotContain(migratedFiltered.MaterialCategories, RetainerOrganizationRule.IsCraftingMaterialCategoryGroup);

        var craftMat = MakeFact(5106u, "铜矿", uiCat: 48u, isMaterial: true, itemLevel: 1u);
        var dtTimedMetal = MakeFact(44001u, "7.0 限时矿", uiCat: 48u, isMaterial: true, itemLevel: 690u,
            minLv: 95, maxLv: 100, sources: [AcquisitionSourceType.TimedGathering]);
        var fishBait = MakeFact(29717u, "万能拟饵", uiCat: 33u, isMaterial: false, itemLevel: 1u);

        Assert.True(RetainerOrganizationPlanner.MatchesRule(migratedCatchAll, craftMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(migratedCatchAll, fishBait));

        Assert.True(RetainerOrganizationPlanner.MatchesRule(migratedFiltered, dtTimedMetal));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(migratedFiltered, craftMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(migratedFiltered, fishBait));
    }

    [Fact]
    public void NewEmptyUnifiedRuleNeverMatchesAnyItemAndRemainsEmptyAfterRoundTrip()
    {
        var store = new RetainerOrganizationStore();
        var rule = store.AddRule(CharKey);
        store.AssignRetainerToRule(CharKey, RetainerA, rule.RuleId);

        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, rule.RuleVersion);
        Assert.False(rule.IncludeCraftingMaterials);
        Assert.False(rule.HasAnyCondition);

        var craftMat = MakeFact(5106u, "铜矿", uiCat: 48u, isMaterial: true, itemLevel: 1u);
        var bait = MakeFact(29717u, "万能拟饵", uiCat: 33u, isMaterial: false, itemLevel: 1u);
        var meal = MakeFact(4639u, "栗鼠肉排", uiCat: 46u, isMaterial: false, itemLevel: 5u);

        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, craftMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, bait));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, meal));

        // 序列化后再加载仍保持空规则，不会按旧版本空规则那样默认匹配全部制作材料
        var json = JsonSerializer.Serialize(store.ExportDictionary());
        var reloaded = new RetainerOrganizationStore(JsonSerializer.Deserialize<Dictionary<string, List<RetainerOrganizationRule>>>(json));
        var restored = Assert.Single(reloaded.GetRules(CharKey));
        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, restored.RuleVersion);
        Assert.False(restored.IncludeCraftingMaterials);
        Assert.False(restored.HasAnyCondition);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(restored, craftMat));
    }

    [Fact]
    public void UnifiedRuleExcludesCrystalsCollectablesAndQuestItemsEvenWhenPinnedOrMatched()
    {
        var rule = RetainerOrganizationRule.CreateNew();
        rule.RuleId = "all_guarded";
        rule.MaterialCategories = [MaterialCategoryGroup.Miscellany, MaterialCategoryGroup.FishingTackle];
        rule.TargetItemIds = [2u, 17549u, 2_000_050u, 10307u, 4542u, 29717u];
        rule.AssignedRetainerKeys = [RetainerA];

        var crystal = MakeFact(2u, "火之碎晶", uiCat: 59u, isMaterial: false, itemLevel: 1u);
        var alwaysCollectable = MakeFact(17549u, "近东风格的收藏品", uiCat: 61u, isMaterial: false, itemLevel: 200u, isAlwaysCollectable: true);
        var questItem = MakeFact(2_000_050u, "任务关键道具", uiCat: 63u, isMaterial: false, itemLevel: 1u, isQuestOrUnmovable: true);
        var currency = MakeFact(10307u, "兵团徽章", uiCat: 100u, isMaterial: false, itemLevel: 1u);
        var soulCrystal = MakeFact(4542u, "骑士之证", uiCat: 62u, isMaterial: false, itemLevel: 30u);
        var validBait = MakeFact(29717u, "万能拟饵", uiCat: 33u, isMaterial: false, itemLevel: 1u);

        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, crystal));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, alwaysCollectable));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, questItem));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, currency));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, soulCrystal));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, validBait));
    }

    [Theory]
    [InlineData(MaterialCategoryGroup.FishingTackle, 33u, true)]
    [InlineData(MaterialCategoryGroup.FishingTackle, 46u, false)]
    [InlineData(MaterialCategoryGroup.Meals, 46u, true)]
    [InlineData(MaterialCategoryGroup.Medicines, 44u, true)]
    [InlineData(MaterialCategoryGroup.Materia, 58u, true)]
    [InlineData(MaterialCategoryGroup.Dyes, 55u, true)]
    [InlineData(MaterialCategoryGroup.Miscellany, 61u, true)]
    [InlineData(MaterialCategoryGroup.Gardening, 82u, true)]
    [InlineData(MaterialCategoryGroup.Housing, 57u, true)]
    [InlineData(MaterialCategoryGroup.Housing, 76u, true)]
    [InlineData(MaterialCategoryGroup.Housing, 78u, true)]
    [InlineData(MaterialCategoryGroup.Housing, 65u, true)]
    [InlineData(MaterialCategoryGroup.Housing, 95u, true)]
    [InlineData(MaterialCategoryGroup.Housing, 46u, false)]
    [InlineData(MaterialCategoryGroup.Collectibles, 81u, true)]
    [InlineData(MaterialCategoryGroup.Collectibles, 86u, true)]
    [InlineData(MaterialCategoryGroup.Collectibles, 94u, true)]
    [InlineData(MaterialCategoryGroup.Collectibles, 95u, true)]
    [InlineData(MaterialCategoryGroup.Collectibles, 33u, false)]
    public void UnifiedQuickCategoryGroupsMatchExpectedUiCategories(
        MaterialCategoryGroup group, uint uiCategoryId, bool expectedMatch)
    {
        var rule = RetainerOrganizationRule.CreateNew();
        rule.RuleId = "cat_test";
        rule.MaterialCategories = [group];
        rule.AssignedRetainerKeys = [RetainerA];

        var fact = MakeFact(50000u + uiCategoryId, "测试物品", uiCat: uiCategoryId, isMaterial: false, itemLevel: 100u);
        Assert.Equal(expectedMatch, RetainerOrganizationPlanner.MatchesRule(rule, fact));
    }

    [Fact]
    public void HybridRuleCraftingSubFiltersOnlyConstrainCraftingMaterialsAndDoNotBlockMeals()
    {
        var rule = RetainerOrganizationRule.CreateNew();
        rule.RuleId = "hybrid01";
        rule.IncludeCraftingMaterials = true;
        rule.ExpansionBands = [UsageExpansionBand.Dt7x];
        rule.MaterialCategories = [MaterialCategoryGroup.MetalStone, MaterialCategoryGroup.Meals];
        rule.MinItemLevel = 650;
        rule.AssignedRetainerKeys = [RetainerA];

        var dtMetal = MakeFact(44001u, "7.0 矿石", uiCat: 48u, isMaterial: true, itemLevel: 690u, minLv: 95, maxLv: 100);
        var arrMetal = MakeFact(5106u, "2.0 铜矿", uiCat: 48u, isMaterial: true, itemLevel: 690u, minLv: 1, maxLv: 10);
        var dtLumber = MakeFact(44002u, "7.0 木材", uiCat: 50u, isMaterial: true, itemLevel: 690u, minLv: 95, maxLv: 100);
        var highMeal = MakeFact(44091u, "7.0 爆发食物", uiCat: 46u, isMaterial: false, itemLevel: 710u);
        var lowMeal = MakeFact(4639u, "2.0 旧食物", uiCat: 46u, isMaterial: false, itemLevel: 50u);

        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, dtMetal));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, arrMetal));  // 制作材料受 7.x 约束
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, dtLumber));  // 制作材料受金属石材子分类约束
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, highMeal));   // 餐食不被 7.x 配方版本误杀，且满足品级 >= 650
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, lowMeal));   // 餐食仍受通用物品等级 >= 650 约束
    }

    [Fact]
    public void UncheckingCraftingMaterialsIgnoresLeftoverCraftingSubFilters()
    {
        var rule = RetainerOrganizationRule.CreateNew();
        rule.RuleId = "unchecked_craft";
        rule.IncludeCraftingMaterials = false;
        rule.ExpansionBands = [UsageExpansionBand.Dt7x];
        rule.Sources = [AcquisitionSourceType.TimedGathering];
        rule.MaterialCategories = [MaterialCategoryGroup.MetalStone];
        rule.RequireMasterOrExpert = true;
        rule.VerdictFilter = OrganizationVerdictFilter.HighDifficultyOnly;
        rule.MinDifficultyScore = 3d;
        rule.AssignedRetainerKeys = [RetainerA];

        // 仅剩隐藏的制作材料专属条件时，不视为有效条件也不匹配任何物品
        Assert.False(rule.HasAnyCondition);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, MakeFact(44001u, "7.0 矿石", 48u, true, 690u, 95, 100, [AcquisitionSourceType.TimedGathering])));

        // 一旦加上餐食，只按餐食匹配，不受残留的 7.x / 金属石材 / 秘籍条件阻断
        rule.MaterialCategories.Add(MaterialCategoryGroup.Meals);
        Assert.True(rule.HasAnyCondition);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, MakeFact(44091u, "7.0 食物", 46u, false, 710u)));
    }

    [Fact]
    public void SingleCategoryQuickGroupsAndUiCategoryIdsNormalizeCanonicallyWithoutDuplicates()
    {
        var raw = RetainerOrganizationRule.CreateNew();
        raw.RuleId = "canon01";
        raw.UiCategoryIds = [33u, 46u, 60u, 59u, 62u, 100u, 60u]; // 33、46、60 去重并迁入 RemainingSubCategoryIds，清空 UiCategoryIds，剔除 59、62、100
        raw.NameKeywords = "  万能拟饵, 强心剂  ";
        raw.TargetItemIds = [0u, 1u, 2u, 19u, 2_000_001u, 29717u, 6141u, 29717u];
        raw.MinItemLevel = 700;
        raw.MaxItemLevel = 500;

        var norm = RetainerOrganizationRule.Normalize(raw, new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, norm.RuleVersion);
        Assert.Equal([MaterialCategoryGroup.Remaining], norm.MaterialCategories);
        Assert.Equal([33u, 46u, 60u], norm.RemainingSubCategoryIds);
        Assert.Empty(norm.UiCategoryIds);
        Assert.Equal("万能拟饵, 强心剂", norm.NameKeywords);
        Assert.Equal([29717u, 6141u], norm.TargetItemIds);
        Assert.Equal(500, norm.MinItemLevel);
        Assert.Equal(700, norm.MaxItemLevel);

        Assert.True(RetainerOrganizationPlanner.MatchesRule(norm, MakeFact(29717u, "万能拟饵", 33u, false, 1u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(norm, MakeFact(5594u, "强心剂触媒", 60u, false, 600u)));
    }

    [Fact]
    public void NameKeywordsAndTargetItemIdsWorkAloneAndCombined()
    {
        var kwOnly = RetainerOrganizationRule.CreateNew();
        kwOnly.RuleId = "kw_only";
        kwOnly.NameKeywords = "强心剂, 传送网";
        Assert.True(RetainerOrganizationPlanner.MatchesRule(kwOnly, MakeFact(6141u, "高级强心剂", 44u, false, 100u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(kwOnly, MakeFact(7569u, "传送网使用券", 63u, false, 1u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(kwOnly, MakeFact(2585u, "沙蚕", 33u, false, 1u)));

        var saddleCombo = RetainerOrganizationRule.CreateNew();
        saddleCombo.RuleId = "saddle_combo";
        saddleCombo.MaterialCategories = [MaterialCategoryGroup.Meals, MaterialCategoryGroup.FishingTackle];
        saddleCombo.MinItemLevel = 600;
        saddleCombo.TargetItemIds = [29717u, 6141u, 7569u];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(saddleCombo, MakeFact(29717u, "万能拟饵", 33u, false, 1u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(saddleCombo, MakeFact(6141u, "强心剂", 44u, false, 25u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(saddleCombo, MakeFact(7569u, "传送网使用券", 63u, false, 1u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(saddleCombo, MakeFact(44091u, "7.0 高级食物", 46u, false, 710u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(saddleCombo, MakeFact(4639u, "旧版本食物", 46u, false, 50u)));
    }

    [Theory]
    [InlineData(",")]
    [InlineData("，； ")]
    [InlineData(" 、 ; , ")]
    public void SeparatorOnlyNameKeywordsNeverMatchAnyItem(string separatorOnlyKeywords)
    {
        var rule = RetainerOrganizationRule.CreateNew();
        rule.RuleId = "sep_only";
        rule.NameKeywords = separatorOnlyKeywords;
        rule.AssignedRetainerKeys = [RetainerA];

        Assert.False(rule.HasAnyCondition);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, MakeFact(29717u, "万能拟饵", 33u, false, 1u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, MakeFact(5106u, "铜矿", 48u, true, 1u)));
    }

    [Fact]
    public void BuildPlan_ItemLevelSplitsHighLevelBaitToSaddleBagAndLowLevelBaitToRetainer_AndSkipsLiveCollectables()
    {
        var saddleHighRule = RetainerOrganizationRule.CreateNew();
        saddleHighRule.RuleId = "r_high_bait";
        saddleHighRule.Name = "高等级鱼饵与常备";
        saddleHighRule.MaterialCategories = [MaterialCategoryGroup.FishingTackle];
        saddleHighRule.MinItemLevel = 500;
        saddleHighRule.TargetItemIds = [29717u];
        saddleHighRule.AssignedRetainerKeys = [OrganizationStorageKeys.SaddleBagKey];

        var retainerLowRule = RetainerOrganizationRule.CreateNew();
        retainerLowRule.RuleId = "r_low_bait";
        retainerLowRule.Name = "旧鱼饵入雇员";
        retainerLowRule.MaterialCategories = [MaterialCategoryGroup.FishingTackle];
        retainerLowRule.MaxItemLevel = 499;
        retainerLowRule.AssignedRetainerKeys = [RetainerA];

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
                        new ItemStackSnapshot { ItemId = 2585u, Quantity = 99, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 43850u, Quantity = 50, Slot = 1 },
                        new ItemStackSnapshot { ItemId = 29717u, Quantity = 10, Slot = 2 },
                    ],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 43850u, Quantity = 20, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 2585u, Quantity = 30, Slot = 1 },
                        new ItemStackSnapshot { ItemId = 5214u, Quantity = 1, Slot = 2, IsCollectable = true },
                    ],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(RetainerA, 1),
                    Scope = InventoryScope.Retainer,
                    RetainerKey = RetainerA,
                    RetainerName = "雇员A",
                    RetainerOrder = 0,
                    Page = 1,
                    Items = [],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            new(OrganizationStorageKeys.SaddleBagKey, InventoryScope.SaddleBag, "陆行鸟鞍囊", 1000, true, 70, 3, IsScannedThisSession: true),
            new(RetainerA, InventoryScope.Retainer, "雇员A", 0, true, 175, 0, IsScannedThisSession: true),
        };

        OrganizationItemFact Resolve(uint id) => id switch
        {
            2585u => MakeFact(2585u, "沙蚕", 33u, false, 1u),
            29717u => MakeFact(29717u, "万能拟饵", 33u, false, 1u),
            43850u => MakeFact(43850u, "高品级拟饵", 33u, false, 680u),
            5214u => MakeFact(5214u, "火砂砾", 48u, true, 150u),
            _ => MakeFact(id, $"物品{id}", 61u, false, 1u),
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.PlayerBag | OrganizationSourceScopes.SaddleBag,
            [saddleHighRule, retainerLowRule],
            snapshot,
            targets,
            Resolve);

        Assert.Equal(3, plan.TotalActionableMoves);
        Assert.DoesNotContain(plan.Moves, m => m.ItemId == 5214u);
        Assert.DoesNotContain(plan.Moves, m => m.ItemId == 29717u);

        var highBaitMove = Assert.Single(plan.Moves, m => m.ItemId == 43850u);
        Assert.Equal(OrganizationStorageKeys.SaddleBagKey, highBaitMove.TargetRetainerKey);
        Assert.Equal(OrganizationMoveEffect.StackIntoExisting, highBaitMove.Effect);

        var lowBaitMoves = plan.Moves.Where(m => m.ItemId == 2585u).ToList();
        Assert.Equal(2, lowBaitMoves.Count);
        Assert.All(lowBaitMoves, m => Assert.Equal(RetainerA, m.TargetRetainerKey));
    }

    [Fact]
    public void BuildPlan_UniqueItemRollsOverToNextRetainerWhenPrimaryAlreadyHoldsCopy()
    {
        var rollRule = RetainerOrganizationRule.CreateNew();
        rollRule.RuleId = "r_unique_rolls";
        rollRule.Name = "乐谱仓";
        rollRule.MaterialCategories = [MaterialCategoryGroup.Collectibles];
        rollRule.AssignedRetainerKeys = [RetainerA, RetainerB];

        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = CharKey,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(RetainerA, 1),
                    Scope = InventoryScope.Retainer,
                    RetainerKey = RetainerA,
                    RetainerName = "雇员A",
                    RetainerOrder = 0,
                    Page = 1,
                    Items = [new ItemStackSnapshot { ItemId = 14221u, Quantity = 1, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(RetainerB, 1),
                    Scope = InventoryScope.Retainer,
                    RetainerKey = RetainerB,
                    RetainerName = "雇员B",
                    RetainerOrder = 1,
                    Page = 1,
                    Items = [],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items = [new ItemStackSnapshot { ItemId = 14221u, Quantity = 1, Slot = 0 }],
                },
            ],
        };

        var targets = new List<OrganizationStorageTarget>
        {
            new(RetainerA, InventoryScope.Retainer, "雇员A", 0, true, 175, 1, IsScannedThisSession: true),
            new(RetainerB, InventoryScope.Retainer, "雇员B", 1, true, 175, 0, IsScannedThisSession: true),
        };

        var plan = RetainerOrganizationPlanner.BuildPlan(
            OrganizationSourceScopes.PlayerBag,
            [rollRule],
            snapshot,
            targets,
            _ => MakeFact(14221u, "管弦乐琴乐谱：雪风", 94u, false, 1u, stackSize: 1u, isUnique: true));

        var move = Assert.Single(plan.Moves);
        Assert.Equal(RetainerB, move.TargetRetainerKey);
        Assert.Equal(OrganizationMoveEffect.UseEmptySlot, move.Effect);
    }

    [Fact]
    public void HousingAndCollectiblesBundlesSupportSubCategoryNarrowingAndIgnoreWhenUnchecked()
    {
        var housingRule = RetainerOrganizationRule.CreateNew();
        housingRule.RuleId = "house_sub";
        housingRule.MaterialCategories = [MaterialCategoryGroup.Housing];
        housingRule.HousingSubCategoryIds = [76u, 78u]; // 仅庭具、桌上

        Assert.True(RetainerOrganizationPlanner.MatchesRule(housingRule, MakeFact(6475u, "莫古信箱", 76u, false, 45u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(housingRule, MakeFact(6541u, "登记台", 78u, false, 35u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(housingRule, MakeFact(6513u, "海滨座椅", 57u, false, 20u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(housingRule, MakeFact(16938u, "风景画", 95u, false, 1u)));

        // 取消勾选房屋家具后，残留的子分类不生效
        housingRule.MaterialCategories.Clear();
        Assert.False(housingRule.HasAnyCondition);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(housingRule, MakeFact(6475u, "莫古信箱", 76u, false, 45u)));

        var collectibleRule = RetainerOrganizationRule.CreateNew();
        collectibleRule.RuleId = "col_sub";
        collectibleRule.MaterialCategories = [MaterialCategoryGroup.Collectibles];
        collectibleRule.CollectibleSubCategoryIds = [81u, 94u]; // 仅宠物、管弦乐琴乐谱

        Assert.True(RetainerOrganizationPlanner.MatchesRule(collectibleRule, MakeFact(6003u, "爆弹仔", 81u, false, 1u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(collectibleRule, MakeFact(14221u, "管弦乐琴乐谱：雪风", 94u, false, 1u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(collectibleRule, MakeFact(9772u, "九宫幻卡：渡渡鸟", 86u, false, 1u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(collectibleRule, MakeFact(16938u, "风景画", 95u, false, 1u)));

        // Normalize 仅保留各自大类合法子分类并克隆往返
        var raw = RetainerOrganizationRule.CreateNew();
        raw.MaterialCategories = [MaterialCategoryGroup.Housing, MaterialCategoryGroup.Collectibles];
        raw.HousingSubCategoryIds = [76u, 46u, 76u]; // 46 食品非房屋子分类应被过滤
        raw.CollectibleSubCategoryIds = [94u, 33u, 81u]; // 33 钓饵非收藏子分类应被过滤
        var norm = RetainerOrganizationRule.Normalize(raw, new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal([76u], norm.HousingSubCategoryIds);
        Assert.Equal([81u, 94u], norm.CollectibleSubCategoryIds);
        var cloned = norm.Clone();
        Assert.Equal(norm.HousingSubCategoryIds, cloned.HousingSubCategoryIds);
        Assert.Equal(norm.CollectibleSubCategoryIds, cloned.CollectibleSubCategoryIds);

        Assert.Equal("房屋家具（庭具）、收藏道具（宠物、管弦乐琴乐谱）", norm.FormatConditionSummary());

        norm.HousingSubCategoryIds.Clear();
        norm.CollectibleSubCategoryIds.Clear();
        Assert.Equal("房屋家具、收藏道具", norm.FormatConditionSummary());

        // 共享分类 95（绘画作品）在同时勾选房屋家具与收藏道具时的 OR 边界
        var sharedRule = RetainerOrganizationRule.CreateNew();
        sharedRule.RuleId = "shared_95";
        sharedRule.MaterialCategories = [MaterialCategoryGroup.Housing, MaterialCategoryGroup.Collectibles];
        sharedRule.HousingSubCategoryIds = [76u];
        var painting = MakeFact(16938u, "风景画", 95u, false, 1u);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(sharedRule, painting));

        sharedRule.CollectibleSubCategoryIds = [81u];
        Assert.False(RetainerOrganizationPlanner.MatchesRule(sharedRule, painting));

        sharedRule.CollectibleSubCategoryIds = [95u];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(sharedRule, painting));
    }

    [Fact]
    public void CraftingSubCategoriesSupportIndividualNativeCategoriesAndLegacyMigration()
    {
        var stoneOnly = RetainerOrganizationRule.CreateNew();
        stoneOnly.RuleId = "stone_only";
        stoneOnly.IncludeCraftingMaterials = true;
        stoneOnly.CraftingSubCategoryIds = [48u]; // 仅石材，不含 49 金属

        Assert.True(RetainerOrganizationPlanner.MatchesRule(stoneOnly, MakeFact(5106u, "铜矿", 48u, true, 1u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(stoneOnly, MakeFact(5056u, "青铜锭", 49u, true, 1u)));
        Assert.Equal("制作材料（石材）", stoneOnly.FormatConditionSummary());

        var alchemyAndDemi = RetainerOrganizationRule.CreateNew();
        alchemyAndDemi.RuleId = "alch_demi";
        alchemyAndDemi.IncludeCraftingMaterials = true;
        alchemyAndDemi.CraftingSubCategoryIds = [54u, 83u]; // 炼金原料、半魔晶石

        Assert.True(RetainerOrganizationPlanner.MatchesRule(alchemyAndDemi, MakeFact(4868u, "鱼油", 54u, true, 1u)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(alchemyAndDemi, MakeFact(8145u, "匠心半魔晶石壹型", 83u, true, 70u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(alchemyAndDemi, MakeFact(5334u, "骨片", 53u, true, 1u)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(alchemyAndDemi, MakeFact(5500u, "小王冠", 56u, true, 1u)));
        Assert.Equal("制作材料（炼金原料、半魔晶石）", alchemyAndDemi.FormatConditionSummary());

        // 取消勾选制作材料时，残留的 CraftingSubCategoryIds 不生效
        stoneOnly.IncludeCraftingMaterials = false;
        Assert.False(stoneOnly.HasAnyCondition);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(stoneOnly, MakeFact(5106u, "铜矿", 48u, true, 1u)));

        // 旧合并分组自动无损拆分为对应游戏原生分类，非法分类被过滤，Clone 完整往返
        var raw = new RetainerOrganizationRule
        {
            RuleId = "legacy_expand",
            MaterialCategories =
            [
                MaterialCategoryGroup.MetalStone,
                MaterialCategoryGroup.BoneAlchemy,
                MaterialCategoryGroup.PartsOther,
                MaterialCategoryGroup.Meals,
            ],
            CraftingSubCategoryIds = [50u, 999u, 48u],
        };
        var norm = RetainerOrganizationRule.Normalize(raw, new HashSet<string>(StringComparer.Ordinal));
        Assert.True(norm.IncludeCraftingMaterials);
        Assert.Equal([MaterialCategoryGroup.Remaining], norm.MaterialCategories);
        Assert.Equal([46u], norm.RemainingSubCategoryIds);
        Assert.Equal(
            [48u, 49u, 50u, 53u, 54u, 55u, 56u, 60u, 82u, 83u, 94u],
            norm.CraftingSubCategoryIds);
        Assert.Equal(
            [
                ItemSpecialSubtype.CraftingOtherCosmic,
                ItemSpecialSubtype.CraftingOtherWorkshop,
                ItemSpecialSubtype.CraftingMiscellanyMaterial,
            ],
            norm.CraftingSpecialSubtypes);
        Assert.Equal(norm.CraftingSubCategoryIds, norm.Clone().CraftingSubCategoryIds);
        Assert.Equal(norm.CraftingSpecialSubtypes, norm.Clone().CraftingSpecialSubtypes);
    }

    [Theory]
    [InlineData(48u, "石材")]
    [InlineData(49u, "金属")]
    [InlineData(50u, "木材")]
    [InlineData(51u, "布料")]
    [InlineData(52u, "皮革")]
    [InlineData(53u, "骨材")]
    [InlineData(54u, "炼金原料")]
    [InlineData(45u, "食材")]
    [InlineData(47u, "水产品")]
    [InlineData(56u, "部件")]
    [InlineData(83u, "半魔晶石")]
    [InlineData(60u, "触媒")]
    [InlineData(55u, "染料")]
    [InlineData(82u, "栽培用品")]
    [InlineData(94u, "管弦乐琴乐谱")]
    public void CraftingSubCategoriesUseExactNativeGameNames(uint uiCategoryId, string expectedName)
    {
        Assert.Contains(uiCategoryId, RetainerOrganizationRule.CraftingUiCategoryIds);
        Assert.Equal(expectedName, RetainerOrganizationRule.GetDefaultUiCategoryName(uiCategoryId));
    }

    [Fact]
    public void FourBundlesAndSpecialSubtypesSeparateMountsMasterBooksFolkloreAndRemainingItems()
    {
        // 验证 ClassifySpecialSubtype 精确区分 63 其他 / 61 杂货 内的关键细项
        Assert.Equal(ItemSpecialSubtype.CraftingOtherWorkshop, ItemCategoryTaxonomy.ClassifySpecialSubtype(63u, true, 12, 0, 0));
        Assert.Equal(ItemSpecialSubtype.CraftingOtherCosmic, ItemCategoryTaxonomy.ClassifySpecialSubtype(63u, true, 50, 0, 0));
        Assert.Equal(ItemSpecialSubtype.CraftingMiscellanyMaterial, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, true, 12, 0, 0));
        Assert.Equal(ItemSpecialSubtype.CollectibleOtherMount, ItemCategoryTaxonomy.ClassifySpecialSubtype(63u, false, 16, 1322, 0));
        Assert.Equal(ItemSpecialSubtype.CollectibleOtherBarding, ItemCategoryTaxonomy.ClassifySpecialSubtype(63u, false, 16, 1013, 0));
        Assert.Equal(ItemSpecialSubtype.RemainingOtherMasterBook, ItemCategoryTaxonomy.ClassifySpecialSubtype(63u, false, 16, 2136, 0));
        Assert.Equal(ItemSpecialSubtype.RemainingOtherFolklore, ItemCategoryTaxonomy.ClassifySpecialSubtype(63u, false, 16, 4107, 0));
        Assert.Equal(ItemSpecialSubtype.CollectibleMiscPortrait, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, false, 16, 29459, 0));
        Assert.Equal(ItemSpecialSubtype.CollectibleMiscHairstyle, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, false, 16, 2633, 4659));
        Assert.Equal(ItemSpecialSubtype.CollectibleMiscEmote, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, false, 16, 2633, 5211));
        Assert.Equal(ItemSpecialSubtype.CollectibleMiscFashion, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, false, 16, 20086, 0));
        Assert.Equal(ItemSpecialSubtype.CollectibleMiscFacewear, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, false, 16, 37312, 0));
        Assert.Equal(ItemSpecialSubtype.RemainingMiscGearCoffer, ItemCategoryTaxonomy.ClassifySpecialSubtype(61u, false, 16, 4647, 0));

        var mount = MakeFact(7001u, "陆行鸟笛", 63u, false, 1u, specialSubtype: ItemSpecialSubtype.CollectibleOtherMount);
        var barding = MakeFact(7002u, "碧海陆行鸟装甲", 63u, false, 1u, specialSubtype: ItemSpecialSubtype.CollectibleOtherBarding);
        var hairstyle = MakeFact(7003u, "发型样式：马尾辫", 61u, false, 1u, specialSubtype: ItemSpecialSubtype.CollectibleMiscHairstyle);
        var pet = MakeFact(7004u, "爆弹仔", 81u, false, 1u);
        var masterBook = MakeFact(7005u, "木工秘籍第一卷", 63u, false, 1u, specialSubtype: ItemSpecialSubtype.RemainingOtherMasterBook);
        var folklore = MakeFact(7006u, "矿物传承录", 63u, false, 1u, specialSubtype: ItemSpecialSubtype.RemainingOtherFolklore);
        var gearCoffer = MakeFact(7007u, "武器箱", 61u, false, 600u, specialSubtype: ItemSpecialSubtype.RemainingMiscGearCoffer);
        var workshopMat = MakeFact(7008u, "气囊元件的材料", 63u, true, 1u, specialSubtype: ItemSpecialSubtype.CraftingOtherWorkshop);
        var cosmicMat = MakeFact(7009u, "宇宙货箱", 63u, true, 1u, specialSubtype: ItemSpecialSubtype.CraftingOtherCosmic);
        var bait = MakeFact(29717u, "万能拟饵", 33u, false, 1u);
        var chair = MakeFact(6513u, "海滨座椅", 57u, false, 20u);

        // 收藏道具：留空匹配原生 + 来自其他/杂货的坐骑、装甲、发型；细选仅坐骑时不匹配宠物/装甲
        var colAll = RetainerOrganizationRule.CreateNew();
        colAll.MaterialCategories = [MaterialCategoryGroup.Collectibles];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(colAll, mount));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(colAll, barding));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(colAll, hairstyle));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(colAll, pet));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(colAll, masterBook));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(colAll, gearCoffer));

        colAll.CollectibleSpecialSubtypes = [ItemSpecialSubtype.CollectibleOtherMount];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(colAll, mount));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(colAll, barding));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(colAll, pet));
        Assert.Equal("收藏道具（坐骑）", colAll.FormatConditionSummary());

        // 制作材料：其他拆出的宇宙探索素材与部队工坊艇船材料可独立筛选，不混入坐骑
        var craftWorkshop = RetainerOrganizationRule.CreateNew();
        craftWorkshop.IncludeCraftingMaterials = true;
        craftWorkshop.CraftingSpecialSubtypes = [ItemSpecialSubtype.CraftingOtherWorkshop];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(craftWorkshop, workshopMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(craftWorkshop, cosmicMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(craftWorkshop, mount));
        Assert.Equal("制作材料（部队工坊艇船材料）", craftWorkshop.FormatConditionSummary());

        // 剩余类型：留空匹配除制作材料、特殊武器、收藏道具、房屋家具外的所有可移动物品
        var remAll = RetainerOrganizationRule.CreateNew();
        remAll.MaterialCategories = [MaterialCategoryGroup.Remaining];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remAll, bait));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remAll, masterBook));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remAll, folklore));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remAll, gearCoffer));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, workshopMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, mount));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, hairstyle));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, pet));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, chair));

        // 秘籍与传承录严格拆分
        remAll.RemainingSpecialSubtypes = [ItemSpecialSubtype.RemainingOtherMasterBook];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remAll, masterBook));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, folklore));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, bait));
        Assert.Equal("剩余类型（秘籍）", remAll.FormatConditionSummary());

        remAll.RemainingSpecialSubtypes = [ItemSpecialSubtype.RemainingOtherFolklore];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remAll, folklore));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remAll, masterBook));
        Assert.Equal("剩余类型（传承录）", remAll.FormatConditionSummary());
    }

    [Fact]
    public void MultiGroupWhitelistSupportsMigrationMultiMembershipAndDeletionInvariants()
    {
        // 老配置：仅含 IsProtected=true 无 GroupIds -> 自动迁入默认白名单
        var legacyEntries = new List<ManualItemOverrideEntry>
        {
            new() { ItemId = 1001u, IsProtected = true, Note = "老保护材料" },
            new() { ItemId = 1002u, IsProtected = false, VerdictOverride = ManualVerdictOverride.ForceHighDifficulty },
        };
        var store = new ManualOverrideStore(legacyEntries);

        var defaultGroup = Assert.Single(store.Groups);
        Assert.Equal(BuiltInWhitelistGroups.DefaultGroupId, defaultGroup.GroupId);
        Assert.True(store.IsInGroup(1001u, BuiltInWhitelistGroups.DefaultGroupId));
        Assert.False(store.IsInGroup(1002u, BuiltInWhitelistGroups.DefaultGroupId));
        Assert.False(store.DeleteGroup(BuiltInWhitelistGroups.DefaultGroupId));

        // 按预设名称建组并允许同一物品同时归属多个白名单组
        var groupRaid = store.GetOrCreateGroupByName("i770 宫廷爱人战职绿装");
        var groupPot = store.GetOrCreateGroupByName("零式爆发药");
        Assert.Equal(groupRaid.GroupId, store.GetOrCreateGroupByName("i770 宫廷爱人战职绿装").GroupId);

        store.AddRangeToGroup([1001u, 2001u, 2002u], groupRaid.GroupId, "绿装预设");
        store.AddRangeToGroup([2001u, 2003u], groupPot.GroupId, "爆发药");

        Assert.True(store.IsInGroup(2001u, groupRaid.GroupId));
        Assert.True(store.IsInGroup(2001u, groupPot.GroupId));
        Assert.True(store.IsProtected(2001u));

        // 仅从爆发药组移出 2001：因仍在绿装组，继续受保护
        Assert.Equal(1, store.RemoveRangeFromGroup([2001u], groupPot.GroupId));
        Assert.False(store.IsInGroup(2001u, groupPot.GroupId));
        Assert.True(store.IsInGroup(2001u, groupRaid.GroupId));
        Assert.True(store.IsProtected(2001u));

        // 删除绿装组：2001 与 2002 失去保护，1001 仍在默认白名单保持保护
        Assert.True(store.DeleteGroup(groupRaid.GroupId));
        Assert.True(store.IsProtected(1001u));
        Assert.False(store.IsProtected(2001u));
        Assert.False(store.IsProtected(2002u));
        Assert.True(store.IsProtected(2003u));
    }

    [Fact]
    public void WhitelistBundleRoutesSpecialWeaponsAndCustomGroupsAndDetectsCrossRuleConflicts()
    {
        var store = new ManualOverrideStore();
        var gRaid = store.CreateGroup("i770 绿装材料");
        var gPot = store.CreateGroup("零式爆发药");
        store.AddRangeToGroup([44001u, 44002u], gRaid.GroupId);
        store.AddRangeToGroup([44002u, 44003u], gPot.GroupId); // 44002 同时在两个白名单组中

        var swRule = RetainerOrganizationRule.CreateNew();
        swRule.RuleId = "r_sw";
        swRule.Name = "绝本与古武仓";
        swRule.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        swRule.IncludeSpecialWeapons = true;
        swRule.SpecialWeaponGroups = [SpecialWeaponSeriesGroup.Ultimate, SpecialWeaponSeriesGroup.CombatRelic];
        swRule.SpecialWeaponRoles = [SpecialWeaponRuleRole.OriginalWeapon, SpecialWeaponRuleRole.UltimateTotem];

        var ultSword = MakeFact(90001u, "绝亚单手剑", 2u, false, 475u, swGroup: SpecialWeaponSeriesGroup.Ultimate, swRole: SpecialWeaponItemRole.MainWeapon);
        var ultTotem = MakeFact(90002u, "绝亚图腾", 61u, false, 1u, swGroup: SpecialWeaponSeriesGroup.Ultimate, swRole: SpecialWeaponItemRole.UltimateTotem);
        var relicReplica = MakeFact(90003u, "古武复刻品", 2u, false, 1u, swGroup: SpecialWeaponSeriesGroup.CombatRelic, swRole: SpecialWeaponItemRole.Replica);
        var normalSword = MakeFact(90004u, "普通铁剑", 2u, false, 10u);

        Assert.True(RetainerOrganizationPlanner.MatchesRule(swRule, ultSword));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(swRule, ultTotem));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(swRule, relicReplica));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(swRule, normalSword));

        // 剩余类型未指定子分类时自动排除特殊武器
        var remRule = RetainerOrganizationRule.CreateNew();
        remRule.MaterialCategories = [MaterialCategoryGroup.Remaining];
        Assert.False(RetainerOrganizationPlanner.MatchesRule(remRule, ultSword));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(remRule, normalSword));

        // 分仓规则按自定义白名单组匹配，并检测跨规则同一物品重叠提醒
        var ruleRaid = RetainerOrganizationRule.CreateNew();
        ruleRaid.RuleId = "r_raid";
        ruleRaid.Name = "绿装仓";
        ruleRaid.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        ruleRaid.WhitelistGroupIds = [gRaid.GroupId];

        var rulePot = RetainerOrganizationRule.CreateNew();
        rulePot.RuleId = "r_pot";
        rulePot.Name = "爆发药仓";
        rulePot.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        rulePot.WhitelistGroupIds = [gPot.GroupId];

        var sharedMat = MakeFact(44002u, "重叠炼金原料", 54u, true, 710u, isWhitelisted: true, wlGroups: [gRaid.GroupId, gPot.GroupId]);
        var potOnlyMat = MakeFact(44003u, "爆发药专属原料", 54u, true, 710u, isWhitelisted: true, wlGroups: [gPot.GroupId]);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(ruleRaid, sharedMat));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(ruleRaid, potOnlyMat));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rulePot, potOnlyMat));
        Assert.Equal("i770 绿装材料", ruleRaid.FormatConditionSummary(resolveWhitelistGroupName: store.GetGroupName));

        var conflict = OrganizationRuleConflictTests.OnlyConfiguredPair([swRule, ruleRaid, rulePot], store, id =>
            id == sharedMat.ItemId ? sharedMat : throw new InvalidOperationException(), ultSword.ItemId);
        Assert.Equal("r_raid", conflict.Higher.Rule.RuleId);
        Assert.Equal(1, conflict.Higher.Index);
        Assert.Equal("r_pot", conflict.Lower.Rule.RuleId);
        Assert.Equal(2, conflict.Lower.Index);
        Assert.Equal([44002u], conflict.OverlappingItemIds);
    }

    [Theory]
    [InlineData(MaterialCategoryGroup.FishingTackle, "钓饵")]
    [InlineData(MaterialCategoryGroup.Meals, "食品")]
    [InlineData(MaterialCategoryGroup.Medicines, "药品")]
    [InlineData(MaterialCategoryGroup.Materia, "魔晶石")]
    [InlineData(MaterialCategoryGroup.Dyes, "染料")]
    [InlineData(MaterialCategoryGroup.Miscellany, "杂货")]
    [InlineData(MaterialCategoryGroup.Gardening, "栽培用品")]
    public void SingleCategoryQuickGroupsUseExactGameCategoryNames(MaterialCategoryGroup group, string expectedName)
    {
        Assert.Equal(expectedName, RetainerOrganizationRule.GetMaterialCategoryDisplayName(group));
    }

    private static OrganizationItemFact MakeFact(
        uint id,
        string name,
        uint uiCat,
        bool isMaterial,
        uint itemLevel,
        int minLv = 0,
        int maxLv = 0,
        AcquisitionSourceType[]? sources = null,
        uint stackSize = 999u,
        bool isAlwaysCollectable = false,
        bool isUnique = false,
        bool isQuestOrUnmovable = false,
        ItemSpecialSubtype specialSubtype = ItemSpecialSubtype.None,
        bool isWhitelisted = false,
        IReadOnlyList<string>? wlGroups = null,
        SpecialWeaponSeriesGroup? swGroup = null,
        SpecialWeaponItemRole? swRole = null)
    {
        var usage = minLv > 0
            ? new MaterialUsageSummary { DirectRecipeCount = 1, DirectMinLevel = minLv, DirectMaxLevel = maxLv }
            : MaterialUsageSummary.Empty;
        return new OrganizationItemFact(
            id,
            name,
            100u,
            stackSize,
            uiCat,
            isMaterial,
            usage,
            sources ?? [],
            RuleVerdict.HighDifficulty,
            IsWhitelisted: isWhitelisted,
            WhitelistNote: string.Empty,
            DifficultyScore: null,
            ItemLevel: itemLevel,
            IsAlwaysCollectable: isAlwaysCollectable,
            IsUnique: isUnique,
            IsQuestOrUnmovable: isQuestOrUnmovable,
            SpecialSubtype: specialSubtype,
            WhitelistGroupIds: wlGroups,
            SpecialWeaponGroup: swGroup,
            SpecialWeaponRole: swRole);
    }
}
