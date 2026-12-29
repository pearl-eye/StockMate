using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.SpecialWeapons;

namespace StockMate.Automation;

/// <summary>
/// 分仓整理待扫描的来源容器集合，可自由组合任意容器。
/// </summary>
[Flags]
public enum OrganizationSourceScopes
{
    None = 0,
    PlayerBag = 1 << 0,
    SaddleBag = 1 << 1,
    PremiumSaddleBag = 1 << 2,
    Retainer = 1 << 3,
    All = PlayerBag | SaddleBag | PremiumSaddleBag | Retainer,
}

public static class OrganizationSourceScopesHelper
{
    public static bool IncludesScope(OrganizationSourceScopes sources, InventoryScope scope) => scope switch
    {
        InventoryScope.PlayerBag => (sources & OrganizationSourceScopes.PlayerBag) != 0,
        InventoryScope.SaddleBag => (sources & OrganizationSourceScopes.SaddleBag) != 0,
        InventoryScope.PremiumSaddleBag => (sources & OrganizationSourceScopes.PremiumSaddleBag) != 0,
        InventoryScope.Retainer => (sources & OrganizationSourceScopes.Retainer) != 0,
        _ => false,
    };

    public static OrganizationSourceScopes FromPlanMode(OrganizationPlanMode mode, bool includeBagInCrossRetainer) => mode switch
    {
        OrganizationPlanMode.BagToRetainers => OrganizationSourceScopes.PlayerBag,
        OrganizationPlanMode.CrossRetainerReorganize => includeBagInCrossRetainer
            ? OrganizationSourceScopes.All
            : (OrganizationSourceScopes.SaddleBag | OrganizationSourceScopes.PremiumSaddleBag | OrganizationSourceScopes.Retainer),
        _ => OrganizationSourceScopes.None,
    };

    public static OrganizationPlanMode ToPlanMode(OrganizationSourceScopes sources) =>
        sources == OrganizationSourceScopes.PlayerBag
            ? OrganizationPlanMode.BagToRetainers
            : OrganizationPlanMode.CrossRetainerReorganize;

    public static string FormatLabel(OrganizationSourceScopes sources)
    {
        if (sources == OrganizationSourceScopes.None)
        {
            return "未选择来源";
        }

        var parts = new List<string>(4);
        if ((sources & OrganizationSourceScopes.PlayerBag) != 0)
        {
            parts.Add("玩家背包");
        }

        if ((sources & OrganizationSourceScopes.SaddleBag) != 0)
        {
            parts.Add("陆行鸟鞍囊");
        }

        if ((sources & OrganizationSourceScopes.PremiumSaddleBag) != 0)
        {
            parts.Add("高级陆行鸟鞍囊");
        }

        if ((sources & OrganizationSourceScopes.Retainer) != 0)
        {
            parts.Add("雇员仓库");
        }

        return string.Join("、", parts);
    }
}

public enum OrganizationPlanMode
{
    /// <summary>
    /// 仅扫描玩家背包中符合条件的物品，按分仓规则归位到目标仓库（未命中规则的物品留在背包）。
    /// </summary>
    BagToRetainers = 0,

    /// <summary>
    /// 扫描全部仓库（雇员及陆行鸟鞍囊，可选包含背包）中符合条件的物品，找出错位物品并规划跨仓整理。
    /// </summary>
    CrossRetainerReorganize = 1,
}

