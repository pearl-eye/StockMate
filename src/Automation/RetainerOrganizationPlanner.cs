using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Automation;

/// <summary>
/// 纯 C# 分仓规则匹配器与预期占位预演器（支持雇员仓库与陆行鸟鞍囊共享仓库池）。
/// 不同条件维度间为 AND，同一维度内多选为 OR；规则按列表顺序从上到下优先匹配。
/// </summary>
public static class RetainerOrganizationPlanner
{
    public static bool MatchesRule(RetainerOrganizationRule rule, OrganizationItemFact fact) =>
        MatchesRule(rule, fact, null, null);

    internal static bool MatchesRule(RetainerOrganizationRule rule, OrganizationItemFact fact,
        IReadOnlyList<string>? keywords, HashSet<uint>? explicitItems)
    {
        if (!rule.Enabled || !fact.CanOrganizeInAllItems)
        {
            return false;
        }

        // 指定物品直通命中（优先于所有分类与通用条件）
        if (explicitItems?.Contains(fact.ItemId) ?? rule.TargetItemIds.Contains(fact.ItemId))
        {
            return true;
        }

        var includeCrafting = rule.EffectiveIncludeCraftingMaterials;
        var hasOtherCategories = rule.HasNonCraftingCategoryFilter;
        var hasAnyCategory = includeCrafting || hasOtherCategories;
        var nameKeywords = keywords ?? RetainerOrganizationRule.ParseNameKeywords(rule.NameKeywords);
        if (!hasAnyCategory && nameKeywords.Count == 0 && !rule.HasUniversalFilterConditions)
        {
            // 未配置任何分类或通用条件时不匹配任何物品。
            return false;
        }

        // 通用筛选条件（适用于全部已选物品）
        if (nameKeywords.Count > 0 && !MatchesName(fact.DisplayName, nameKeywords))
        {
            return false;
        }

        if (rule.MinItemLevel.HasValue && fact.ItemLevel < (uint)rule.MinItemLevel.Value)
        {
            return false;
        }

        if (rule.MaxItemLevel.HasValue && fact.ItemLevel > (uint)rule.MaxItemLevel.Value)
        {
            return false;
        }

        if (rule.RequireWhitelisted && !fact.IsWhitelisted)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.WhitelistNoteKeyword))
        {
            var kw = rule.WhitelistNoteKeyword.Trim();
            if (string.IsNullOrWhiteSpace(fact.WhitelistNote)
                || !fact.WhitelistNote.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!hasAnyCategory)
        {
            return true;
        }

        // 分支 A：勾选了「制作材料」大类时，用制作材料专属子条件校验制作材料
        if (includeCrafting && fact.IsMaterialInScope && MatchesCraftingSubFilters(rule, fact))
        {
            return true;
        }

        // 分支 B：勾选了非材料常用分类、房屋家具、收藏道具或游戏细分类别
        if (hasOtherCategories)
        {
            if (rule.UiCategoryIds.Contains(fact.UiCategoryId))
            {
                return true;
            }

            foreach (var group in rule.MaterialCategories)
            {
                if (!RetainerOrganizationRule.IsCraftingMaterialCategoryGroup(group)
                    && rule.MatchesNonCraftingCategoryGroup(
                        group,
                        fact.UiCategoryId,
                        fact.IsMaterialInScope,
                        fact.EffectiveSpecialSubtype,
                        fact.IsWhitelisted,
                        fact.WhitelistGroupIds,
                        fact.SpecialWeaponGroup,
                        fact.SpecialWeaponRole))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesName(string name, IReadOnlyList<string> keywords)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            for (var i = 0; i < keywords.Count; i++)
            {
                if (name.Contains(keywords[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesCraftingSubFilters(RetainerOrganizationRule rule, OrganizationItemFact fact)
    {
        if (!rule.MatchesCraftingSubCategory(fact.UiCategoryId, fact.EffectiveSpecialSubtype))
        {
            return false;
        }

        if (rule.ExpansionBands.Count > 0)
        {
            var band = rule.ExpansionMode == ExpansionMatchMode.IntroducedInBand
                ? MaterialUsageSummary.GetExpansionBand(fact.Usage.DirectMinLevel)
                : fact.Usage.MaxExpansionBand;
            if (band == UsageExpansionBand.None || !rule.ExpansionBands.Contains(band))
            {
                return false;
            }
        }

        if (rule.Sources.Count > 0)
        {
            if (fact.EffectiveSources.Count == 0 || !fact.EffectiveSources.Any(s => rule.Sources.Contains(s)))
            {
                return false;
            }
        }

        if (rule.RequireMasterOrExpert && !fact.Usage.HasMasterOrExpertUsage)
        {
            return false;
        }

        return rule.MatchesDifficulty(fact.EffectiveVerdict, fact.DifficultyScore);
    }

    public static RetainerOrganizationRule? MatchFirstActiveRule(
        IReadOnlyList<RetainerOrganizationRule> rules,
        OrganizationItemFact fact,
        IReadOnlySet<string> availableStorageKeys)
    {
        foreach (var rule in rules)
        {
            var status = OrganizationRuleState.Classify(rule, OrganizationRuleState.HasEffectiveConditions(rule),
                rule.AssignedRetainerKeys.Count(availableStorageKeys.Contains), 0);
            if (OrganizationRuleState.IsActive(status) && MatchesRule(rule, fact))
            {
                return rule;
            }
        }

        return null;
    }

    public static OrganizationPlanResult BuildPlan(
        OrganizationPlanMode mode,
        IReadOnlyList<RetainerOrganizationRule> rules,
        CharacterInventorySnapshot? snapshot,
        IReadOnlyList<RetainerScanInfo> retainers,
        Func<uint, OrganizationItemFact> resolveFact,
        bool includeBagInCrossRetainer = true,
        IReadOnlySet<string>? selectedEntryKeysFilter = null)
    {
        var targets = retainers.Select(OrganizationStorageTarget.FromRetainer).ToList();
        return BuildPlan(mode, rules, snapshot, targets, resolveFact, includeBagInCrossRetainer, selectedEntryKeysFilter);
    }

    public static OrganizationPlanResult BuildPlan(
        OrganizationPlanMode mode,
        IReadOnlyList<RetainerOrganizationRule> rules,
        CharacterInventorySnapshot? snapshot,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        Func<uint, OrganizationItemFact> resolveFact,
        bool includeBagInCrossRetainer = true,
        IReadOnlySet<string>? selectedEntryKeysFilter = null,
        Func<RetainerOrganizationRule, string>? resolveRuleTitle = null)
    {
        var sourceScopes = OrganizationSourceScopesHelper.FromPlanMode(mode, includeBagInCrossRetainer);
        return BuildPlan(sourceScopes, rules, snapshot, storageTargets, resolveFact, selectedEntryKeysFilter, resolveRuleTitle);
    }

    /// <summary>
    /// 根据当前快照、勾选的来源容器、仓库节点列表（雇员与陆行鸟鞍囊）及分仓规则构建搬运预演计划，
    /// 并按各仓库真实上限（雇员 175 格，陆行鸟鞍囊 70 格）计算预期占位与满仓预警。
    /// </summary>
    public static OrganizationPlanResult BuildPlan(
        OrganizationSourceScopes sourceScopes,
        IReadOnlyList<RetainerOrganizationRule> rules,
        CharacterInventorySnapshot? snapshot,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        Func<uint, OrganizationItemFact> resolveFact,
        IReadOnlySet<string>? selectedEntryKeysFilter = null,
        Func<RetainerOrganizationRule, string>? resolveRuleTitle = null,
        OrganizationPlanningContext? context = null)
    {
        if (snapshot is null || storageTargets.Count == 0)
        {
            return OrganizationPlanResult.Empty;
        }

        return BuildPlan(sourceScopes, new OrganizationRuleSet(rules, storageTargets), snapshot, storageTargets,
            resolveFact, selectedEntryKeysFilter, resolveRuleTitle, context);
    }

    internal static OrganizationPlanResult BuildPlan(
        OrganizationSourceScopes sourceScopes,
        OrganizationRuleSet ruleSet,
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        Func<uint, OrganizationItemFact> resolveFact,
        IReadOnlySet<string>? selectedEntryKeysFilter = null,
        Func<RetainerOrganizationRule, string>? resolveRuleTitle = null,
        OrganizationPlanningContext? context = null)
    {
        var rules = ruleSet.Rules;
        string FormatTitle(RetainerOrganizationRule rule) => resolveRuleTitle?.Invoke(rule) ?? rule.GetEffectiveTitle();

        var storage = storageTargets.ToDictionary(
            static target => target.StorageKey,
            static target => new StorageSimState(target),
            StringComparer.Ordinal);
        var available = ruleSet.Available;
        foreach (var (key, equipment) in snapshot.RetainerEquippedByKey)
        {
            if (storage.TryGetValue(key, out var retainer))
            {
                retainer.ItemIds.UnionWith(equipment.ItemIds);
            }
        }

        var allowNonMaterials = ruleSet.AllowNonMaterials;
        var facts = new Dictionary<uint, OrganizationItemFact>();
        var sources = new Dictionary<(string? Key, uint ItemId, bool IsHq), SourceGroup>();
        var player = new PlayerState(context ?? new OrganizationPlanningContext(true, true), snapshot.ArmoryAndEquippedItemIds);

        foreach (var page in snapshot.Containers)
        {
            StorageSimState? source = null;
            if (page.Scope != InventoryScope.PlayerBag
                && (!TryResolveContainerStorageKey(page, out var key) || !storage.TryGetValue(key, out source)))
            {
                continue;
            }

            var selected = OrganizationSourceScopesHelper.IncludesScope(sourceScopes, page.Scope)
                && (source is null || source.Target.CanExecute);
            foreach (var stack in page.Items)
            {
                if (stack.ItemId == 0 || stack.Quantity <= 0)
                {
                    continue;
                }

                // 未勾选的自留物和收藏品仍占用格子，并参与珍稀冲突检查。
                if (source is null)
                {
                    player.AddStack(stack.ItemId);
                }
                else
                {
                    source.CurrentUsedSlots++;
                    source.ItemIds.Add(stack.ItemId);
                }

                if (stack.IsCollectable || source is null && !selected)
                {
                    continue;
                }

                if (!facts.TryGetValue(stack.ItemId, out var fact))
                {
                    facts[stack.ItemId] = fact = resolveFact(stack.ItemId);
                }

                if (!fact.CanOrganizeInAllItems || (!page.HasCollectableMetadata && fact.CanBeCollectable)
                    || (!allowNonMaterials && !fact.IsMaterialInScope))
                {
                    continue;
                }

                // 同物品总是命中同一规则。目标池内的同款物品已归位，其剩余容量可供所有来源共用。
                source?.AddStackSpace(stack, fact.StackSize);
                if (!selected)
                {
                    continue;
                }

                var groupKey = (source?.Target.StorageKey, stack.ItemId, stack.IsHq);
                if (!sources.TryGetValue(groupKey, out var group))
                {
                    sources[groupKey] = group = new SourceGroup(source, fact, stack.IsHq);
                }

                group.Slots.Add((page.Page, stack.Slot, stack.Quantity));
            }
        }

        var pending = new List<Allocation>();
        var matchedQuantities = new Dictionary<uint, long>();
        var alreadyInPlace = 0;
        var unmatched = 0;
        foreach (var group in sources.Values)
        {
            var winner = ruleSet.Resolve(group.Fact).Winner;
            if (winner is null)
            {
                unmatched++;
                continue;
            }

            var rule = winner.Rule;

            // 统计当前来源实际匹配的件数，包含已归位和容量不足的物品，按物品种类合并各来源与品质。
            var selected = selectedEntryKeysFilter is null || selectedEntryKeysFilter.Contains(group.SelectionKey);
            var inPlace = group.Source is not null
                && rule.AssignedRetainerKeys.Contains(group.Source.Target.StorageKey, StringComparer.Ordinal);
            if (selected || inPlace)
            {
                var id = group.Fact.ItemId;
                matchedQuantities[id] = matchedQuantities.GetValueOrDefault(id) + group.Slots.Sum(s => (long)s.Quantity);
            }

            if (inPlace)
            {
                alreadyInPlace++;
                continue;
            }

            if (selected)
            {
                var candidates = rule.AssignedRetainerKeys.Where(available.Contains).Distinct(StringComparer.Ordinal)
                    .Select(key => storage[key]).ToList();
                pending.Add(new Allocation(group, rule, winner.Index, FormatTitle(rule), candidates));
            }
        }

        // 共享仓库按规则从上到下优先占格；同规则内先安排背包迁出。只有目标能接收整堆才计入释放空间。
        var ordered = pending.OrderBy(static p => p.RuleIndex)
            .ThenBy(static p => p.Group.Source is not null)
            .ThenByDescending(static p => p.Group.Slots.Sum(static s => s.Quantity))
            .ThenBy(static p => p.Group.Fact.DisplayName, StringComparer.CurrentCulture)
            .ToList();
        // 本轮只使用开始时已有的空位。完成后再释放迁出的格子，让同轮条目可以按窗口顺序执行。
        var round = 0;
        bool progressed;
        do
        {
            progressed = false;
            var deferredForTransit = false;
            var transitBlockedTargets = player.HasTransitSpace ? null : new HashSet<StorageSimState>();
            foreach (var allocation in ordered)
            {
                progressed |= allocation.Assign(player, round, transitBlockedTargets, ref deferredForTransit);
            }

            // 若背包满且没有其他不冲突的背包迁出项，放行延后项以避免双方死锁。
            if (!progressed && deferredForTransit)
            {
                foreach (var allocation in ordered)
                {
                    progressed |= allocation.Assign(player, round, transitBlockedTargets: null, ref deferredForTransit);
                }
            }

            player.CommitDepartures();
            foreach (var sim in storage.Values)
            {
                sim.CommitDepartures();
            }

            round++;
        }
        while (progressed && ordered.Any(static p => p.Group.Slots.Count > 0));

        var moves = new List<OrganizationMoveEntry>(pending.Count);
        var overflow = new OrganizationOverflow(player, storage);
        foreach (var allocation in ordered)
        {
            allocation.ReserveOverflow(overflow);
        }

        overflow.Summarize();
        foreach (var allocation in ordered)
        {
            allocation.AppendMoves(moves);
        }

        var projections = new List<RetainerCapacityProjection>(storage.Count);
        foreach (var sim in storage.Values.OrderBy(static s => s.Target.SortOrder))
        {
            var target = sim.Target;
            var matchedRules = rules.Where(r => r.AssignedRetainerKeys.Contains(target.StorageKey, StringComparer.Ordinal)).ToList();
            var ruleIds = matchedRules.Count == 0 ? Array.Empty<string>() : matchedRules.Select(static r => r.RuleId).ToArray();
            var ruleNames = matchedRules.Count == 0 ? Array.Empty<string>() : matchedRules.Select(FormatTitle).ToArray();
            projections.Add(new RetainerCapacityProjection
            {
                RetainerKey = target.StorageKey,
                RetainerName = target.Name,
                Scope = target.Scope,
                SortOrder = target.SortOrder,
                IsAvailable = target.CanExecute,
                AssignedRuleId = ruleIds.Length > 0 ? ruleIds[0] : null,
                AssignedRuleName = ruleNames.Length > 0 ? string.Join("、", ruleNames) : null,
                AssignedRuleIds = ruleIds,
                AssignedRuleNames = ruleNames,
                CurrentUsedSlots = sim.CurrentUsedSlots,
                MaxSlots = target.MaxSlots,
                OutboundSlots = sim.OutboundSlots,
                InboundNewSlots = sim.InboundNewSlots,
                InboundStackedGroups = sim.InboundStackedGroups,
                ProjectedUsedSlots = sim.ProjectedUsedSlots,
                OverflowSlotCount = overflow.Count(sim),
            });
        }

        var sorted = moves.OrderBy(static m => !m.CanExecute)
            .ThenBy(m => m.TargetRetainerKey is null ? int.MaxValue : storage[m.TargetRetainerKey].Target.SortOrder)
            .ThenBy(static m => m.DisplayName, StringComparer.CurrentCulture)
            .ToList();
        return new OrganizationPlanResult(sorted, projections, overflow.ByRule, alreadyInPlace, unmatched)
        {
            AdditionalSlotsByRuleId = overflow.AdditionalByRule,
            MatchedQuantities = matchedQuantities,
        };
    }

    public static string BuildEntryKey(InventoryScope scope, string? storageKey, uint itemId, bool isHq)
    {
        return $"{(int)scope}:{storageKey ?? "bag"}:{itemId}:{(isHq ? 1 : 0)}";
    }

    private static bool TryResolveContainerStorageKey(ContainerSnapshot container, out string storageKey)
    {
        if (container.Scope == InventoryScope.Retainer)
        {
            storageKey = container.RetainerKey ?? string.Empty;
            return storageKey.Length > 0;
        }

        return OrganizationStorageKeys.TryGetKeyForScope(container.Scope, out storageKey);
    }

    internal sealed class SourceGroup(StorageSimState? source, OrganizationItemFact fact, bool isHq)
    {
        public StorageSimState? Source { get; } = source;
        public OrganizationItemFact Fact { get; } = fact;
        public bool IsHq { get; } = isHq;
        public string SelectionKey { get; } = BuildEntryKey(
            source?.Target.Scope ?? InventoryScope.PlayerBag, source?.Target.StorageKey, fact.ItemId, isHq);
        public List<(int Page, int Slot, int Quantity)> Slots { get; } = [];
    }

    internal sealed class PlayerState(OrganizationPlanningContext context, IReadOnlyList<uint> armory)
    {
        private readonly Dictionary<uint, int> stacks = [];
        private int freeSlots = InventoryValidityEvaluator.PlayerBagPageCount * InventoryValidityEvaluator.LocalPageSize;
        public List<uint> Departures { get; } = [];
        public bool HasTransitSpace => this.freeSlots >= 2;

        public void AddStack(uint itemId)
        {
            this.stacks[itemId] = this.stacks.GetValueOrDefault(itemId) + 1;
            this.freeSlots--;
        }

        public void CommitDepartures()
        {
            foreach (var itemId in this.Departures)
            {
                this.stacks[itemId]--;
                this.freeSlots++;
            }

            this.Departures.Clear();
        }

        public string CheckRoute(SourceGroup group, StorageSimState destination)
        {
            if (!context.PlayerBagReady)
            {
                return "背包尚未完整读取，请刷新背包鸟包库存";
            }

            if (group.Source is null || (group.Source.Target.IsSaddleBag && destination.Target.IsSaddleBag))
            {
                return string.Empty;
            }

            if (group.Fact.IsUnique)
            {
                if (!context.ArmoryReady)
                {
                    return "未能确认已装备物品和兵装库，暂时无法中转珍稀物品";
                }

                if (this.stacks.GetValueOrDefault(group.Fact.ItemId) > 0 || armory.Contains(group.Fact.ItemId))
                {
                    return "背包、已装备物品或兵装库中已有同款珍稀物品";
                }
            }

            return this.freeSlots >= 2 ? string.Empty : "背包中转需要至少 2 个空格（预留 1 格）";
        }

        public bool IsTransitSpaceBlocked(SourceGroup group, StorageSimState destination)
        {
            if (this.freeSlots >= 2
                || !context.PlayerBagReady
                || group.Source is null
                || (group.Source.Target.IsSaddleBag && destination.Target.IsSaddleBag))
            {
                return false;
            }

            if (group.Fact.IsUnique
                && (!context.ArmoryReady || this.stacks.GetValueOrDefault(group.Fact.ItemId) > 0 || armory.Contains(group.Fact.ItemId)))
            {
                return false;
            }

            return true;
        }
    }

    private sealed class Allocation(
        SourceGroup group,
        RetainerOrganizationRule rule,
        int ruleIndex,
        string ruleTitle,
        IReadOnlyList<StorageSimState> candidates)
    {
        private readonly Dictionary<(StorageSimState Target, int Round), Destination> assigned = [];
        private readonly List<string> candidateKeys = candidates.Select(static s => s.Target.StorageKey).ToList();
        private OrganizationOverflow.Shortage? shortage;

        public SourceGroup Group { get; } = group;
        public int RuleIndex { get; } = ruleIndex;

        // 游戏的移动接口不能指定数量。每个来源格只交给一个目标，允许在该目标内部依次填充多个未满堆叠。
        public bool Assign(
            PlayerState player,
            int round,
            HashSet<StorageSimState>? transitBlockedTargets,
            ref bool deferredForTransit)
        {
            var remaining = this.Group.Slots;
            if (remaining.Count == 0)
            {
                return false;
            }

            var before = remaining.Count;
            foreach (var target in candidates)
            {
                if (transitBlockedTargets is not null && transitBlockedTargets.Contains(target))
                {
                    deferredForTransit = true;
                    continue;
                }

                if (player.CheckRoute(this.Group, target).Length > 0)
                {
                    if (transitBlockedTargets is not null
                        && player.IsTransitSpaceBlocked(this.Group, target)
                        && target.CanPossiblyReceiveAny(this.Group))
                    {
                        transitBlockedTargets.Add(target);
                    }

                    continue;
                }

                for (var i = 0; i < remaining.Count;)
                {
                    var slot = remaining[i];
                    if (target.HasUniqueConflict(this.Group.Fact))
                    {
                        break;
                    }

                    if (!target.TryReceive(this.Group, slot.Quantity, out var newSlots))
                    {
                        i++;
                        continue;
                    }

                    if (!this.assigned.TryGetValue((target, round), out var destination))
                    {
                        this.assigned[(target, round)] = destination = new Destination();
                    }

                    destination.Slots.Add(slot);
                    destination.NewSlots += newSlots;
                    remaining.RemoveAt(i);
                    if (this.Group.Source is null)
                    {
                        player.Departures.Add(this.Group.Fact.ItemId);
                    }
                    else
                    {
                        this.Group.Source.Departures++;
                    }
                }

                if (remaining.Count == 0)
                {
                    break;
                }
            }

            return before != remaining.Count;
        }

        public void ReserveOverflow(OrganizationOverflow overflow)
        {
            if (this.Group.Slots.Count > 0)
            {
                this.shortage = overflow.Estimate(this.Group, rule);
            }
        }

        public void AppendMoves(List<OrganizationMoveEntry> moves)
        {
            foreach (var ((target, round), destination) in this.assigned)
            {
                if (destination.NewSlots == 0)
                {
                    target.InboundStackedGroups++;
                }

                moves.Add(this.CreateEntry(target, destination.Slots, destination.NewSlots,
                    destination.NewSlots == 0 ? OrganizationMoveEffect.StackIntoExisting : OrganizationMoveEffect.UseEmptySlot,
                    string.Empty, round));
            }

            if (this.shortage != null)
            {
                moves.Add(this.CreateEntry(null, this.Group.Slots, 0, this.shortage.Effect, this.shortage.Format()));
            }
        }

        private OrganizationMoveEntry CreateEntry(
            StorageSimState? destination,
            IReadOnlyList<(int Page, int Slot, int Quantity)> slots,
            int newSlots,
            OrganizationMoveEffect effect,
            string reason,
            int round = 0)
        {
            var source = this.Group.Source?.Target;
            var target = destination?.Target;
            var fact = this.Group.Fact;
            var selectionKey = this.Group.SelectionKey;
            var split = this.assigned.Count + (this.Group.Slots.Count > 0 ? 1 : 0) > 1;
            return new OrganizationMoveEntry
            {
                EntryKey = split ? $"{selectionKey}:{target?.StorageKey}:{round}" : selectionKey,
                SelectionKey = selectionKey,
                ExecutionOrder = round,
                ItemId = fact.ItemId,
                DisplayName = fact.DisplayName,
                IconId = fact.IconId,
                IsHq = this.Group.IsHq,
                IsUnique = fact.IsUnique,
                TotalQuantity = slots.Sum(static s => s.Quantity),
                SourceSlotCount = slots.Count,
                SourceSlots = slots,
                StackSize = Math.Max(1u, fact.StackSize),
                SourceScope = source?.Scope ?? InventoryScope.PlayerBag,
                SourceRetainerKey = source?.StorageKey,
                SourceName = source?.Name ?? "玩家背包",
                MatchedRuleId = rule.RuleId,
                MatchedRuleName = ruleTitle,
                TargetScope = target?.Scope ?? candidates[0].Target.Scope,
                TargetRetainerKey = target?.StorageKey,
                TargetRetainerName = target?.Name ?? ruleTitle,
                RuleCandidateRetainerKeys = this.candidateKeys,
                Effect = effect,
                BlockedReason = reason,
                EstimatedNewTargetSlots = newSlots,
            };
        }

        private sealed class Destination
        {
            public int NewSlots { get; set; }
            public List<(int Page, int Slot, int Quantity)> Slots { get; } = [];
        }
    }

    internal sealed class StorageSimState(OrganizationStorageTarget target)
    {
        internal Dictionary<(uint ItemId, bool IsHq), OrganizationOverflow.StackSpace> Stacks { get; } = [];

        public OrganizationStorageTarget Target { get; } = target;
        public HashSet<uint> ItemIds { get; } = [];
        public int CurrentUsedSlots { get; set; }
        public int Departures { get; set; }
        public int OutboundSlots { get; private set; }
        public int InboundNewSlots { get; private set; }
        public int InboundStackedGroups { get; set; }
        public int ProjectedUsedSlots => this.CurrentUsedSlots - this.OutboundSlots + this.InboundNewSlots;

        public void CommitDepartures()
        {
            this.OutboundSlots += this.Departures;
            this.Departures = 0;
        }

        public void AddStackSpace(ItemStackSnapshot stack, uint stackSize)
        {
            if (stack.Quantity < stackSize)
            {
                this.GetStack((stack.ItemId, stack.IsHq)).AddOriginal(stackSize - stack.Quantity);
            }
        }

        public bool HasUniqueConflict(OrganizationItemFact fact) => fact.IsUnique && this.ItemIds.Contains(fact.ItemId);

        public bool CanPossiblyReceiveAny(SourceGroup group)
        {
            if (this.HasUniqueConflict(group.Fact) || group.Slots.Count == 0)
            {
                return false;
            }

            var stackSize = Math.Max(1u, group.Fact.StackSize);
            var hasFreeSlot = this.ProjectedUsedSlots < this.Target.MaxSlots;
            var room = this.Stacks.GetValueOrDefault((group.Fact.ItemId, group.IsHq))?.Room ?? 0;
            for (var i = 0; i < group.Slots.Count; i++)
            {
                var qty = group.Slots[i].Quantity;
                if (qty <= stackSize && (qty <= room || hasFreeSlot))
                {
                    return true;
                }
            }

            return false;
        }

        private OrganizationOverflow.StackSpace GetStack((uint ItemId, bool IsHq) key)
        {
            return this.Stacks.TryGetValue(key, out var stack)
                ? stack : this.Stacks[key] = new OrganizationOverflow.StackSpace();
        }

        public bool TryReceive(SourceGroup group, int quantity, out int newSlots)
        {
            var key = (group.Fact.ItemId, group.IsHq);
            var space = this.Stacks.GetValueOrDefault(key)?.Room ?? 0;
            var stackSize = Math.Max(1u, group.Fact.StackSize);
            newSlots = quantity > space ? 1 : 0;
            if (quantity > stackSize || this.ProjectedUsedSlots + newSlots > this.Target.MaxSlots)
            {
                return false;
            }

            this.GetStack(key).Receive(quantity, newSlots * (long)stackSize);
            this.ItemIds.Add(group.Fact.ItemId);
            this.InboundNewSlots += newSlots;
            return true;
        }
    }
}
