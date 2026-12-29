using System;
using System.Collections.Generic;
using StockMate.SpecialWeapons;

namespace StockMate.Rules;

/// <summary>
/// 特殊武器在分仓规则中的形态过滤选项（将原版主武器、骑士副盾与同源款式归为「原版武器与副盾」）。
/// </summary>
public enum SpecialWeaponRuleRole
{
    OriginalWeapon = 1,
    Replica = 2,
    UltimateTotem = 3,
}

/// <summary>
/// 藏在游戏原生「杂货（61）」与「其他（63）」中的二次细分子类型。
/// 由游戏本地 ItemUICategory、FilterGroup 与 ItemAction 表确定性识别。
/// </summary>
public enum ItemSpecialSubtype
{
    None = 0,

    // 制作材料 -> 来自游戏「其他」（63）
    CraftingOtherCosmic = 101,
    CraftingOtherWorkshop = 102,

    // 制作材料 -> 来自游戏「杂货」（61）
    CraftingMiscellanyMaterial = 111,

    // 收藏道具 -> 来自游戏「其他」（63）
    CollectibleOtherMount = 201,
    CollectibleOtherBarding = 202,

    // 收藏道具 -> 来自游戏「杂货」（61）
    CollectibleMiscPortrait = 211,
    CollectibleMiscHairstyle = 212,
    CollectibleMiscEmote = 213,
    CollectibleMiscFashion = 214,
    CollectibleMiscFacewear = 215,
    CollectibleMiscMahjong = 216,
    CollectibleMiscFacepaint = 217,

    // 剩余类型 -> 来自游戏「其他」（63）
    RemainingOtherMasterBook = 301,
    RemainingOtherFolklore = 302,
    RemainingOtherRidingMap = 303,
    RemainingOtherAetheryteTicket = 304,
    RemainingOtherManual = 305,
    RemainingOtherBlueTotem = 306,
    RemainingOtherCompanyWheel = 307,
    RemainingOtherBozjaAction = 308,
    RemainingOtherGeneral = 309,

    // 剩余类型 -> 来自游戏「杂货」（61）
    RemainingMiscGearCoffer = 311,
    RemainingMiscAdventureBook = 312,
    RemainingMiscFieldRecord = 313,
    RemainingMiscTriadPack = 314,
    RemainingMiscChocoboFeed = 315,
    RemainingMiscPrism = 316,
    RemainingMiscGeneral = 319,
}

/// <summary>
/// 物品分类与分仓规则类型定义表：包含制作材料、收藏道具、房屋家具、剩余类型的原生分类与二次细分子类型，以及特殊武器形态映射与分仓大类展示文案。
/// </summary>
public static class ItemCategoryTaxonomy
{
    // 1. 制作材料：原生独立分类（15 项） + 来自「杂货（61）」 + 来自「其他（63）」
    public static readonly uint[] CraftingNativeUiCategoryIds =
    [
        48u, 49u, 50u, 51u, 52u, 53u, 54u, 45u, 47u,
        56u, 83u, 60u, 55u, 82u, 94u,
    ];

    public static readonly ItemSpecialSubtype[] CraftingOtherSubtypes =
    [
        ItemSpecialSubtype.CraftingOtherCosmic,
        ItemSpecialSubtype.CraftingOtherWorkshop,
    ];

    public static readonly ItemSpecialSubtype[] CraftingMiscSubtypes =
    [
        ItemSpecialSubtype.CraftingMiscellanyMaterial,
    ];

    // 2. 收藏道具：原生独立分类（4 项） + 来自「其他（63）」 + 来自「杂货（61）」
    public static readonly uint[] CollectibleNativeUiCategoryIds = [81u, 86u, 94u, 95u];

    public static readonly ItemSpecialSubtype[] CollectibleOtherSubtypes =
    [
        ItemSpecialSubtype.CollectibleOtherMount,
        ItemSpecialSubtype.CollectibleOtherBarding,
    ];

