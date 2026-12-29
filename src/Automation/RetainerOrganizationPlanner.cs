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
    public static bool MatchesRule(RetainerOrganizationRule rule, OrganizationItemFact fact)
    {
        if (!rule.Enabled || !fact.CanOrganizeInAllItems)
        {
            return false;
        }

        // 指定物品直通命中（优先于所有分类与通用条件）
        if (rule.TargetItemIds.Count > 0 && rule.TargetItemIds.Contains(fact.ItemId))
        {
            return true;
        }

        var includeCrafting = rule.EffectiveIncludeCraftingMaterials;
        var hasOtherCategories = rule.HasNonCraftingCategoryFilter;
        var hasAnyCategory = includeCrafting || hasOtherCategories;
        var hasUniversal = rule.HasUniversalFilterConditions;

        if (!hasAnyCategory && !hasUniversal)
        {
            // 未配置任何分类或通用条件时不匹配任何物品。
            return false;
        }

        // 通用筛选条件（适用于全部已选物品）
        var nameKeywords = RetainerOrganizationRule.ParseNameKeywords(rule.NameKeywords);
        if (nameKeywords.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(fact.DisplayName)
                || !nameKeywords.Any(kw => fact.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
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

            if (rule.MaterialCategories.Any(group =>
                    !RetainerOrganizationRule.IsCraftingMaterialCategoryGroup(group)
                    && rule.MatchesNonCraftingCategoryGroup(
                        group,
                        fact.UiCategoryId,
                        fact.IsMaterialInScope,
                        fact.EffectiveSpecialSubtype,
                        fact.IsWhitelisted,
                        fact.WhitelistGroupIds,
                        fact.SpecialWeaponGroup,
                        fact.SpecialWeaponRole)))
            {
                return true;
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
            if (!rule.Enabled)
            {
                continue;
            }

            if (!rule.AssignedRetainerKeys.Any(availableStorageKeys.Contains))
            {
                continue;
            }

            if (MatchesRule(rule, fact))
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
        Func<RetainerOrganizationRule, string>? resolveRuleTitle = null)
    {
        if (snapshot is null || storageTargets.Count == 0)
        {
            return OrganizationPlanResult.Empty;
        }

        string FormatTitle(RetainerOrganizationRule rule) => resolveRuleTitle?.Invoke(rule) ?? rule.GetEffectiveTitle();

        var targetByKey = storageTargets.ToDictionary(static t => t.StorageKey, StringComparer.Ordinal);
        var availableStorageKeys = storageTargets
            .Where(static t => t.IsAvailable)
            .Select(static t => t.StorageKey)
            .ToHashSet(StringComparer.Ordinal);

        // 建立每个仓库节点（雇员 / 陆行鸟鞍囊 / 高级陆行鸟鞍囊）的模拟容量状态
        var simByStorage = new Dictionary<string, StorageSimState>(StringComparer.Ordinal);
        foreach (var target in storageTargets)
        {
            var assignedRule = rules.FirstOrDefault(rule => rule.AssignedRetainerKeys.Contains(target.StorageKey, StringComparer.Ordinal));
            simByStorage[target.StorageKey] = new StorageSimState
            {
                Target = target,
                AssignedRule = assignedRule,
            };
        }

        var factCache = new Dictionary<uint, OrganizationItemFact>();
        OrganizationItemFact GetFact(uint itemId)
        {
            if (!factCache.TryGetValue(itemId, out var fact))
            {
                fact = resolveFact(itemId);
                factCache[itemId] = fact;
            }

            return fact;
        }

        var hasActiveAllItemsRule = rules.Any(r =>
            r.Enabled
            && r.AssignedRetainerKeys.Any(availableStorageKeys.Contains)
            && r.MatchesNonMaterials);

        // 第 1 步：统计每个仓库当前的真实占格，并按 (来源, ItemId, IsHq) 聚合待评估物品
        var bagMaterials = new Dictionary<(uint ItemId, bool IsHq), MutableSourceGroup>();
        var storageMaterials = new Dictionary<(string StorageKey, uint ItemId, bool IsHq), MutableSourceGroup>();

        foreach (var container in snapshot.Containers)
        {
            if (container.Scope == InventoryScope.PlayerBag)
            {
                foreach (var stack in container.Items)
                {
                    if (stack.ItemId == 0 || stack.Quantity <= 0 || stack.IsCollectable)
                    {
                        continue;
                    }

                    var fact = GetFact(stack.ItemId);
                    if (!fact.CanOrganizeInAllItems || (!container.HasCollectableMetadata && fact.CanBeCollectable) || (!hasActiveAllItemsRule && !fact.IsMaterialInScope))
                    {
                        continue;
                    }

                    var key = (stack.ItemId, stack.IsHq);
                    if (!bagMaterials.TryGetValue(key, out var grp))
                    {
                        grp = new MutableSourceGroup(
                            InventoryScope.PlayerBag,
                            null,
                            "玩家背包",
                            stack.ItemId,
                            stack.IsHq,
                            fact);
                        bagMaterials[key] = grp;
                    }

                    grp.AddStack(stack.Quantity);
                }

                continue;
            }

            if (!TryResolveContainerStorageKey(container, out var storageKey)
                || !simByStorage.TryGetValue(storageKey, out var sim))
            {
                continue;
            }

            foreach (var stack in container.Items)
            {
                if (stack.ItemId == 0 || stack.Quantity <= 0)
                {
                    continue;
                }

                sim.CurrentUsedSlots++;
                if (stack.IsCollectable)
                {
                    // 收藏品不可与普通物品堆叠，也不参与迁出
                    continue;
                }

                var fact = GetFact(stack.ItemId);
                if (!fact.CanOrganizeInAllItems || (!container.HasCollectableMetadata && fact.CanBeCollectable) || (!hasActiveAllItemsRule && !fact.IsMaterialInScope))
                {
                    // 不可移动、旧版未确认收藏品标记或不在当前规则作用域内的物品留在原仓库，不参与迁出。
                    sim.AddStayingStack(stack.ItemId, stack.IsHq, stack.Quantity);
                    continue;
                }

                var key = (storageKey, stack.ItemId, stack.IsHq);
                if (!storageMaterials.TryGetValue(key, out var grp))
                {
                    grp = new MutableSourceGroup(
                        container.Scope,
                        storageKey,
                        sim.Target.Name,
                        stack.ItemId,
                        stack.IsHq,
                        fact);
                    storageMaterials[key] = grp;
                }

                grp.AddStack(stack.Quantity);
            }
        }

        // 第 2 步：判定每组物品是否需要迁出；留在原仓库的物品先写入 StayingStacks
        var pendingInbound = new List<(MutableSourceGroup Source, RetainerOrganizationRule Rule, string EntryKey)>();
        var alreadyInPlace = 0;
        var unmatchedCount = 0;

        foreach (var grp in storageMaterials.Values)
        {
            var sim = simByStorage[grp.SourceStorageKey!];
            var sourceEnabled = OrganizationSourceScopesHelper.IncludesScope(sourceScopes, grp.SourceScope);
            if (!sourceEnabled || !sim.Target.IsAvailable)
            {
                // 未勾选该来源或仓库不可用：现有物品留在原仓库（用于计算叠加和容量）
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            var matchedRule = MatchFirstActiveRule(rules, grp.Fact, availableStorageKeys);
            if (matchedRule is null)
            {
                unmatchedCount++;
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            // 当前仓库已在命中规则的仓库池内，视为已归位，不在同规则的多个仓库之间重复转移。
            if (matchedRule.AssignedRetainerKeys.Contains(grp.SourceStorageKey!, StringComparer.Ordinal))
            {
                alreadyInPlace++;
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            var entryKey = BuildEntryKey(grp.SourceScope, grp.SourceStorageKey, grp.ItemId, grp.IsHq);
            if (selectedEntryKeysFilter is not null && !selectedEntryKeysFilter.Contains(entryKey))
            {
                // 用户取消勾选该搬家项：留在原仓库
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            // 确认迁出
            sim.OutboundSlots += grp.SlotQuantities.Count;
            pendingInbound.Add((grp, matchedRule, entryKey));
        }

        if (OrganizationSourceScopesHelper.IncludesScope(sourceScopes, InventoryScope.PlayerBag))
        {
            foreach (var grp in bagMaterials.Values)
            {
                var matchedRule = MatchFirstActiveRule(rules, grp.Fact, availableStorageKeys);
                if (matchedRule is null)
                {
                    unmatchedCount++;
                    continue;
                }

                var entryKey = BuildEntryKey(InventoryScope.PlayerBag, null, grp.ItemId, grp.IsHq);
                if (selectedEntryKeysFilter is not null && !selectedEntryKeysFilter.Contains(entryKey))
                {
                    continue;
                }

                pendingInbound.Add((grp, matchedRule, entryKey));
            }
        }

        // 初始化各仓库迁出后的基础占位
        foreach (var sim in simByStorage.Values)
        {
            sim.ProjectedUsedSlots = Math.Max(0, sim.CurrentUsedSlots - sim.OutboundSlots);
        }

        // 第 3 步：按确定性顺序（优先背包 → 按数量降序 → 按名称）把待入仓物品分配给命中规则的仓库池
        pendingInbound.Sort((a, b) =>
        {
            var cmp = (a.Source.SourceScope == InventoryScope.PlayerBag ? 0 : 1)
                .CompareTo(b.Source.SourceScope == InventoryScope.PlayerBag ? 0 : 1);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = b.Source.TotalQuantity.CompareTo(a.Source.TotalQuantity);
            if (cmp != 0)
            {
                return cmp;
            }

            return StringComparer.CurrentCulture.Compare(a.Source.Fact.DisplayName, b.Source.Fact.DisplayName);
        });

        var moves = new List<OrganizationMoveEntry>(pendingInbound.Count);
        var overflowByRule = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (grp, rule, entryKey) in pendingInbound)
        {
            var candidateKeys = rule.AssignedRetainerKeys
                .Where(availableStorageKeys.Contains)
                .ToList();

            var assigned = TryAssignToRulePool(candidateKeys, simByStorage, grp, out var chosenKey, out var effect, out var newSlotsUsed);
            if (assigned && !string.IsNullOrEmpty(chosenKey))
            {
                var targetSim = simByStorage[chosenKey];
                moves.Add(new OrganizationMoveEntry
                {
                    EntryKey = entryKey,
                    ItemId = grp.ItemId,
                    DisplayName = grp.Fact.DisplayName,
                    IconId = grp.Fact.IconId,
                    IsHq = grp.IsHq,
                    TotalQuantity = grp.TotalQuantity,
                    SourceSlotCount = grp.SlotQuantities.Count,
                    StackSize = grp.StackSize,
                    SourceScope = grp.SourceScope,
                    SourceRetainerKey = grp.SourceStorageKey,
                    SourceName = grp.SourceName,
                    MatchedRuleId = rule.RuleId,
                    MatchedRuleName = FormatTitle(rule),
                    TargetScope = targetSim.Target.Scope,
                    TargetRetainerKey = chosenKey,
                    TargetRetainerName = targetSim.Target.Name,
                    RuleCandidateRetainerKeys = candidateKeys,
                    Effect = effect,
                    EstimatedNewTargetSlots = newSlotsUsed,
                });
            }
            else
            {
                // 规则下全部仓库均已满仓时，若物品位于源仓库，回滚其 OutboundSlots 与 ProjectedUsedSlots 以保留在原处。
                var neededSlots = StackFragmentationAnalyzer.CalcMinSlots(grp.TotalQuantity, grp.StackSize);
                if (grp.SourceScope != InventoryScope.PlayerBag
                    && !string.IsNullOrEmpty(grp.SourceStorageKey)
                    && simByStorage.TryGetValue(grp.SourceStorageKey, out var srcSim))
                {
                    srcSim.OutboundSlots = Math.Max(0, srcSim.OutboundSlots - grp.SlotQuantities.Count);
                    srcSim.ProjectedUsedSlots += grp.SlotQuantities.Count;
                }

                overflowByRule.TryGetValue(rule.RuleId, out var prevOver);
                overflowByRule[rule.RuleId] = prevOver + neededSlots;
                var primaryScope = InventoryScope.Retainer;
                if (candidateKeys.Count > 0 && simByStorage.TryGetValue(candidateKeys[0], out var primarySim))
                {
                    primarySim.OverflowSlotCount += neededSlots;
                    primaryScope = primarySim.Target.Scope;
                }

                moves.Add(new OrganizationMoveEntry
                {
                    EntryKey = entryKey,
                    ItemId = grp.ItemId,
                    DisplayName = grp.Fact.DisplayName,
                    IconId = grp.Fact.IconId,
                    IsHq = grp.IsHq,
                    TotalQuantity = grp.TotalQuantity,
                    SourceSlotCount = grp.SlotQuantities.Count,
                    StackSize = grp.StackSize,
                    SourceScope = grp.SourceScope,
                    SourceRetainerKey = grp.SourceStorageKey,
                    SourceName = grp.SourceName,
                    MatchedRuleId = rule.RuleId,
                    MatchedRuleName = FormatTitle(rule),
                    TargetScope = primaryScope,
                    TargetRetainerKey = null,
                    TargetRetainerName = $"{FormatTitle(rule)}（仓库已满）",
                    RuleCandidateRetainerKeys = candidateKeys,
                    Effect = OrganizationMoveEffect.TargetPoolFull,
                    EstimatedNewTargetSlots = neededSlots,
                });
            }
        }

        // 按可执行状态、目标仓库顺序与名称整理搬家预览列表
        moves.Sort((a, b) =>
        {
            var cmp = (a.CanExecute ? 0 : 1).CompareTo(b.CanExecute ? 0 : 1);
            if (cmp != 0)
            {
                return cmp;
            }

            var ta = !string.IsNullOrEmpty(a.TargetRetainerKey) && targetByKey.TryGetValue(a.TargetRetainerKey, out var ra)
                ? ra.SortOrder
                : int.MaxValue;
            var tb = !string.IsNullOrEmpty(b.TargetRetainerKey) && targetByKey.TryGetValue(b.TargetRetainerKey, out var rb)
                ? rb.SortOrder
                : int.MaxValue;
            cmp = ta.CompareTo(tb);
            if (cmp != 0)
            {
                return cmp;
            }

            return StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        var projections = simByStorage.Values
            .OrderBy(static s => s.Target.SortOrder)
            .Select(s => new RetainerCapacityProjection
            {
                RetainerKey = s.Target.StorageKey,
                RetainerName = s.Target.Name,
                Scope = s.Target.Scope,
                SortOrder = s.Target.SortOrder,
                IsAvailable = s.Target.IsAvailable,
                AssignedRuleId = s.AssignedRule?.RuleId,
                AssignedRuleName = s.AssignedRule is not null ? FormatTitle(s.AssignedRule) : null,
                CurrentUsedSlots = s.CurrentUsedSlots,
                MaxSlots = s.Target.MaxSlots,
                OutboundSlots = s.OutboundSlots,
                InboundNewSlots = s.InboundNewSlots,
                InboundStackedGroups = s.InboundStackedGroups,
                ProjectedUsedSlots = s.ProjectedUsedSlots,
                OverflowSlotCount = s.OverflowSlotCount,
            })
            .ToList();

        return new OrganizationPlanResult(moves, projections, overflowByRule, alreadyInPlace, unmatchedCount);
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

    private static bool TryAssignToRulePool(
        IReadOnlyList<string> candidateKeys,
        Dictionary<string, StorageSimState> simByStorage,
        MutableSourceGroup grp,
        out string? chosenKey,
        out OrganizationMoveEffect effect,
        out int newSlotsUsed)
    {
        chosenKey = null;
        effect = OrganizationMoveEffect.TargetPoolFull;
        newSlotsUsed = 0;

        bool TryCommitToStorage(StorageSimState sim, out int slots)
        {
            slots = 0;
            if (grp.Fact.IsUnique && sim.HasAnyItem(grp.ItemId))
            {
                return false;
            }

            var needed = sim.CalculateNewSlotsNeeded(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize);
            if (sim.ProjectedUsedSlots + needed > sim.Target.MaxSlots)
            {
                return false;
            }

            sim.CommitInbound(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize, out slots);
            return true;
        }

        // 依次优先未满堆叠、已有同物品、任意可容纳的仓库。每轮保留规则中的顺序。
        for (var priority = 0; priority < 3; priority++)
        {
            foreach (var key in candidateKeys)
            {
                var sim = simByStorage[key];
                if ((priority == 0 && !sim.HasPartialStack(grp.ItemId, grp.IsHq, grp.StackSize))
                    || (priority == 1 && !sim.HasAnyStack(grp.ItemId, grp.IsHq))
                    || !TryCommitToStorage(sim, out newSlotsUsed))
                {
                    continue;
                }

                chosenKey = key;
                effect = newSlotsUsed == 0 ? OrganizationMoveEffect.StackIntoExisting : OrganizationMoveEffect.UseEmptySlot;
                return true;
            }
        }

        return false;
    }

    private sealed class MutableSourceGroup
    {
        public MutableSourceGroup(
            InventoryScope sourceScope,
            string? sourceStorageKey,
            string sourceName,
            uint itemId,
            bool isHq,
            OrganizationItemFact fact)
        {
            this.SourceScope = sourceScope;
            this.SourceStorageKey = sourceStorageKey;
            this.SourceName = sourceName;
            this.ItemId = itemId;
            this.IsHq = isHq;
            this.Fact = fact;
            this.StackSize = Math.Max(1u, fact.StackSize);
        }

        public InventoryScope SourceScope { get; }

        public string? SourceStorageKey { get; }

        public string SourceName { get; }

        public uint ItemId { get; }

        public bool IsHq { get; }

        public OrganizationItemFact Fact { get; }

        public uint StackSize { get; }

        public int TotalQuantity { get; private set; }

        public List<int> SlotQuantities { get; } = [];

        public void AddStack(int quantity)
        {
            this.TotalQuantity += quantity;
            this.SlotQuantities.Add(quantity);
        }
    }

    private sealed class StorageSimState
    {
        private readonly Dictionary<(uint ItemId, bool IsHq), List<int>> stayingStacks = [];

        public required OrganizationStorageTarget Target { get; init; }

        public RetainerOrganizationRule? AssignedRule { get; init; }

        public int CurrentUsedSlots { get; set; }

        public int OutboundSlots { get; set; }

        public int InboundNewSlots { get; set; }

        public int InboundStackedGroups { get; set; }

        public int ProjectedUsedSlots { get; set; }

        public int OverflowSlotCount { get; set; }

        public void AddStayingStack(uint itemId, bool isHq, int qty)
        {
            var key = (itemId, isHq);
            if (!this.stayingStacks.TryGetValue(key, out var list))
            {
                list = [];
                this.stayingStacks[key] = list;
            }

            list.Add(qty);
        }

        public bool HasAnyStack(uint itemId, bool isHq)
        {
            return this.stayingStacks.TryGetValue((itemId, isHq), out var list) && list.Count > 0;
        }

        public bool HasAnyItem(uint itemId)
        {
            return (this.stayingStacks.TryGetValue((itemId, false), out var nq) && nq.Count > 0)
                || (this.stayingStacks.TryGetValue((itemId, true), out var hq) && hq.Count > 0);
        }

        public bool HasPartialStack(uint itemId, bool isHq, uint stackSize)
        {
            return this.stayingStacks.TryGetValue((itemId, isHq), out var list)
                && list.Any(q => q > 0 && q < stackSize);
        }

        public int CalculateNewSlotsNeeded(uint itemId, bool isHq, int incomingQty, uint stackSize)
        {
            var remaining = incomingQty;
            if (this.stayingStacks.TryGetValue((itemId, isHq), out var list))
            {
                foreach (var q in list)
                {
                    if (q > 0 && q < stackSize)
                    {
                        var room = (int)stackSize - q;
                        var absorbed = Math.Min(remaining, room);
                        remaining -= absorbed;
                        if (remaining <= 0)
                        {
                            return 0;
                        }
                    }
                }
            }

            return StackFragmentationAnalyzer.CalcMinSlots(remaining, stackSize);
        }

        public void CommitInbound(uint itemId, bool isHq, int incomingQty, uint stackSize, out int newSlotsUsed)
        {
            var key = (itemId, isHq);
            if (!this.stayingStacks.TryGetValue(key, out var list))
            {
                list = [];
                this.stayingStacks[key] = list;
            }

            var remaining = incomingQty;
            for (var i = 0; i < list.Count && remaining > 0; i++)
            {
                if (list[i] > 0 && list[i] < stackSize)
                {
                    var room = (int)stackSize - list[i];
                    var absorbed = Math.Min(remaining, room);
                    list[i] += absorbed;
                    remaining -= absorbed;
                }
            }

            newSlotsUsed = 0;
            while (remaining > 0)
            {
                var chunk = (int)Math.Min(remaining, stackSize);
                list.Add(chunk);
                remaining -= chunk;
                newSlotsUsed++;
            }

            this.ProjectedUsedSlots += newSlotsUsed;
            this.InboundNewSlots += newSlotsUsed;
            if (newSlotsUsed == 0)
            {
                this.InboundStackedGroups++;
            }
        }
    }
}
