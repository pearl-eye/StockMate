using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Automation;

public enum OrganizationPlanMode
{
    /// <summary>
    /// 高频日常：仅扫描玩家背包中的制作材料，按分仓规则一键归位到目标雇员（未命中规则的材料留在背包不动）。
    /// </summary>
    BagToRetainers = 0,

    /// <summary>
    /// 定期大扫除：扫描全部雇员中的制作材料（可选同时包含背包），找出放错雇员的错位物品并规划跨仓重整。
    /// </summary>
    CrossRetainerReorganize = 1,
}

public enum OrganizationMoveEffect
{
    StackIntoExisting = 0,
    UseEmptySlot = 1,
    TargetPoolFull = 2,
}

/// <summary>
/// 单件物品用于分仓规则匹配与容量模拟的快照事实（纯 C#，解耦游戏运行时）。
/// </summary>
public sealed record OrganizationItemFact(
    uint ItemId,
    string DisplayName,
    uint IconId,
    uint StackSize,
    uint UiCategoryId,
    bool IsMaterialInScope,
    MaterialUsageSummary Usage,
    IReadOnlyList<AcquisitionSourceType> EffectiveSources,
    RuleVerdict EffectiveVerdict,
    bool IsWhitelisted,
    string WhitelistNote);

/// <summary>
/// 单条待搬运/待归位物品记录（按来源容器 + 物品 ID + NQ/HQ 聚合）。
/// </summary>
public sealed class OrganizationMoveEntry
{
    public required string EntryKey { get; init; }

    public required uint ItemId { get; init; }

    public required string DisplayName { get; init; }

    public required uint IconId { get; init; }

    public required bool IsHq { get; init; }

    public required int TotalQuantity { get; init; }

    public required int SourceSlotCount { get; init; }

    public required uint StackSize { get; init; }

    public required InventoryScope SourceScope { get; init; }

    public string? SourceRetainerKey { get; init; }

    public required string SourceName { get; init; }

    public required string MatchedRuleId { get; init; }

    public required string MatchedRuleName { get; init; }

    public string? TargetRetainerKey { get; init; }

    public required string TargetRetainerName { get; init; }

    public required IReadOnlyList<string> RuleCandidateRetainerKeys { get; init; }

    public required OrganizationMoveEffect Effect { get; init; }

    public required int EstimatedNewTargetSlots { get; init; }

    public bool CanExecute => this.Effect != OrganizationMoveEffect.TargetPoolFull && !string.IsNullOrEmpty(this.TargetRetainerKey);
}

/// <summary>
/// 单个雇员按当前分仓规则预演后的预期占位情况。
/// </summary>
public sealed class RetainerCapacityProjection
{
    public const int DefaultMaxSlots = 175;

    public required string RetainerKey { get; init; }

    public required string RetainerName { get; init; }

    public required int SortOrder { get; init; }

    public required bool IsAvailable { get; init; }

    public string? AssignedRuleId { get; init; }

    public string? AssignedRuleName { get; init; }

    public required int CurrentUsedSlots { get; init; }

    public int MaxSlots { get; init; } = DefaultMaxSlots;

    public required int OutboundSlots { get; init; }

    public required int InboundNewSlots { get; init; }

    public required int InboundStackedGroups { get; init; }

    public required int ProjectedUsedSlots { get; init; }

    public required int OverflowSlotCount { get; init; }

    public int NetSlotDelta => this.ProjectedUsedSlots - this.CurrentUsedSlots;

    public bool IsOverCapacity => this.OverflowSlotCount > 0 || this.ProjectedUsedSlots > this.MaxSlots;
}

public sealed class OrganizationPlanResult
{
    public static readonly OrganizationPlanResult Empty = new([], [], new Dictionary<string, int>(), 0, 0);

    public OrganizationPlanResult(
        IReadOnlyList<OrganizationMoveEntry> moves,
        IReadOnlyList<RetainerCapacityProjection> retainerProjections,
        IReadOnlyDictionary<string, int> overflowByRuleId,
        int alreadyInPlaceCount,
        int unmatchedMaterialCount)
    {
        this.Moves = moves;
        this.RetainerProjections = retainerProjections;
        this.OverflowByRuleId = overflowByRuleId;
        this.AlreadyInPlaceCount = alreadyInPlaceCount;
        this.UnmatchedMaterialCount = unmatchedMaterialCount;
        this.TotalActionableMoves = moves.Count(static m => m.CanExecute);
        this.TotalOverflowMoves = moves.Count(static m => m.Effect == OrganizationMoveEffect.TargetPoolFull);
    }

