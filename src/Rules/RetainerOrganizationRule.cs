using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Knowledge;
using StockMate.SpecialWeapons;

namespace StockMate.Rules;

/// <summary>
/// 版本块匹配口径：仅限该版本新增材料 vs 含跨版本复用老材料。
/// </summary>
public enum ExpansionMatchMode
{
    /// <summary>
    /// 仅该版本新增材料（按材料最低直接配方用途等级判定，例如 7.x 仅匹配 91~100 级才开始使用的 7.0 新材）。
    /// </summary>
    IntroducedInBand = 0,

    /// <summary>
    /// 含跨版本复用材料（按最高直接配方用途等级判定，只要 7.x 配方用到即匹配）。
    /// </summary>
    MaxUsageInBand = 1,
}

/// <summary>
/// 用于迁移早期版本分仓规则的物品范围枚举；当前版本规则固定规范为 AllItems，实际范围由五大分类开关与筛选条件决定。
/// </summary>
public enum RuleItemScope
{
    CraftingMaterialsOnly = 0,
    AllItems = 1,
}

/// <summary>
/// 分仓规则使用的物品大类分组标识。
/// 1..6 与 10..16 保留用于迁移早期规则配置；17..20 对应房屋家具、收藏道具、剩余类型与白名单与保护组。
/// </summary>
public enum MaterialCategoryGroup
{
    MetalStone = 1,
    Lumber = 2,
    ClothLeather = 3,
    BoneAlchemy = 4,
    IngredientSeafood = 5,
    PartsOther = 6,
    FishingTackle = 10,
    Meals = 11,
    Medicines = 12,
    Materia = 13,
    Dyes = 14,
    Miscellany = 15,
    Gardening = 16,
    Housing = 17,
    Collectibles = 18,
    Remaining = 19,
    WhitelistBundle = 20,
}

public enum OrganizationVerdictFilter
{
    Any = 0,
    LowDifficultyOnly = 1,
    HighDifficultyOnly = 2,
    PriorityKeepOnly = 3,
    KeepAndPriorityOnly = 4,
}

internal enum WhitelistMatchMode
{
    All,
    Selected,
    None,
}

/// <summary>
/// 单条分仓规则：支持按五大物品分类、通用筛选条件与指定物品列表匹配，并可分配一个或多个仓库（雇员仓库或陆行鸟鞍囊）组成容量池。
/// </summary>
public sealed partial class RetainerOrganizationRule
{
    public const int CurrentRuleVersion = 2;

    internal static string NewRuleId() => Guid.NewGuid().ToString("N")[..12];

    public static RetainerOrganizationRule CreateNew() => new() { RuleVersion = CurrentRuleVersion };

    public string RuleId { get; set; } = NewRuleId();

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public int RuleVersion { get; set; }

    public bool IncludeCraftingMaterials { get; set; }

    public RuleItemScope ItemScope { get; set; } = RuleItemScope.CraftingMaterialsOnly;

    /// <summary>
    /// 分配给该规则的仓库标识列表（包含雇员匿名标识与陆行鸟鞍囊固定标识），按优先顺序排列，满仓时自动顺延至下一个仓库。
    /// </summary>
    public List<string> AssignedRetainerKeys { get; set; } = [];

    public List<UsageExpansionBand> ExpansionBands { get; set; } = [];

    public ExpansionMatchMode ExpansionMode { get; set; } = ExpansionMatchMode.IntroducedInBand;

    public List<AcquisitionSourceType> Sources { get; set; } = [];

    public static readonly uint[] CraftingUiCategoryIds = ItemCategoryTaxonomy.CraftingNativeUiCategoryIds;

    public static readonly uint[] HousingUiCategoryIds = ItemCategoryTaxonomy.HousingNativeUiCategoryIds;

    public static readonly uint[] CollectibleUiCategoryIds = ItemCategoryTaxonomy.CollectibleNativeUiCategoryIds;

    public List<MaterialCategoryGroup> MaterialCategories { get; set; } = [];

    public List<uint> CraftingSubCategoryIds { get; set; } = [];