    public static readonly ItemSpecialSubtype[] CollectibleMiscSubtypes =
    [
        ItemSpecialSubtype.CollectibleMiscPortrait,
        ItemSpecialSubtype.CollectibleMiscHairstyle,
        ItemSpecialSubtype.CollectibleMiscEmote,
        ItemSpecialSubtype.CollectibleMiscFashion,
        ItemSpecialSubtype.CollectibleMiscFacewear,
        ItemSpecialSubtype.CollectibleMiscMahjong,
        ItemSpecialSubtype.CollectibleMiscFacepaint,
    ];

    // 3. 房屋家具：原生独立分类（19 项）
    public static readonly uint[] HousingNativeUiCategoryIds =
    [
        57u, 76u, 77u, 78u, 79u, 80u, 73u, 74u, 75u,
        65u, 66u, 67u, 68u, 69u, 70u, 71u, 72u, 64u, 95u,
    ];

    // 4. 剩余类型：常规日用 + 防具饰品 + 艇船部件 + 武器与主副工具 + 来自「其他（63）」 + 来自「杂货（61）」
    public static readonly uint[] RemainingRegularUiCategoryIds =
    [
        33u, 46u, 44u, 58u, 55u, 82u, 60u, 47u, 85u, 112u, 39u,
    ];

    public static readonly uint[] RemainingArmorAccessoryUiCategoryIds =
    [
        11u, 34u, 35u, 37u, 36u, 38u, 41u, 40u, 42u, 43u,
    ];

    public static readonly uint[] RemainingAirshipSubUiCategoryIds =
    [
        90u, 91u, 93u, 92u, 101u, 102u, 103u, 104u,
    ];

    public static readonly uint[] RemainingWeaponUiCategoryIds =
    [
        2u, 3u, 87u, 106u, 5u, 108u, 1u, 96u, 84u, 110u,
        4u, 88u, 107u, 6u, 7u, 10u, 97u, 111u, 8u, 9u,
        98u, 89u, 109u, 105u, 113u,
    ];

    public static readonly uint[] RemainingToolUiCategoryIds =
    [
        12u, 13u, 14u, 15u, 16u, 17u, 18u, 19u, 20u, 21u,
        22u, 23u, 24u, 25u, 26u, 27u, 28u, 29u, 30u, 31u,
        32u, 99u,
    ];

    public static readonly ItemSpecialSubtype[] RemainingOtherSubtypes =
    [
        ItemSpecialSubtype.RemainingOtherMasterBook,
        ItemSpecialSubtype.RemainingOtherFolklore,
        ItemSpecialSubtype.RemainingOtherRidingMap,
        ItemSpecialSubtype.RemainingOtherAetheryteTicket,
        ItemSpecialSubtype.RemainingOtherManual,
        ItemSpecialSubtype.RemainingOtherBlueTotem,
        ItemSpecialSubtype.RemainingOtherCompanyWheel,
        ItemSpecialSubtype.RemainingOtherBozjaAction,
        ItemSpecialSubtype.RemainingOtherGeneral,
    ];

    public static readonly ItemSpecialSubtype[] RemainingMiscSubtypes =
    [
        ItemSpecialSubtype.RemainingMiscGearCoffer,
        ItemSpecialSubtype.RemainingMiscAdventureBook,
        ItemSpecialSubtype.RemainingMiscFieldRecord,
        ItemSpecialSubtype.RemainingMiscTriadPack,
        ItemSpecialSubtype.RemainingMiscChocoboFeed,
        ItemSpecialSubtype.RemainingMiscPrism,
        ItemSpecialSubtype.RemainingMiscGeneral,
    ];

    public static bool IsCraftingNativeUiCategoryId(uint uiCategoryId) =>
        uiCategoryId is 45u or 47u or 48u or 49u or 50u or 51u or 52u or 53u or 54u or 55u or 56u or 60u or 82u or 83u or 94u;

    public static bool IsHousingNativeUiCategoryId(uint uiCategoryId) =>
        uiCategoryId is 57u or (>= 64u and <= 80u) or 95u;

    public static bool IsCollectibleNativeUiCategoryId(uint uiCategoryId) =>
        uiCategoryId is 81u or 86u or 94u or 95u;

