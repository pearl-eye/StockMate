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
internal sealed class OrganizationView
{
    private const string SwapConfirmPopupId = "确认执行雇员整仓对换？###StockMateRetainerSwapConfirmModal";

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
    private OrganizationPlanMode cachedDashMode;
    private OrganizationPlanResult cachedDashPlan = OrganizationPlanResult.Empty;

    public OrganizationView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var snapshot = this.plugin.Inventory.CurrentSnapshot;
        var retainers = this.plugin.Inventory.GetRetainers();

        UiFormat.DrawColoredText(UiFormat.ColorGold, "雇员分仓整理");
        if (snapshot is null)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "等待角色登录并读取本地库存快照……");
            return;
        }

        var charKey = snapshot.CharacterKey;
        var rules = this.plugin.OrganizationRules.GetRules(charKey);
        var assignedRetainerCount = rules
            .SelectMany(static r => r.AssignedRetainerKeys)
            .Distinct(StringComparer.Ordinal)
            .Count(k => retainers.Any(r => string.Equals(r.RetainerKey, k, StringComparison.Ordinal)));

        ImGui.SameLine(0f, 14f);
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"角色：{snapshot.CharacterName}（规则按角色隔离）  |  已建 {rules.Count} 条规则  |  已分配雇员 {assignedRetainerCount} / {retainers.Count}");
        ImGui.Spacing();

        if (retainers.Count == 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped("尚未读取到当前角色的雇员列表。请先与传唤铃交互一次（或执行雇员全量扫描），即可在此分配雇员与规划分仓。");
            return;
        }

        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "提示：制作材料知识索引正在后台构建，完成后将自动刷新规则匹配结果……");
        }

        this.EnsurePlansFresh(charKey, snapshot, retainers, rules);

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

        var actionableBadge = this.cachedFullPlan.TotalActionableMoves;
        var execTabLabel = actionableBadge > 0
            ? $"归位与跨仓重整 ({actionableBadge} 项待搬运)###OrgExecTab"
            : "归位与跨仓重整###OrgExecTab";
        if (ImGui.BeginTabItem(execTabLabel))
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

    private void DrawRetainerSwapTab(string charKey, IReadOnlyList<RetainerScanInfo> retainers)
    {
        var swapService = this.plugin.RetainerSwap;
        if (!swapService.IsRunning && this.swapCharKey != charKey)
        {
            this.swapCharKey = charKey;
            this.selectedSwapKeyA = string.Empty;
            this.selectedSwapKeyB = string.Empty;
            this.cachedSwapPreview = null;
            this.lastSwapError = null;
        }

        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted,
            "物品范围仅限 7 页雇员仓库，可同步对换游戏原生雇员备注和分仓规则归属。雇员穿戴装备、市场在售商品和雇员金币保持原样。"
            + "珍稀（Unique）冲突项保留在原雇员，其余物品继续置换。全程只移入空格，保留魔晶石、幻化、染色、精炼度和耐久，背包原有物品保持原样。");
        ImGui.Spacing();

        ImGui.BeginDisabled(swapService.IsRunning);
        DrawSwapRetainerCombo("雇员 A：", "##swapRetainerA", "请选择雇员 A", retainers, ref this.selectedSwapKeyA);
        ImGui.SameLine();
        if (ImGui.Button("互换 A/B##swapFlip"u8))
        {
            (this.selectedSwapKeyA, this.selectedSwapKeyB) = (this.selectedSwapKeyB, this.selectedSwapKeyA);
        }

        DrawSwapRetainerCombo("雇员 B：", "##swapRetainerB", "请选择雇员 B", retainers, ref this.selectedSwapKeyB);
        ImGui.SameLine();
        var refresh = ImGui.Button("刷新预览##swapRefreshPreview"u8);
        ImGui.Checkbox("同步对换两人的游戏原生雇员备注##swapCommentsOpt"u8, ref this.swapCommentsOption);
        ImGui.Checkbox("同步对换两人在【分仓规则】中的归属##swapRulesOpt"u8, ref this.swapRulesOption);
        ImGui.Checkbox("对换完成后使用游戏自带「整理」自动整理双方雇员仓库##swapAutoSortOpt"u8, ref this.swapAutoSortOption);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("对换完成后，按游戏默认排序规则自动整理雇员仓库（/itemsort）。");
        }

        ImGui.EndDisabled();

        var inputs = (KeyA: this.selectedSwapKeyA, KeyB: this.selectedSwapKeyB,
            SwapComments: this.swapCommentsOption, SnapshotRevision: this.plugin.Inventory.SnapshotRevision);
        var hasPair = inputs.KeyA.Length > 0 && inputs.KeyB.Length > 0 && inputs.KeyA != inputs.KeyB;
        var now = Environment.TickCount64;
        if (!swapService.IsRunning)
        {
            if (!hasPair)
            {
                this.cachedSwapPreview = null;
            }
            else if (refresh || this.cachedSwapPreview is null || inputs != this.cachedSwapInputs || now - this.lastSwapPreviewAt >= 1000)
            {
                this.cachedSwapPreview = swapService.BuildPreview(inputs.KeyA, inputs.KeyB, inputs.SwapComments);
                this.cachedSwapInputs = inputs;
                this.lastSwapPreviewAt = now;
            }
        }

        var preview = hasPair ? this.cachedSwapPreview : null;
        if (preview is not null)
        {
            this.DrawSwapPreview(preview);
        }

        var blockedReason = "请选择两名不同的雇员。";
        var canStart = preview is not null && swapService.CanStartFromPreview(preview, out blockedReason);
        ImGui.BeginDisabled(!canStart);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("开始整仓对换###swapStartBtn"u8))
        {
            this.swapConfirmPopupOpen = true;
            ImGui.OpenPopup(SwapConfirmPopupId);
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (!canStart && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(blockedReason);
        }

        ImGui.SameLine(0f, 8f);
        ImGui.BeginDisabled(!swapService.IsRunning);
        if (ImGui.Button("停止对换###swapStopBtn"u8))
        {
            swapService.Stop();
        }

        ImGui.EndDisabled();
        if (this.swapConfirmPopupOpen)
        {
            this.DrawSwapConfirmation(swapService, preview, canStart, blockedReason);
        }

        if (!string.IsNullOrEmpty(this.lastSwapError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastSwapError);
        }

        if (swapService.IsRunning)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, swapService.CurrentStepDescription);
            ImGui.ProgressBar(swapService.Progress, new Vector2(-1f, 18f),
                $"已完成 {swapService.CompletedMoves} / {swapService.TotalPlannedMoves} 次移动（已访问 {swapService.CompletedVisits} 次）");
        }
        else
        {
            var color = swapService.Status switch
            {
                RetainerSwapStatus.Completed => UiFormat.ColorSuccess,
                RetainerSwapStatus.Stopped => UiFormat.ColorWarning,
                RetainerSwapStatus.Aborted => UiFormat.ColorDanger,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredTextWrapped(color, swapService.LastSummaryMessage);
        }

        if (swapService.SkippedDetails.Count > 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"跳过明细（{swapService.SkippedDetails.Count} 项）");
            var height = MathF.Min(110f, (swapService.SkippedDetails.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateSwapSkipped"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                foreach (var detail in swapService.SkippedDetails)
                {
                    ImGui.TextWrapped($"• {detail}");
                }
            }

            ImGui.EndChild();
        }

        if (swapService.RecentLogs.Count > 0 && ImGui.CollapsingHeader("最近对换记录###OrgSwapLogs"u8))
        {
            var height = MathF.Min(140f, (swapService.RecentLogs.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateSwapLogs"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                for (var i = swapService.RecentLogs.Count - 1; i >= 0; i--)
                {
                    ImGui.TextWrapped(swapService.RecentLogs[i]);
                }
            }

            ImGui.EndChild();
        }
    }

    private static void DrawSwapRetainerCombo(
        string label, string id, string placeholder, IReadOnlyList<RetainerScanInfo> retainers, ref string selectedKey)
    {
        var key = selectedKey;
        var selected = retainers.FirstOrDefault(retainer => retainer.RetainerKey == key);
        ImGui.TextUnformatted(label);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Max(120f, MathF.Min(400f, ImGui.GetContentRegionAvail().X - 110f)));
        if (ImGui.BeginCombo(id, selected is null ? placeholder : FormatSwapRetainer(selected)))
        {
            foreach (var retainer in retainers)
            {
                ImGui.PushID(retainer.RetainerKey);
                var isSelected = selectedKey == retainer.RetainerKey;
                if (ImGui.Selectable(FormatSwapRetainer(retainer), isSelected))
                {
                    selectedKey = retainer.RetainerKey;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }

                ImGui.PopID();
            }

            ImGui.EndCombo();
        }
    }

    private static string FormatSwapRetainer(RetainerScanInfo retainer)
        => $"{retainer.Name} ({retainer.CachedItemCount}/{RetainerSwapPlanner.RetainerTotalSlots} 格)"
            + (string.IsNullOrWhiteSpace(retainer.Comment) ? string.Empty : $" · {retainer.Comment}");

    private static string FormatSwapComment(string comment) => string.IsNullOrWhiteSpace(comment) ? "（无）" : comment;

    private void DrawSwapPreview(RetainerSwapPlanPreview preview)
    {
        ImGui.Spacing();
        if (ImGui.BeginTable("StockMateSwapPreview"u8, 2, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn();
            DrawSwapPreviewColumn($"雇员 A：{preview.RetainerNameA}", preview.TotalSlotsA, preview.MovableSlotsA,
                preview.SkippedSlotsA, preview.FinalSlotsA, preview.CommentA, this.swapCommentsOption ? preview.CommentB : preview.CommentA);
            ImGui.TableNextColumn();
            DrawSwapPreviewColumn($"雇员 B：{preview.RetainerNameB}", preview.TotalSlotsB, preview.MovableSlotsB,
                preview.SkippedSlotsB, preview.FinalSlotsB, preview.CommentB, this.swapCommentsOption ? preview.CommentA : preview.CommentB);
            ImGui.EndTable();
        }

        ImGui.TextWrapped($"玩家背包空位：{preview.PlayerBagEmptySlots} 格（可用中转 {preview.UsableBagTransitSlots} 格，保留 1 格余量）"
            + $" | 预计核验移动：{preview.TotalPlannedMoves} 次（约 {preview.EstimatedRoundTrips} 轮切换）");

        if (preview.Conflicts.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning,
                $"检测到 {preview.Conflicts.Count} 处珍稀（Unique）冲突（将自动跳过并保留在原雇员，继续置换其余物品）：");
            var height = MathF.Min(120f, (preview.Conflicts.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateSwapConflicts"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                foreach (var conflict in preview.Conflicts)
                {
                    ImGui.TextWrapped($"• {conflict.RetainerName} 第{conflict.Page}页第{conflict.Slot + 1}格「{conflict.ItemName}」：{conflict.Reason}");
                }
            }

            ImGui.EndChild();
        }
        else if (preview.CanExecute)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorSuccess,
                "珍稀（Unique）冲突检测：未发现与背包 / 已装备 / 兵装库 / 陆行鸟包或两雇员间的同名珍稀冲突，可 100% 完整置换。");
        }

        if (!preview.CanExecute && !string.IsNullOrEmpty(preview.BlockedReason))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, preview.BlockedReason);
        }
    }

    private static void DrawSwapPreviewColumn(string title, int total, int movable, int skipped, int final, string comment, string after)
    {
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, title);
        ImGui.TextWrapped($"当前仓库：{total} / {RetainerSwapPlanner.RetainerTotalSlots} 格（可搬运 {movable}，冲突跳过 {skipped}）");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, $"对换后预计：{final} / {RetainerSwapPlanner.RetainerTotalSlots} 格");
        ImGui.TextWrapped($"当前备注：{FormatSwapComment(comment)}");
        ImGui.TextWrapped($"对换后：{FormatSwapComment(after)}");
    }

    private void DrawSwapConfirmation(RetainerSwapService service, RetainerSwapPlanPreview? preview, bool canStart, string blockedReason)
    {
        if (!ImGui.BeginPopupModal(SwapConfirmPopupId, ref this.swapConfirmPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        if (preview is null)
        {
            this.swapConfirmPopupOpen = false;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 450f);
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, $"{preview.RetainerNameA} ↔ {preview.RetainerNameB}（预计核验 {preview.TotalPlannedMoves} 次移动）");
        ImGui.TextWrapped($"{preview.RetainerNameA} 备注：{FormatSwapComment(preview.CommentA)} → {FormatSwapComment(this.swapCommentsOption ? preview.CommentB : preview.CommentA)}");
        ImGui.TextWrapped($"{preview.RetainerNameB} 备注：{FormatSwapComment(preview.CommentB)} → {FormatSwapComment(this.swapCommentsOption ? preview.CommentA : preview.CommentB)}");
        ImGui.TextWrapped($"分仓规则归属：{(this.swapRulesOption ? "同步对换" : "保持原样")}");
        ImGui.TextWrapped($"游戏自带整理：{(this.swapAutoSortOption ? "整理双方已改动的雇员仓库" : "关闭")}");
        if (preview.SkippedSlotsA + preview.SkippedSlotsB > 0)
        {
            ImGui.TextWrapped($"将跳过 {preview.SkippedSlotsA + preview.SkippedSlotsB} 格珍稀物品（{preview.Conflicts.Count} 处冲突）。");
        }

        if (!canStart)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, blockedReason);
        }

        ImGui.PopTextWrapPos();
        ImGui.Separator();
        ImGui.BeginDisabled(!canStart);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("确认开始对换"u8))
        {
            this.lastSwapError = service.TryStart(this.selectedSwapKeyA, this.selectedSwapKeyB,
                this.swapCommentsOption, this.swapRulesOption, out var message, this.swapAutoSortOption) ? null : message;
            this.swapConfirmPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("取消"u8))
        {
            this.swapConfirmPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawRulesAndAssignmentTab(
        string charKey,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var orgStore = this.plugin.OrganizationRules;
        var orgRunning = this.plugin.RetainerOrganization.IsRunning;

        var avail = ImGui.GetContentRegionAvail();
        var rightPaneWidth = Math.Clamp(avail.X * 0.36f, 290f, 380f);
        var leftPaneWidth = MathF.Max(360f, avail.X - rightPaneWidth - 10f);

        // 左侧：可组合规则块列表与雇员接收槽
        if (ImGui.BeginChild("StockMateOrgRulesLeftPane"u8, new Vector2(leftPaneWidth, 0f), false, ImGuiWindowFlags.None))
        {
            ImGui.BeginDisabled(orgRunning);
            UiFormat.PushGoldButtonStyle();
            if (ImGui.Button("+ 新建分仓规则##orgAddRule"u8))
            {
                orgStore.AddRule(charKey);
                this.plugin.SaveConfiguration();
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();

            ImGui.SameLine(0f, 10f);
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "从上到下优先匹配（不同维度 AND，同维度多选 OR）；可将右侧雇员拖入任意规则，支持拖入多名雇员自动顺延满仓。");

            ImGui.Separator();

            if (rules.Count == 0)
            {
                ImGui.Spacing();
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorTextSoft,
                    "尚未创建任何分仓规则。点击上方「+ 新建分仓规则」，组合如「7.x新材 + 限时采集」「白名单 + 随时/限时采集」等积木块，再把右侧雇员拖进去即可实时预览各雇员占位情况。");
            }
            else
            {
                this.DrawRuleCardsList(charKey, retainers, rules, orgRunning);
            }
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, 10f);

        // 右侧：未分配雇员池 + 雇员预期占位看板
        if (ImGui.BeginChild("StockMateOrgRightPane"u8, new Vector2(0f, 0f), true, ImGuiWindowFlags.None))
        {
            this.DrawRightRetainerPoolAndDashboard(charKey, retainers, rules, orgRunning);
        }

        ImGui.EndChild();
    }

    private void DrawRuleCardsList(
        string charKey,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules,
        bool orgRunning)
    {
        var orgStore = this.plugin.OrganizationRules;
        var retainerMap = retainers.ToDictionary(static r => r.RetainerKey, StringComparer.Ordinal);
        var projMap = this.cachedDashPlan.RetainerProjections.ToDictionary(static p => p.RetainerKey, StringComparer.Ordinal);

        var configChanged = false;
        (int From, int To)? pendingRuleMove = null;
        string? pendingRemoveRuleId = null;
        RetainerOrganizationRule? pendingCloneRule = null;
        (string RetainerKey, string TargetRuleId, int InsertIndex)? pendingAssign = null;
        string? pendingUnassignRetainer = null;

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            ImGui.PushID(rule.RuleId);

            var hasOverflow = this.cachedDashPlan.OverflowByRuleId.TryGetValue(rule.RuleId, out var overflowSlots) && overflowSlots > 0;
            var borderColor = hasOverflow
                ? UiFormat.ColorDanger
                : (rule.Enabled ? new Vector4(0.84f, 0.71f, 0.46f, 0.42f) : new Vector4(0.45f, 0.45f, 0.48f, 0.28f));

            var cardMin = ImGui.GetCursorScreenPos();
            var cardWidth = ImGui.GetContentRegionAvail().X;
            ImGui.BeginGroup();
            ImGui.Dummy(new Vector2(0f, 4f));
            ImGui.Indent(8f);

            // 规则卡标题行：拖拽排序把手 / 启用 / 名称 / 上下移 / 折叠 / 复制 / 删除
            ImGui.BeginDisabled(orgRunning);
            if (ImGui.SmallButton("::##rDrag"u8))
            {
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("按住拖动到另一条规则上以调整匹配优先级（越靠上优先级越高）");
            }

            if (ImGui.BeginDragDropSource())
            {
                ImGuiDragDrop.SetOrgRulePayload(i);
                ImGui.TextUnformatted($"调整优先级：#{i + 1} {rule.GetEffectiveTitle()}");
                ImGui.EndDragDropSource();
            }

            ImGui.SameLine(0f, 4f);
            var enabled = rule.Enabled;
            if (ImGui.Checkbox("##rEn"u8, ref enabled))
            {
                rule.Enabled = enabled;
                orgStore.TouchRevision();
                configChanged = true;
            }

            ImGui.SameLine(0f, 6f);
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"#{i + 1}");

            ImGui.SameLine(0f, 6f);
            var ruleName = rule.Name;
            ImGui.SetNextItemWidth(210f);
            if (ImGui.InputTextWithHint("##rName"u8, rule.FormatConditionSummary(), ref ruleName, 48))
            {
                rule.Name = ruleName;
                orgStore.TouchRevision();
                configChanged = true;
            }

            ImGui.SameLine(0f, 6f);
            ImGui.BeginDisabled(i == 0);
            if (ImGui.SmallButton("↑##rUp"u8))
            {
                pendingRuleMove = (i, i - 1);
            }

            ImGui.EndDisabled();

            ImGui.SameLine(0f, 2f);
            ImGui.BeginDisabled(i == rules.Count - 1);
            if (ImGui.SmallButton("↓##rDn"u8))
            {
                pendingRuleMove = (i, i + 1);
            }

            ImGui.EndDisabled();

            ImGui.SameLine(0f, 6f);
            var isCollapsed = this.collapsedRuleIds.Contains(rule.RuleId);
            if (ImGui.SmallButton(isCollapsed ? "展开条件##rCol"u8 : "收起条件##rCol"u8))
            {
                if (isCollapsed)
                {
                    this.collapsedRuleIds.Remove(rule.RuleId);
                }
                else
                {
                    this.collapsedRuleIds.Add(rule.RuleId);
                }
            }

            ImGui.SameLine(0f, 4f);
            if (ImGui.SmallButton("复制##rDup"u8))
            {
                var clone = rule.Clone();
                clone.RuleId = string.Empty;
                clone.AssignedRetainerKeys.Clear();
                if (!string.IsNullOrWhiteSpace(clone.Name))
                {
                    clone.Name = $"{clone.Name} (副本)";
                }

                pendingCloneRule = clone;
            }

            ImGui.SameLine(0f, 4f);
            UiFormat.PushDangerButtonStyle();
            if (ImGui.SmallButton("删除##rDel"u8))
            {
                pendingRemoveRuleId = rule.RuleId;
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();

            // 规则条件摘要
            UiFormat.DrawColoredTextWrapped(
                rule.HasAnyCondition ? UiFormat.ColorAccent : UiFormat.ColorMuted,
                $"条件：{rule.FormatConditionSummary()}");

            // 可折叠的条件积木块编辑区
            if (!isCollapsed)
            {
                ImGui.Spacing();
                ImGui.BeginDisabled(orgRunning);
                configChanged |= this.DrawRuleBlocksEditor(rule, orgStore);
                ImGui.EndDisabled();
            }

            ImGui.Spacing();

            // 雇员接收槽（可直接拖入多名雇员卡片！）
            this.DrawRuleRetainerDropZone(
                rule,
                retainers,
                retainerMap,
                projMap,
                orgRunning,
                ref pendingAssign,
                ref pendingUnassignRetainer);

            if (hasOverflow)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorDanger,
                    $"容量预警：按当前预演，本规则下所有雇员均已满 175 格，仍预计溢出 {overflowSlots} 格。建议再拖入 1 名雇员到本规则槽中。");
            }

            ImGui.Unindent(8f);
            ImGui.Dummy(new Vector2(MathF.Max(0f, cardWidth - 2f), 6f));
            ImGui.EndGroup();

            var cardMax = new Vector2(cardMin.X + MathF.Max(cardWidth, ImGui.GetItemRectSize().X), ImGui.GetItemRectMax().Y);
            var drawList = ImGui.GetWindowDrawList();
            drawList.AddRect(
                cardMin,
                cardMax,
                ImGui.ColorConvertFloat4ToU32(borderColor),
                6f,
                ImDrawFlags.None,
                hasOverflow ? 1.5f : 1.0f);

            // 整个规则卡片同时支持接受“规则拖拽排序”与“雇员拖拽归入”
            if (!orgRunning && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptOrgRulePayload(out var fromIdx) && fromIdx != i)
                {
                    pendingRuleMove = (fromIdx, i);
                }

                if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedRetKey))
                {
                    pendingAssign = (droppedRetKey, rule.RuleId, -1);
                }

                ImGui.EndDragDropTarget();
            }

            ImGui.PopID();
            ImGui.Spacing();
        }

        if (pendingRuleMove.HasValue)
        {
            configChanged |= orgStore.MoveRule(charKey, pendingRuleMove.Value.From, pendingRuleMove.Value.To);
        }

        if (pendingCloneRule is not null)
        {
            orgStore.AddRule(charKey, pendingCloneRule);
            configChanged = true;
        }

        if (!string.IsNullOrEmpty(pendingRemoveRuleId))
        {
            configChanged |= orgStore.RemoveRule(charKey, pendingRemoveRuleId);
            this.collapsedRuleIds.Remove(pendingRemoveRuleId);
        }

        if (pendingAssign.HasValue)
        {
            configChanged |= orgStore.AssignRetainerToRule(
                charKey,
                pendingAssign.Value.RetainerKey,
                pendingAssign.Value.TargetRuleId,
                pendingAssign.Value.InsertIndex);
        }

        if (!string.IsNullOrEmpty(pendingUnassignRetainer))
        {
            configChanged |= orgStore.UnassignRetainer(charKey, pendingUnassignRetainer);
        }

        if (configChanged)
        {
            this.plugin.SaveConfiguration();
        }
    }

    private bool DrawRuleBlocksEditor(RetainerOrganizationRule rule, RetainerOrganizationStore orgStore)
    {
        var changed = false;

        // 1. 版本块
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "版本：");
        foreach (var band in ExpansionButtons)
        {
            ImGui.SameLine(0f, 4f);
            var active = rule.ExpansionBands.Contains(band);
            if (DrawToggleChip($"{MaterialUsageSummary.GetExpansionShortLabel(band)}##exp_{(int)band}", active))
            {
                if (active)
                {
                    rule.ExpansionBands.Remove(band);
                }
                else
                {
                    rule.ExpansionBands.Add(band);
                }

                changed = true;
            }
        }

        if (rule.ExpansionBands.Count > 0)
        {
            ImGui.SameLine(0f, 10f);
            var isIntro = rule.ExpansionMode == ExpansionMatchMode.IntroducedInBand;
            if (ImGui.SmallButton(isIntro ? "口径：仅该版新增##expMode"u8 : "口径：含老材复用##expMode"u8))
            {
                rule.ExpansionMode = isIntro ? ExpansionMatchMode.MaxUsageInBand : ExpansionMatchMode.IntroducedInBand;
                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(isIntro
                    ? "当前为【仅该版新增】：按材料最低配方等级判定（例如 7.x 仅匹配 91~100 级才开始使用的新材料，不会混入旧铁矿）。点击切换。"
                    : "当前为【含老材复用】：按材料最高配方等级判定（只要该版本配方会用到，即便是旧版本底料也会匹配）。点击切换。");
            }
        }

        // 2. 来源块（两行紧凑排布，保证不横向撑爆）
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "来源：");
        for (var idx = 0; idx < SourceButtons.Length; idx++)
        {
            var src = SourceButtons[idx];
            if (idx == 5)
            {
                ImGui.Dummy(new Vector2(40f, 0f));
                ImGui.SameLine(0f, 4f);
            }
            else
            {
                ImGui.SameLine(0f, 4f);
            }

            var active = rule.Sources.Contains(src);
            if (DrawToggleChip($"{RulePolicy.GetShortName(src)}##src_{(int)src}", active))
            {
                if (active)
                {
                    rule.Sources.Remove(src);
                }
                else
                {
                    rule.Sources.Add(src);
                }

                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(RulePolicy.GetDisplayName(src));
            }
        }

        // 3. 材料分类块
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "分类：");
        foreach (var cat in CategoryButtons)
        {
            ImGui.SameLine(0f, 4f);
            var active = rule.MaterialCategories.Contains(cat);
            if (DrawToggleChip($"{RetainerOrganizationRule.GetMaterialCategoryDisplayName(cat)}##cat_{(int)cat}", active))
            {
                if (active)
                {
                    rule.MaterialCategories.Remove(cat);
                }
                else
                {
                    rule.MaterialCategories.Add(cat);
                }

                changed = true;
            }
        }

        // 4. 状态与白名单块
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "标签：");
        ImGui.SameLine(0f, 4f);
        if (DrawToggleChip("白名单##tagWl", rule.RequireWhitelisted))
        {
            rule.RequireWhitelisted = !rule.RequireWhitelisted;
            changed = true;
        }

        ImGui.SameLine(0f, 4f);
        if (DrawToggleChip("秘籍/高难##tagMaster", rule.RequireMasterOrExpert))
        {
            rule.RequireMasterOrExpert = !rule.RequireMasterOrExpert;
            changed = true;
        }

        ImGui.SameLine(0f, 8f);
        ImGui.SetNextItemWidth(104f);
        var verdictLabel = rule.VerdictFilter switch
        {
            OrganizationVerdictFilter.LowDifficultyOnly => "仅可精简",
            OrganizationVerdictFilter.HighDifficultyOnly => "仅建议保留",
            _ => "任意结论",
        };
        if (ImGui.BeginCombo("##rVerdict"u8, verdictLabel))
        {
            if (ImGui.Selectable("任意结论"u8, rule.VerdictFilter == OrganizationVerdictFilter.Any))
            {
                rule.VerdictFilter = OrganizationVerdictFilter.Any;
                changed = true;
            }

            if (ImGui.Selectable("仅可精简"u8, rule.VerdictFilter == OrganizationVerdictFilter.LowDifficultyOnly))
            {
                rule.VerdictFilter = OrganizationVerdictFilter.LowDifficultyOnly;
                changed = true;
            }

            if (ImGui.Selectable("仅建议保留"u8, rule.VerdictFilter == OrganizationVerdictFilter.HighDifficultyOnly))
            {
                rule.VerdictFilter = OrganizationVerdictFilter.HighDifficultyOnly;
                changed = true;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, 8f);
        var noteKw = rule.WhitelistNoteKeyword;
        ImGui.SetNextItemWidth(136f);
        if (ImGui.InputTextWithHint("##rNoteKw"u8, "备注关键词(如 宫廷)"u8, ref noteKw, 48))
        {
            rule.WhitelistNoteKeyword = noteKw;
            changed = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("可选：只匹配白名单备注中包含该关键词的材料（例如输入“宫廷爱人”或“4级宝药”）。");
        }

        if (changed)
        {
            orgStore.TouchRevision();
        }

        return changed;
    }

    private void DrawRuleRetainerDropZone(
        RetainerOrganizationRule rule,
        IReadOnlyList<RetainerScanInfo> allRetainers,
        Dictionary<string, RetainerScanInfo> retainerMap,
        Dictionary<string, RetainerCapacityProjection> projMap,
        bool orgRunning,
        ref (string RetainerKey, string TargetRuleId, int InsertIndex)? pendingAssign,
        ref string? pendingUnassignRetainer)
    {
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"负责雇员 ({rule.AssignedRetainerKeys.Count})：");

        var unassigned = allRetainers
            .Where(r => !rule.AssignedRetainerKeys.Contains(r.RetainerKey, StringComparer.Ordinal))
            .ToList();

        ImGui.SameLine(0f, 6f);
        ImGui.BeginDisabled(orgRunning || unassigned.Count == 0);
        if (ImGui.SmallButton("+ 添雇员##addRetBtn"u8))
        {
            ImGui.OpenPopup($"addRetPop_{rule.RuleId}");
        }

        ImGui.EndDisabled();

        if (ImGui.BeginPopup($"addRetPop_{rule.RuleId}"))
        {
            foreach (var r in unassigned)
            {
                var currentRule = this.plugin.OrganizationRules.FindAssignedRule(this.cachedCharKey ?? string.Empty, r.RetainerKey);
                var suffix = currentRule is not null ? $"（当前在：{currentRule.GetEffectiveTitle()}）" : "（未分配）";
                if (ImGui.Selectable($"{r.Name}{suffix}##opt_{r.RetainerKey}"))
                {
                    pendingAssign = (r.RetainerKey, rule.RuleId, -1);
                }
            }

            ImGui.EndPopup();
        }

        if (rule.AssignedRetainerKeys.Count == 0)
        {
            ImGui.SameLine(0f, 8f);
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "（把右侧雇员卡片拖入本规则卡片，或点击“+ 添雇员”）");
            return;
        }

        // 展示已拖入的雇员芯片（支持继续拖到别的规则、组内拖拽排序或点击 × 移除）
        for (var idx = 0; idx < rule.AssignedRetainerKeys.Count; idx++)
        {
            var retKey = rule.AssignedRetainerKeys[idx];
            var retName = retainerMap.TryGetValue(retKey, out var info) ? info.Name : "已失效雇员";
            var capLabel = projMap.TryGetValue(retKey, out var proj)
                ? $" {proj.CurrentUsedSlots}→{proj.ProjectedUsedSlots}/175"
                : string.Empty;

            ImGui.PushID(retKey);
            if (idx > 0)
            {
                ImGui.SameLine(0f, 6f);
            }

            var isOver = proj is not null && proj.IsOverCapacity;
            ImGui.PushStyleColor(ImGuiCol.Button, isOver ? new Vector4(0.56f, 0.20f, 0.20f, 0.90f) : new Vector4(0.32f, 0.27f, 0.16f, 0.92f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, isOver ? new Vector4(0.68f, 0.25f, 0.25f, 0.95f) : new Vector4(0.46f, 0.38f, 0.21f, 0.96f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.26f, 0.22f, 0.13f, 1.0f));
            ImGui.SmallButton($"#{idx + 1} {retName}{capLabel}##retChip");
            ImGui.PopStyleColor(3);

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"按住拖动到其他规则可切换归属，拖到同规则其他雇员芯片可调整先后顺序，拖回右侧雇员池可取消分配。");
            }

            if (!orgRunning && ImGui.BeginDragDropSource())
            {
                ImGuiDragDrop.SetRetainerPayload(retKey);
                ImGui.TextUnformatted($"移动雇员：{retName}");
                ImGui.EndDragDropSource();
            }

            if (!orgRunning && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedKey)
                    && !string.Equals(droppedKey, retKey, StringComparison.Ordinal))
                {
                    pendingAssign = (droppedKey, rule.RuleId, idx);
                }

                ImGui.EndDragDropTarget();
            }

            ImGui.SameLine(0f, 2f);
            ImGui.BeginDisabled(orgRunning);
            if (ImGui.SmallButton("×##rmRet"u8))
            {
                pendingUnassignRetainer = retKey;
            }

            ImGui.EndDisabled();
            ImGui.PopID();
        }
    }

    private void DrawRightRetainerPoolAndDashboard(
        string charKey,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules,
        bool orgRunning)
    {
        var orgStore = this.plugin.OrganizationRules;
        var assignedSet = rules.SelectMany(static r => r.AssignedRetainerKeys).ToHashSet(StringComparer.Ordinal);
        var unassignedRetainers = retainers.Where(r => !assignedSet.Contains(r.RetainerKey)).ToList();

        UiFormat.DrawColoredText(UiFormat.ColorGold, $"未分配雇员池 ({unassignedRetainers.Count})");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "按住雇员卡片拖到左侧任意分仓规则中；把规则里的雇员拖回此区域可取消分配。");
        ImGui.Spacing();

        var poolHeight = Math.Clamp((Math.Max(1, unassignedRetainers.Count) * 28f) + 18f, 54f, 180f);
        if (ImGui.BeginChild("StockMateUnassignedRetainerPool"u8, new Vector2(0f, poolHeight), true, ImGuiWindowFlags.None))
        {
            if (unassignedRetainers.Count == 0)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "全部雇员均已分配（将左侧雇员拖回此处可释放）。");
            }
            else
            {
                foreach (var r in unassignedRetainers)
                {
                    ImGui.PushID(r.RetainerKey);
                    var label = $":: {r.Name}   （当前 {r.CachedItemCount} / 175 格）##poolCard";
                    ImGui.Button(label, new Vector2(-1f, 24f));
                    if (!orgRunning && ImGui.BeginDragDropSource())
                    {
                        ImGuiDragDrop.SetRetainerPayload(r.RetainerKey);
                        ImGui.TextUnformatted($"拖入规则：{r.Name}");
                        ImGui.EndDragDropSource();
                    }

                    ImGui.PopID();
                }
            }
        }

        ImGui.EndChild();

        // 雇员池接受来自规则的雇员回拖（取消分配）
        if (!orgRunning && ImGui.BeginDragDropTarget())
        {
            if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedKey)
                && orgStore.UnassignRetainer(charKey, droppedKey))
            {
                this.plugin.SaveConfiguration();
            }

            ImGui.EndDragDropTarget();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 下半部：实时预期占位看板
        UiFormat.DrawColoredText(UiFormat.ColorGold, "雇员预期占位总览");
        ImGui.SameLine(0f, 8f);
        if (ImGui.SmallButton(this.dashboardPreviewMode == OrganizationPlanMode.CrossRetainerReorganize
                ? "预演口径：跨雇员重整##dashMode"u8
                : "预演口径：仅背包归位##dashMode"u8))
        {
            this.dashboardPreviewMode = this.dashboardPreviewMode == OrganizationPlanMode.CrossRetainerReorganize
                ? OrganizationPlanMode.BagToRetainers
                : OrganizationPlanMode.CrossRetainerReorganize;
        }

        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"待搬运 {this.cachedDashPlan.TotalActionableMoves} 项 | 满仓溢出 {this.cachedDashPlan.TotalOverflowMoves} 项 | 未命中 {this.cachedDashPlan.UnmatchedMaterialCount} 项");
        ImGui.Spacing();

        var dashHeight = MathF.Max(140f, ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginChild("StockMateCapacityDashboardScroll"u8, new Vector2(0f, dashHeight), false, ImGuiWindowFlags.None))
        {
            foreach (var proj in this.cachedDashPlan.RetainerProjections)
            {
                this.DrawRetainerCapacityCard(proj);
            }
        }

        ImGui.EndChild();
    }

    private void DrawRetainerCapacityCard(RetainerCapacityProjection proj)
    {
        var roleLabel = string.IsNullOrEmpty(proj.AssignedRuleName) ? "未分配" : proj.AssignedRuleName;
        var delta = proj.NetSlotDelta;
        var deltaText = delta switch
        {
            > 0 => $"+{delta}",
            < 0 => delta.ToString(CultureInfo.InvariantCulture),
            _ => "±0",
        };

        var headerColor = proj.IsOverCapacity
            ? UiFormat.ColorDanger
            : (string.IsNullOrEmpty(proj.AssignedRuleName) ? UiFormat.ColorMuted : UiFormat.ColorTextSoft);

        UiFormat.DrawColoredText(headerColor, $"{proj.RetainerName}  [{roleLabel}]");

        var ratio = Math.Clamp((float)proj.ProjectedUsedSlots / Math.Max(1, proj.MaxSlots), 0f, 1f);
        var barColor = proj.IsOverCapacity
            ? new Vector4(0.76f, 0.24f, 0.24f, 0.92f)
            : (proj.ProjectedUsedSlots >= 160
                ? new Vector4(0.76f, 0.56f, 0.20f, 0.92f)
                : new Vector4(0.28f, 0.56f, 0.36f, 0.90f));
        var overlay = proj.OverflowSlotCount > 0
            ? $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（溢出 +{proj.OverflowSlotCount} 格!）"
            : $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（{deltaText}，出-{proj.OutboundSlots} / 新+{proj.InboundNewSlots} / 叠{proj.InboundStackedGroups}）";

        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, barColor);
        ImGui.ProgressBar(ratio, new Vector2(-1f, 18f), overlay);
        ImGui.PopStyleColor();
        ImGui.Spacing();
    }

    private void DrawExecutionTab(
        string charKey,
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var exec = this.plugin.RetainerOrganization;
        var rulesCount = rules.Count(static r => r.Enabled && r.AssignedRetainerKeys.Count > 0);

        // 第 1 行：模式切换（高频日常 vs 定期跨雇员重整）
        ImGui.BeginDisabled(exec.IsRunning);
        var isBagMode = this.activeMode == OrganizationPlanMode.BagToRetainers;
        if (isBagMode)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.Button("背包材料一键归位（日常）##orgModeBag"u8))
        {
            this.activeMode = OrganizationPlanMode.BagToRetainers;
            this.excludedEntryKeys.Clear();
        }

        if (isBagMode)
        {
            UiFormat.PopButtonStyle();
        }

        ImGui.SameLine(0f, 8f);
        if (!isBagMode)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.Button("跨雇员自动重整（定期）##orgModeCross"u8))
        {
            this.activeMode = OrganizationPlanMode.CrossRetainerReorganize;
            this.excludedEntryKeys.Clear();
        }

        if (!isBagMode)
        {
            UiFormat.PopButtonStyle();
        }

        if (!isBagMode)
        {
            ImGui.SameLine(0f, 14f);
            ImGui.Checkbox("同时归位背包材料##orgIncBag"u8, ref this.includeBagInCrossRetainer);
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, 14f);
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            isBagMode
                ? "仅处理玩家背包中的制作材料；未命中任何规则的材料默认留在背包不动。"
                : "找出全部雇员中放错规则的错位制作材料，按分仓规则分批安全搬家（已在正确规则雇员内的材料不动）。");

        if (rulesCount == 0)
        {
            ImGui.Separator();
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "当前还没有任何已启用且分配了雇员的分仓规则。请先切到「分仓规则与雇员分配」创建规则并把雇员拖进去。");
            return;
        }

        // 确保按最新模式更新基础计划
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "提示：制作材料知识索引正在后台构建，完成后将自动刷新规则匹配结果……");
        }

        this.EnsurePlansFresh(charKey, snapshot, retainers, rules);

        // 计算当前勾选后的搬家项集合与实时预期占位
        var validKeys = this.cachedFullPlan.Moves.Select(static m => m.EntryKey).ToHashSet(StringComparer.Ordinal);
        this.excludedEntryKeys.RemoveWhere(k => !validKeys.Contains(k));

        var selectedKeys = this.cachedFullPlan.Moves
            .Where(m => m.CanExecute && !this.excludedEntryKeys.Contains(m.EntryKey))
            .Select(static m => m.EntryKey)
            .ToHashSet(StringComparer.Ordinal);

        var effectivePlan = this.excludedEntryKeys.Count == 0
            ? this.cachedFullPlan
            : RetainerOrganizationPlanner.BuildPlan(
                this.activeMode,
                rules,
                snapshot,
                retainers,
                this.ResolveItemFact,
                this.includeBagInCrossRetainer,
                selectedKeys);

        var selectedMoves = effectivePlan.Moves.Where(static m => m.CanExecute).ToList();

        // 顶部紧凑预期占位预览条（随勾选实时变化！）
        ImGui.Separator();
        this.DrawCompactCapacityStrip(effectivePlan.RetainerProjections);
        ImGui.Separator();

        // 筛选与勾选行
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("筛选：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(164f);
        ImGui.InputTextWithHint("##orgMoveSearch"u8, "物品名称或 ID..."u8, ref this.moveSearchText, 64);

        ImGui.SameLine(0f, 8f);
        ImGui.SetNextItemWidth(150f);
        var ruleFilterLabel = string.IsNullOrEmpty(this.moveRuleFilterId)
            ? "全部命中规则"
            : (rules.FirstOrDefault(r => string.Equals(r.RuleId, this.moveRuleFilterId, StringComparison.Ordinal))?.GetEffectiveTitle() ?? "全部命中规则");
        if (ImGui.BeginCombo("##orgMoveRuleF"u8, ruleFilterLabel))
        {
            if (ImGui.Selectable("全部命中规则"u8, string.IsNullOrEmpty(this.moveRuleFilterId)))
            {
                this.moveRuleFilterId = string.Empty;
            }

            foreach (var r in rules)
            {
                if (ImGui.Selectable($"{r.GetEffectiveTitle()}##rf_{r.RuleId}", string.Equals(this.moveRuleFilterId, r.RuleId, StringComparison.Ordinal)))
                {
                    this.moveRuleFilterId = r.RuleId;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, 8f);
        ImGui.SetNextItemWidth(130f);
        var targetFilterLabel = string.IsNullOrEmpty(this.moveTargetFilterKey)
            ? "全部目标雇员"
            : (retainers.FirstOrDefault(r => string.Equals(r.RetainerKey, this.moveTargetFilterKey, StringComparison.Ordinal))?.Name ?? "全部目标雇员");
        if (ImGui.BeginCombo("##orgMoveTargetF"u8, targetFilterLabel))
        {
            if (ImGui.Selectable("全部目标雇员"u8, string.IsNullOrEmpty(this.moveTargetFilterKey)))
            {
                this.moveTargetFilterKey = string.Empty;
            }

            foreach (var r in retainers)
            {
                if (ImGui.Selectable($"{r.Name}##tf_{r.RetainerKey}", string.Equals(this.moveTargetFilterKey, r.RetainerKey, StringComparison.Ordinal)))
                {
                    this.moveTargetFilterKey = r.RetainerKey;
                }
            }

            ImGui.EndCombo();
        }

        var visibleMoves = this.FilterMoves(this.cachedFullPlan.Moves);

        ImGui.SameLine(0f, 10f);
        ImGui.BeginDisabled(exec.IsRunning);
        if (ImGui.SmallButton("全选当前##orgSelAll"u8))
        {
            foreach (var m in visibleMoves.Where(static x => x.CanExecute))
            {
                this.excludedEntryKeys.Remove(m.EntryKey);
            }
        }

        ImGui.SameLine(0f, 4f);
        if (ImGui.SmallButton("取消当前##orgSelNone"u8))
        {
            foreach (var m in visibleMoves)
            {
                this.excludedEntryKeys.Add(m.EntryKey);
            }
        }

        ImGui.EndDisabled();

        // 执行按钮与状态行
        ImGui.BeginDisabled(exec.IsRunning);
        ImGui.Checkbox("完成后自动整理已改动雇员仓库##orgAutoSortOpt"u8, ref this.orgAutoSortOption);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("搬运完成后，按游戏默认排序规则自动整理雇员仓库（/itemsort）。");
        }

        ImGui.EndDisabled();
        var bagEmpty = exec.GetLivePlayerBagEmptySlots();
        var canStart = exec.CanStart(selectedMoves, out var blockedReason);
        ImGui.BeginDisabled(!canStart);
        UiFormat.PushGoldButtonStyle();
        var startLabel = isBagMode
            ? $"一键归位背包材料（已选 {selectedMoves.Count} 项）##orgStartBtn"
            : $"一键执行跨雇员重整（已选 {selectedMoves.Count} 项）##orgStartBtn";
        if (ImGui.Button(startLabel))
        {
            this.lastExecError = exec.TryStart(this.activeMode, selectedMoves, out var err, this.orgAutoSortOption) ? null : err;
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStart
                ? "在传唤铃界面自动执行安全移动（优先叠加已有未满组，满仓自动顺延同规则下一雇员；绝不丢弃、卖店或降质）。"
                : blockedReason);
        }

        ImGui.SameLine(0f, 8f);
        ImGui.BeginDisabled(!exec.IsRunning);
        if (ImGui.Button("停止整理##orgStopBtn"u8))
        {
            exec.Stop();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, 12f);
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"当前背包空位：{bagEmpty} 格 | 已在正确位置：{this.cachedFullPlan.AlreadyInPlaceCount} 项 | 未命中保持不动：{this.cachedFullPlan.UnmatchedMaterialCount} 项");

        if (!string.IsNullOrEmpty(this.lastExecError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastExecError);
        }

        if (exec.IsRunning)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, exec.CurrentStepDescription);
            ImGui.ProgressBar(
                exec.Progress,
                new Vector2(-1f, 18f),
                $"已移动 {exec.CompletedMoves} 次（叠加省格 {exec.StackedSaves} 次）");
        }
        else if (exec.Status != OrganizationExecStatus.Idle)
        {
            var color = exec.Status switch
            {
                OrganizationExecStatus.Completed => UiFormat.ColorSuccess,
                OrganizationExecStatus.Stopped => UiFormat.ColorWarning,
                OrganizationExecStatus.Aborted => UiFormat.ColorDanger,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredTextWrapped(color, $"上次结果：{exec.LastSummaryMessage}");
            if (exec.SkippedDetails.Count > 0)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"跳过 / 提示（{exec.SkippedDetails.Count}）：{string.Join("；", exec.SkippedDetails.Take(3))}");
            }
        }

        ImGui.Separator();

        if (visibleMoves.Count == 0)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorSuccess,
                this.cachedFullPlan.Moves.Count == 0
                    ? (isBagMode
                        ? "背包中没有命中分仓规则的制作材料需要归位。"
                        : "太整洁了！当前所有命中规则的雇员制作材料均已位于正确雇员中，无需搬家。")
                    : "当前筛选条件下没有匹配的待搬运项。");
            return;
        }

        this.DrawMovePreviewTable(visibleMoves, exec.IsRunning);
    }

    private void DrawCompactCapacityStrip(IReadOnlyList<RetainerCapacityProjection> projections)
    {
        var active = projections
            .Where(static p => !string.IsNullOrEmpty(p.AssignedRuleId) || p.OutboundSlots > 0 || p.InboundNewSlots > 0)
            .ToList();
        if (active.Count == 0)
        {
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, "雇员预期占位：");
        for (var i = 0; i < active.Count; i++)
        {
            var p = active[i];
            if (i > 0)
            {
                if (i % 4 == 0)
                {
                    ImGui.Dummy(new Vector2(88f, 0f));
                }

                ImGui.SameLine(0f, 10f);
            }
            else
            {
                ImGui.SameLine(0f, 6f);
            }

            var color = p.IsOverCapacity
                ? UiFormat.ColorDanger
                : (p.ProjectedUsedSlots >= 160 ? UiFormat.ColorWarning : UiFormat.ColorTextSoft);
            var text = p.OverflowSlotCount > 0
                ? $"{p.RetainerName} {p.CurrentUsedSlots}→{p.ProjectedUsedSlots}/175(溢+{p.OverflowSlotCount})"
                : $"{p.RetainerName} {p.CurrentUsedSlots}→{p.ProjectedUsedSlots}/175";
            UiFormat.DrawColoredText(color, text);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(
                    $"雇员：{p.RetainerName}\n归属规则：{p.AssignedRuleName ?? "未分配"}\n当前占格：{p.CurrentUsedSlots} / {p.MaxSlots}\n预计迁出：-{p.OutboundSlots} 格\n预计新占：+{p.InboundNewSlots} 格（另有 {p.InboundStackedGroups} 项直接叠加零新占）\n预期最终：{p.ProjectedUsedSlots} / {p.MaxSlots}");
            }
        }
    }

    private void DrawMovePreviewTable(IReadOnlyList<OrganizationMoveEntry> moves, bool orgRunning)
    {
        var tableHeight = MathF.Max(180f, ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateOrgMovePreviewTableV1"u8,
                7,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight)))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, 50f);
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, 196f);
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, 48f);
        ImGui.TableSetupColumn("数量"u8, ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("命中规则"u8, ImGuiTableColumnFlags.WidthFixed, 168f);
        ImGui.TableSetupColumn("搬运路线（当前 → 目标）"u8, ImGuiTableColumnFlags.WidthFixed, 210f);
        ImGui.TableSetupColumn("预计状态"u8, ImGuiTableColumnFlags.WidthFixed, 128f);
        ImGui.TableHeadersRow();

        foreach (var move in moves)
        {
            ImGui.TableNextRow();
            ImGui.PushID(move.EntryKey);

            // 1. 勾选
            ImGui.TableNextColumn();
            if (move.CanExecute)
            {
                var isChecked = !this.excludedEntryKeys.Contains(move.EntryKey);
                ImGui.BeginDisabled(orgRunning);
                if (ImGui.Checkbox("##mChk"u8, ref isChecked))
                {
                    if (isChecked)
                    {
                        this.excludedEntryKeys.Remove(move.EntryKey);
                    }
                    else
                    {
                        this.excludedEntryKeys.Add(move.EntryKey);
                    }
                }

                ImGui.EndDisabled();
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorDanger, "满仓");
            }

            // 2. 物品
            ImGui.TableNextColumn();
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, move.IconId, move.IsHq, 18f);
            ImGui.SameLine(0f, 6f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(move.DisplayName);

            // 3. 品质
            ImGui.TableNextColumn();
            UiFormat.DrawColoredText(move.IsHq ? UiFormat.ColorHq : UiFormat.ColorMuted, move.IsHq ? "HQ" : "NQ");

            // 4. 数量
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{move.TotalQuantity} ({move.SourceSlotCount}格)");

            // 5. 命中规则
            ImGui.TableNextColumn();
            UiFormat.DrawColoredText(UiFormat.ColorGold, move.MatchedRuleName);

            // 6. 搬运路线
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{move.SourceName} → {move.TargetRetainerName}");

            // 7. 预计状态
            ImGui.TableNextColumn();
            switch (move.Effect)
            {
                case OrganizationMoveEffect.StackIntoExisting:
                    UiFormat.DrawColoredText(UiFormat.ColorSuccess, "直接叠加 (+0格)");
                    break;
                case OrganizationMoveEffect.UseEmptySlot:
                    UiFormat.DrawColoredText(UiFormat.ColorAccent, $"新占 +{move.EstimatedNewTargetSlots} 格");
                    break;
                default:
                    UiFormat.DrawColoredText(UiFormat.ColorDanger, $"目标满仓 (需 {move.EstimatedNewTargetSlots} 格)");
                    break;
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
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

        var displayName = !string.IsNullOrEmpty(meta.Name) ? meta.Name : $"物品 #{itemId}";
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
            applied.ManualNote);
    }

    private static bool DrawToggleChip(string label, bool active)
    {
        if (active)
        {
            UiFormat.PushGoldButtonStyle();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.18f, 0.19f, 0.22f, 0.85f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.26f, 0.28f, 0.32f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.22f, 0.24f, 0.28f, 1.0f));
        }

        var clicked = ImGui.SmallButton(label);
        if (active)
        {
            UiFormat.PopButtonStyle();
        }
        else
        {
            ImGui.PopStyleColor(3);
        }

        return clicked;
    }
}