    public List<ItemSpecialSubtype> CraftingSpecialSubtypes { get; set; } = [];

    public List<uint> HousingSubCategoryIds { get; set; } = [];

    public List<uint> CollectibleSubCategoryIds { get; set; } = [];

    public List<ItemSpecialSubtype> CollectibleSpecialSubtypes { get; set; } = [];

    public List<uint> RemainingSubCategoryIds { get; set; } = [];

    public List<ItemSpecialSubtype> RemainingSpecialSubtypes { get; set; } = [];

    public bool IncludeSpecialWeapons { get; set; }

    public List<SpecialWeaponSeriesGroup> SpecialWeaponGroups { get; set; } = [];

    public List<SpecialWeaponRuleRole> SpecialWeaponRoles { get; set; } = [];

    public List<string> WhitelistGroupIds { get; set; } = [];

    // 旧规则未指定分组时包含全部白名单与特殊武器。清空已有选择后，保留空条件，防止扩大范围。
    public bool RequireWhitelistSelection { get; set; }

    internal WhitelistMatchMode WhitelistMode =>
        this.IncludeSpecialWeapons || this.WhitelistGroupIds.Count > 0
            ? WhitelistMatchMode.Selected
            : this.RequireWhitelistSelection ? WhitelistMatchMode.None : WhitelistMatchMode.All;

    public List<uint> UiCategoryIds { get; set; } = [];

    public string NameKeywords { get; set; } = string.Empty;

    public List<uint> TargetItemIds { get; set; } = [];

    public int? MinItemLevel { get; set; }

    public int? MaxItemLevel { get; set; }

    public bool RequireWhitelisted { get; set; }

    public bool RequireMasterOrExpert { get; set; }

    public OrganizationVerdictFilter VerdictFilter { get; set; } = OrganizationVerdictFilter.Any;

    public double? MinDifficultyScore { get; set; }

    public double? MaxDifficultyScore { get; set; }

    public string WhitelistNoteKeyword { get; set; } = string.Empty;

    internal void RemoveWhitelistGroups(string? groupId = null)
    {
        if (this.WhitelistGroupIds.RemoveAll(id => groupId is null || id == groupId) > 0)
        {
            this.RequireWhitelistSelection = true;
        }
    }

    internal void SetSpecialWeaponSelection(bool selected)
    {
        if (this.IncludeSpecialWeapons && !selected)
        {
            this.RequireWhitelistSelection = true;
        }

        this.IncludeSpecialWeapons = selected;
    }

    public static bool IsCraftingMaterialCategoryGroup(MaterialCategoryGroup group) => (int)group is >= 1 and <= 6;

    public static bool IsCraftingUiCategoryId(uint uiCategoryId) =>
        ItemCategoryTaxonomy.IsCraftingNativeUiCategoryId(uiCategoryId);

    public static IReadOnlyList<uint> ExpandLegacyCraftingCategoryGroup(MaterialCategoryGroup group) => group switch
    {
        MaterialCategoryGroup.MetalStone => [48u, 49u],
        MaterialCategoryGroup.Lumber => [50u],
        MaterialCategoryGroup.ClothLeather => [51u, 52u],
        MaterialCategoryGroup.BoneAlchemy => [53u, 54u],
        MaterialCategoryGroup.IngredientSeafood => [45u, 47u],
        MaterialCategoryGroup.PartsOther => [55u, 56u, 60u, 82u, 83u, 94u],
        _ => [],
    };

    public static bool IsHousingUiCategoryId(uint uiCategoryId) =>
        ItemCategoryTaxonomy.IsHousingNativeUiCategoryId(uiCategoryId);

    public static bool IsCollectibleUiCategoryId(uint uiCategoryId) =>
        ItemCategoryTaxonomy.IsCollectibleNativeUiCategoryId(uiCategoryId);

    private static string ResolveUiCategoryDisplay(uint uiCategoryId, Func<uint, string>? resolveUiCategoryName)
    {
        var label = resolveUiCategoryName?.Invoke(uiCategoryId);
        return string.IsNullOrWhiteSpace(label) ? GetDefaultUiCategoryName(uiCategoryId) : label;
    }