    public static bool IsRemainingNativeUiCategoryId(uint uiCategoryId) =>
        uiCategoryId > 0u
        && uiCategoryId is not (59u or 61u or 62u or 63u or 100u)
        && !IsHousingNativeUiCategoryId(uiCategoryId)
        && !IsCollectibleNativeUiCategoryId(uiCategoryId);

    public static bool IsCraftingSpecialSubtype(ItemSpecialSubtype subtype) => subtype is
        ItemSpecialSubtype.CraftingOtherCosmic
        or ItemSpecialSubtype.CraftingOtherWorkshop
        or ItemSpecialSubtype.CraftingMiscellanyMaterial;

    public static bool IsCollectibleSpecialSubtype(ItemSpecialSubtype subtype) => subtype is
        ItemSpecialSubtype.CollectibleOtherMount
        or ItemSpecialSubtype.CollectibleOtherBarding
        or ItemSpecialSubtype.CollectibleMiscPortrait
        or ItemSpecialSubtype.CollectibleMiscHairstyle
        or ItemSpecialSubtype.CollectibleMiscEmote
        or ItemSpecialSubtype.CollectibleMiscFashion
        or ItemSpecialSubtype.CollectibleMiscFacewear
        or ItemSpecialSubtype.CollectibleMiscMahjong
        or ItemSpecialSubtype.CollectibleMiscFacepaint;

    public static bool IsRemainingSpecialSubtype(ItemSpecialSubtype subtype) => subtype is
        ItemSpecialSubtype.RemainingOtherMasterBook
        or ItemSpecialSubtype.RemainingOtherFolklore
        or ItemSpecialSubtype.RemainingOtherRidingMap
        or ItemSpecialSubtype.RemainingOtherAetheryteTicket
        or ItemSpecialSubtype.RemainingOtherManual
        or ItemSpecialSubtype.RemainingOtherBlueTotem
        or ItemSpecialSubtype.RemainingOtherCompanyWheel
        or ItemSpecialSubtype.RemainingOtherBozjaAction
        or ItemSpecialSubtype.RemainingOtherGeneral
        or ItemSpecialSubtype.RemainingMiscGearCoffer
        or ItemSpecialSubtype.RemainingMiscAdventureBook
        or ItemSpecialSubtype.RemainingMiscFieldRecord
        or ItemSpecialSubtype.RemainingMiscTriadPack
        or ItemSpecialSubtype.RemainingMiscChocoboFeed
        or ItemSpecialSubtype.RemainingMiscPrism
        or ItemSpecialSubtype.RemainingMiscGeneral;

    public static ItemSpecialSubtype ClassifySpecialSubtype(
        uint uiCategoryId,
        bool isMaterialInScope,
        byte filterGroup,
        ushort actionType,
        ushort actionData1)
    {
        if (uiCategoryId == 63u)
        {
            if (isMaterialInScope)
            {
                return filterGroup == 12
                    ? ItemSpecialSubtype.CraftingOtherWorkshop
                    : ItemSpecialSubtype.CraftingOtherCosmic;
            }

            return actionType switch
            {
                1322 => ItemSpecialSubtype.CollectibleOtherMount,
                1013 => ItemSpecialSubtype.CollectibleOtherBarding,
                2136 => ItemSpecialSubtype.RemainingOtherMasterBook,
                4107 => ItemSpecialSubtype.RemainingOtherFolklore,
                2633 when actionData1 is 1306 or 1307 => ItemSpecialSubtype.RemainingOtherRidingMap,
                2633 when actionData1 == 0 => ItemSpecialSubtype.RemainingOtherBlueTotem,
                9994 => ItemSpecialSubtype.RemainingOtherAetheryteTicket,
                816 => ItemSpecialSubtype.RemainingOtherManual,
                0 when filterGroup == 26 => ItemSpecialSubtype.RemainingOtherCompanyWheel,
                0 when filterGroup is 37 or 39 => ItemSpecialSubtype.RemainingOtherBozjaAction,
                _ => ItemSpecialSubtype.RemainingOtherGeneral,
            };
        }

        if (uiCategoryId == 61u)
        {
            if (isMaterialInScope)
            {
                return ItemSpecialSubtype.CraftingMiscellanyMaterial;
            }

            return actionType switch
            {
                29459 => ItemSpecialSubtype.CollectibleMiscPortrait,
                2633 when actionData1 == 5854 => ItemSpecialSubtype.CollectibleMiscPortrait,
                2633 when actionData1 == 4659 => ItemSpecialSubtype.CollectibleMiscHairstyle,
                20086 => ItemSpecialSubtype.CollectibleMiscFashion,
                37312 => ItemSpecialSubtype.CollectibleMiscFacewear,
                2633 when actionData1 == 10900 => ItemSpecialSubtype.CollectibleMiscMahjong,
                2633 when actionData1 == 9390 => ItemSpecialSubtype.CollectibleMiscFacepaint,
                2633 when actionData1 != 0 && actionData1 != 9949 => ItemSpecialSubtype.CollectibleMiscEmote,
                4647 or 29153 => ItemSpecialSubtype.RemainingMiscGearCoffer,
                25174 => ItemSpecialSubtype.RemainingMiscAdventureBook,
                19743 or 43141 => ItemSpecialSubtype.RemainingMiscFieldRecord,
                2120 => ItemSpecialSubtype.RemainingMiscTriadPack,
                2483 => ItemSpecialSubtype.RemainingMiscChocoboFeed,
                944 => ItemSpecialSubtype.RemainingMiscPrism,
                _ => ItemSpecialSubtype.RemainingMiscGeneral,
            };
        }

        return ItemSpecialSubtype.None;
    }