    public IReadOnlyList<OrganizationMoveEntry> Moves { get; }

    public IReadOnlyList<RetainerCapacityProjection> RetainerProjections { get; }

    public IReadOnlyDictionary<string, int> OverflowByRuleId { get; }

    public int AlreadyInPlaceCount { get; }

    public int UnmatchedMaterialCount { get; }

    public int TotalActionableMoves { get; }

    public int TotalOverflowMoves { get; }
}

/// <summary>
/// 纯 C# 雇员分仓规则匹配器与预期占位预演器。
/// 不同条件维度间为 AND，同一维度内多选为 OR；规则按列表顺序从上到下优先匹配。
/// </summary>
public static class RetainerOrganizationPlanner
{
    public static bool MatchesRule(RetainerOrganizationRule rule, OrganizationItemFact fact)
    {
        if (!rule.Enabled || !fact.IsMaterialInScope)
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

        if (rule.MaterialCategories.Count > 0)
        {
            var catGroup = RetainerOrganizationRule.ClassifyUiCategory(fact.UiCategoryId);
            if (!rule.MaterialCategories.Contains(catGroup))
            {
                return false;
            }
        }

        if (rule.RequireWhitelisted && !fact.IsWhitelisted)
        {
            return false;
        }

        if (rule.RequireMasterOrExpert && !fact.Usage.HasMasterOrExpertUsage)
        {
            return false;
        }

        if (rule.VerdictFilter == OrganizationVerdictFilter.LowDifficultyOnly
            && fact.EffectiveVerdict != RuleVerdict.LowDifficulty)
        {
            return false;
        }

        if (rule.VerdictFilter == OrganizationVerdictFilter.HighDifficultyOnly
            && fact.EffectiveVerdict != RuleVerdict.HighDifficulty)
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

        return true;
    }

