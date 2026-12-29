using StockMate.Knowledge;
using Xunit;

namespace StockMate.Tests.Knowledge;

public class CatalogTests
{
    [Fact]
    public void SearchKeepsMatchPriorityAndStableTiesAcrossQueries()
    {
        var index = new CatalogSearchIndex([
            Item(310, "宫廷爱人长剑", 800),
            Item(301, "旧宫廷 爱人长剑", 700),
            Item(302, "宫廷 爱人长剑", 600),
            Item(303, "宫廷 爱人", 500),
            Item(304, "宫廷 爱人", 500),
            Item(305, "宫廷长剑", 900),
        ]);

        Assert.Equal([303u, 304u, 302u, 301u, 310u], Ids(index.Search(" 宫廷 爱人 ", CatalogSearchCategory.All)));
        Assert.Equal([303u, 304u], Ids(index.Search("宫廷 爱人", CatalogSearchCategory.All, 2)));
        Assert.Equal([310u, 301u, 302u, 303u, 304u], Ids(index.Search("爱人  宫廷", CatalogSearchCategory.All)));
        Assert.Empty(index.Search("不存在", CatalogSearchCategory.All));
        Assert.Equal([305u, 310u], Ids(index.Search("", CatalogSearchCategory.All, 2)));
    }

    [Fact]
    public void NumericSearchOrdersExactIdBeforeNameAndIdPrefix()
    {
        var index = new CatalogSearchIndex([
            Item(1234, "剑", 700),
            Item(440, "12", 600),
            Item(441, "12级", 800),
            Item(442, "第12", 900),
            Item(12, "水晶", 1),
        ]);

        Assert.Equal([12u, 440u, 441u, 442u, 1234u], Ids(index.Search("12", CatalogSearchCategory.All)));
        Assert.Equal([12u], Ids(index.Search("0012", CatalogSearchCategory.All)));
        Assert.Equal([12u], Ids(index.Search("12", CatalogSearchCategory.All, 0)));
    }

    [Fact]
    public void SearchFiltersBeforeApplyingLimitAndOrdersByMaterialAndNameLength()
    {
        var index = new CatalogSearchIndex([
            Item(101, "abc") with { IsGear = true },
            Item(102, "ABcdef") with { IsCraftable = true, IsGear = true },
            Item(103, "xabcx") with { IsMaterialInScope = true },
            Item(104, "z") with { IsMeal = true },
            Item(105, "zzyy") with { IsMedicine = true, IsCraftable = true },
        ]);

        Assert.Equal([103u, 104u, 101u, 105u, 102u], Ids(index.Search("", CatalogSearchCategory.All)));
        Assert.Equal([102u], Ids(index.Search("abc", CatalogSearchCategory.CraftableGear, 1)));
        Assert.Equal([103u], Ids(index.Search("ABC", CatalogSearchCategory.CraftingMaterials)));
        Assert.Equal([104u], Ids(index.Search("", CatalogSearchCategory.Meals)));
        Assert.Equal([105u], Ids(index.Search("", CatalogSearchCategory.Medicines)));
        Assert.Equal([105u, 102u], Ids(index.Search("", CatalogSearchCategory.CraftableOutputs)));
    }

    [Fact]
    public void PresetsKeepCurrentGearLegacyGearAndCraftedMedicines()
    {
        var items = Enumerable.Range(1, 30).Select(i =>
            Item((uint)i, $"宫廷爱人{i}", i <= 15 ? 770u : 640u) with
            {
                IsCraftable = true, IsGear = true, GearRole = CraftedGearRole.Combat,
                EquipLevel = i <= 15 ? (byte)100 : (byte)90, Rarity = 2,
            }).ToList();
        items.AddRange(Enumerable.Range(100, 3).Select(i => Item((uint)i, $"4级{i}之宝药", 700)
            with { IsCraftable = true, IsCombatBurstTincture = true }));
        items.Add(Item(103, "药茶", 650) with { IsCraftable = true, IsCrafterGathererDraught = true });
        items.Add(Item(104, "非制作药茶", 800) with { IsCrafterGathererDraught = true });

        var presets = WhitelistPresetCatalogBuilder.Build(items);
        Assert.Equal(["cur_100_1_770_r2", "tincture_700", "dohl_draught_650", "legacy_90_combat_640"],
            presets.Select(p => p.PresetId));
        Assert.Equal([15, 3, 1, 15], presets.Select(p => p.TargetItems.Count));
        Assert.True(presets[0].IsLatestHighlight);
    }

    [Fact]
    public void ExpansionTracksMinimumDepthAndCountsEachTargetOnceForSharedRecipes()
    {
        var recipes = new Dictionary<uint, IReadOnlyList<CraftingRecipeInfo>>
        {
            [100] = [Recipe(100, 200, 300, 2), Recipe(100, 300, 400)],
            [101] = [Recipe(101, 200, 2)],
            [200] = [Recipe(200, 300, 400)],
            [300] = [Recipe(300, 200, 400)],
        };
        var lookups = new Dictionary<uint, int>();
        IReadOnlyList<CraftingRecipeInfo> GetRecipes(uint id)
        {
            lookups[id] = lookups.GetValueOrDefault(id) + 1;
            return recipes.GetValueOrDefault(id) ?? [];
        }

        var targets = new[] { Target(100), Target(101) };
        var materials = WhitelistPresetExpander.Expand(targets, GetRecipes, Resolve);
        Assert.Equal([200u, 300u, 400u], materials.Select(m => m.ItemId).Order());
        Assert.All(materials, m =>
        {
            Assert.Equal(1, m.MinDepth);
            Assert.True(m.IsDirectIngredient);
            Assert.Equal(2, m.UsedByTargetCount);
            Assert.Equal(["成品100", "成品101"], m.SampleTargetNames);
            Assert.Equal(1, lookups[m.ItemId]);
        });

        var leaf = Assert.Single(WhitelistPresetExpander.Expand(targets, GetRecipes, Resolve, leafMaterialsOnly: true));
        Assert.Equal(400u, leaf.ItemId);
        var direct = Assert.Single(WhitelistPresetExpander.Expand([Target(101)], GetRecipes, Resolve, includeSubRecipeMaterials: false));
        Assert.Equal(200u, direct.ItemId);
        Assert.True(direct.IsIntermediateCraftable);
    }

    [Fact]
    public void ExpansionStopsAtDepthLimitAndSkipsInvalidIngredients()
    {
        var materials = WhitelistPresetExpander.Expand([Target(100)],
            id => [new CraftingRecipeInfo(id, id, 1, false, [new(id + 1, 1), new(0, 1), new(1000, 0)])], Resolve);
        Assert.Equal(10, materials.Count);
        Assert.Equal(110u, materials[^1].ItemId);
        Assert.Equal(10, materials[^1].MinDepth);
        Assert.False(materials[^1].IsDirectIngredient);
    }

    private static CatalogItemEntry Item(uint id, string name, uint level = 100) =>
        new(id, name, 1, level, 0, 1, 0, "", false, false, false, false, false, false, false, false, CraftedGearRole.None);

    private static IEnumerable<uint> Ids(IEnumerable<CatalogItemEntry> items) => items.Select(i => i.ItemId);

    private static WhitelistPresetItem Target(uint id) => new(id, $"成品{id}", 0, 0, 0, 0);

    private static CraftingRecipeInfo Recipe(uint id, params uint[] ingredients) =>
        new(id, id, 1, false, ingredients.Select(i => new RecipeIngredientEntry(i, 1)).ToArray());

    private static (string, uint, bool) Resolve(uint id) => ($"材料{id}", 1, id == 2);
}
