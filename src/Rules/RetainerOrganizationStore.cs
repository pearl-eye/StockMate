using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Knowledge;

namespace StockMate.Rules;

public sealed partial class RetainerOrganizationRule
{
    private static string NormalizeText(string? value, int maxLength = 48)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    public static RetainerOrganizationRule Normalize(
        RetainerOrganizationRule raw,
        HashSet<string> usedRetainerKeys,
        IReadOnlySet<string>? validWhitelistGroupIds = null)
    {
        var id = string.IsNullOrWhiteSpace(raw.RuleId) ? NewRuleId() : raw.RuleId.Trim();
        var name = NormalizeText(raw.Name);
        var noteKw = NormalizeText(raw.WhitelistNoteKeyword);
        var nameKw = NormalizeText(raw.NameKeywords, 128);
        var retainers = TakeUnassignedKeys(
            (raw.AssignedRetainerKeys ?? []).Select(static key => key?.Trim() ?? string.Empty),
            usedRetainerKeys);

        static double? Bound(double? value) =>
            value is double score && double.IsFinite(score) && score >= 0 ? score : null;

        var min = Bound(raw.MinDifficultyScore);
        var max = Bound(raw.MaxDifficultyScore);
        if (min > max)
        {
            (min, max) = (max, min);
        }

        static int? BoundLevel(int? value) => value is int lv && lv >= 0 ? lv : null;
        var minLv = BoundLevel(raw.MinItemLevel);
        var maxLv = BoundLevel(raw.MaxItemLevel);
        if (minLv > maxLv)
        {
            (minLv, maxLv) = (maxLv, minLv);
        }

        var includeCrafting = raw.EffectiveIncludeCraftingMaterials;
        var craftingSubs = new List<uint>();
        var craftingSpecials = (raw.CraftingSpecialSubtypes ?? [])
            .Where(ItemCategoryTaxonomy.IsCraftingSpecialSubtype)
            .Distinct()
            .ToList();
        foreach (var subId in raw.CraftingSubCategoryIds ?? [])
        {
            if (subId == 61u)
            {
                AddUnique(craftingSpecials, ItemSpecialSubtype.CraftingMiscellanyMaterial);
            }
            else if (subId == 63u)
            {
                AddUnique(craftingSpecials, ItemSpecialSubtype.CraftingOtherCosmic);
                AddUnique(craftingSpecials, ItemSpecialSubtype.CraftingOtherWorkshop);
            }
            else if (IsCraftingUiCategoryId(subId))
            {
                AddUnique(craftingSubs, subId);
            }
        }

        var housingSubs = (raw.HousingSubCategoryIds ?? [])
            .Where(IsHousingUiCategoryId)
            .Distinct()
            .ToList();
        var collectibleSubs = (raw.CollectibleSubCategoryIds ?? [])
            .Where(IsCollectibleUiCategoryId)
            .Distinct()
            .ToList();
        var collectibleSpecials = (raw.CollectibleSpecialSubtypes ?? [])
            .Where(ItemCategoryTaxonomy.IsCollectibleSpecialSubtype)
            .Distinct()
            .ToList();
        var remainingSubs = (raw.RemainingSubCategoryIds ?? [])
            .Where(ItemCategoryTaxonomy.IsRemainingNativeUiCategoryId)
            .Distinct()
            .ToList();
        var remainingSpecials = (raw.RemainingSpecialSubtypes ?? [])
            .Where(ItemCategoryTaxonomy.IsRemainingSpecialSubtype)
            .Distinct()
            .ToList();

        var rawCategories = (raw.MaterialCategories ?? []).Where(static c => Enum.IsDefined(c)).Distinct().ToList();
        var allHousing = rawCategories.Contains(MaterialCategoryGroup.Housing) && housingSubs.Count == 0;
        var allCollectibles = rawCategories.Contains(MaterialCategoryGroup.Collectibles)
            && collectibleSubs.Count == 0
            && collectibleSpecials.Count == 0;
        var allRemaining = rawCategories.Contains(MaterialCategoryGroup.Remaining)
            && remainingSubs.Count == 0
            && remainingSpecials.Count == 0;

        var categories = new List<MaterialCategoryGroup>();
        foreach (var cat in rawCategories)
        {
            if (IsCraftingMaterialCategoryGroup(cat))
            {
                foreach (var subId in ExpandLegacyCraftingCategoryGroup(cat))
                {
                    AddUnique(craftingSubs, subId);
                }

                if (cat == MaterialCategoryGroup.PartsOther)
                {
                    AddUnique(craftingSpecials, ItemSpecialSubtype.CraftingMiscellanyMaterial);
                    AddUnique(craftingSpecials, ItemSpecialSubtype.CraftingOtherCosmic);
                    AddUnique(craftingSpecials, ItemSpecialSubtype.CraftingOtherWorkshop);
                }
            }
            else if (cat == MaterialCategoryGroup.Miscellany)
            {
                AddUnique(categories, MaterialCategoryGroup.Remaining);
                if (!allRemaining)
                {
                    foreach (var miscSub in ItemCategoryTaxonomy.RemainingMiscSubtypes)
                    {
                        AddUnique(remainingSpecials, miscSub);
                    }
                }
            }
            else if (TryGetSingleUiCategoryId(cat, out var singleUiCatId))
            {
                AddUnique(categories, MaterialCategoryGroup.Remaining);
                if (!allRemaining)
                {
                    AddUnique(remainingSubs, singleUiCatId);
                }
            }
            else
            {
                AddUnique(categories, cat);
            }
        }

        foreach (var catId in (raw.UiCategoryIds ?? []).Where(static id => id > 0u && id is not (59u or 62u or 100u)).Distinct())
        {
            if (catId == 61u)
            {
                AddUnique(categories, MaterialCategoryGroup.Remaining);
                if (!allRemaining)
                {
                    foreach (var miscSub in ItemCategoryTaxonomy.RemainingMiscSubtypes)
                    {
                        AddUnique(remainingSpecials, miscSub);
                    }
                }
            }
            else if (catId == 63u)
            {
                AddUnique(categories, MaterialCategoryGroup.Remaining);
                if (!allRemaining)
                {
                    foreach (var otherSub in ItemCategoryTaxonomy.RemainingOtherSubtypes)
                    {
                        AddUnique(remainingSpecials, otherSub);
                    }
                }
            }
            else if (IsCollectibleUiCategoryId(catId))
            {
                AddUnique(categories, MaterialCategoryGroup.Collectibles);
                if (!allCollectibles)
                {
                    AddUnique(collectibleSubs, catId);
                }
            }
            else if (IsHousingUiCategoryId(catId))
            {
                AddUnique(categories, MaterialCategoryGroup.Housing);
                if (!allHousing)
                {
                    AddUnique(housingSubs, catId);
                }
            }
            else if (ItemCategoryTaxonomy.IsRemainingNativeUiCategoryId(catId))
            {
                AddUnique(categories, MaterialCategoryGroup.Remaining);
                if (!allRemaining)
                {
                    AddUnique(remainingSubs, catId);
                }
            }
        }

        craftingSubs.Sort();
        craftingSpecials.Sort();
        housingSubs.Sort();
        collectibleSubs.Sort();
        collectibleSpecials.Sort();
        remainingSubs.Sort();
        remainingSpecials.Sort();

        return new RetainerOrganizationRule
        {
            RuleId = id,
            Name = name,
            Enabled = raw.Enabled,
            RuleVersion = CurrentRuleVersion,
            IncludeCraftingMaterials = includeCrafting,
            ItemScope = RuleItemScope.AllItems,
            AssignedRetainerKeys = retainers,
            ExpansionBands = (raw.ExpansionBands ?? [])
                .Where(static b => b != UsageExpansionBand.None && Enum.IsDefined(b))
                .Distinct()
                .ToList(),
            ExpansionMode = Enum.IsDefined(raw.ExpansionMode) ? raw.ExpansionMode : ExpansionMatchMode.IntroducedInBand,
            Sources = (raw.Sources ?? [])
                .Where(static s => Enum.IsDefined(s))
                .Distinct()
                .ToList(),
            MaterialCategories = categories,
            CraftingSubCategoryIds = craftingSubs,
            CraftingSpecialSubtypes = craftingSpecials,
            HousingSubCategoryIds = housingSubs,
            CollectibleSubCategoryIds = collectibleSubs,
            CollectibleSpecialSubtypes = collectibleSpecials,
            RemainingSubCategoryIds = remainingSubs,
            RemainingSpecialSubtypes = remainingSpecials,
            IncludeSpecialWeapons = raw.IncludeSpecialWeapons,
            SpecialWeaponGroups = (raw.SpecialWeaponGroups ?? [])
                .Where(static g => Enum.IsDefined(g))
                .Distinct()
                .OrderBy(static g => (int)g)
                .ToList(),
            SpecialWeaponRoles = (raw.SpecialWeaponRoles ?? [])
                .Where(static r => Enum.IsDefined(r))
                .Distinct()
                .OrderBy(static r => (int)r)
                .ToList(),
            RequireWhitelistSelection = raw.RequireWhitelistSelection || raw.WhitelistGroupIds is { Count: > 0 } || raw.IncludeSpecialWeapons,
            WhitelistGroupIds = (raw.WhitelistGroupIds ?? [])
                .Select(static g => (g ?? string.Empty).Trim())
                .Where(g => g.Length > 0 && (validWhitelistGroupIds is null || validWhitelistGroupIds.Contains(g)))
                .Distinct(StringComparer.Ordinal)
                .ToList(),
            UiCategoryIds = [],
            NameKeywords = nameKw,
            TargetItemIds = (raw.TargetItemIds ?? [])
                .Where(static id => id > 1u && id <= 1_999_999u && id is not (>= 2u and <= 19u))
                .Distinct()
                .ToList(),
            MinItemLevel = minLv,
            MaxItemLevel = maxLv,
            RequireWhitelisted = raw.RequireWhitelisted,
            RequireMasterOrExpert = raw.RequireMasterOrExpert,
            VerdictFilter = Enum.IsDefined(raw.VerdictFilter) ? raw.VerdictFilter : OrganizationVerdictFilter.Any,
            MinDifficultyScore = min,
            MaxDifficultyScore = max,
            WhitelistNoteKeyword = noteKw,
        };
    }
}