    public static bool TryGetSingleCategoryGroup(uint uiCategoryId, out MaterialCategoryGroup group) =>
        ItemCategoryTaxonomy.TryGetSingleCategoryGroup(uiCategoryId, out group);

    public static bool TryGetSingleUiCategoryId(MaterialCategoryGroup group, out uint uiCategoryId) =>
        ItemCategoryTaxonomy.TryGetSingleUiCategoryId(group, out uiCategoryId);

    public static string GetDefaultUiCategoryName(uint uiCategoryId) =>
        ItemCategoryTaxonomy.GetDefaultUiCategoryName(uiCategoryId);

    public bool MatchesCraftingSubCategory(uint uiCategoryId, ItemSpecialSubtype specialSubtype = ItemSpecialSubtype.None)
    {
        var hasNative = this.CraftingSubCategoryIds.Count > 0;
        var hasSpecial = this.CraftingSpecialSubtypes.Count > 0;
        var hasLegacy = this.MaterialCategories.Any(IsCraftingMaterialCategoryGroup);
        if (!hasNative && !hasSpecial && !hasLegacy)
        {
            return true;
        }

        if (hasNative && IsCraftingUiCategoryId(uiCategoryId) && this.CraftingSubCategoryIds.Contains(uiCategoryId))
        {
            return true;
        }

        if (hasSpecial && ItemCategoryTaxonomy.IsCraftingSpecialSubtype(specialSubtype) && this.CraftingSpecialSubtypes.Contains(specialSubtype))
        {
            return true;
        }

        if (hasNative && uiCategoryId is 61u or 63u && this.CraftingSubCategoryIds.Contains(uiCategoryId))
        {
            return true;
        }

        return hasLegacy && this.MaterialCategories.Contains(ClassifyUiCategory(uiCategoryId));
    }

    public void MigrateLegacyCraftingCategories()
    {
        if (this.CraftingSubCategoryIds.Remove(61u))
        {
            AddUnique(this.CraftingSpecialSubtypes, ItemSpecialSubtype.CraftingMiscellanyMaterial);
        }

        if (this.CraftingSubCategoryIds.Remove(63u))
        {
            AddUnique(this.CraftingSpecialSubtypes, ItemSpecialSubtype.CraftingOtherCosmic);
            AddUnique(this.CraftingSpecialSubtypes, ItemSpecialSubtype.CraftingOtherWorkshop);
        }

        var legacyGroups = this.MaterialCategories.Where(IsCraftingMaterialCategoryGroup).Distinct().ToList();
        if (legacyGroups.Count > 0)
        {
            foreach (var group in legacyGroups)
            {
                foreach (var id in ExpandLegacyCraftingCategoryGroup(group))
                {
                    AddUnique(this.CraftingSubCategoryIds, id);
                }

                if (group == MaterialCategoryGroup.PartsOther)
                {
                    AddUnique(this.CraftingSpecialSubtypes, ItemSpecialSubtype.CraftingMiscellanyMaterial);
                    AddUnique(this.CraftingSpecialSubtypes, ItemSpecialSubtype.CraftingOtherCosmic);
                    AddUnique(this.CraftingSpecialSubtypes, ItemSpecialSubtype.CraftingOtherWorkshop);
                }
            }

            this.MaterialCategories.RemoveAll(IsCraftingMaterialCategoryGroup);
        }

        this.CraftingSubCategoryIds.Sort();
        this.CraftingSpecialSubtypes.Sort();
    }

    public bool MatchesSpecialWeapon(SpecialWeaponSeriesGroup? swGroup, SpecialWeaponItemRole? swRole)
    {
        if (!swGroup.HasValue)
        {
            return false;
        }

        if (this.SpecialWeaponGroups.Count > 0 && !this.SpecialWeaponGroups.Contains(swGroup.Value))
        {
            return false;
        }

        if (this.SpecialWeaponRoles.Count > 0
            && (!swRole.HasValue || !this.SpecialWeaponRoles.Contains(ItemCategoryTaxonomy.MapSpecialWeaponRole(swRole.Value))))
        {
            return false;
        }

        return true;
    }

