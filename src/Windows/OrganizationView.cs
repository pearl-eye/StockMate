using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Presentation;
using StockMate.Rules;

namespace StockMate.Windows;

/// <summary>
/// 【分仓整理】页面：
/// 子页 1：分仓规则与仓库分配（支持拖入雇员仓库与陆行鸟鞍囊并实时预览容量）；
/// 子页 2：按勾选来源生成整理预览并执行搬运；
/// 子页 3：雇员整仓对换预览与执行。
/// </summary>
internal sealed partial class OrganizationView
{
    private const string SwapConfirmPopupId = "确认对换两名雇员的仓库物品？###StockMateRetainerSwapConfirmModal";
    private const string RuleItemPickerPopupId = "为分仓规则选择物品###StockMateOrgRuleItemPickerModal";

    private static readonly UsageExpansionBand[] ExpansionButtons =
    [
        UsageExpansionBand.Dt7x,
        UsageExpansionBand.Ew6x,
        UsageExpansionBand.Shb5x,
        UsageExpansionBand.Sb4x,
        UsageExpansionBand.Hw3x,
        UsageExpansionBand.Arr2x,
    ];

    private static readonly AcquisitionSourceType[] SourceButtons =
    [
        AcquisitionSourceType.NpcGilPurchase,
        AcquisitionSourceType.AnyTimeGathering,
        AcquisitionSourceType.TimedGathering,
        AcquisitionSourceType.SpecialCurrencyExchange,
        AcquisitionSourceType.MonsterDrop,
        AcquisitionSourceType.SubmarineAirship,
        AcquisitionSourceType.RetainerVenture,
        AcquisitionSourceType.DungeonDrop,
        AcquisitionSourceType.DesynthOrReduction,
        AcquisitionSourceType.Gardening,
    ];

