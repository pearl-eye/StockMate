using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

/// <summary>
/// 独立一级页面【分仓整理】：
/// 子页 1：积木式可组合分仓规则 + 雇员卡片拖入规则槽（支持多雇员共享容量）+ 雇员预期占位实时预演；
/// 子页 2：背包材料一键归位（高频日常）与跨雇员自动重整（定期整理）搬家预览与执行；
/// 子页 3：雇员整仓对换预览与执行。
/// </summary>
internal sealed partial class OrganizationView
{
    private const string SwapConfirmPopupId = "确认对换两名雇员的仓库物品？###StockMateRetainerSwapConfirmModal";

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

    private static readonly MaterialCategoryGroup[] CategoryButtons =
    [
        MaterialCategoryGroup.MetalStone,
        MaterialCategoryGroup.Lumber,
        MaterialCategoryGroup.ClothLeather,
        MaterialCategoryGroup.BoneAlchemy,
        MaterialCategoryGroup.IngredientSeafood,
        MaterialCategoryGroup.PartsOther,
    ];

    private readonly Plugin plugin;
    private readonly AutoBellButton autoBell = new();
    private int requestedSubTab = -1;

    private OrganizationPlanMode activeMode = OrganizationPlanMode.BagToRetainers;
    private bool includeBagInCrossRetainer = true;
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