/// <summary>
/// 按角色匿名标识（CharacterKey）隔离管理的分仓规则存储。
/// 同一仓库节点可关联多条分仓规则，单条规则内自动去重并保留目标顺序。
/// </summary>
public sealed class RetainerOrganizationStore
{
    private readonly Dictionary<string, List<RetainerOrganizationRule>> rulesByCharacter = new(StringComparer.Ordinal);

    public RetainerOrganizationStore(
        Dictionary<string, List<RetainerOrganizationRule>>? initial = null,
        IEnumerable<WhitelistGroupDefinition>? whitelistGroups = null)
    {
        this.LoadFrom(initial, whitelistGroups);
    }

    public long Revision { get; private set; } = 1;

    public IReadOnlyList<RetainerOrganizationRule> GetRules(string? characterKey)
    {
        if (string.IsNullOrWhiteSpace(characterKey))
        {
            return [];
        }

        return this.rulesByCharacter.TryGetValue(characterKey, out var list) ? list : [];
    }

    public RetainerOrganizationRule AddRule(string characterKey, RetainerOrganizationRule? template = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterKey);
        var normalizedKey = characterKey.Trim();
        var list = this.GetOrCreateList(normalizedKey);
        // 单条规则内保持仓库唯一，允许同一雇员或陆行鸟鞍囊在多条规则间共享。
        var rule = template is null
            ? RetainerOrganizationRule.CreateNew()
            : RetainerOrganizationRule.Normalize(template, new HashSet<string>(StringComparer.Ordinal));

