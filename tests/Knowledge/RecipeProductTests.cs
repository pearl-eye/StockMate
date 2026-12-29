using StockMate.Knowledge;
using Xunit;

namespace StockMate.Tests.Knowledge;

public class RecipeProductTests
{
    [Fact]
    public void RestockPrefersNonQuestThenRegularThenLowestId()
    {
        var products = new RecipeProductIndex();
        products.Add(100, 1, 1, true, false);
        Assert.Equal(1u, products.GetRestockRecipeId(100));
        products.Add(100, 2, 1, false, true);
        Assert.Equal(2u, products.GetRestockRecipeId(100));
        products.Add(100, 4, 2, false, false);
        products.Add(100, 3, 5, false, false);
        products.Add(100, 5, 3, false, false);
        products.Add(100, 0, 0, false, false);
        Assert.Equal(3u, products.GetRestockRecipeId(100));
    }

    [Fact]
    public void CrystalAndZeroYieldAreStillKnownProducts()
    {
        var products = new RecipeProductIndex();
        products.Add(0, 1, 1, false, false);
        products.Add(2, 2, 1, false, false);
        products.Add(20, 3, 0, false, false);
        Assert.False(products.IsCraftable(0));
        Assert.True(products.IsCraftable(2));
        Assert.True(products.IsCraftable(20));
        Assert.Null(products.GetRestockRecipeId(2));
        Assert.Null(products.GetRestockRecipeId(20));
        products.Add(20, 4, 1, false, false);
        Assert.Equal(4u, products.GetRestockRecipeId(20));
    }
}
