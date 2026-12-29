using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using StockMate.Knowledge;
using Xunit;

namespace StockMate.Knowledge.Tests;

public sealed class KnowledgeBoundaryTests
{
    [Fact]
    public void MaterialUsageIndexBuilder_QuestOnlyRecipeLevelDoesNotLeakIntoTransitiveMaxLevel()
    {
        // A -> B (非任务 Lv.50) -> C (仅任务 Lv.99)：A 的间接最高等级应为 50，不应被任务配方 C 污染为 99。
        var raw = new List<RawRecipeUsageRecord>
        {
            new(IngredientItemId: 100, ResultItemId: 200, ResultItemName: "半成品B", ResultIconId: 0,
                RecipeLevel: 50, Stars: 0, AmountRequired: 1, CraftJobName: "铸甲匠",
                RequiresMasterBook: false, IsExpert: false, IsQuestExclusive: false),
            new(IngredientItemId: 200, ResultItemId: 300, ResultItemName: "任务成品C", ResultIconId: 0,
                RecipeLevel: 99, Stars: 0, AmountRequired: 1, CraftJobName: "铸甲匠",
                RequiresMasterBook: false, IsExpert: false, IsQuestExclusive: true),
        };

        var index = MaterialUsageIndexBuilder.Build(raw, CancellationToken.None);
        Assert.True(index.TryGetValue(100, out var usageA));
        Assert.Equal(50, usageA!.DirectMaxLevel);
        Assert.Equal(50, usageA.TransitiveMaxLevel);

        // 若 B 还有一条非任务成品 D (Lv.80)，则 A 的间接最高等级应正常传递到 80。
        raw.Add(new RawRecipeUsageRecord(
            IngredientItemId: 200, ResultItemId: 301, ResultItemName: "常规成品D", ResultIconId: 0,
            RecipeLevel: 80, Stars: 0, AmountRequired: 1, CraftJobName: "铸甲匠",
            RequiresMasterBook: false, IsExpert: false, IsQuestExclusive: false));
        var indexWithNormal = MaterialUsageIndexBuilder.Build(raw, CancellationToken.None);
        Assert.Equal(80, indexWithNormal[100].TransitiveMaxLevel);
    }

    [Fact]
    public void WhitelistPresetExpander_RecipeCycleInvolvingTarget_DoesNotEmitTargetAsOwnMaterial()
    {
        // 环路配方：成品 T(1000) 需要 A(2000)，A(2000) 的配方又反向引用 T(1000) 与水晶(2) 与基础原料 B(3000)。
        var recipes = new Dictionary<uint, IReadOnlyList<CraftingRecipeInfo>>
        {
            [1000] = [new CraftingRecipeInfo(1, 1000, 1, false, [new RecipeIngredientEntry(2000, 2)])],
            [2000] = [new CraftingRecipeInfo(2, 2000, 1, false,
            [
                new RecipeIngredientEntry(1000, 1),
                new RecipeIngredientEntry(2, 5),
                new RecipeIngredientEntry(3000, 3),
            ])],
        };

        var expanded = WhitelistPresetExpander.Expand(
            [new WhitelistPresetItem(1000, "成品T", 0, 710, 100, Rarity: 2)],
            id => recipes.TryGetValue(id, out var list) ? list : [],
            id => ($"物品{id}", 0u, id is >= 2u and <= 19u));

        Assert.DoesNotContain(expanded, m => m.ItemId == 1000);
        Assert.DoesNotContain(expanded, m => m.ItemId == 2);
        Assert.Contains(expanded, m => m.ItemId == 2000 && m.MinDepth == 1);
        Assert.Contains(expanded, m => m.ItemId == 3000 && m.MinDepth == 2);
    }

    [Fact]
    public void KnowledgeCsv_HandlesUtf8BomCrlfNegativeAndOverflowIdsGracefully()
    {
        var csv = "\uFEFF# 注释行\r\n"
            + "0,100\r\n"
            + "-5,100\r\n"
            + "99999999999999999999,100\r\n"
            + "1001,2001\r\n"
            + "1001,0\r\n"
            + "1002,2002\r\n";

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var pairs = KnowledgeCsv.ReadPairs(ms, CancellationToken.None, allowZeroSecond: false);
        Assert.Equal(2, pairs.Count);
        Assert.Equal([2001u], pairs[1001]);
        Assert.Equal([2002u], pairs[1002]);

        Assert.False(KnowledgeCsv.TryReadItemFields("99999999999999999999,a,b", out _, out _, out _));
        Assert.False(KnowledgeCsv.TryReadItemFields("-1,a,b", out _, out _, out _));
        Assert.True(KnowledgeCsv.TryReadItemFields(" 1001 , 名称 , 说明,补充 ", out var id, out var second, out var third, keepRemainder: true));
        Assert.Equal(1001u, id);
        Assert.Equal("名称", second.Trim().ToString());
        Assert.Equal("说明,补充", third.Trim().ToString());
    }
}