    public static string GetSpecialSubtypeDisplayName(ItemSpecialSubtype subtype) => subtype switch
    {
        ItemSpecialSubtype.CraftingOtherCosmic => "宇宙探索素材",
        ItemSpecialSubtype.CraftingOtherWorkshop => "部队工坊艇船材料",
        ItemSpecialSubtype.CraftingMiscellanyMaterial => "杂货类制作材料",
        ItemSpecialSubtype.CollectibleOtherMount => "坐骑",
        ItemSpecialSubtype.CollectibleOtherBarding => "陆行鸟装甲",
        ItemSpecialSubtype.CollectibleMiscPortrait => "肖像教材",
        ItemSpecialSubtype.CollectibleMiscHairstyle => "发型样式",
        ItemSpecialSubtype.CollectibleMiscEmote => "演技教材",
        ItemSpecialSubtype.CollectibleMiscFashion => "时尚配饰",
        ItemSpecialSubtype.CollectibleMiscFacewear => "面部配饰",
        ItemSpecialSubtype.CollectibleMiscMahjong => "方城金句集",
        ItemSpecialSubtype.CollectibleMiscFacepaint => "面妆样式",
        ItemSpecialSubtype.RemainingOtherMasterBook => "秘籍",
        ItemSpecialSubtype.RemainingOtherFolklore => "传承录",
        ItemSpecialSubtype.RemainingOtherRidingMap => "详细地图",
        ItemSpecialSubtype.RemainingOtherAetheryteTicket => "传送网使用券",
        ItemSpecialSubtype.RemainingOtherManual => "经验指南",
        ItemSpecialSubtype.RemainingOtherBlueTotem => "青魔图腾",
        ItemSpecialSubtype.RemainingOtherCompanyWheel => "充能转轮",
        ItemSpecialSubtype.RemainingOtherBozjaAction => "失传技能与碎晶",
        ItemSpecialSubtype.RemainingOtherGeneral => "未分类道具",
        ItemSpecialSubtype.RemainingMiscGearCoffer => "武器与装备箱",
        ItemSpecialSubtype.RemainingMiscAdventureBook => "冒险录",
        ItemSpecialSubtype.RemainingMiscFieldRecord => "战果与调查记录",
        ItemSpecialSubtype.RemainingMiscTriadPack => "九宫幻卡包",
        ItemSpecialSubtype.RemainingMiscChocoboFeed => "陆行鸟饲料",
        ItemSpecialSubtype.RemainingMiscPrism => "魔法棱晶与消耗杂货",
        ItemSpecialSubtype.RemainingMiscGeneral => "未分类杂货",
        _ => string.Empty,
    };

