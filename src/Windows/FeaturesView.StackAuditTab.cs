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

internal sealed partial class FeaturesView
{
    private void DrawStackAuditTab(StackFragmentationReport report)
    {
        var inventory = this.plugin.Inventory;
        var stackMerge = this.plugin.StackMerge;
        var snapshot = inventory.CurrentSnapshot;

        ImGui.TextWrapped(
            "检查背包、雇员仓库、陆行鸟包和高级陆行鸟包中的同类物品。勾选后可自动合并，也可以只取回背包。混有 NQ 和 HQ 的材料可选择降低品质后合并。");

        if (snapshot is null)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "正在等待角色登录并读取库存。");
            return;
        }

        // 实时清理已合并/不再存在或已不再符合降质资格的勾选项与自定义目标
        var validMergeKeys = new HashSet<(uint ItemId, bool? IsHq)>();
        foreach (var g in report.MergeableGroups)
        {
            if (g.IsAutoMergeSupported && g.IsHq.HasValue)
            {
                validMergeKeys.Add((g.ItemId, g.IsHq.Value));
            }
        }

        if (this.allowLowerQualityMerge)
        {
            foreach (var g in report.MixedQualityGroups)
            {
                if (this.IsMixedGroupEligibleForLowerQuality(g, out _, out _))
                {
                    validMergeKeys.Add((g.ItemId, null));
                }
            }
        }

        this.selectedMergeKeys.RemoveWhere(k => !validMergeKeys.Contains(k));
        foreach (var staleKey in this.targetLocationOverrides.Keys.Where(k => !validMergeKeys.Contains(k)).ToList())
        {
            this.targetLocationOverrides.Remove(staleKey);
        }

        // 计算过滤后统计，避免仅看制作材料时顶部摘要与列表割裂
        var baseIssues = this.auditOnlyCraftingMaterials
            ? report.AllIssues.Where(g => this.plugin.Knowledge.GetProfile(g.ItemId).IsMaterialInScope).ToList()
            : report.AllIssues.ToList();

        var crossGroups = baseIssues.Count(static g => g.IssueKind == StackAuditIssueKind.CrossLocationFragmented);
        var sameGroups = baseIssues.Count(static g => g.IssueKind == StackAuditIssueKind.SameLocationFragmented);
        var mergeSaveSlots = baseIssues
            .Where(static g => g.IssueKind != StackAuditIssueKind.MixedQualitySplit)
            .Sum(static g => g.SaveableSlots);
        var mixedGroups = baseIssues.Count(static g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit);
        var mixedExtraSlots = baseIssues
            .Where(static g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit)
            .Sum(static g => g.SaveableSlots);

        var scopeLabel = this.auditOnlyCraftingMaterials ? "制作材料" : "全部物品";
        UiFormat.DrawColoredText(
            mergeSaveSlots > 0 ? UiFormat.ColorGold : UiFormat.ColorSuccess,
            $"{scopeLabel}：分散在不同位置的有 {crossGroups} 组，同一位置分成多组的有 {sameGroups} 组，合并可节省 {mergeSaveSlots} 格。另有 {mixedGroups} 种材料同时持有 NQ 和 HQ，降低品质后合并可再节省 {mixedExtraSlots} 格。");
        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.BeginDisabled(stackMerge.IsRunning);
        if (ImGui.SmallButton("重新扫描##auditRefresh"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        // 第 1 行独立筛选：搜索 / 体检类型 / 涉及范围
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(176f));
        ImGui.InputTextWithHint("##auditSearch"u8, "名称或 ID..."u8, ref this.auditSearchText, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("合并类型：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(146f));
        var kindLabel = this.auditKindFilter switch
        {
            1 => "分散在不同位置",
            2 => "同一位置分成多组",
            3 => "同时持有 NQ 和 HQ",
            _ => "全部类型",
        };
        if (ImGui.BeginCombo("##auditKind"u8, kindLabel))
        {
            if (ImGui.Selectable("全部类型"u8, this.auditKindFilter == 0))
            {
                this.auditKindFilter = 0;
            }

            if (ImGui.Selectable("分散在不同位置"u8, this.auditKindFilter == 1))
            {
                this.auditKindFilter = 1;
            }

            if (ImGui.Selectable("同一位置分成多组"u8, this.auditKindFilter == 2))
            {
                this.auditKindFilter = 2;
            }

            if (ImGui.Selectable("同时持有 NQ 和 HQ"u8, this.auditKindFilter == 3))
            {
                this.auditKindFilter = 3;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("存放位置：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(128f));
        var scopeFilterLabel = this.auditScopeFilter switch
        {
            (int)InventoryScope.Retainer => "含雇员仓库",
            (int)InventoryScope.PlayerBag => "含玩家背包",
            (int)InventoryScope.SaddleBag => "含陆行鸟包",
            (int)InventoryScope.PremiumSaddleBag => "含高级陆行鸟包",
            _ => "全部范围",
        };
        if (ImGui.BeginCombo("##auditScope"u8, scopeFilterLabel))
        {
            if (ImGui.Selectable("全部范围"u8, this.auditScopeFilter == -1))
            {
                this.auditScopeFilter = -1;
            }

            if (ImGui.Selectable("含雇员仓库"u8, this.auditScopeFilter == (int)InventoryScope.Retainer))
            {
                this.auditScopeFilter = (int)InventoryScope.Retainer;
            }

            if (ImGui.Selectable("含玩家背包"u8, this.auditScopeFilter == (int)InventoryScope.PlayerBag))
            {
                this.auditScopeFilter = (int)InventoryScope.PlayerBag;
            }

            if (ImGui.Selectable("含陆行鸟包"u8, this.auditScopeFilter == (int)InventoryScope.SaddleBag))
            {
                this.auditScopeFilter = (int)InventoryScope.SaddleBag;
            }

            if (ImGui.Selectable("含高级陆行鸟包"u8, this.auditScopeFilter == (int)InventoryScope.PremiumSaddleBag))
            {
                this.auditScopeFilter = (int)InventoryScope.PremiumSaddleBag;
            }

            ImGui.EndCombo();
        }

        // 第 2 行：排序 / 仅显示制作材料 / 重置筛选
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(132f));
        var sortLabel = this.auditSortField switch
        {
            1 => "按存放位置数量",
            2 => "按总数量",
            3 => "按物品名称",
            _ => "按可省格数",
        };
        if (ImGui.BeginCombo("##auditSort"u8, sortLabel))
        {
            if (ImGui.Selectable("按可省格数"u8, this.auditSortField == 0))
            {
                this.auditSortField = 0;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按存放位置数量"u8, this.auditSortField == 1))
            {
                this.auditSortField = 1;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按总数量"u8, this.auditSortField == 2))
            {
                this.auditSortField = 2;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按物品名称"u8, this.auditSortField == 3))
            {
                this.auditSortField = 3;
                this.auditSortDescending = false;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button(this.auditSortDescending ? "降序 ▼##auditDir"u8 : "升序 ▲##auditDir"u8))
        {
            this.auditSortDescending = !this.auditSortDescending;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        ImGui.Checkbox("仅显示制作材料##auditOnlyMat"u8, ref this.auditOnlyCraftingMaterials);

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        if (ImGui.Button("重置筛选##auditReset"u8))
        {
            this.auditSearchText = string.Empty;
            this.auditKindFilter = 0;
            this.auditScopeFilter = -1;
            this.auditOnlyCraftingMaterials = true;
        }

        // 执行过滤与排序
        IEnumerable<StackMergeGroup> query = baseIssues;
        var term = this.auditSearchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(g =>
                g.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || g.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal));
        }

        query = this.auditKindFilter switch
        {
            1 => query.Where(static g => g.IssueKind == StackAuditIssueKind.CrossLocationFragmented),
            2 => query.Where(static g => g.IssueKind == StackAuditIssueKind.SameLocationFragmented),
            3 => query.Where(static g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit),
            _ => query,
        };

        if (this.auditScopeFilter >= 0 && Enum.IsDefined((InventoryScope)this.auditScopeFilter))
        {
            var targetScope = (InventoryScope)this.auditScopeFilter;
            query = query.Where(g => g.InvolvedScopes.Contains(targetScope));
        }

        var visible = query.ToList();
        visible.Sort((a, b) =>
        {
            var cmp = this.auditSortField switch
            {
                1 => a.DistinctLocationCount.CompareTo(b.DistinctLocationCount),
                2 => a.TotalQuantity.CompareTo(b.TotalQuantity),
                3 => StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName),
                _ => a.SaveableSlots.CompareTo(b.SaveableSlots),
            };
            if (cmp != 0)
            {
                return this.auditSortDescending ? -cmp : cmp;
            }

            cmp = b.SaveableSlots.CompareTo(a.SaveableSlots);
            return cmp != 0 ? cmp : StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        // 构造当前勾选的待合并请求列表（若同物品已选降质合并，则由降质合并统一处理其 NQ+HQ，避免重复条目）
        var selectedRequests = new List<StackMergeItemRequest>();
        var selectedLowerPreviewRows = new List<LowerQualityConfirmPreviewRow>();
        var selectedMixedItemIds = new HashSet<uint>();
        var selectedSaveSlots = 0;

        if (this.allowLowerQualityMerge)
        {
            foreach (var group in report.MixedQualityGroups)
            {
                if (!this.selectedMergeKeys.Contains((group.ItemId, null)))
                {
                    continue;
                }

                if (!this.IsMixedGroupEligibleForLowerQuality(group, out var usage, out _))
                {
                    continue;
                }

                var req = this.BuildMergeRequest(group, lowerQualityToNq: true);
                var totalSave = Math.Max(group.SaveableSlots, group.CurrentSlotCount - group.MinSlotsNeeded);
                selectedRequests.Add(req);
                selectedMixedItemIds.Add(group.ItemId);
                selectedSaveSlots += totalSave;
                selectedLowerPreviewRows.Add(new LowerQualityConfirmPreviewRow(
                    group.ItemId,
                    group.IconId,
                    group.DisplayName,
                    usage.MaxExpansionBand,
                    group.HqQuantity,
                    group.HqSlotCount,
                    group.NqQuantity,
                    group.NqSlotCount,
                    totalSave,
                    req.Target.DisplayName));
            }
        }

        foreach (var group in report.MergeableGroups)
        {
            if (!group.IsAutoMergeSupported || !group.IsHq.HasValue)
            {
                continue;
            }

            if (selectedMixedItemIds.Contains(group.ItemId))
            {
                continue;
            }

            var key = (group.ItemId, (bool?)group.IsHq.Value);
            if (!this.selectedMergeKeys.Contains(key))
            {
                continue;
            }

            selectedRequests.Add(this.BuildMergeRequest(group, lowerQualityToNq: false));
            selectedSaveSlots += group.SaveableSlots;
        }

        ImGui.Separator();

        // 老版本降质合并可选开关行（默认关闭 + 强制二次确认）
        ImGui.BeginDisabled(stackMerge.IsRunning);
        if (ImGui.Checkbox("允许旧版本材料降低品质后合并##mergeAllowLowerQ"u8, ref this.allowLowerQualityMerge))
        {
            if (!this.allowLowerQualityMerge)
            {
                this.selectedMergeKeys.RemoveWhere(static k => !k.IsHq.HasValue);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(
                "勾选后，可选择同时持有 NQ 和 HQ 的旧版本材料。\n"
                + "未满一组的 HQ 材料会降为 NQ 后合并。降低品质后无法恢复。\n"
                + "• 永久保护的材料保留原品质。\n"
                + "• 每组已满 999 件的 HQ 材料保留原品质。\n"
                + "• 开始合并前，请核对材料清单并勾选确认。");
        }

        if (this.allowLowerQualityMerge)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(12f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("版本范围：");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(178f));
            if (ImGui.BeginCombo("##mergeLowerScope"u8, StackMergePlanner.GetLowerQualityScopeLabel(this.lowerQualityScope)))
            {
                foreach (var scopeOpt in Enum.GetValues<LowerQualityExpansionScope>())
                {
                    if (ImGui.Selectable(
                            $"{StackMergePlanner.GetLowerQualityScopeLabel(scopeOpt)}###lqScope_{(int)scopeOpt}",
                            this.lowerQualityScope == scopeOpt))
                    {
                        this.lowerQualityScope = scopeOpt;
                    }
                }

                ImGui.EndCombo();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("默认可选择 2.x 至 6.x 配方使用的材料。");
            }
        }

        ImGui.EndDisabled();

        // 合并助手快捷勾选行
        var bagEmptySlots = stackMerge.GetLivePlayerBagEmptySlots();
        var visibleMergeable = visible.Where(static g => g.IsAutoMergeSupported && g.IsHq.HasValue).ToList();
        var visibleEligibleMixed = this.allowLowerQualityMerge
            ? visible.Where(g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit && this.IsMixedGroupEligibleForLowerQuality(g, out _, out _)).ToList()
            : [];
        ImGui.BeginDisabled(stackMerge.IsRunning);
        if (ImGui.SmallButton("全选可合并物品##mergeSelectAll"u8))
        {
            foreach (var g in visibleMergeable)
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅选不同位置##mergeSelectCross"u8))
        {
            this.selectedMergeKeys.Clear();
            foreach (var g in visibleMergeable.Where(static x => x.IssueKind == StackAuditIssueKind.CrossLocationFragmented))
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅选同一位置##mergeSelectSame"u8))
        {
            this.selectedMergeKeys.Clear();
            foreach (var g in visibleMergeable.Where(static x => x.IssueKind == StackAuditIssueKind.SameLocationFragmented))
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        if (this.allowLowerQualityMerge)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.BeginDisabled(visibleEligibleMixed.Count == 0);
            if (ImGui.SmallButton($"勾选可降低品质的材料 ({visibleEligibleMixed.Count})##mergeSelectMixed"))
            {
                foreach (var g in visibleEligibleMixed)
                {
                    this.selectedMergeKeys.Add((g.ItemId, null));
                }
            }

            ImGui.EndDisabled();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("取消全部勾选##mergeClear"u8))
        {
            this.selectedMergeKeys.Clear();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        var lowerCountText = selectedLowerPreviewRows.Count > 0
            ? $"，需降低品质的有 {selectedLowerPreviewRows.Count} 种"
            : string.Empty;
        UiFormat.DrawColoredText(
            selectedRequests.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            $"已选 {selectedRequests.Count} 项，预计节省 {selectedSaveSlots} 格{lowerCountText} | 背包空位 {bagEmptySlots} 格");

        // 合并助手执行按钮与半自动选项行
        var canStartMerge = stackMerge.CanStart(selectedRequests, out var mergeBlockedReason);
        ImGui.BeginDisabled(!canStartMerge);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("自动合并所选物品##mergeFullBtn"u8))
        {
            this.LaunchOrConfirmMerge(
                StackMergeMode.FullConsolidate,
                selectedRequests,
                selectedLowerPreviewRows,
                openTargetRetainerAfterRetrieve: false);
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStartMerge
                ? "先合并背包中的物品，再从各雇员处取回零散物品，分批存入指定仓库。涉及降低品质时会弹出确认清单。"
                : mergeBlockedReason);
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.BeginDisabled(!canStartMerge);
        if (ImGui.Button("仅取回背包##mergeRetrieveBtn"u8))
        {
            this.LaunchOrConfirmMerge(
                StackMergeMode.RetrieveToBagOnly,
                selectedRequests,
                selectedLowerPreviewRows,
                this.plugin.Configuration.MergeOpenTargetAfterRetrieve);
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStartMerge
                ? "从各雇员处取回零散物品，在背包内合并。涉及降低品质时会弹出确认清单。"
                : mergeBlockedReason);
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.BeginDisabled(!stackMerge.IsRunning);
        if (ImGui.Button("停止合并##mergeStopBtn"u8))
        {
            stackMerge.Stop();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.BeginDisabled(stackMerge.IsRunning);
        var openTarget = this.plugin.Configuration.MergeOpenTargetAfterRetrieve;
        if (ImGui.Checkbox("取回后打开雇员仓库##mergeOpenTarget"u8, ref openTarget))
        {
            this.plugin.Configuration.MergeOpenTargetAfterRetrieve = openTarget;
            this.plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("选择「仅取回背包」后，自动打开预计存入材料最多的雇员仓库，方便核对。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        var includeBag = this.plugin.Configuration.MergeIncludePlayerBagPartials;
        if (ImGui.Checkbox("同时存入背包中的零散物品##mergeIncludeBag"u8, ref includeBag))
        {
            this.plugin.Configuration.MergeIncludePlayerBagPartials = includeBag;
            this.plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("合并到雇员仓库时，将背包中同类且未满一组的物品一起存入。");
        }

        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(this.lastMergeError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastMergeError);
        }

        if (stackMerge.IsRunning)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, stackMerge.CurrentStepDescription);
            var progressLabel = stackMerge.LoweredStacksCount > 0
                ? $"已降低 {stackMerge.LoweredStacksCount} 组物品的品质，已移动 {stackMerge.CompletedMoves} 次，已腾出 {stackMerge.ActualSlotsSaved} 格"
                : $"已移动 {stackMerge.CompletedMoves} 次，已腾出 {stackMerge.ActualSlotsSaved} 格";
            ImGui.ProgressBar(
                stackMerge.Progress,
                new Vector2(-1f, UiTheme.Scaled(18f)),
                progressLabel);
        }
        else if (stackMerge.Status != StackMergeStatus.Idle)
        {
            var statusColor = UiFormat.GetTaskStatusColor(stackMerge.Status);
            UiFormat.DrawColoredTextWrapped(statusColor, $"上次合并：{stackMerge.LastSummaryMessage}");
            if (stackMerge.SkippedDetails.Count > 0)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"合并提示和跳过详情（{stackMerge.SkippedDetails.Count}）：{string.Join("；", stackMerge.SkippedDetails.Take(3))}{(stackMerge.SkippedDetails.Count > 3 ? "……请在「批量任务状态」查看详情。" : string.Empty)}");
            }
        }

        ImGui.Separator();

        if (visible.Count == 0)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorSuccess,
                baseIssues.Count == 0
                    ? "当前范围内没有可合并的物品。"
                    : "没有符合筛选条件的物品。");
            this.DrawLowerQualityConfirmModal();
            return;
        }

        this.DrawStackAuditTable(visible);
    }

    private bool IsMixedGroupEligibleForLowerQuality(
        StackMergeGroup group,
        out MaterialUsageSummary usage,
        out string blockedReason)
    {
        var profile = this.plugin.Knowledge.GetProfile(group.ItemId);
        usage = profile.Usage;
        var isProtected = this.plugin.ManualOverrides.IsProtected(group.ItemId);
        return StackMergePlanner.IsEligibleForLowerQuality(
            usage.MaxExpansionBand,
            this.lowerQualityScope,
            isProtected,
            this.plugin.Knowledge.IsReady,
            out blockedReason);
    }

    private void LaunchOrConfirmMerge(
        StackMergeMode mode,
        List<StackMergeItemRequest> requests,
        List<LowerQualityConfirmPreviewRow> lowerPreviewRows,
        bool openTargetRetainerAfterRetrieve)
    {
        if (lowerPreviewRows.Count > 0)
        {
            this.pendingMergeMode = mode;
            this.pendingOpenTargetAfterRetrieve = openTargetRetainerAfterRetrieve;
            this.pendingMergeRequests = requests.ToList();
            this.pendingLowerPreviewRows = lowerPreviewRows.ToList();
            this.lowerQualityConfirmAcknowledged = false;
            this.requestLowerQualityConfirmPopup = true;
            this.lowerQualityConfirmPopupOpen = true;
            return;
        }

        this.lastMergeError = this.plugin.StackMerge.TryStart(
            mode,
            requests,
            openTargetRetainerAfterRetrieve,
            out var err)
            ? null
            : err;
    }

    private StackMergeTarget ResolveTargetForGroup(StackMergeGroup group)
    {
        var key = (group.ItemId, group.IsHq);
        if (this.targetLocationOverrides.TryGetValue(key, out var overrideKey))
        {
            if (string.Equals(overrideKey, "bag", StringComparison.Ordinal))
            {
                return new StackMergeTarget(InventoryScope.PlayerBag, "bag", null, "背包");
            }

            var matched = group.Locations.FirstOrDefault(
                l => string.Equals(l.BaseLocationKey, overrideKey, StringComparison.Ordinal));
            if (matched is not null)
            {
                return new StackMergeTarget(matched.Scope, matched.BaseLocationKey, matched.RetainerKey, matched.BaseLocationName);
            }
        }

        var recommended = group.Locations.FirstOrDefault(
            l => string.Equals(l.BaseLocationKey, group.RecommendedTargetKey, StringComparison.Ordinal))
            ?? group.Locations[0];
        return new StackMergeTarget(recommended.Scope, recommended.BaseLocationKey, recommended.RetainerKey, recommended.BaseLocationName);
    }

    private StackMergeItemRequest BuildMergeRequest(StackMergeGroup group, bool lowerQualityToNq)
    {
        var target = this.ResolveTargetForGroup(group);
        var saveSlots = lowerQualityToNq
            ? Math.Max(group.SaveableSlots, group.CurrentSlotCount - group.MinSlotsNeeded)
            : group.SaveableSlots;
        return new StackMergeItemRequest(
            group.ItemId,
            group.DisplayName,
            lowerQualityToNq ? false : group.IsHq == true,
            group.StackSize,
            target,
            group.Locations,
            saveSlots,
            this.plugin.Configuration.MergeIncludePlayerBagPartials,
            lowerQualityToNq);
    }
}
