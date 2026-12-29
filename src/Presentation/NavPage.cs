using StockMate.Inventory;

namespace StockMate.Presentation;

/// <summary>
/// 与具体 UI 渲染引擎解耦的一级页面标识。
/// </summary>
public enum NavPage
{
    Intro = 0,
    RetainerInventory = 1,
    PlayerBag = 2,
    SaddleBag = 3,
    PremiumSaddleBag = 4,
    Features = 5,
    Whitelist = 6,
    Organization = 7,
    Commands = 8,
    AchievementArmoire = 9,
    Settings = 10,
    SpecialWeapons = 11,
}

internal static class NavPageCatalog
{
    public static string GetTitle(NavPage page) => page switch
    {
        NavPage.Intro => "使用介绍",
        NavPage.RetainerInventory => "雇员库存",
        NavPage.PlayerBag => "背包",
        NavPage.SaddleBag => "陆行鸟鞍囊",
        NavPage.PremiumSaddleBag => "高级陆行鸟鞍囊",
        NavPage.Features => "功能",
        NavPage.Whitelist => "白名单",
        NavPage.Organization => "分仓整理",
        NavPage.AchievementArmoire => "成就收藏柜",
        NavPage.SpecialWeapons => "特殊武器",
        NavPage.Settings => "设置",
        NavPage.Commands => "指令帮助",
        _ => "StockMate",
    };

    public static bool TryGetInventoryScope(NavPage page, out InventoryScope scope)
    {
        switch (page)
        {
            case NavPage.RetainerInventory:
                scope = InventoryScope.Retainer;
                return true;
            case NavPage.PlayerBag:
                scope = InventoryScope.PlayerBag;
                return true;
            case NavPage.SaddleBag:
                scope = InventoryScope.SaddleBag;
                return true;
            case NavPage.PremiumSaddleBag:
                scope = InventoryScope.PremiumSaddleBag;
                return true;
            default:
                scope = default;
                return false;
        }
    }

    public static NavPage FromInventoryScope(InventoryScope scope) => scope switch
    {
        InventoryScope.Retainer => NavPage.RetainerInventory,
        InventoryScope.PlayerBag => NavPage.PlayerBag,
        InventoryScope.SaddleBag => NavPage.SaddleBag,
        InventoryScope.PremiumSaddleBag => NavPage.PremiumSaddleBag,
        _ => NavPage.Intro,
    };
}