public enum OrganizationMoveEffect
{
    StackIntoExisting = 0,
    UseEmptySlot = 1,
    TargetPoolFull = 2,
    Blocked = 3,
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
    string WhitelistNote,
    double? DifficultyScore = null,
    uint ItemLevel = 0u,
    bool IsAlwaysCollectable = false,
    bool IsUnique = false,
    bool IsQuestOrUnmovable = false,
    ItemSpecialSubtype SpecialSubtype = ItemSpecialSubtype.None,
    IReadOnlyList<string>? WhitelistGroupIds = null,
    SpecialWeaponSeriesGroup? SpecialWeaponGroup = null,
    SpecialWeaponItemRole? SpecialWeaponRole = null,
    bool CanBeCollectable = false)
{
    public bool IsSpecialWeapon => this.SpecialWeaponGroup.HasValue;

    public ItemSpecialSubtype EffectiveSpecialSubtype =>
        this.SpecialSubtype != ItemSpecialSubtype.None
            ? this.SpecialSubtype
            : this.UiCategoryId switch
            {
                61u => this.IsMaterialInScope ? ItemSpecialSubtype.CraftingMiscellanyMaterial : ItemSpecialSubtype.RemainingMiscGeneral,
                63u => this.IsMaterialInScope ? ItemSpecialSubtype.CraftingOtherCosmic : ItemSpecialSubtype.RemainingOtherGeneral,
                _ => ItemSpecialSubtype.None,
            };

    public bool CanOrganizeInAllItems =>
        this.ItemId > 0u
        && this.ItemId <= 1_999_999u
        && !this.IsAlwaysCollectable
        && !this.IsQuestOrUnmovable
        && !RetainerOrganizationRule.IsNonMovableUiCategory(this.ItemId, this.UiCategoryId);
}

/// <summary>
/// 单条待搬运物品记录。跨目标分配的行共享来源、物品 ID 与品质组成的勾选键。
/// </summary>
public sealed class OrganizationMoveEntry
{
    public required string EntryKey { get; init; }
    public string SelectionKey { get => field ?? this.EntryKey; init; }
    /// <summary>同一轮可按窗口合并执行，下一轮依赖本轮迁出释放的空间。</summary>
    public int ExecutionOrder { get; init; }
    public required uint ItemId { get; init; }
    public required string DisplayName { get; init; }
    public required uint IconId { get; init; }
    public required bool IsHq { get; init; }

    public required int TotalQuantity { get; init; }
    public required int SourceSlotCount { get; init; }
    public IReadOnlyList<(int Page, int Slot, int Quantity)> SourceSlots { get; init; } = [];
    public required uint StackSize { get; init; }
    public bool IsUnique { get; init; }

    public required InventoryScope SourceScope { get; init; }
    public string? SourceRetainerKey { get; init; }
    public required string SourceName { get; init; }

    public required string MatchedRuleId { get; init; }
    public required string MatchedRuleName { get; init; }

    public InventoryScope TargetScope { get; init; } = InventoryScope.Retainer;
    public string? TargetRetainerKey { get; init; }
    public required string TargetRetainerName { get; init; }

    public required IReadOnlyList<string> RuleCandidateRetainerKeys { get; init; }

    public required OrganizationMoveEffect Effect { get; init; }

    public required int EstimatedNewTargetSlots { get; init; }

    public string BlockedReason { get; init; } = string.Empty;

    public bool CanExecute =>
        this.Effect is OrganizationMoveEffect.StackIntoExisting or OrganizationMoveEffect.UseEmptySlot
        && this.BlockedReason.Length == 0
        && !string.IsNullOrEmpty(this.TargetRetainerKey);
}

/// <summary>
/// 单个仓库节点（雇员或陆行鸟鞍囊）按当前分仓规则预演后的预期占位情况。
/// </summary>
public sealed class RetainerCapacityProjection
{
    public const int DefaultMaxSlots = OrganizationStorageKeys.RetainerMaxSlots;

    public required string RetainerKey { get; init; }
    public required string RetainerName { get; init; }
    public InventoryScope Scope { get; init; } = InventoryScope.Retainer;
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

    public bool IsSaddleBag => this.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag;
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

    internal IReadOnlyDictionary<uint, long> MatchedQuantities { get; init; } = new Dictionary<uint, long>();
}

/// <summary>
/// 两条启用分仓规则在白名单/保护组层面存在相同物品重叠时的提醒记录（排在前面的规则优先命中）。
/// </summary>
public sealed record WhitelistRuleConflict(
    string HigherRuleId,
    int HigherRuleIndex,
    string HigherRuleTitle,
    string LowerRuleId,
    int LowerRuleIndex,
    string LowerRuleTitle,
    IReadOnlyList<string> HigherGroupNames,
    IReadOnlyList<string> LowerGroupNames,
    IReadOnlyList<uint> OverlappingItemIds);