    public static string GetSpecialSubtypeTooltip(ItemSpecialSubtype subtype) => subtype switch
    {
        ItemSpecialSubtype.CraftingOtherCosmic => "用于宇宙探索的加工和交纳。",
        ItemSpecialSubtype.CraftingOtherWorkshop => "用于在部队工坊制作飞空艇和潜水艇部件。",
        ItemSpecialSubtype.CollectibleOtherMount => "包括用于解锁坐骑的角笛、认证密钥等。",
        ItemSpecialSubtype.CollectibleOtherBarding => "包括陆行鸟装甲和半装甲。",
        ItemSpecialSubtype.CollectibleMiscEmote => "用于学习情感动作。",
        ItemSpecialSubtype.CollectibleMiscFashion => "包括阳伞、翅膀等时尚配饰。",
        ItemSpecialSubtype.CollectibleMiscFacewear => "包括眼镜等面部配饰。",
        ItemSpecialSubtype.RemainingOtherManual => "包括军用和商用的工程学指南、生存学指南。",
        ItemSpecialSubtype.RemainingOtherBozjaAction => "包括博兹雅的失传技能和记忆。",
        ItemSpecialSubtype.RemainingOtherGeneral => "「其他」分类中未单独列出的非制作材料。",
        ItemSpecialSubtype.RemainingMiscAdventureBook => "包括剧情冒险录和职业冒险录。",
        ItemSpecialSubtype.RemainingMiscChocoboFeed => "用于陆行鸟变色或培育。",
        ItemSpecialSubtype.RemainingMiscGeneral => "「杂货」分类中未单独列出的非制作材料，如亚拉戈币和代币。",
        _ => string.Empty,
    };

    public static string GetDefaultUiCategoryName(uint uiCategoryId) => uiCategoryId switch
    {
        1u => "格斗武器",
        2u => "单手剑",
        3u => "大斧",
        4u => "弓",
        5u => "长枪",
        6u => "单手咒杖",
        7u => "双手咒杖",
        8u => "单手幻杖",
        9u => "双手幻杖",
        10u => "魔导书",
        11u => "盾",
        12u => "刻木工具（主工具）",
        13u => "刻木工具（副工具）",
        14u => "锻铁工具（主工具）",
        15u => "锻铁工具（副工具）",
        16u => "铸甲工具（主工具）",
        17u => "铸甲工具（副工具）",
        18u => "雕金工具（主工具）",
        19u => "雕金工具（副工具）",
        20u => "制革工具（主工具）",
        21u => "制革工具（副工具）",
        22u => "裁衣工具（主工具）",
        23u => "裁衣工具（副工具）",
        24u => "炼金工具（主工具）",
        25u => "炼金工具（副工具）",
        26u => "烹调工具（主工具）",
        27u => "烹调工具（副工具）",
        28u => "采矿工具（主工具）",
        29u => "采矿工具（副工具）",
        30u => "园艺工具（主工具）",
        31u => "园艺工具（副工具）",
        32u => "捕鱼用具（主工具）",
        33u => "钓饵",
        34u => "头部防具",
        35u => "身体防具",
        36u => "腿部防具",
        37u => "手部防具",
        38u => "脚部防具",
        39u => "停止流通道具",
        40u => "项链",
        41u => "耳饰",
        42u => "手镯",
        43u => "戒指",
        44u => "药品",
        45u => "食材",
        46u => "食品",
        47u => "水产品",
        48u => "石材",
        49u => "金属",
        50u => "木材",
        51u => "布料",
        52u => "皮革",
        53u => "骨材",
        54u => "炼金原料",
        55u => "染料",
        56u => "部件",
        57u => "家具",
        58u => "魔晶石",
        60u => "触媒",
        61u => "杂货",
        63u => "其他",
        64u => "房产证书",
        65u => "房顶",
        66u => "外墙",
        67u => "窗户",
        68u => "房门",
        69u => "房顶装饰",
        70u => "外墙装饰",
        71u => "门牌",
        72u => "院墙",
        73u => "内墙",
        74u => "地板",
        75u => "屋顶照明",
        76u => "庭具",
        77u => "桌台",
        78u => "桌上",
        79u => "壁挂",
        80u => "地毯",
        81u => "宠物",
        82u => "栽培用品",
        83u => "半魔晶石",
        84u => "双剑",
        85u => "杂货（季节活动）",
        86u => "九宫幻卡",
        87u => "双手剑",
        88u => "火枪",
        89u => "天球仪",
        90u => "飞空艇部件（船体）",
        91u => "飞空艇部件（舾装）",
        92u => "飞空艇部件（船尾）",
        93u => "飞空艇部件（船首）",
        94u => "管弦乐琴乐谱",
        95u => "绘画作品",
        96u => "武士刀",
        97u => "刺剑",
        98u => "魔导书（学者专用）",
        99u => "捕鱼用具（副工具）",
        101u => "潜水艇部件（船体）",
        102u => "潜水艇部件（船尾）",
        103u => "潜水艇部件（船首）",
        104u => "潜水艇部件（舰桥）",
        105u => "青魔杖",
        106u => "枪刃",
        107u => "投掷武器",
        108u => "双手镰刀",
        109u => "贤具",
        110u => "蝰蛇对剑",
        111u => "画笔",
        112u => "套装",
        113u => "单手斧",
        _ => $"分类#{uiCategoryId}",
    };

