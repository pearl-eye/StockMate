using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Rules;
using StockMate.SpecialWeapons;

namespace StockMate.Automation;

internal readonly record struct OrganizationFactRevision(
    string CharacterKey, long Policy, long Knowledge, bool Ready,
    IReadOnlyDictionary<uint, SpecialWeaponClassification> Weapons);

/// <summary>规则页和整理预览共用物品信息和优先顺序。库存变化只需按新计划汇总。</summary>
internal sealed class OrganizationRuleAnalysis(ManualOverrideStore store, Func<uint, OrganizationItemFact> readFact)
{
    private readonly Dictionary<uint, OrganizationItemFact> facts = [];
    private OrganizationFactRevision revision;
    private long manualRevision = -1;
    private long ruleRevision = -1;
    private OrganizationStorageTarget[] targets = [];
    private OrganizationPlanResult? dashboardPlan;
    private OrganizationConflictReport dashboard = OrganizationConflictReport.Empty;

    internal bool KnowledgeReady => this.revision.Ready;
    internal OrganizationRuleSet RuleSet { get; private set; } = new([], []);
    internal IReadOnlyDictionary<uint, OrganizationRuleMatch> Configured { get; private set; } =
        new Dictionary<uint, OrganizationRuleMatch>();

    internal bool Update(OrganizationFactRevision next, long rulesRevision,
        IReadOnlyList<RetainerOrganizationRule> rules, IReadOnlyList<OrganizationStorageTarget> storage)
    {
        var factsChanged = this.revision != next || this.manualRevision != store.Revision;
        if (!factsChanged && this.ruleRevision == rulesRevision && this.SameAvailability(storage))
        {
            return false;
        }

        if (factsChanged)
        {
            this.facts.Clear();
        }

        this.revision = next;
        this.manualRevision = store.Revision;
        this.ruleRevision = rulesRevision;
        this.targets = storage.ToArray();
        this.RuleSet = new OrganizationRuleSet(rules, storage, store);
        this.Configured = next.Ready
            ? OrganizationRuleConflictDetector.FindConfiguredConflicts(this.RuleSet, store, next.Weapons.Keys, this.ResolveFact)
            : new Dictionary<uint, OrganizationRuleMatch>();
        this.dashboardPlan = null;
        this.dashboard = OrganizationConflictReport.Empty;
        return true;
    }

    internal OrganizationItemFact ResolveFact(uint itemId)
    {
        if (!this.facts.TryGetValue(itemId, out var fact))
        {
            this.facts.Add(itemId, fact = readFact(itemId));
        }

        return fact;
    }

    internal OrganizationConflictReport Dashboard(OrganizationPlanResult plan)
    {
        if (this.dashboardPlan != plan)
        {
            this.dashboard = OrganizationConflictReport.ForPlan(this.RuleSet, plan, this.Configured);
            this.dashboardPlan = plan;
        }

        return this.dashboard;
    }

    private bool SameAvailability(IReadOnlyList<OrganizationStorageTarget> storage)
    {
        if (storage.Count != this.targets.Length)
        {
            return false;
        }

        for (var i = 0; i < storage.Count; i++)
        {
            var old = this.targets[i];
            var current = storage[i];
            if (old.StorageKey != current.StorageKey || old.IsAvailable != current.IsAvailable
                || old.IsScannedThisSession != current.IsScannedThisSession)
            {
                return false;
            }
        }

        return true;
    }
}