public static class WhitelistRuleConflictDetector
{
    public static List<WhitelistRuleConflict> FindConflicts(
        IReadOnlyList<RetainerOrganizationRule> rules,
        ManualOverrideStore whitelistStore,
        Func<RetainerOrganizationRule, string>? resolveRuleTitle = null,
        Func<RetainerOrganizationRule, IEnumerable<uint>>? resolveSpecialWeaponItemIds = null,
        Func<uint, OrganizationItemFact>? resolveFact = null)
    {
        var activeSets = new List<(int Index, RetainerOrganizationRule Rule, HashSet<uint> Items, List<string> GroupNames)>();

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!rule.Enabled)
            {
                continue;
            }

            var items = new HashSet<uint>();
            var groupNames = new List<string>();
            var hasWhitelistBundle = rule.MaterialCategories.Contains(MaterialCategoryGroup.WhitelistBundle);

            if (hasWhitelistBundle)
            {
                if (rule.WhitelistMode == WhitelistMatchMode.All)
                {
                    foreach (var grp in whitelistStore.Groups)
                    {
                        items.UnionWith(whitelistStore.GetGroupItemIds(grp.GroupId));
                    }

                    if (resolveSpecialWeaponItemIds is not null)
                    {
                        items.UnionWith(resolveSpecialWeaponItemIds(rule));
                    }

                    groupNames.Add("全部白名单与特殊武器");
                }
                else if (rule.WhitelistMode == WhitelistMatchMode.Selected)
                {
                    if (rule.IncludeSpecialWeapons)
                    {
                        if (resolveSpecialWeaponItemIds is not null)
                        {
                            items.UnionWith(resolveSpecialWeaponItemIds(rule));
                        }

                        groupNames.Add(BuiltInWhitelistGroups.SpecialWeaponsGroupName);
                    }

                    foreach (var gid in rule.WhitelistGroupIds.Distinct(StringComparer.Ordinal))
                    {
                        items.UnionWith(whitelistStore.GetGroupItemIds(gid));
                        groupNames.Add(whitelistStore.GetGroupName(gid));
                    }
                }
            }
            else if (rule.RequireWhitelisted)
            {
                foreach (var grp in whitelistStore.Groups)
                {
                    items.UnionWith(whitelistStore.GetGroupItemIds(grp.GroupId));
                }

                groupNames.Add("白名单");
            }

            if (items.Count > 0)
            {
                activeSets.Add((i, rule, items, groupNames));
            }
        }

        var conflicts = new List<WhitelistRuleConflict>();
        var facts = new Dictionary<uint, OrganizationItemFact>();
        for (var a = 0; a < activeSets.Count; a++)
        {
            for (var b = a + 1; b < activeSets.Count; b++)
            {
                var higher = activeSets[a];
                var lower = activeSets[b];
                var overlap = new List<uint>();
                foreach (var itemId in higher.Items)
                {
                    if (!lower.Items.Contains(itemId))
                    {
                        continue;
                    }

                    if (resolveFact is not null)
                    {
                        if (!facts.TryGetValue(itemId, out var fact))
                        {
                            facts[itemId] = fact = resolveFact(itemId);
                        }

                        if (!RetainerOrganizationPlanner.MatchesRule(higher.Rule, fact)
                            || !RetainerOrganizationPlanner.MatchesRule(lower.Rule, fact))
                        {
                            continue;
                        }
                    }

                    overlap.Add(itemId);
                }

                if (overlap.Count == 0)
                {
                    continue;
                }

                overlap.Sort();
                var higherTitle = resolveRuleTitle?.Invoke(higher.Rule) ?? higher.Rule.GetEffectiveTitle(resolveWhitelistGroupName: whitelistStore.GetGroupName);
                var lowerTitle = resolveRuleTitle?.Invoke(lower.Rule) ?? lower.Rule.GetEffectiveTitle(resolveWhitelistGroupName: whitelistStore.GetGroupName);
                conflicts.Add(new WhitelistRuleConflict(
                    higher.Rule.RuleId,
                    higher.Index,
                    higherTitle,
                    lower.Rule.RuleId,
                    lower.Index,
                    lowerTitle,
                    higher.GroupNames,
                    lower.GroupNames,
                    overlap));
            }
        }

        return conflicts;
    }
}
