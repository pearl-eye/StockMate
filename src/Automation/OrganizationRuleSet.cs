using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Rules;

namespace StockMate.Automation;

internal enum OrganizationRuleStatus
{
    Disabled,
    NoConditions,
    Unassigned,
    Unavailable,
    AwaitingScan,
    PartiallyAvailable,
    Active,
}

/// <summary>仓库能否参与匹配只取决于可访问性和本次登录的扫描状态。容量由分仓预演处理。</summary>
internal sealed class OrganizationRuleState
{
    private readonly HashSet<uint>? explicitItems;
    private readonly IReadOnlyList<string> keywords;

    internal OrganizationRuleState(RetainerOrganizationRule rule, int index,
        IReadOnlyDictionary<string, OrganizationStorageTarget> targets, IReadOnlySet<string> available,
        IReadOnlySet<string>? groups)
    {
        this.Rule = rule;
        this.Index = index;
        this.keywords = RetainerOrganizationRule.ParseNameKeywords(rule.NameKeywords);
        this.explicitItems = rule.TargetItemIds.Count > 8 ? [.. rule.TargetItemIds] : null;
        var bundle = rule.MaterialCategories.Contains(MaterialCategoryGroup.WhitelistBundle);
        this.MissingGroup = bundle && groups != null && rule.WhitelistGroupIds.Any(id => !groups.Contains(id));
        this.PausedGroup = bundle && rule.WhitelistMode == WhitelistMatchMode.None;

        foreach (var key in rule.AssignedRetainerKeys)
        {
            if (!targets.TryGetValue(key, out var target))
            {
                this.MissingTargets++;
            }
            else if (available.Contains(key))
            {
                this.AvailableTargets++;
            }
            else if (target.IsAvailable)
            {
                this.UnscannedTargets++;
            }
        }

        this.HasConditions = HasEffectiveConditions(rule, groups);
        this.Status = Classify(rule, this.HasConditions, this.AvailableTargets, this.UnscannedTargets);
    }

    internal static OrganizationRuleStatus Classify(RetainerOrganizationRule rule, bool hasConditions, int available, int unscanned) =>
        !rule.Enabled ? OrganizationRuleStatus.Disabled
            : !hasConditions ? OrganizationRuleStatus.NoConditions
            : rule.AssignedRetainerKeys.Count == 0 ? OrganizationRuleStatus.Unassigned
            : available == 0 ? unscanned > 0
                ? OrganizationRuleStatus.AwaitingScan : OrganizationRuleStatus.Unavailable
            : available < rule.AssignedRetainerKeys.Count ? OrganizationRuleStatus.PartiallyAvailable
            : OrganizationRuleStatus.Active;

    internal RetainerOrganizationRule Rule { get; }
    internal int Index { get; }
    internal OrganizationRuleStatus Status { get; }
    internal int AvailableTargets { get; }
    internal int MissingTargets { get; }
    internal int UnscannedTargets { get; }
    internal bool MissingGroup { get; }
    internal bool PausedGroup { get; }
    internal bool HasConditions { get; }
    internal bool Active => IsActive(this.Status);

    internal static bool IsActive(OrganizationRuleStatus status) =>
        status is OrganizationRuleStatus.Active or OrganizationRuleStatus.PartiallyAvailable;

    internal bool Matches(OrganizationItemFact fact) =>
        RetainerOrganizationPlanner.MatchesRule(this.Rule, fact, this.keywords, this.explicitItems);

    internal bool ExplicitlyIncludes(OrganizationItemFact fact) =>
        (this.explicitItems?.Contains(fact.ItemId) ?? this.Rule.TargetItemIds.Contains(fact.ItemId))
        || this.Rule.RequireWhitelisted || !string.IsNullOrWhiteSpace(this.Rule.WhitelistNoteKeyword)
        || (this.Rule.MaterialCategories.Contains(MaterialCategoryGroup.WhitelistBundle)
            && this.Rule.MatchesNonCraftingCategoryGroup(MaterialCategoryGroup.WhitelistBundle,
                fact.UiCategoryId, fact.IsMaterialInScope, fact.EffectiveSpecialSubtype, fact.IsWhitelisted,
                fact.WhitelistGroupIds, fact.SpecialWeaponGroup, fact.SpecialWeaponRole));