    public bool MatchesNonCraftingCategoryGroup(
        MaterialCategoryGroup group,
        uint uiCategoryId,
        bool isMaterialInScope = false,
        ItemSpecialSubtype specialSubtype = ItemSpecialSubtype.None,
        bool isWhitelisted = false,
        IReadOnlyList<string>? itemWhitelistGroupIds = null,
        SpecialWeaponSeriesGroup? swGroup = null,
        SpecialWeaponItemRole? swRole = null) => group switch
    {
        MaterialCategoryGroup.Housing => this.HousingSubCategoryIds.Count > 0
            ? IsHousingUiCategoryId(uiCategoryId) && this.HousingSubCategoryIds.Contains(uiCategoryId)
            : IsHousingUiCategoryId(uiCategoryId),
        MaterialCategoryGroup.Collectibles => this.CollectibleSubCategoryIds.Count > 0 || this.CollectibleSpecialSubtypes.Count > 0
            ? (IsCollectibleUiCategoryId(uiCategoryId) && this.CollectibleSubCategoryIds.Contains(uiCategoryId))
                || (ItemCategoryTaxonomy.IsCollectibleSpecialSubtype(specialSubtype) && this.CollectibleSpecialSubtypes.Contains(specialSubtype))
            : IsCollectibleUiCategoryId(uiCategoryId) || ItemCategoryTaxonomy.IsCollectibleSpecialSubtype(specialSubtype),
        MaterialCategoryGroup.WhitelistBundle => this.WhitelistMode switch
        {
            WhitelistMatchMode.All => isWhitelisted || swGroup.HasValue,
            WhitelistMatchMode.Selected => (this.IncludeSpecialWeapons && this.MatchesSpecialWeapon(swGroup, swRole))
                || (isWhitelisted && itemWhitelistGroupIds is { Count: > 0 }
                    && itemWhitelistGroupIds.Any(this.WhitelistGroupIds.Contains)),
            _ => false,
        },
        MaterialCategoryGroup.Remaining => this.RemainingSubCategoryIds.Count > 0 || this.RemainingSpecialSubtypes.Count > 0
            ? (ItemCategoryTaxonomy.IsRemainingNativeUiCategoryId(uiCategoryId) && this.RemainingSubCategoryIds.Contains(uiCategoryId))
                || (ItemCategoryTaxonomy.IsRemainingSpecialSubtype(specialSubtype) && this.RemainingSpecialSubtypes.Contains(specialSubtype))
            : !isMaterialInScope
                && !swGroup.HasValue
                && !IsHousingUiCategoryId(uiCategoryId)
                && !IsCollectibleUiCategoryId(uiCategoryId)
                && !ItemCategoryTaxonomy.IsCollectibleSpecialSubtype(specialSubtype),
        _ => MatchesCategoryGroup(group, uiCategoryId, RuleItemScope.AllItems),
    };

    public bool EffectiveIncludeCraftingMaterials =>
        this.RuleVersion >= CurrentRuleVersion
            ? this.IncludeCraftingMaterials
            : this.ItemScope == RuleItemScope.AllItems
                ? this.CraftingSubCategoryIds.Count > 0
                    || this.CraftingSpecialSubtypes.Count > 0
                    || this.MaterialCategories.Any(IsCraftingMaterialCategoryGroup)
                : true;

    public bool HasNonCraftingCategoryFilter =>
        this.MaterialCategories.Any(static g => !IsCraftingMaterialCategoryGroup(g))
        || this.UiCategoryIds.Count > 0;

    public bool HasAnyCategorySelection => this.EffectiveIncludeCraftingMaterials || this.HasNonCraftingCategoryFilter;

    public bool HasUniversalFilterConditions =>
        ParseNameKeywords(this.NameKeywords).Count > 0
        || this.MinItemLevel.HasValue || this.MaxItemLevel.HasValue
        || this.RequireWhitelisted
        || !string.IsNullOrWhiteSpace(this.WhitelistNoteKeyword);