    public static RetainerOrganizationRule? MatchFirstActiveRule(
        IReadOnlyList<RetainerOrganizationRule> rules,
        OrganizationItemFact fact,
        IReadOnlySet<string> availableRetainerKeys)
    {
        foreach (var rule in rules)
        {
            if (!rule.Enabled)
            {
                continue;
            }

            if (!rule.AssignedRetainerKeys.Any(availableRetainerKeys.Contains))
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

    /// <summary>
    /// 根据当前快照、雇员列表与分仓规则构建搬家/归位预演计划，并精确计算每名雇员预期占位与爆仓预警。
    /// </summary>
    public static OrganizationPlanResult BuildPlan(
        OrganizationPlanMode mode,
        IReadOnlyList<RetainerOrganizationRule> rules,
        CharacterInventorySnapshot? snapshot,
        IReadOnlyList<RetainerScanInfo> retainers,
        Func<uint, OrganizationItemFact> resolveFact,
        bool includeBagInCrossRetainer = true,
        IReadOnlySet<string>? selectedEntryKeysFilter = null)
    {
        if (snapshot is null || retainers.Count == 0)
        {
            return OrganizationPlanResult.Empty;
        }

        var retainerByKey = retainers.ToDictionary(static r => r.RetainerKey, StringComparer.Ordinal);
        var availableRetainerKeys = retainers
            .Where(static r => r.IsAvailable)
            .Select(static r => r.RetainerKey)
            .ToHashSet(StringComparer.Ordinal);

        // 建立每名雇员的模拟容量状态
        var simByRetainer = new Dictionary<string, RetainerSimState>(StringComparer.Ordinal);
        foreach (var r in retainers)
        {
            var assignedRule = rules.FirstOrDefault(rule => rule.AssignedRetainerKeys.Contains(r.RetainerKey, StringComparer.Ordinal));
            simByRetainer[r.RetainerKey] = new RetainerSimState
            {
                Retainer = r,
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

        // 第 1 步：统计每个雇员当前的真实占格，并按 (来源, ItemId, IsHq) 聚合待评估制作材料
        var bagMaterials = new Dictionary<(uint ItemId, bool IsHq), MutableSourceGroup>();
        var retainerMaterials = new Dictionary<(string RetainerKey, uint ItemId, bool IsHq), MutableSourceGroup>();

        foreach (var container in snapshot.Containers)
        {
            if (container.Scope == InventoryScope.Retainer
                && !string.IsNullOrEmpty(container.RetainerKey)
                && simByRetainer.TryGetValue(container.RetainerKey, out var sim))
            {
                foreach (var stack in container.Items)
                {
                    if (stack.ItemId == 0 || stack.Quantity <= 0)
                    {
                        continue;
                    }

                    sim.CurrentUsedSlots++;
                    var fact = GetFact(stack.ItemId);
                    if (!fact.IsMaterialInScope)
                    {
                        // 非制作材料永久留在原雇员，不参与迁出
                        sim.AddStayingStack(stack.ItemId, stack.IsHq, stack.Quantity);
                        continue;
                    }

                    var key = (container.RetainerKey, stack.ItemId, stack.IsHq);
                    if (!retainerMaterials.TryGetValue(key, out var grp))
                    {
                        grp = new MutableSourceGroup(
                            InventoryScope.Retainer,
                            container.RetainerKey,
                            sim.Retainer.Name,
                            stack.ItemId,
                            stack.IsHq,
                            fact);
                        retainerMaterials[key] = grp;
                    }

                    grp.AddStack(stack.Quantity);
                }
            }
            else if (container.Scope == InventoryScope.PlayerBag)
            {
                foreach (var stack in container.Items)
                {
                    if (stack.ItemId == 0 || stack.Quantity <= 0)
                    {
                        continue;
                    }

                    var fact = GetFact(stack.ItemId);
                    if (!fact.IsMaterialInScope)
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
            }
        }

        // 第 2 步：判定每组制作材料是否需要迁出；留在原雇员的材料先写入 StayingStacks
        var pendingInbound = new List<(MutableSourceGroup Source, RetainerOrganizationRule Rule, string EntryKey)>();
        var alreadyInPlace = 0;
        var unmatchedCount = 0;

        foreach (var grp in retainerMaterials.Values)
        {
            var sim = simByRetainer[grp.SourceRetainerKey!];
            if (mode == OrganizationPlanMode.BagToRetainers)
            {
                // 仅背包归位模式：雇员现有物品全部留在原雇员（用于计算叠加和容量）
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            var matchedRule = MatchFirstActiveRule(rules, grp.Fact, availableRetainerKeys);
            if (matchedRule is null)
            {
                unmatchedCount++;
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            // 若当前雇员本身就在命中规则的雇员池里，视为已正确归位，绝不在同规则多雇员间来回倒腾！
            if (matchedRule.AssignedRetainerKeys.Contains(grp.SourceRetainerKey!, StringComparer.Ordinal))
            {
                alreadyInPlace++;
                foreach (var q in grp.SlotQuantities)
                {
                    sim.AddStayingStack(grp.ItemId, grp.IsHq, q);
                }

                continue;
            }

            var entryKey = BuildEntryKey(InventoryScope.Retainer, grp.SourceRetainerKey, grp.ItemId, grp.IsHq);
            if (selectedEntryKeysFilter is not null && !selectedEntryKeysFilter.Contains(entryKey))
            {
                // 用户取消勾选该搬家项：留在原雇员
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

        if (mode == OrganizationPlanMode.BagToRetainers || includeBagInCrossRetainer)
        {
            foreach (var grp in bagMaterials.Values)
            {
                var matchedRule = MatchFirstActiveRule(rules, grp.Fact, availableRetainerKeys);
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

        // 初始化各雇员迁出后的基础占位
        foreach (var sim in simByRetainer.Values)
        {
            sim.ProjectedUsedSlots = Math.Max(0, sim.CurrentUsedSlots - sim.OutboundSlots);
        }

        // 第 3 步：按确定性顺序（优先背包 → 按来源顺序 → 按数量降序）把待入仓物品分配给命中规则的雇员池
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
                .Where(availableRetainerKeys.Contains)
                .ToList();

            var assigned = TryAssignToRulePool(candidateKeys, simByRetainer, grp, out var chosenKey, out var effect, out var newSlotsUsed);
            if (assigned && !string.IsNullOrEmpty(chosenKey))
            {
                var targetSim = simByRetainer[chosenKey];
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
                    SourceRetainerKey = grp.SourceRetainerKey,
                    SourceName = grp.SourceName,
                    MatchedRuleId = rule.RuleId,
                    MatchedRuleName = rule.GetEffectiveTitle(),
                    TargetRetainerKey = chosenKey,
                    TargetRetainerName = targetSim.Retainer.Name,
                    RuleCandidateRetainerKeys = candidateKeys,
                    Effect = effect,
                    EstimatedNewTargetSlots = newSlotsUsed,
                });
            }
            else
            {
                // 规则下全部雇员均已满仓：若原物品在源雇员中，回滚其 OutboundSlots（安全保留原处不搬出！）
                var neededSlots = StackFragmentationAnalyzer.CalcMinSlots(grp.TotalQuantity, grp.StackSize);
                if (grp.SourceScope == InventoryScope.Retainer
                    && !string.IsNullOrEmpty(grp.SourceRetainerKey)
                    && simByRetainer.TryGetValue(grp.SourceRetainerKey, out var srcSim))
                {
                    srcSim.OutboundSlots = Math.Max(0, srcSim.OutboundSlots - grp.SlotQuantities.Count);
                    srcSim.ProjectedUsedSlots += grp.SlotQuantities.Count;
                }

                overflowByRule.TryGetValue(rule.RuleId, out var prevOver);
                overflowByRule[rule.RuleId] = prevOver + neededSlots;
                if (candidateKeys.Count > 0 && simByRetainer.TryGetValue(candidateKeys[0], out var primarySim))
                {
                    primarySim.OverflowSlotCount += neededSlots;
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
                    SourceRetainerKey = grp.SourceRetainerKey,
                    SourceName = grp.SourceName,
                    MatchedRuleId = rule.RuleId,
                    MatchedRuleName = rule.GetEffectiveTitle(),
                    TargetRetainerKey = null,
                    TargetRetainerName = $"{rule.GetEffectiveTitle()}（满仓）",
                    RuleCandidateRetainerKeys = candidateKeys,
                    Effect = OrganizationMoveEffect.TargetPoolFull,
                    EstimatedNewTargetSlots = neededSlots,
                });
            }
        }

        // 按目标雇员顺序、规则顺序与名称整理搬家预览列表
        moves.Sort((a, b) =>
        {
            var cmp = (a.CanExecute ? 0 : 1).CompareTo(b.CanExecute ? 0 : 1);
            if (cmp != 0)
            {
                return cmp;
            }

            var ta = !string.IsNullOrEmpty(a.TargetRetainerKey) && retainerByKey.TryGetValue(a.TargetRetainerKey, out var ra)
                ? ra.SortOrder
                : int.MaxValue;
            var tb = !string.IsNullOrEmpty(b.TargetRetainerKey) && retainerByKey.TryGetValue(b.TargetRetainerKey, out var rb)
                ? rb.SortOrder
                : int.MaxValue;
            cmp = ta.CompareTo(tb);
            if (cmp != 0)
            {
                return cmp;
            }

            return StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        var projections = simByRetainer.Values
            .OrderBy(static s => s.Retainer.SortOrder)
            .Select(static s => new RetainerCapacityProjection
            {
                RetainerKey = s.Retainer.RetainerKey,
                RetainerName = s.Retainer.Name,
                SortOrder = s.Retainer.SortOrder,
                IsAvailable = s.Retainer.IsAvailable,
                AssignedRuleId = s.AssignedRule?.RuleId,
                AssignedRuleName = s.AssignedRule?.GetEffectiveTitle(),
                CurrentUsedSlots = s.CurrentUsedSlots,
                MaxSlots = RetainerCapacityProjection.DefaultMaxSlots,
                OutboundSlots = s.OutboundSlots,
                InboundNewSlots = s.InboundNewSlots,
                InboundStackedGroups = s.InboundStackedGroups,
                ProjectedUsedSlots = s.ProjectedUsedSlots,
                OverflowSlotCount = s.OverflowSlotCount,
            })
            .ToList();

        return new OrganizationPlanResult(moves, projections, overflowByRule, alreadyInPlace, unmatchedCount);
    }

    public static string BuildEntryKey(InventoryScope scope, string? retainerKey, uint itemId, bool isHq)
    {
        return $"{(int)scope}:{retainerKey ?? "bag"}:{itemId}:{(isHq ? 1 : 0)}";
    }

    private static bool TryAssignToRulePool(
        IReadOnlyList<string> candidateKeys,
        Dictionary<string, RetainerSimState> simByRetainer,
        MutableSourceGroup grp,
        out string? chosenKey,
        out OrganizationMoveEffect effect,
        out int newSlotsUsed)
    {
        chosenKey = null;
        effect = OrganizationMoveEffect.TargetPoolFull;
        newSlotsUsed = 0;

        if (candidateKeys.Count == 0)
        {
            return false;
        }

        // 策略 1：优先找规则池中已存在同物品未满组、且能全部无痛叠加或装得下余量的雇员（最省格）
        foreach (var key in candidateKeys)
        {
            var sim = simByRetainer[key];
            if (!sim.HasPartialStack(grp.ItemId, grp.IsHq, grp.StackSize))
            {
                continue;
            }

            var needed = sim.CalculateNewSlotsNeeded(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize);
            if (sim.ProjectedUsedSlots + needed <= RetainerCapacityProjection.DefaultMaxSlots)
            {
                sim.CommitInbound(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize, out var actualNew);
                chosenKey = key;
                effect = actualNew == 0 ? OrganizationMoveEffect.StackIntoExisting : OrganizationMoveEffect.UseEmptySlot;
                newSlotsUsed = actualNew;
                return true;
            }
        }

        // 策略 2：优先找规则池中已有同物品（即使已满组）且仍有空位的雇员（让同材料尽量聚在一起）
        foreach (var key in candidateKeys)
        {
            var sim = simByRetainer[key];
            if (!sim.HasAnyStack(grp.ItemId, grp.IsHq))
            {
                continue;
            }

            var needed = sim.CalculateNewSlotsNeeded(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize);
            if (sim.ProjectedUsedSlots + needed <= RetainerCapacityProjection.DefaultMaxSlots)
            {
                sim.CommitInbound(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize, out var actualNew);
                chosenKey = key;
                effect = actualNew == 0 ? OrganizationMoveEffect.StackIntoExisting : OrganizationMoveEffect.UseEmptySlot;
                newSlotsUsed = actualNew;
                return true;
            }
        }

        // 策略 3：按规则内雇员顺序，放入第一个有足够空位的雇员（满 175 格后无缝顺延至下一个雇员）
        foreach (var key in candidateKeys)
        {
            var sim = simByRetainer[key];
            var needed = sim.CalculateNewSlotsNeeded(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize);
            if (sim.ProjectedUsedSlots + needed <= RetainerCapacityProjection.DefaultMaxSlots)
            {
                sim.CommitInbound(grp.ItemId, grp.IsHq, grp.TotalQuantity, grp.StackSize, out var actualNew);
                chosenKey = key;
                effect = actualNew == 0 ? OrganizationMoveEffect.StackIntoExisting : OrganizationMoveEffect.UseEmptySlot;
                newSlotsUsed = actualNew;
                return true;
            }
        }

        return false;
    }

    private sealed class MutableSourceGroup
    {
        public MutableSourceGroup(
            InventoryScope sourceScope,
            string? sourceRetainerKey,
            string sourceName,
            uint itemId,
            bool isHq,
            OrganizationItemFact fact)
        {
            this.SourceScope = sourceScope;
            this.SourceRetainerKey = sourceRetainerKey;
            this.SourceName = sourceName;
            this.ItemId = itemId;
            this.IsHq = isHq;
            this.Fact = fact;
            this.StackSize = Math.Max(1u, fact.StackSize);
        }

        public InventoryScope SourceScope { get; }

        public string? SourceRetainerKey { get; }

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

    private sealed class RetainerSimState
    {
        private readonly Dictionary<(uint ItemId, bool IsHq), List<int>> stayingStacks = [];

        public required RetainerScanInfo Retainer { get; init; }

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
