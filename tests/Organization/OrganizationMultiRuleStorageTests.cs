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
}
