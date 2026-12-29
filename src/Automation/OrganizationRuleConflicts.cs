using System;
using System.Collections.Generic;
using StockMate.Rules;

namespace StockMate.Automation;

/// <summary>同一物品只从首条命中规则指向其余各条，不在后续规则之间生成提示。</summary>
internal sealed class OrganizationRuleConflict(OrganizationRuleState higher, OrganizationRuleState lower)
{
    internal OrganizationRuleState Higher { get; } = higher;
    internal OrganizationRuleState Lower { get; } = lower;
    internal List<uint> OverlappingItemIds { get; } = [];
    internal int InventoryKinds { get; set; }
    internal long Quantity { get; set; }
}

internal sealed class OrganizationConflictReport
{
    internal static readonly OrganizationConflictReport Empty = new();

    private readonly Dictionary<string, List<OrganizationRuleConflict>> byLowerRule = new(StringComparer.Ordinal);
    private readonly HashSet<int> involved = [];

    internal IReadOnlyDictionary<string, List<OrganizationRuleConflict>> ByLowerRule => this.byLowerRule;
    internal int RuleCount => this.involved.Count;
    internal int InventoryKinds { get; private set; }
    internal long Quantity { get; private set; }
    internal int ConfiguredOnlyKinds { get; private set; }

    internal static OrganizationConflictReport ForPlan(OrganizationRuleSet rules, OrganizationPlanResult plan,
        IReadOnlyDictionary<uint, OrganizationRuleMatch>? configured = null)
    {
        if (rules.Active.Count < 2 || (plan.MatchedQuantities.Count == 0 && configured is not { Count: > 0 }))
        {
            return Empty;
        }

        var report = new OrganizationConflictReport();
        var pairs = new Dictionary<(int, int), OrganizationRuleConflict>();
        foreach (var (id, quantity) in plan.MatchedQuantities)
        {
            var match = rules.GetResolved(id);
            if (match.Overlaps)
            {
                report.Add(id, match, quantity, pairs);
            }
        }

        if (configured != null)
        {
            foreach (var (id, match) in configured)
            {
                if (!plan.MatchedQuantities.ContainsKey(id))
                {
                    report.Add(id, match, 0, pairs);
                }
            }
        }

        foreach (var conflicts in report.byLowerRule.Values)
        {
            conflicts.Sort(static (a, b) => a.Higher.Index.CompareTo(b.Higher.Index));
        }

        return report;
    }

    private void Add(uint id, OrganizationRuleMatch match, long quantity,
        Dictionary<(int, int), OrganizationRuleConflict> pairs)
    {
        if (quantity > 0)
        {
            this.InventoryKinds++;
            this.Quantity += quantity;
        }
        else
        {
            this.ConfiguredOnlyKinds++;
        }

        var higher = match.Winner!;
        this.involved.Add(higher.Index);
        foreach (var lower in match.Others)
        {
            var key = (higher.Index, lower.Index);
            if (!pairs.TryGetValue(key, out var conflict))
            {
                conflict = new(higher, lower);
                pairs.Add(key, conflict);
                if (!this.byLowerRule.TryGetValue(lower.Rule.RuleId, out var list))
                {
                    this.byLowerRule.Add(lower.Rule.RuleId, list = []);
                }

                list.Add(conflict);
                this.involved.Add(lower.Index);
            }

            // 先加入当前来源的物品，方便提示优先列出库存里已有的物品。
            conflict.OverlappingItemIds.Add(id);
            if (quantity > 0)
            {
                conflict.InventoryKinds++;
                conflict.Quantity += quantity;
            }
        }
    }
}

internal static class OrganizationRuleConflictDetector
{
    /// <summary>仅检查能从配置列举的物品。范围条件的重叠由预演实际匹配的物品补充。</summary>
    internal static IReadOnlyDictionary<uint, OrganizationRuleMatch> FindConfiguredConflicts(
        OrganizationRuleSet rules, ManualOverrideStore store, IEnumerable<uint> specialWeaponIds,
        Func<uint, OrganizationItemFact> resolveFact)
    {
        var result = new Dictionary<uint, OrganizationRuleMatch>();
        if (rules.Active.Count < 2)
        {
            return result;
        }

        var first = new Dictionary<uint, int>();
        var candidates = new HashSet<uint>();
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var allProtected = new List<int>();
        var weapons = new List<int>();
        var notes = new List<int>();

        void Include(uint id, int index)
        {
            if (!first.TryAdd(id, index) && first[id] != index)
            {
                candidates.Add(id);
            }
        }

        foreach (var state in rules.Active)
        {
            var rule = state.Rule;
            foreach (var id in rule.TargetItemIds)
            {
                Include(id, state.Index);
            }

            var bundle = rule.MaterialCategories.Contains(MaterialCategoryGroup.WhitelistBundle);
            var all = bundle && rule.WhitelistMode == WhitelistMatchMode.All;
            if (all || rule.RequireWhitelisted)
            {
                allProtected.Add(state.Index);
            }

            if (!string.IsNullOrWhiteSpace(rule.WhitelistNoteKeyword))
            {
                notes.Add(state.Index);
            }

            if (all || (bundle && rule.IncludeSpecialWeapons))
            {
                weapons.Add(state.Index);
            }

            if (bundle && rule.WhitelistMode == WhitelistMatchMode.Selected && !rule.RequireWhitelisted)
            {
                foreach (var groupId in rule.WhitelistGroupIds)
                {
                    if (!groups.TryGetValue(groupId, out var indices))
                    {
                        groups.Add(groupId, indices = []);
                    }

                    indices.Add(state.Index);
                }
            }
        }

        if (groups.Count + allProtected.Count + notes.Count > 0)
        {
            foreach (var entry in store.EnumerateEntries())
            {
                if (entry.IsProtected)
                {
                    foreach (var index in allProtected)
                    {
                        Include(entry.ItemId, index);
                    }

                    foreach (var groupId in entry.GroupIds)
                    {
                        if (groups.TryGetValue(groupId, out var indices))
                        {
                            foreach (var index in indices)
                            {
                                Include(entry.ItemId, index);
                            }
                        }
                    }
                }

                if (notes.Count > 0 && !string.IsNullOrWhiteSpace(entry.Note))
                {
                    foreach (var index in notes)
                    {
                        Include(entry.ItemId, index);
                    }
                }
            }
        }

        if (weapons.Count > 0)
        {
            foreach (var id in specialWeaponIds)
            {
                foreach (var index in weapons)
                {
                    Include(id, index);
                }
            }
        }

        foreach (var id in candidates)
        {
            var fact = resolveFact(id);
            var match = rules.Resolve(fact);
            if (!match.Overlaps)
            {
                continue;
            }

            // 特殊武器系列、用途及其他筛选也必须符合。排在前面的分类规则仍可先于两条指定规则命中。
            var count = match.Winner!.ExplicitlyIncludes(fact) ? 1 : 0;
            foreach (var state in match.Others)
            {
                if (state.ExplicitlyIncludes(fact) && ++count == 2)
                {
                    result.Add(id, match);
                    break;
                }
            }
        }

        return result;
    }
}