    public bool HasAnyCondition =>
        this.HasAnyCategorySelection || this.HasUniversalFilterConditions || this.TargetItemIds.Count > 0;

    public bool MatchesNonMaterials =>
        this.HasNonCraftingCategoryFilter
        || this.TargetItemIds.Count > 0
        || (!this.EffectiveIncludeCraftingMaterials && this.HasUniversalFilterConditions);

    public bool MatchesDifficulty(RuleVerdict verdict, double? score)
    {
        var min = this.MinDifficultyScore is double minVal && double.IsFinite(minVal) && minVal >= 0 ? minVal : (double?)null;
        var max = this.MaxDifficultyScore is double maxVal && double.IsFinite(maxVal) && maxVal >= 0 ? maxVal : (double?)null;
        if ((min.HasValue || max.HasValue)
            && (score is not double value || !double.IsFinite(value) || value <= 0
                || value < min || value > max))
        {
            return false;
        }

        return this.VerdictFilter switch
        {
            OrganizationVerdictFilter.Any => true,
            OrganizationVerdictFilter.LowDifficultyOnly => verdict == RuleVerdict.LowDifficulty,
            OrganizationVerdictFilter.HighDifficultyOnly => verdict == RuleVerdict.HighDifficulty,
            OrganizationVerdictFilter.PriorityKeepOnly => verdict == RuleVerdict.PriorityKeep,
            OrganizationVerdictFilter.KeepAndPriorityOnly => verdict is RuleVerdict.HighDifficulty or RuleVerdict.PriorityKeep,
            _ => false,
        };
    }

    public string GetEffectiveTitle(
        Func<uint, string>? resolveUiCategoryName = null,
        Func<uint, string>? resolveItemName = null,
        Func<string, string>? resolveWhitelistGroupName = null)
    {
        var trimmed = (this.Name ?? string.Empty).Trim();
        return trimmed.Length > 0 ? trimmed : this.FormatConditionSummary(resolveUiCategoryName, resolveItemName, resolveWhitelistGroupName);
    }

    internal string FormatWhitelistSelection(Func<string, string>? resolveGroupName)
    {
        if (this.WhitelistMode == WhitelistMatchMode.All)
        {
            return "全部白名单与特殊武器";
        }

        if (this.WhitelistMode == WhitelistMatchMode.None)
        {
            return "白名单与保护组（未选择，暂不匹配）";
        }

        var parts = new List<string>();
        if (this.IncludeSpecialWeapons)
        {
            var filters = new List<string>();
            if (this.SpecialWeaponGroups.Count > 0)
                filters.Add(string.Join("、", this.SpecialWeaponGroups.Distinct().Select(SpecialWeaponClassification.GetGroupDisplayName)));
            if (this.SpecialWeaponRoles.Count > 0)
                filters.Add(string.Join("、", this.SpecialWeaponRoles.Distinct().Select(ItemCategoryTaxonomy.GetSpecialWeaponRoleDisplayName)));
            parts.Add(filters.Count > 0 ? $"特殊武器（{string.Join(" · ", filters)}）" : "特殊武器");
        }

        foreach (var groupId in this.WhitelistGroupIds.Distinct(StringComparer.Ordinal))
        {
            parts.Add(resolveGroupName?.Invoke(groupId)
                ?? (groupId == BuiltInWhitelistGroups.DefaultGroupId ? BuiltInWhitelistGroups.DefaultGroupName : "白名单分组"));
        }

        return FormatTruncatedList(parts, 6);
    }