        while (string.IsNullOrWhiteSpace(rule.RuleId)
            || list.Any(r => string.Equals(r.RuleId, rule.RuleId, StringComparison.Ordinal)))
        {
            rule.RuleId = RetainerOrganizationRule.NewRuleId();
        }

        list.Add(rule);
        this.Revision++;
        return rule;
    }

    public bool RemoveRule(string characterKey, string ruleId)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var idx = list.FindIndex(r => string.Equals(r.RuleId, ruleId, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        list.RemoveAt(idx);
        this.Revision++;
        return true;
    }

    public bool MoveRule(string characterKey, int fromIndex, int toIndex)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        if (fromIndex < 0 || fromIndex >= list.Count)
        {
            return false;
        }

        var clamped = Math.Clamp(toIndex, 0, list.Count - 1);
        if (clamped == fromIndex)
        {
            return false;
        }

        var rule = list[fromIndex];
        list.RemoveAt(fromIndex);
        list.Insert(clamped, rule);
        this.Revision++;
        return true;
    }

    /// <summary>
    /// 将指定仓库关联到目标规则（允许同一仓库同时关联多条规则）；若已在目标规则中且指定了位置则调整顺序。
    /// </summary>
    public bool AssignRetainerToRule(string characterKey, string retainerKey, string targetRuleId, int insertIndex = -1)
    {
        if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(retainerKey))
        {
            return false;
        }

        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var targetRule = list.FirstOrDefault(r => string.Equals(r.RuleId, targetRuleId, StringComparison.Ordinal));
        if (targetRule is null)
        {
            return false;
        }

        var existingIdx = targetRule.AssignedRetainerKeys.FindIndex(k => string.Equals(k, retainerKey, StringComparison.Ordinal));
        if (existingIdx >= 0)
        {
            if (insertIndex < 0)
            {
                return false;
            }

            var desired = Math.Clamp(insertIndex, 0, targetRule.AssignedRetainerKeys.Count - 1);
            if (existingIdx == desired)
            {
                return false;
            }

            targetRule.AssignedRetainerKeys.RemoveAt(existingIdx);
            targetRule.AssignedRetainerKeys.Insert(desired, retainerKey);
            this.Revision++;
            return true;
        }

        if (insertIndex >= 0 && insertIndex <= targetRule.AssignedRetainerKeys.Count)
        {
            targetRule.AssignedRetainerKeys.Insert(insertIndex, retainerKey);
        }
        else
        {
            targetRule.AssignedRetainerKeys.Add(retainerKey);
        }

        this.Revision++;
        return true;
    }

    /// <summary>
    /// 将仓库从源规则移动到目标规则；同规则内按指定位置调序，目标规则已有该仓库时移出源规则且不重复添加。
    /// </summary>
    public bool MoveRetainerBetweenRules(
        string characterKey,
        string retainerKey,
        string sourceRuleId,
        string targetRuleId,
        int insertIndex = -1)
    {
        if (string.IsNullOrWhiteSpace(characterKey)
            || string.IsNullOrWhiteSpace(retainerKey)
            || string.IsNullOrWhiteSpace(sourceRuleId)
            || string.IsNullOrWhiteSpace(targetRuleId)
            || !this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        if (string.Equals(sourceRuleId, targetRuleId, StringComparison.Ordinal))
        {
            var sameRule = list.FirstOrDefault(r => string.Equals(r.RuleId, sourceRuleId, StringComparison.Ordinal));
            if (sameRule is null || !sameRule.AssignedRetainerKeys.Any(k => string.Equals(k, retainerKey, StringComparison.Ordinal)))
            {
                return false;
            }

            return this.AssignRetainerToRule(characterKey, retainerKey, targetRuleId, insertIndex);
        }

        var sourceRule = list.FirstOrDefault(r => string.Equals(r.RuleId, sourceRuleId, StringComparison.Ordinal));
        var targetRule = list.FirstOrDefault(r => string.Equals(r.RuleId, targetRuleId, StringComparison.Ordinal));
        if (sourceRule is null || targetRule is null)
        {
            return false;
        }

        var removed = sourceRule.AssignedRetainerKeys.RemoveAll(k => string.Equals(k, retainerKey, StringComparison.Ordinal)) > 0;
        if (!removed)
        {
            return false;
        }

        var existingIdx = targetRule.AssignedRetainerKeys.FindIndex(k => string.Equals(k, retainerKey, StringComparison.Ordinal));
        if (existingIdx >= 0)
        {
            if (insertIndex >= 0)
            {
                var desired = Math.Clamp(insertIndex, 0, targetRule.AssignedRetainerKeys.Count - 1);
                if (existingIdx != desired)
                {
                    targetRule.AssignedRetainerKeys.RemoveAt(existingIdx);
                    targetRule.AssignedRetainerKeys.Insert(desired, retainerKey);
                }
            }
        }
        else if (insertIndex >= 0 && insertIndex <= targetRule.AssignedRetainerKeys.Count)
        {
            targetRule.AssignedRetainerKeys.Insert(insertIndex, retainerKey);
        }
        else
        {
            targetRule.AssignedRetainerKeys.Add(retainerKey);
        }

        this.Revision++;
        return true;
    }

    public bool UnassignRetainerFromRule(string characterKey, string retainerKey, string ruleId)
    {
        if (string.IsNullOrWhiteSpace(characterKey)
            || string.IsNullOrWhiteSpace(retainerKey)
            || string.IsNullOrWhiteSpace(ruleId)
            || !this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var rule = list.FirstOrDefault(r => string.Equals(r.RuleId, ruleId, StringComparison.Ordinal));
        if (rule is null)
        {
            return false;
        }

        if (rule.AssignedRetainerKeys.RemoveAll(k => string.Equals(k, retainerKey, StringComparison.Ordinal)) == 0)
        {
            return false;
        }

        this.Revision++;
        return true;
    }

    public bool UnassignRetainer(string characterKey, string retainerKey)
    {
        if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(retainerKey))
        {
            return false;
        }

        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var removed = false;
        foreach (var rule in list)
        {
            if (rule.AssignedRetainerKeys.RemoveAll(k => string.Equals(k, retainerKey, StringComparison.Ordinal)) > 0)
            {
                removed = true;
            }
        }

        if (removed)
        {
            this.Revision++;
        }

        return removed;
    }

    public RetainerOrganizationRule? FindAssignedRule(string characterKey, string retainerKey)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return null;
        }

        return list.FirstOrDefault(r => r.AssignedRetainerKeys.Any(k => string.Equals(k, retainerKey, StringComparison.Ordinal)));
    }

    public IReadOnlyList<RetainerOrganizationRule> FindAssignedRules(string characterKey, string retainerKey)
    {
        if (string.IsNullOrWhiteSpace(characterKey)
            || string.IsNullOrWhiteSpace(retainerKey)
            || !this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return [];
        }

        List<RetainerOrganizationRule>? matched = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].AssignedRetainerKeys.Any(k => string.Equals(k, retainerKey, StringComparison.Ordinal)))
            {
                (matched ??= []).Add(list[i]);
            }
        }

        return matched ?? (IReadOnlyList<RetainerOrganizationRule>)[];
    }

    /// <summary>对换两名雇员的规则归属，保留各自原有的分配位置。</summary>
    public bool SwapRetainerAssignments(string characterKey, string retainerKeyA, string retainerKeyB)
    {
        if (string.IsNullOrWhiteSpace(characterKey)
            || string.IsNullOrWhiteSpace(retainerKeyA)
            || string.IsNullOrWhiteSpace(retainerKeyB)
            || string.Equals(retainerKeyA, retainerKeyB, StringComparison.Ordinal)
            || !this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var replaced = false;
        foreach (var rule in list)
        {
            var keys = rule.AssignedRetainerKeys;
            var ruleChanged = false;
            for (var i = 0; i < keys.Count; i++)
            {
                if (string.Equals(keys[i], retainerKeyA, StringComparison.Ordinal))
                {
                    keys[i] = retainerKeyB;
                    ruleChanged = true;
                }
                else if (string.Equals(keys[i], retainerKeyB, StringComparison.Ordinal))
                {
                    keys[i] = retainerKeyA;
                    ruleChanged = true;
                }
            }

            if (ruleChanged)
            {
                rule.AssignedRetainerKeys = RetainerOrganizationRule.TakeUnassignedKeys(
                    keys,
                    new HashSet<string>(StringComparer.Ordinal));
                replaced = true;
            }
        }

        if (replaced)
        {
            this.Revision++;
        }

        return replaced;
    }

    public void TouchRevision()
    {
        this.Revision++;
    }

    internal IEnumerable<(string CharacterKey, int Index, RetainerOrganizationRule Rule)> GetWhitelistGroupReferences(string groupId)
    {
        foreach (var (characterKey, rules) in this.rulesByCharacter)
        {
            for (var i = 0; i < rules.Count; i++)
            {
                if (rules[i].WhitelistGroupIds.Contains(groupId, StringComparer.Ordinal))
                {
                    yield return (characterKey, i, rules[i]);
                }
            }
        }
    }

    internal void RemoveWhitelistGroupReferences(string groupId)
    {
        var changed = false;
        foreach (var (_, _, rule) in this.GetWhitelistGroupReferences(groupId))
        {
            rule.RemoveWhitelistGroups(groupId);
            changed = true;
        }

        if (changed)
        {
            this.Revision++;
        }
    }

    public Dictionary<string, List<RetainerOrganizationRule>> ExportDictionary()
    {
        var result = new Dictionary<string, List<RetainerOrganizationRule>>(StringComparer.Ordinal);
        foreach (var (charKey, rules) in this.rulesByCharacter)
        {
            if (rules.Count > 0)
            {
                result[charKey] = rules.Select(static r => r.Clone()).ToList();
            }
        }

        return result;
    }

    public void LoadFrom(
        Dictionary<string, List<RetainerOrganizationRule>>? source,
        IEnumerable<WhitelistGroupDefinition>? whitelistGroups = null)
    {
        this.rulesByCharacter.Clear();
        foreach (var (charKey, rules) in NormalizeDictionary(source, whitelistGroups))
        {
            this.rulesByCharacter[charKey] = rules;
        }

        this.Revision++;
    }

    public static Dictionary<string, List<RetainerOrganizationRule>> NormalizeDictionary(
        Dictionary<string, List<RetainerOrganizationRule>>? source,
        IEnumerable<WhitelistGroupDefinition>? whitelistGroups = null)
    {
        var result = new Dictionary<string, List<RetainerOrganizationRule>>(StringComparer.Ordinal);
        if (source is null)
        {
            return result;
        }

        var validGroupIds = whitelistGroups?.Select(static group => group.GroupId).ToHashSet(StringComparer.Ordinal);
        validGroupIds?.Add(BuiltInWhitelistGroups.DefaultGroupId);
        foreach (var (rawCharKey, rawRules) in source)
        {
            var charKey = (rawCharKey ?? string.Empty).Trim();
            if (charKey.Length == 0 || rawRules is null)
            {
                continue;
            }

            if (!result.TryGetValue(charKey, out var normalizedList))
            {
                normalizedList = [];
            }

            var usedRuleIds = normalizedList.Select(static r => r.RuleId).ToHashSet(StringComparer.Ordinal);

            foreach (var raw in rawRules)
            {
                if (raw is null)
                {
                    continue;
                }

                // 单条规则内去重，允许同一雇员或陆行鸟鞍囊在多条规则中共享使用。
                var norm = RetainerOrganizationRule.Normalize(raw, new HashSet<string>(StringComparer.Ordinal), validGroupIds);
                while (!usedRuleIds.Add(norm.RuleId))
                {
                    norm.RuleId = RetainerOrganizationRule.NewRuleId();
                }

                normalizedList.Add(norm);
            }

            if (normalizedList.Count > 0)
            {
                result[charKey] = normalizedList;
            }
        }

        return result;
    }

    private List<RetainerOrganizationRule> GetOrCreateList(string characterKey)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            list = [];
            this.rulesByCharacter[characterKey] = list;
        }

        return list;
    }
}