    public static bool TryGetSingleCategoryGroup(uint uiCategoryId, out MaterialCategoryGroup group)
    {
        switch (uiCategoryId)
        {
            case 33u: group = MaterialCategoryGroup.FishingTackle; return true;
            case 46u: group = MaterialCategoryGroup.Meals; return true;
            case 44u: group = MaterialCategoryGroup.Medicines; return true;
            case 58u: group = MaterialCategoryGroup.Materia; return true;
            case 55u: group = MaterialCategoryGroup.Dyes; return true;
            case 61u: group = MaterialCategoryGroup.Miscellany; return true;
            case 82u: group = MaterialCategoryGroup.Gardening; return true;
            default: group = default; return false;
        }
    }

    public static bool TryGetSingleUiCategoryId(MaterialCategoryGroup group, out uint uiCategoryId)
    {
        switch (group)
        {
            case MaterialCategoryGroup.FishingTackle: uiCategoryId = 33u; return true;
            case MaterialCategoryGroup.Meals: uiCategoryId = 46u; return true;
            case MaterialCategoryGroup.Medicines: uiCategoryId = 44u; return true;
            case MaterialCategoryGroup.Materia: uiCategoryId = 58u; return true;
            case MaterialCategoryGroup.Dyes: uiCategoryId = 55u; return true;
            case MaterialCategoryGroup.Miscellany: uiCategoryId = 61u; return true;
            case MaterialCategoryGroup.Gardening: uiCategoryId = 82u; return true;
            default: uiCategoryId = 0u; return false;
        }
    }

    public static bool MatchesCategoryGroup(MaterialCategoryGroup group, uint uiCategoryId, RuleItemScope scope) => group switch
    {
        MaterialCategoryGroup.MetalStone => uiCategoryId is 48u or 49u,
        MaterialCategoryGroup.Lumber => uiCategoryId == 50u,
        MaterialCategoryGroup.ClothLeather => uiCategoryId is 51u or 52u,
        MaterialCategoryGroup.BoneAlchemy => uiCategoryId is 53u or 54u,
        MaterialCategoryGroup.IngredientSeafood => uiCategoryId is 45u or 47u,
        MaterialCategoryGroup.PartsOther => scope == RuleItemScope.CraftingMaterialsOnly
            ? RetainerOrganizationRule.ClassifyUiCategory(uiCategoryId) == MaterialCategoryGroup.PartsOther
            : uiCategoryId is 56u or 60u or 83u or (>= 90u and <= 93u) or (>= 101u and <= 104u),
        MaterialCategoryGroup.FishingTackle => uiCategoryId == 33u,
        MaterialCategoryGroup.Meals => uiCategoryId == 46u,
        MaterialCategoryGroup.Medicines => uiCategoryId == 44u,
        MaterialCategoryGroup.Materia => uiCategoryId == 58u,
        MaterialCategoryGroup.Dyes => uiCategoryId == 55u,
        MaterialCategoryGroup.Miscellany => uiCategoryId == 61u,
        MaterialCategoryGroup.Gardening => uiCategoryId == 82u,
        MaterialCategoryGroup.Housing => IsHousingNativeUiCategoryId(uiCategoryId),
        MaterialCategoryGroup.Collectibles => IsCollectibleNativeUiCategoryId(uiCategoryId),
        _ => false,
    };