    public string FormatConditionSummary(
        Func<uint, string>? resolveUiCategoryName = null,
        Func<uint, string>? resolveItemName = null,
        Func<string, string>? resolveWhitelistGroupName = null)
    {
        if (!this.HasAnyCondition)
        {
            return "请选择物品类型、填写筛选条件或指定物品。";
        }

        var blocks = new List<string>();
        if (this.EffectiveIncludeCraftingMaterials)
        {
            var craftParts = new List<string>();
            var craftCatLabels = new List<string>();
            var craftSubIds = new List<uint>();
            foreach (var subId in this.CraftingSubCategoryIds.Where(IsCraftingUiCategoryId))
            {
                AddUnique(craftSubIds, subId);
            }

            foreach (var legacyGroup in this.MaterialCategories.Where(IsCraftingMaterialCategoryGroup).Distinct())
            {
                foreach (var subId in ExpandLegacyCraftingCategoryGroup(legacyGroup))
                {
                    AddUnique(craftSubIds, subId);
                }
            }

            foreach (var subId in craftSubIds)
            {
                craftCatLabels.Add(ResolveUiCategoryDisplay(subId, resolveUiCategoryName));
            }

            foreach (var sub in this.CraftingSpecialSubtypes.Where(ItemCategoryTaxonomy.IsCraftingSpecialSubtype).Distinct())
            {
                craftCatLabels.Add(ItemCategoryTaxonomy.GetSpecialSubtypeDisplayName(sub));
            }

            if (craftCatLabels.Count > 0)
            {
                craftParts.Add(FormatTruncatedList(craftCatLabels, 6));
            }
            if (this.ExpansionBands.Count > 0)
            {
                var bands = string.Join("、", this.ExpansionBands.Distinct().OrderByDescending(static b => (int)b).Select(MaterialUsageSummary.GetExpansionShortLabel));
                craftParts.Add($"{(this.ExpansionMode == ExpansionMatchMode.IntroducedInBand ? "最低配方等级" : "最高配方等级")}对应 {bands}");
            }
            if (this.Sources.Count > 0) craftParts.Add(string.Join("、", this.Sources.Distinct().Select(RulePolicy.GetDisplayName)));
            if (this.RequireMasterOrExpert) craftParts.Add("秘籍或高难");
            var verdictLabel = this.VerdictFilter switch
            {
                OrganizationVerdictFilter.LowDifficultyOnly => "可精简",
                OrganizationVerdictFilter.HighDifficultyOnly => "建议保留",
                OrganizationVerdictFilter.PriorityKeepOnly => "优先保留",
                OrganizationVerdictFilter.KeepAndPriorityOnly => "建议保留及优先保留",
                _ => null,
            };
            if (verdictLabel is not null) craftParts.Add(verdictLabel);
            if (this.MinDifficultyScore is double minD) craftParts.Add($"难度≥{minD}");
            if (this.MaxDifficultyScore is double maxD) craftParts.Add($"难度≤{maxD}");
            blocks.Add(craftParts.Count > 0 ? $"制作材料（{string.Join(" · ", craftParts)}）" : "全部制作材料");
        }

        var otherCategories = new List<string>();
        foreach (var group in this.MaterialCategories.Where(static g => !IsCraftingMaterialCategoryGroup(g)).Distinct())
        {
            if (group == MaterialCategoryGroup.Housing && this.HousingSubCategoryIds.Count > 0)
            {
                var subNames = this.HousingSubCategoryIds
                    .Where(IsHousingUiCategoryId)
                    .Distinct()
                    .Select(id => ResolveUiCategoryDisplay(id, resolveUiCategoryName))
                    .ToList();
                otherCategories.Add(subNames.Count > 0 ? $"房屋家具（{FormatTruncatedList(subNames, 6)}）" : "房屋家具");
            }
            else if (group == MaterialCategoryGroup.Collectibles && (this.CollectibleSubCategoryIds.Count > 0 || this.CollectibleSpecialSubtypes.Count > 0))
            {
                var subNames = new List<string>();
                subNames.AddRange(this.CollectibleSubCategoryIds
                    .Where(IsCollectibleUiCategoryId)
                    .Distinct()
                    .Select(id => ResolveUiCategoryDisplay(id, resolveUiCategoryName)));
                subNames.AddRange(this.CollectibleSpecialSubtypes
                    .Where(ItemCategoryTaxonomy.IsCollectibleSpecialSubtype)
                    .Distinct()
                    .Select(ItemCategoryTaxonomy.GetSpecialSubtypeDisplayName));
                otherCategories.Add(subNames.Count > 0 ? $"收藏道具（{FormatTruncatedList(subNames, 6)}）" : "收藏道具");
            }
            else if (group == MaterialCategoryGroup.WhitelistBundle)
            {
                otherCategories.Add(this.FormatWhitelistSelection(resolveWhitelistGroupName));
            }
            else if (group == MaterialCategoryGroup.Remaining)
            {
                var subNames = new List<string>();
                subNames.AddRange(this.RemainingSubCategoryIds
                    .Where(ItemCategoryTaxonomy.IsRemainingNativeUiCategoryId)
                    .Distinct()
                    .Select(id => ResolveUiCategoryDisplay(id, resolveUiCategoryName)));
                subNames.AddRange(this.RemainingSpecialSubtypes
                    .Where(ItemCategoryTaxonomy.IsRemainingSpecialSubtype)
                    .Distinct()
                    .Select(ItemCategoryTaxonomy.GetSpecialSubtypeDisplayName));
                otherCategories.Add(subNames.Count > 0 ? $"剩余类型（{FormatTruncatedList(subNames, 6)}）" : "剩余类型");
            }
            else if (TryGetSingleUiCategoryId(group, out var singleId))
            {
                otherCategories.Add(ResolveUiCategoryDisplay(singleId, resolveUiCategoryName));
            }
            else
            {
                otherCategories.Add(GetMaterialCategoryDisplayName(group));
            }
        }

        foreach (var catId in this.UiCategoryIds.Where(static id => id > 0).Distinct())
        {
            otherCategories.Add(ResolveUiCategoryDisplay(catId, resolveUiCategoryName));
        }

        if (otherCategories.Count > 0) blocks.Add(string.Join("、", otherCategories.Distinct(StringComparer.Ordinal)));

        var keywords = ParseNameKeywords(this.NameKeywords);
        if (keywords.Count > 0) blocks.Add($"名称含「{string.Join(" / ", keywords.Take(4))}{(keywords.Count > 4 ? "…" : string.Empty)}」");
        if (this.MinItemLevel.HasValue && this.MaxItemLevel.HasValue) blocks.Add($"物品等级 {this.MinItemLevel.Value}~{this.MaxItemLevel.Value}");
        else if (this.MinItemLevel.HasValue) blocks.Add($"物品等级 ≥ {this.MinItemLevel.Value}");
        else if (this.MaxItemLevel.HasValue) blocks.Add($"物品等级 ≤ {this.MaxItemLevel.Value}");
        if (this.RequireWhitelisted) blocks.Add("白名单");
        if (!string.IsNullOrWhiteSpace(this.WhitelistNoteKeyword)) blocks.Add($"备注含「{this.WhitelistNoteKeyword.Trim()}」");

        if (this.TargetItemIds.Count > 0)
        {
            var distinctIds = this.TargetItemIds.Where(static id => id > 0).Distinct().ToList();
            if (distinctIds.Count > 0)
            {
                var sampleNames = distinctIds.Take(3).Select(id => resolveItemName is not null ? resolveItemName(id) : $"#{id}").ToList();
                var itemSummary = distinctIds.Count > 3 ? $"{string.Join("、", sampleNames)} 等 {distinctIds.Count} 种" : string.Join("、", sampleNames);
                blocks.Add($"指定物品：{itemSummary}");
            }
        }

        return string.Join(" · ", blocks);
    }