    // 按各版本修订号缓存规划结果，避免每帧重复计算
    private string? cachedCharKey;
    private long cachedSnapshotRev = -1;
    private long cachedPolicyRev = -1;
    private long cachedOverrideRev = -1;
    private long cachedOrgRev = -1;
    private long cachedKnowledgeRev = -1;
    private OrganizationPlanMode cachedPlanMode;
    private bool cachedIncludeBag;
    private OrganizationPlanResult cachedFullPlan = OrganizationPlanResult.Empty;
    private long cachedPlanVersion;
    private long selectionRevision;
    private (long Plan, long Selection)? cachedSelection;
    private List<OrganizationMoveEntry> cachedSelectedMoves = [];
    private List<(RetainerCapacityProjection Projection, string Label)> cachedCapacity = [];
    private string cachedStartLabel = string.Empty;
    private string cachedPlanSummary = string.Empty;
    private string cachedExecTabLabel = string.Empty;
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
        this.activeMode = OrganizationPlanMode.BagToRetainers;
        this.ResetSelection();
        this.requestedSubTab = 1;
    }

    public void Draw()
    {
        var snapshot = this.plugin.Inventory.CurrentSnapshot;
        var retainers = this.plugin.Inventory.GetRetainers();

        UiFormat.DrawColoredText(UiFormat.ColorGold, "雇员分仓整理");
        if (snapshot is null)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "正在等待角色登录并读取库存……");
            return;
        }

        var charKey = snapshot.CharacterKey;
        var rules = this.plugin.OrganizationRules.GetRules(charKey);
        if (retainers.Count > 0)
        {
            this.EnsurePlansFresh(charKey, snapshot, retainers, rules);
        }

        var assignedRetainerCount = retainers.Count == 0 ? 0 : this.cachedAssignedCount;

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"当前角色有 {rules.Count} 条分仓规则  |  已分配雇员 {assignedRetainerCount} / {retainers.Count}");
        ImGui.Spacing();

        if (retainers.Count == 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped("请使用传唤铃打开雇员列表，或在「功能中心」点击「一键扫描全部雇员」。");
            this.autoBell.Draw(this.plugin);
            return;
        }

        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "正在读取材料用途，完成后会自动更新分仓结果。");
        }

        if (!ImGui.BeginTabBar("StockMateOrgSubTabs"u8, ImGuiTabBarFlags.None))
        {
            return;
        }

        if (ImGui.BeginTabItem("分仓规则与雇员分配###OrgRulesTab"u8))
        {
            ImGui.Spacing();
            this.DrawRulesAndAssignmentTab(charKey, retainers, rules);
            ImGui.EndTabItem();
        }

        var flags = this.requestedSubTab == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        this.requestedSubTab = -1;
        if (ImGui.BeginTabItem(this.cachedExecTabLabel, flags))
        {
            ImGui.Spacing();
            this.DrawExecutionTab(charKey, snapshot, retainers, rules);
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
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var key = (this.cachedPlanVersion, this.selectionRevision);
        if (this.cachedSelection == key)
        {
            return;
        }

        var plan = this.cachedFullPlan;
        if (this.excludedEntryKeys.Count > 0)
        {
            var selectedKeys = plan.Moves
                .Where(m => m.CanExecute && !this.excludedEntryKeys.Contains(m.EntryKey))
                .Select(static m => m.EntryKey)
                .ToHashSet(StringComparer.Ordinal);
            plan = RetainerOrganizationPlanner.BuildPlan(
                this.activeMode, rules, snapshot, retainers, this.ResolveItemFact,
                this.includeBagInCrossRetainer, selectedKeys);
        }

        this.cachedSelectedMoves = plan.Moves.Where(static m => m.CanExecute).ToList();
        this.cachedCapacity = plan.RetainerProjections
            .Where(static p => !string.IsNullOrEmpty(p.AssignedRuleId) || p.OutboundSlots > 0 || p.InboundNewSlots > 0)
            .Select(static p => (Projection: p, Label: p.OverflowSlotCount > 0
                ? $"{p.RetainerName} {p.CurrentUsedSlots}→{p.ProjectedUsedSlots}/175（缺少 {p.OverflowSlotCount} 格）"
                : $"{p.RetainerName} {p.CurrentUsedSlots}→{p.ProjectedUsedSlots}/175"))
            .ToList();
        var action = this.activeMode == OrganizationPlanMode.BagToRetainers ? "将背包材料存入仓库" : "整理雇员仓库";
        this.cachedStartLabel = $"{action}（已选 {this.cachedSelectedMoves.Count} 项）##orgStartBtn";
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

    private void EnsurePlansFresh(
        string charKey,
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var snapRev = this.plugin.Inventory.SnapshotRevision;
        var policyRev = this.plugin.Policy.Revision;
        var overrideRev = this.plugin.ManualOverrides.Revision;
        var orgRev = this.plugin.OrganizationRules.Revision;
        var knowledgeRev = this.plugin.Knowledge.IndexRevision;

        var baseChanged = !string.Equals(this.cachedCharKey, charKey, StringComparison.Ordinal)
            || this.cachedSnapshotRev != snapRev
            || this.cachedPolicyRev != policyRev
            || this.cachedOverrideRev != overrideRev
            || this.cachedOrgRev != orgRev
            || this.cachedKnowledgeRev != knowledgeRev;

        if (baseChanged || this.cachedPlanMode != this.activeMode || this.cachedIncludeBag != this.includeBagInCrossRetainer)
        {
            this.cachedFullPlan = RetainerOrganizationPlanner.BuildPlan(
                this.activeMode,
                rules,
                snapshot,
                retainers,
                this.ResolveItemFact,
                this.includeBagInCrossRetainer);
            this.cachedPlanMode = this.activeMode;
            this.cachedIncludeBag = this.includeBagInCrossRetainer;

            if (baseChanged)
            {
                this.cachedPlanVersion++;
                this.cachedAssignedCount = rules.SelectMany(static r => r.AssignedRetainerKeys)
                    .Intersect(retainers.Select(static r => r.RetainerKey), StringComparer.Ordinal)
                    .Count();
                this.hasAssignedRules = rules.Any(static r => r.Enabled && r.AssignedRetainerKeys.Count > 0);
            }

            // 模式或背包选项也会重建计划，即使数据版本未变。
            this.cachedSelection = null;
            this.cachedFilter = null;
            var count = this.cachedFullPlan.TotalActionableMoves;
            this.cachedExecTabLabel = count > 0
                ? $"存入材料与整理仓库 ({count} 项待搬运)###OrgExecTab"
                : "存入材料与整理仓库###OrgExecTab";
            this.cachedPlanSummary = $"位置正确 {this.cachedFullPlan.AlreadyInPlaceCount} 项 | 未匹配规则 {this.cachedFullPlan.UnmatchedMaterialCount} 项";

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
            this.cachedDashPlan = RetainerOrganizationPlanner.BuildPlan(
                this.dashboardPreviewMode,
                rules,
                snapshot,
                retainers,
                this.ResolveItemFact,
                includeBagInCrossRetainer: true);
            this.cachedDashMode = this.dashboardPreviewMode;
        }

        this.cachedCharKey = charKey;
        this.cachedSnapshotRev = snapRev;
        this.cachedPolicyRev = policyRev;
        this.cachedOverrideRev = overrideRev;
        this.cachedOrgRev = orgRev;
        this.cachedKnowledgeRev = knowledgeRev;
    }

    private OrganizationItemFact ResolveItemFact(uint itemId)
    {
        var meta = this.plugin.Inventory.GetItemMetadata(itemId);
        var profile = this.plugin.Knowledge.GetProfile(itemId);
        var autoEval = this.plugin.Knowledge.EvaluateItem(itemId, this.plugin.Policy);
        var manual = this.plugin.ManualOverrides.Get(itemId);
        var applied = ManualOverrideEvaluator.Apply(autoEval, profile, manual, meta.Name);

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

        return new OrganizationItemFact(
            itemId,
            displayName,
            meta.IconId,
            Math.Max(1u, meta.StackSize),
            uiCategoryId,
            profile.IsMaterialInScope,
            profile.Usage,
            effectiveSources,
            applied.EffectiveVerdict.Verdict,
            applied.IsProtected,
            applied.ManualNote,
            applied.EffectiveVerdict.DifficultyScore);
    }
}