    private readonly Plugin plugin;
    private readonly AutoBellButton autoBell = new();
    private int requestedSubTab = -1;
    private WhitelistItemSearchModal? ruleItemPickerModal;
    private string? itemPickerCharKey;
    private string? itemPickerRuleId;
    private bool openItemPickerPopup;
    private readonly Dictionary<string, (string MinText, string MaxText, int? SyncedMin, int? SyncedMax)> itemLevelDrafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string MinText, string MaxText, double? SyncedMin, double? SyncedMax)> difficultyDrafts = new(StringComparer.Ordinal);

    private OrganizationSourceScopes activeSourceScopes = OrganizationSourceScopes.PlayerBag;
    private OrganizationPlanMode dashboardPreviewMode = OrganizationPlanMode.CrossRetainerReorganize;

    private string moveSearchText = string.Empty;
    private string moveRuleFilterId = string.Empty;
    private string moveTargetFilterKey = string.Empty;
    private string? lastExecError;

    private string? swapCharKey;
    private string selectedSwapKeyA = string.Empty;
    private string selectedSwapKeyB = string.Empty;
    private bool swapCommentsOption = true;
    private bool swapRulesOption = true;
    private bool swapAutoSortOption = true;
    private bool orgAutoSortOption = true;
    private bool swapConfirmPopupOpen;
    private string? lastSwapError;
    private RetainerSwapPlanPreview? cachedSwapPreview;
    private (string KeyA, string KeyB, bool SwapComments, long SnapshotRevision) cachedSwapInputs;
    private long lastSwapPreviewAt;

    // 取消勾选集（默认所有可执行搬家项均为勾选状态，取消某项时实时重算预期占位）
    private readonly HashSet<string> excludedEntryKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> collapsedRuleIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> collapsedBundleKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> expandedSubBoxKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> expandedNarrowRuleIds = new(StringComparer.Ordinal);
    private IReadOnlyList<WhitelistRuleConflict> cachedWhitelistConflicts = [];

    // 按各版本修订号缓存规划结果，避免每帧重复计算
    private string? cachedCharKey;
    private long cachedSnapshotRev = -1;
    private long cachedPolicyRev = -1;
    private long cachedOverrideRev = -1;
    private long cachedOrgRev = -1;
    private long cachedKnowledgeRev = -1;
    private int cachedStorageSignature;
    private OrganizationSourceScopes cachedEffectiveSources;
    private OrganizationPlanResult cachedFullPlan = OrganizationPlanResult.Empty;
    private long cachedPlanVersion;
    private long selectionRevision;
    private (long Plan, long Selection)? cachedSelection;
    private List<OrganizationMoveEntry> cachedSelectedMoves = [];
    private List<(RetainerCapacityProjection Projection, string Label)> cachedCapacity = [];
    private string cachedStartLabel = string.Empty;
    private string cachedSaddleBagHint = string.Empty;
    private string cachedPlanSummary = string.Empty;
    private string cachedExecTabLabel = "预览与整理###OrgExecTab";
    private readonly Dictionary<uint, OrganizationItemFact> cachedFacts = [];
    private int cachedAssignedCount;
    private bool hasAssignedRules;
    private (long Plan, string Search, string Rule, string Target)? cachedFilter;
    private IReadOnlyList<OrganizationMoveEntry> cachedVisibleMoves = [];

    private OrganizationPlanMode cachedDashMode;
    private OrganizationPlanResult cachedDashPlan = OrganizationPlanResult.Empty;

    public OrganizationView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void SelectBagReturnTab()
    {
        this.activeSourceScopes = OrganizationSourceScopes.PlayerBag;
        this.ResetSelection();
        this.requestedSubTab = 1;
    }

    private static OrganizationSourceScopes GetAvailableSourceMask(IReadOnlyList<OrganizationStorageTarget> storageTargets)
    {
        var mask = OrganizationSourceScopes.PlayerBag;
        foreach (var target in storageTargets)
        {
            if (!target.IsAvailable)
            {
                continue;
            }

            mask |= target.Scope switch
            {
                InventoryScope.SaddleBag => OrganizationSourceScopes.SaddleBag,
                InventoryScope.PremiumSaddleBag => OrganizationSourceScopes.PremiumSaddleBag,
                InventoryScope.Retainer => OrganizationSourceScopes.Retainer,
                _ => OrganizationSourceScopes.None,
            };
        }

        return mask;
    }

    private OrganizationSourceScopes GetEffectiveSourceScopes(IReadOnlyList<OrganizationStorageTarget> storageTargets) =>
        this.activeSourceScopes & GetAvailableSourceMask(storageTargets);

    public void Draw()
    {
        var snapshot = this.plugin.Inventory.CurrentSnapshot;
        var retainers = this.plugin.Inventory.GetRetainers();
        var storageTargets = this.plugin.Inventory.GetOrganizationStorageTargets(retainers);

        UiFormat.DrawColoredText(UiFormat.ColorGold, "分仓整理");
        if (snapshot is null)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "正在等待角色登录并读取库存……");
            return;
        }

        var charKey = snapshot.CharacterKey;
        var rules = this.plugin.OrganizationRules.GetRules(charKey);
        var knowledgeReady = this.plugin.Knowledge.IsReady;
        if (knowledgeReady && storageTargets.Count > 0)
        {
            this.EnsurePlansFresh(charKey, snapshot, storageTargets, rules);
        }

        var assignedStorageCount = storageTargets.Count == 0 ? 0 : this.cachedAssignedCount;

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            knowledgeReady
                ? $"规则 {rules.Count} 条  |  已分配仓库 {assignedStorageCount} / {storageTargets.Count}"
                : $"规则 {rules.Count} 条");
        ImGui.Spacing();

        if (storageTargets.Count == 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped("请使用传唤铃打开雇员列表，或在「功能」页点击「一键扫描全部雇员」。");
            this.autoBell.Draw(this.plugin);
            return;
        }

        if (retainers.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "要分配雇员仓库，请使用传唤铃打开雇员列表。");
            this.autoBell.Draw(this.plugin);
        }

        if (!knowledgeReady)
        {
            UiFormat.DrawKnowledgeStatus(this.plugin.Knowledge);
        }

        if (!ImGui.BeginTabBar("StockMateOrgSubTabs"u8, ImGuiTabBarFlags.None))
        {
            return;
        }

        if (ImGui.BeginTabItem("分仓规则与仓库分配###OrgRulesTab"u8))
        {
            ImGui.Spacing();
            this.DrawRulesAndAssignmentTab(charKey, storageTargets, rules);
            ImGui.EndTabItem();
        }

        var flags = this.requestedSubTab == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        this.requestedSubTab = -1;
        if (ImGui.BeginTabItem(this.cachedExecTabLabel, flags))
        {
            ImGui.Spacing();
            if (knowledgeReady)
            {
                this.DrawExecutionTab(charKey, snapshot, storageTargets, rules);
            }
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("雇员整仓对换###OrgSwapTab"u8))
        {
            ImGui.Spacing();
            this.DrawRetainerSwapTab(charKey, retainers);
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void ResetSelection()
    {
        if (this.excludedEntryKeys.Count > 0)
        {
            this.excludedEntryKeys.Clear();
            this.selectionRevision++;
        }
    }

    private void SetSelected(string entryKey, bool selected)
    {
        if (selected ? this.excludedEntryKeys.Remove(entryKey) : this.excludedEntryKeys.Add(entryKey))
        {
            this.selectionRevision++;
        }
    }

    private void EnsureSelectionFresh(
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var key = (this.cachedPlanVersion, this.selectionRevision);
        if (this.cachedSelection == key)
        {
            return;
        }

        var effectiveSources = this.GetEffectiveSourceScopes(storageTargets);
        var plan = this.cachedFullPlan;
        if (this.excludedEntryKeys.Count > 0)
        {
            var selectedKeys = plan.Moves
                .Where(m => m.CanExecute && !this.excludedEntryKeys.Contains(m.EntryKey))
                .Select(static m => m.EntryKey)
                .ToHashSet(StringComparer.Ordinal);
            plan = RetainerOrganizationPlanner.BuildPlan(
                effectiveSources, rules, snapshot, storageTargets, this.ResolveItemFact, selectedKeys, this.FormatRuleTitle);
        }

        this.cachedSelectedMoves = plan.Moves.Where(static m => m.CanExecute).ToList();
        this.cachedCapacity = plan.RetainerProjections
            .Where(static p => !string.IsNullOrEmpty(p.AssignedRuleId) || p.OutboundSlots > 0 || p.InboundNewSlots > 0)
            .Select(static p => (Projection: p, Label: p.OverflowSlotCount > 0
                ? $"{p.RetainerName} {p.CurrentUsedSlots}→{p.ProjectedUsedSlots}/{p.MaxSlots}（缺少 {p.OverflowSlotCount} 格）"
                : $"{p.RetainerName} {p.CurrentUsedSlots}→{p.ProjectedUsedSlots}/{p.MaxSlots}"))
            .ToList();
        var manualCount = this.cachedSelectedMoves.Count(RetainerOrganizationService.InvolvesSaddleBag);
        this.cachedStartLabel = $"开始整理（自动搬运 {this.cachedSelectedMoves.Count - manualCount} 项）##orgStartBtn";
        this.cachedSaddleBagHint = manualCount > 0
            ? $"已选物品中有 {manualCount} 项需手动移入或移出陆行鸟鞍囊。"
            : string.Empty;
        this.cachedSelection = key;
    }

    private List<OrganizationMoveEntry> FilterMoves(IReadOnlyList<OrganizationMoveEntry> source)
    {
        IEnumerable<OrganizationMoveEntry> query = source;
        var term = this.moveSearchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(m =>
                m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || m.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal));
        }

        if (!string.IsNullOrEmpty(this.moveRuleFilterId))
        {
            query = query.Where(m => string.Equals(m.MatchedRuleId, this.moveRuleFilterId, StringComparison.Ordinal));
        }

        if (!string.IsNullOrEmpty(this.moveTargetFilterKey))
        {
            query = query.Where(m => string.Equals(m.TargetRetainerKey, this.moveTargetFilterKey, StringComparison.Ordinal));
        }

        return query.ToList();
    }

    private static int ComputeStorageSignature(IReadOnlyList<OrganizationStorageTarget> storageTargets)
    {
        var hash = new HashCode();
        hash.Add(storageTargets.Count);
        foreach (var target in storageTargets)
        {
            hash.Add(target.StorageKey, StringComparer.Ordinal);
            hash.Add(target.Scope);
            hash.Add(target.Name, StringComparer.Ordinal);
            hash.Add(target.SortOrder);
            hash.Add(target.IsAvailable);
            hash.Add(target.MaxSlots);
            hash.Add(target.CachedItemCount);
        }

        return hash.ToHashCode();
    }

    private void EnsurePlansFresh(
        string charKey,
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var snapRev = this.plugin.Inventory.SnapshotRevision;
        var policyRev = this.plugin.Policy.Revision;
        var overrideRev = this.plugin.ManualOverrides.Revision;
        var orgRev = this.plugin.OrganizationRules.Revision;
        var knowledgeRev = this.plugin.Knowledge.IndexRevision;
        var storageSig = ComputeStorageSignature(storageTargets);

        var baseChanged = !string.Equals(this.cachedCharKey, charKey, StringComparison.Ordinal)
            || this.cachedSnapshotRev != snapRev
            || this.cachedPolicyRev != policyRev
            || this.cachedOverrideRev != overrideRev
            || this.cachedOrgRev != orgRev
            || this.cachedKnowledgeRev != knowledgeRev
            || this.cachedStorageSignature != storageSig;

        var effectiveSources = this.GetEffectiveSourceScopes(storageTargets);
        if (baseChanged || this.cachedEffectiveSources != effectiveSources)
        {
            if (baseChanged)
            {
                // 整理计划、容量预览和白名单冲突检查共用本次解析的物品信息。
                this.cachedFacts.Clear();
            }

            this.cachedFullPlan = RetainerOrganizationPlanner.BuildPlan(
                effectiveSources,
                rules,
                snapshot,
                storageTargets,
                this.ResolveItemFact,
                resolveRuleTitle: this.FormatRuleTitle);
            this.cachedEffectiveSources = effectiveSources;

            if (baseChanged)
            {
                this.cachedPlanVersion++;
                var storageKeys = storageTargets.Select(static t => t.StorageKey).ToHashSet(StringComparer.Ordinal);
                var availableKeys = storageTargets
                    .Where(static t => t.IsAvailable)
                    .Select(static t => t.StorageKey)
                    .ToHashSet(StringComparer.Ordinal);
                this.cachedAssignedCount = rules.SelectMany(static r => r.AssignedRetainerKeys)
                    .Intersect(storageKeys, StringComparer.Ordinal)
                    .Count();
                this.hasAssignedRules = rules.Any(r => r.Enabled && r.AssignedRetainerKeys.Any(availableKeys.Contains));
                this.cachedWhitelistConflicts = WhitelistRuleConflictDetector.FindConflicts(
                    rules,
                    this.plugin.ManualOverrides,
                    this.FormatRuleTitle,
                    this.ResolveRuleSpecialWeaponItemIds,
                    this.ResolveItemFact);
            }

            // 勾选来源变动也会重建计划，即使数据版本未变。
            this.cachedSelection = null;
            this.cachedFilter = null;
            var count = this.cachedFullPlan.TotalActionableMoves;
            this.cachedExecTabLabel = count > 0
                ? $"预览与整理（{count} 项）###OrgExecTab"
                : "预览与整理###OrgExecTab";
            this.cachedPlanSummary = $"已归位 {this.cachedFullPlan.AlreadyInPlaceCount} 项 | 无匹配规则 {this.cachedFullPlan.UnmatchedMaterialCount} 项";

            if (this.excludedEntryKeys.Count > 0)
            {
                var validKeys = this.cachedFullPlan.Moves.Select(static m => m.EntryKey).ToHashSet(StringComparer.Ordinal);
                if (this.excludedEntryKeys.RemoveWhere(k => !validKeys.Contains(k)) > 0)
                {
                    this.selectionRevision++;
                }
            }
        }

        if (baseChanged || this.cachedDashMode != this.dashboardPreviewMode)
        {
            var dashboardSources = OrganizationSourceScopesHelper.FromPlanMode(this.dashboardPreviewMode, includeBagInCrossRetainer: true);
            this.cachedDashPlan = dashboardSources == effectiveSources
                ? this.cachedFullPlan
                : RetainerOrganizationPlanner.BuildPlan(
                    dashboardSources, rules, snapshot, storageTargets, this.ResolveItemFact, resolveRuleTitle: this.FormatRuleTitle);
            this.cachedDashMode = this.dashboardPreviewMode;
        }

        this.cachedCharKey = charKey;
        this.cachedSnapshotRev = snapRev;
        this.cachedPolicyRev = policyRev;
        this.cachedOverrideRev = overrideRev;
        this.cachedOrgRev = orgRev;
        this.cachedKnowledgeRev = knowledgeRev;
        this.cachedStorageSignature = storageSig;
    }

    private OrganizationItemFact ResolveItemFact(uint itemId)
    {
        if (this.cachedFacts.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var meta = this.plugin.Inventory.GetItemMetadata(itemId);
        var profile = this.plugin.Knowledge.GetProfile(itemId);
        var autoEval = this.plugin.Knowledge.EvaluateItem(itemId, this.plugin.Policy);
        var manual = this.plugin.ManualOverrides.Get(itemId);
        var verdict = ManualOverrideEvaluator.ApplyVerdict(autoEval.Verdict, manual?.VerdictOverride ?? ManualVerdictOverride.None);

        IReadOnlyList<AcquisitionSourceType> effectiveSources;
        if (autoEval.ResolvedViaSubRecipe)
        {
            var combined = new HashSet<AcquisitionSourceType>(profile.DistinctSources);
            foreach (var s in autoEval.Verdict.LowShortcutHits)
            {
                combined.Add(s);
            }

            foreach (var s in autoEval.Verdict.HighWeightedHits)
            {
                combined.Add(s);
            }

            effectiveSources = combined.ToArray();
        }
        else
        {
            effectiveSources = profile.DistinctSources;
        }

        var displayName = UiFormat.ResolveItemDisplayName(itemId, meta.Name);
        var uiCategoryId = this.plugin.Knowledge.GetItemUiCategoryId(itemId);
        var specialSubtype = this.plugin.Knowledge.GetItemSpecialSubtype(itemId, profile.IsMaterialInScope);

        var fact = new OrganizationItemFact(
            itemId,
            displayName,
            meta.IconId,
            Math.Max(1u, meta.StackSize),
            uiCategoryId,
            profile.IsMaterialInScope,
            profile.Usage,
            effectiveSources,
            verdict.Verdict,
            manual?.IsProtected == true,
            manual?.Note ?? string.Empty,
            verdict.DifficultyScore,
            ItemLevel: meta.ItemLevel,
            IsAlwaysCollectable: meta.IsAlwaysCollectable,
            IsUnique: meta.IsUnique,
            IsQuestOrUnmovable: itemId > 1_999_999u,
            SpecialSubtype: specialSubtype,
            WhitelistGroupIds: manual?.IsProtected == true ? manual.GroupIds : null,
            SpecialWeaponGroup: profile.SpecialWeapon?.Group,
            SpecialWeaponRole: profile.SpecialWeapon?.Role,
            CanBeCollectable: meta.CanBeCollectable);
        this.cachedFacts[itemId] = fact;
        return fact;
    }

    private IEnumerable<uint> ResolveRuleSpecialWeaponItemIds(RetainerOrganizationRule rule)
    {
        var byItemId = this.plugin.SpecialWeapons.Catalog.Data.ByItemId;
        if (byItemId.Count == 0)
        {
            return [];
        }

        if (rule.WhitelistMode == WhitelistMatchMode.All)
        {
            return byItemId.Keys;
        }

        return byItemId
            .Where(kv => rule.MatchesSpecialWeapon(kv.Value.Group, kv.Value.Role))
            .Select(static kv => kv.Key);
    }

    private string ResolveRuleItemDisplayName(uint itemId) =>
        UiFormat.ResolveItemDisplayName(itemId, this.plugin.Inventory.GetItemMetadata(itemId).Name);

    private string FormatRuleSummary(RetainerOrganizationRule rule) =>
        rule.FormatConditionSummary(
            this.plugin.Knowledge.GetUiCategoryName,
            this.ResolveRuleItemDisplayName,
            this.plugin.ManualOverrides.GetGroupName);

    private string FormatRuleTitle(RetainerOrganizationRule rule) =>
        rule.GetEffectiveTitle(
            this.plugin.Knowledge.GetUiCategoryName,
            this.ResolveRuleItemDisplayName,
            this.plugin.ManualOverrides.GetGroupName);

    private void OpenRuleItemPicker(string charKey, string ruleId)
    {
        this.itemPickerCharKey = charKey;
        this.itemPickerRuleId = ruleId;
        this.ruleItemPickerModal ??= new WhitelistItemSearchModal(
            this.plugin,
            new CatalogItemPickerMode(
                IntroText: "可搜索尚未持有的物品。勾选多种物品后，点击「加入规则」。",
                StatusColumnHeader: "状态",
                SelectedStatusLabel: "已加入",
                SingleAddLabel: "加入规则",
                SingleRemoveLabel: "移出规则",
                BatchAddVerb: "加入规则",
                IsAlreadySelected: this.IsItemPinnedInPickerTarget,
                AddItems: this.AddItemsToPickerTarget,
                RemoveItem: this.RemoveItemFromPickerTarget,
                ExcludeNonMovable: true));
        this.ruleItemPickerModal.ResetSelection();
        this.openItemPickerPopup = true;
    }

    private RetainerOrganizationRule? ResolveActivePickerRule()
    {
        if (string.IsNullOrEmpty(this.itemPickerCharKey) || string.IsNullOrEmpty(this.itemPickerRuleId))
        {
            return null;
        }

        return this.plugin.OrganizationRules
            .GetRules(this.itemPickerCharKey)
            .FirstOrDefault(r => string.Equals(r.RuleId, this.itemPickerRuleId, StringComparison.Ordinal));
    }

    private bool IsItemPinnedInPickerTarget(uint itemId)
    {
        var rule = this.ResolveActivePickerRule();
        return rule is not null && rule.TargetItemIds.Contains(itemId);
    }

    private int AddItemsToPickerTarget(IReadOnlyList<uint> itemIds)
    {
        var rule = this.ResolveActivePickerRule();
        if (rule is null)
        {
            return 0;
        }

        var added = 0;
        for (var i = 0; i < itemIds.Count; i++)
        {
            var id = itemIds[i];
            var uiCat = this.plugin.Knowledge.GetItemUiCategoryId(id);
            if (RetainerOrganizationRule.IsNonMovableUiCategory(id, uiCat)
                || this.plugin.Inventory.GetItemMetadata(id).IsAlwaysCollectable)
            {
                continue;
            }

            if (!rule.TargetItemIds.Contains(id))
            {
                rule.TargetItemIds.Add(id);
                added++;
            }
        }

        if (added > 0)
        {
            this.plugin.OrganizationRules.TouchRevision();
            this.plugin.SaveConfiguration();
        }

        return added;
    }

    private bool RemoveItemFromPickerTarget(uint itemId)
    {
        var rule = this.ResolveActivePickerRule();
        if (rule is null || !rule.TargetItemIds.Remove(itemId))
        {
            return false;
        }

        this.plugin.OrganizationRules.TouchRevision();
        this.plugin.SaveConfiguration();
        return true;
    }

    private void DrawRuleItemPickerModal()
    {
        if (this.openItemPickerPopup)
        {
            ImGui.OpenPopup(RuleItemPickerPopupId);
            this.openItemPickerPopup = false;
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(UiTheme.Scaled(860f), UiTheme.Scaled(580f)), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal(RuleItemPickerPopupId, ref open, ImGuiWindowFlags.None))
        {
            return;
        }

        var rule = this.ResolveActivePickerRule();
        if (rule is null || this.ruleItemPickerModal is null)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "这条分仓规则已删除，请关闭窗口。");
            if (ImGui.Button("关闭##orgPickerCloseMissing"u8))
            {
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, $"当前规则：{this.FormatRuleTitle(rule)}");
        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"已指定 {rule.TargetItemIds.Count} 种物品");
        ImGui.Separator();

        var bodyHeight = MathF.Max(UiTheme.Scaled(260f), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(34f));
        if (ImGui.BeginChild("StockMateOrgPickerBody"u8, new Vector2(0f, bodyHeight), false, ImGuiWindowFlags.None))
        {
            this.ruleItemPickerModal.DrawEmbedded();
        }

        ImGui.EndChild();
        ImGui.Separator();

        if (ImGui.Button("完成##orgPickerDone"u8, new Vector2(UiTheme.Scaled(120f), 0f)))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }
}