    public RetainerOrganizationRule Clone() => new()
    {
        RuleId = this.RuleId,
        Name = this.Name,
        Enabled = this.Enabled,
        RuleVersion = this.RuleVersion,
        IncludeCraftingMaterials = this.IncludeCraftingMaterials,
        ItemScope = this.ItemScope,
        AssignedRetainerKeys = [.. this.AssignedRetainerKeys],
        ExpansionBands = [.. this.ExpansionBands],
        ExpansionMode = this.ExpansionMode,
        Sources = [.. this.Sources],
        MaterialCategories = [.. this.MaterialCategories],
        CraftingSubCategoryIds = [.. this.CraftingSubCategoryIds],
        CraftingSpecialSubtypes = [.. this.CraftingSpecialSubtypes],
        HousingSubCategoryIds = [.. this.HousingSubCategoryIds],
        CollectibleSubCategoryIds = [.. this.CollectibleSubCategoryIds],
        CollectibleSpecialSubtypes = [.. this.CollectibleSpecialSubtypes],
        RemainingSubCategoryIds = [.. this.RemainingSubCategoryIds],
        RemainingSpecialSubtypes = [.. this.RemainingSpecialSubtypes],
        IncludeSpecialWeapons = this.IncludeSpecialWeapons,
        SpecialWeaponGroups = [.. this.SpecialWeaponGroups],
        SpecialWeaponRoles = [.. this.SpecialWeaponRoles],
        WhitelistGroupIds = [.. this.WhitelistGroupIds],
        RequireWhitelistSelection = this.RequireWhitelistSelection,
        UiCategoryIds = [.. this.UiCategoryIds],
        NameKeywords = this.NameKeywords,
        TargetItemIds = [.. this.TargetItemIds],
        MinItemLevel = this.MinItemLevel,
        MaxItemLevel = this.MaxItemLevel,
        RequireWhitelisted = this.RequireWhitelisted,
        RequireMasterOrExpert = this.RequireMasterOrExpert,
        VerdictFilter = this.VerdictFilter,
        MinDifficultyScore = this.MinDifficultyScore,
        MaxDifficultyScore = this.MaxDifficultyScore,
        WhitelistNoteKeyword = this.WhitelistNoteKeyword,
    };

