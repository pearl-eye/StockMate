using System.Collections.Generic;

namespace StockMate.Knowledge;

/// <summary>
/// 记录所有配方成品，同时按制作笔记的选方规则为备料保留一个配方编号。
/// 备料可使用任务配方并需要水晶，难度判定单独保存全部非任务配方。
/// </summary>
internal sealed class RecipeProductIndex
{
    private readonly Dictionary<uint, (bool Quest, bool Expert, uint RecipeId)?> products = [];

    public bool IsCraftable(uint itemId) => this.products.ContainsKey(itemId);

    public uint? GetRestockRecipeId(uint itemId) => this.products.GetValueOrDefault(itemId)?.RecipeId;

    public void Add(uint resultId, uint recipeId, int yield, bool quest, bool expert)
    {
        if (resultId == 0)
        {
            return;
        }

        if (resultId is >= 2 and <= 19 || yield <= 0)
        {
            this.products.TryAdd(resultId, null);
            return;
        }

        var candidate = (quest, expert, recipeId);
        if (this.products.GetValueOrDefault(resultId) is not { } current || candidate.CompareTo(current) < 0)
        {
            this.products[resultId] = candidate;
        }
    }
}