    public static readonly SpecialWeaponSeriesGroup[] AllSpecialWeaponGroups =
    [
        SpecialWeaponSeriesGroup.Ultimate,
        SpecialWeaponSeriesGroup.CombatRelic,
        SpecialWeaponSeriesGroup.CrafterGathererRelic,
        SpecialWeaponSeriesGroup.DeepDungeonAndPrimal,
        SpecialWeaponSeriesGroup.OtherRare,
    ];

    public static readonly SpecialWeaponRuleRole[] AllSpecialWeaponRoles =
    [
        SpecialWeaponRuleRole.OriginalWeapon,
        SpecialWeaponRuleRole.Replica,
        SpecialWeaponRuleRole.UltimateTotem,
    ];

    public static SpecialWeaponRuleRole MapSpecialWeaponRole(SpecialWeaponItemRole role) => role switch
    {
        SpecialWeaponItemRole.Replica => SpecialWeaponRuleRole.Replica,
        SpecialWeaponItemRole.UltimateTotem => SpecialWeaponRuleRole.UltimateTotem,
        _ => SpecialWeaponRuleRole.OriginalWeapon,
    };

    public static string GetSpecialWeaponRoleDisplayName(SpecialWeaponRuleRole role) => role switch
    {
        SpecialWeaponRuleRole.OriginalWeapon => "原版武器与副盾",
        SpecialWeaponRuleRole.Replica => "复刻品",
        SpecialWeaponRuleRole.UltimateTotem => "绝境战图腾",
        _ => "其他",
    };

    public static string GetMaterialCategoryDisplayName(MaterialCategoryGroup group) => group switch
    {
        MaterialCategoryGroup.MetalStone => "金属与石材",
        MaterialCategoryGroup.Lumber => "木材",
        MaterialCategoryGroup.ClothLeather => "布料与皮革",
        MaterialCategoryGroup.BoneAlchemy => "骨材与炼金材料",
        MaterialCategoryGroup.IngredientSeafood => "食材与水产",
        MaterialCategoryGroup.PartsOther => "部件与杂项",
        MaterialCategoryGroup.FishingTackle => "钓饵",
        MaterialCategoryGroup.Meals => "食品",
        MaterialCategoryGroup.Medicines => "药品",
        MaterialCategoryGroup.Materia => "魔晶石",
        MaterialCategoryGroup.Dyes => "染料",
        MaterialCategoryGroup.Miscellany => "杂货",
        MaterialCategoryGroup.Gardening => "栽培用品",
        MaterialCategoryGroup.Housing => "房屋家具",
        MaterialCategoryGroup.Collectibles => "收藏道具",
        MaterialCategoryGroup.Remaining => "剩余类型",
        MaterialCategoryGroup.WhitelistBundle => "白名单与保护组",
        _ => "其他",
    };

    public static string GetMaterialCategoryTooltip(MaterialCategoryGroup group) => group switch
    {
        MaterialCategoryGroup.Housing => "包括家具、庭具、房屋内外装、房产证书和绘画作品等。",
        MaterialCategoryGroup.Collectibles => "包括宠物、坐骑、九宫幻卡、乐谱、发型和配饰等。",
        MaterialCategoryGroup.Remaining => "未选子分类时，包含制作材料、特殊武器、收藏道具和房屋家具以外的可移动物品。",
        MaterialCategoryGroup.WhitelistBundle => "可按白名单分组或特殊武器筛选。清空选择后，本项暂不匹配。",
        MaterialCategoryGroup.PartsOther => "包含部件、触媒、半魔晶石等其余制作材料",
        _ => GetMaterialCategoryDisplayName(group),
    };
}