    internal static bool HasEffectiveConditions(RetainerOrganizationRule rule, IReadOnlySet<string>? groups = null)
    {
        if (rule.EffectiveIncludeCraftingMaterials
            || rule.TargetItemIds.Exists(static id => !RetainerOrganizationRule.IsNonMovableUiCategory(id, 0))
            || rule.UiCategoryIds.Exists(static id => id is not (0 or 59 or 62 or 100)))
        {
            return true;
        }

        foreach (var category in rule.MaterialCategories)
        {
            if (category == MaterialCategoryGroup.WhitelistBundle)
            {
                if (rule.WhitelistMode == WhitelistMatchMode.All || rule.IncludeSpecialWeapons
                    || rule.WhitelistGroupIds.Exists(id => groups == null || groups.Contains(id)))
                {
                    return true;
                }
            }
            else if (!RetainerOrganizationRule.IsCraftingMaterialCategoryGroup(category))
            {
                return true;
            }
        }

        // 暂停的白名单仍是分类限制。此时名称和等级不能独立匹配全部物品。
        return !rule.HasAnyCategorySelection && rule.HasUniversalFilterConditions;
    }
}

internal readonly record struct OrganizationRuleMatch(
    OrganizationRuleState? Winner, IReadOnlyList<OrganizationRuleState> Others)
{
    internal bool Overlaps => this.Others is { Count: > 0 };
}

/// <summary>同一版本的规则和物品信息共用匹配结果。来源、品质、库存数量和剩余空间不改变匹配顺序。</summary>
internal sealed class OrganizationRuleSet
{
    private readonly Dictionary<uint, OrganizationRuleMatch> matches = [];
    private readonly OrganizationRuleState[] active;

    internal OrganizationRuleSet(IReadOnlyList<RetainerOrganizationRule> rules,
        IReadOnlyList<OrganizationStorageTarget> targets, ManualOverrideStore? store = null)
    {
        this.Rules = rules;
        var map = targets.ToDictionary(t => t.StorageKey, StringComparer.Ordinal);
        this.Available = targets.Where(t => t.CanExecute).Select(t => t.StorageKey).ToHashSet(StringComparer.Ordinal);
        var groups = store?.Groups.Select(g => g.GroupId).ToHashSet(StringComparer.Ordinal);
        this.States = rules.Select((rule, i) => new OrganizationRuleState(rule, i, map, this.Available, groups)).ToArray();
        this.active = this.States.Where(s => s.Active).ToArray();
        this.AllowNonMaterials = this.active.Any(s => s.Rule.MatchesNonMaterials);
    }

    internal IReadOnlyList<RetainerOrganizationRule> Rules { get; }
    internal IReadOnlyList<OrganizationRuleState> States { get; }
    internal IReadOnlyList<OrganizationRuleState> Active => this.active;
    internal IReadOnlySet<string> Available { get; }
    internal bool AllowNonMaterials { get; }
    internal int ResolvedCount => this.matches.Count;

    internal OrganizationRuleMatch GetResolved(uint itemId) => this.matches[itemId];

    internal OrganizationRuleMatch Resolve(OrganizationItemFact fact)
    {
        if (this.matches.TryGetValue(fact.ItemId, out var cached))
        {
            return cached;
        }

        OrganizationRuleState? winner = null;
        List<OrganizationRuleState>? others = null;
        foreach (var state in this.active)
        {
            if (!state.Matches(fact))
            {
                continue;
            }

            if (winner == null)
            {
                winner = state;
            }
            else
            {
                (others ??= []).Add(state);
            }
        }

        return this.matches[fact.ItemId] = new(winner, others ?? (IReadOnlyList<OrganizationRuleState>)[]);
    }
}