    private static readonly char[] NameKeywordSeparators = [' ', '\t', '\r', '\n', ',', '，', ';', '；', '、'];

    public static IReadOnlyList<string> ParseNameKeywords(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var parts = raw.Split(NameKeywordSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length <= 1)
        {
            return parts;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (seen.Add(part))
            {
                result.Add(part);
            }
        }

        return result;
    }

    public static bool IsNonMovableUiCategory(uint itemId, uint uiCategoryId) =>
        itemId is 0u or 1u or (>= 2u and <= 19u) or > 1_999_999u
        || uiCategoryId is 59u or 62u or 100u;

    public static MaterialCategoryGroup ClassifyUiCategory(uint uiCategoryId) => uiCategoryId switch
    {
        48u or 49u => MaterialCategoryGroup.MetalStone,
        50u => MaterialCategoryGroup.Lumber,
        51u or 52u => MaterialCategoryGroup.ClothLeather,
        53u or 54u => MaterialCategoryGroup.BoneAlchemy,
        45u or 47u => MaterialCategoryGroup.IngredientSeafood,
        _ => MaterialCategoryGroup.PartsOther,
    };

    public static bool MatchesCategoryGroup(MaterialCategoryGroup group, uint uiCategoryId, RuleItemScope scope) =>
        ItemCategoryTaxonomy.MatchesCategoryGroup(group, uiCategoryId, scope);

    public static string GetMaterialCategoryDisplayName(MaterialCategoryGroup group) =>
        ItemCategoryTaxonomy.GetMaterialCategoryDisplayName(group);

    public static string GetMaterialCategoryTooltip(MaterialCategoryGroup group) =>
        ItemCategoryTaxonomy.GetMaterialCategoryTooltip(group);

    private static string FormatTruncatedList(IReadOnlyList<string> labels, int maxShow) =>
        labels.Count <= maxShow
            ? string.Join("、", labels)
            : $"{string.Join("、", labels.Take(maxShow))} 等 {labels.Count} 项";

    private static void AddUnique<T>(List<T> list, T value)
    {
        if (!list.Contains(value))
        {
            list.Add(value);
        }
    }

    internal static List<string> TakeUnassignedKeys(IEnumerable<string> keys, HashSet<string> usedRetainerKeys) =>
        keys.Where(key => !string.IsNullOrWhiteSpace(key) && usedRetainerKeys.Add(key)).ToList();
}
