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
            "扫描当前角色已缓存的全部雇员仓库、玩家背包、陆行鸟包与高级陆行鸟包，精确找出可合并省格的分散堆叠与 NQ+HQ 双占格物品；勾选可合并条目后可一键跨雇员自动合并，或仅取回零散堆叠到背包并打开主存雇员交由你核对（默认纯无损移动；老版本 NQ+HQ 双占格可按需开启下方带二次确认的「降低品质后合并」）。");

        if (snapshot is null)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "等待角色登录并读取库存快照。");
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

        var scopeLabel = this.auditOnlyCraftingMaterials ? "制作材料范围" : "全部物品范围";
        UiFormat.DrawColoredText(
            mergeSaveSlots > 0 ? UiFormat.ColorGold : UiFormat.ColorSuccess,
            $"体检汇总（{scopeLabel}）：跨处分散 {crossGroups} 组 + 同容器碎格 {sameGroups} 组，合并预计立省 {mergeSaveSlots} 格；另有 NQ+HQ 双占格 {mixedGroups} 种（降质合并可再省 {mixedExtraSlots} 格）。");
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
        ImGui.TextUnformatted("体检类型：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(146f));
        var kindLabel = this.auditKindFilter switch
        {
            1 => "跨容器/跨雇员分散",
            2 => "同容器内碎格",
            3 => "NQ+HQ 双占格",
            _ => "全部体检项",
        };
        if (ImGui.BeginCombo("##auditKind"u8, kindLabel))
        {
            if (ImGui.Selectable("全部体检项"u8, this.auditKindFilter == 0))
            {
                this.auditKindFilter = 0;
            }

            if (ImGui.Selectable("跨容器/跨雇员分散"u8, this.auditKindFilter == 1))
            {
                this.auditKindFilter = 1;
            }

            if (ImGui.Selectable("同容器内碎格"u8, this.auditKindFilter == 2))
            {
                this.auditKindFilter = 2;
            }

            if (ImGui.Selectable("NQ+HQ 双占格"u8, this.auditKindFilter == 3))
            {
                this.auditKindFilter = 3;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("涉及范围：");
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
            1 => "按分布处数",
            2 => "按总数量",
            3 => "按名称顺序",
            _ => "按可省格数",
        };
        if (ImGui.BeginCombo("##auditSort"u8, sortLabel))
        {
            if (ImGui.Selectable("按可省格数"u8, this.auditSortField == 0))
            {
                this.auditSortField = 0;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按分布处数"u8, this.auditSortField == 1))
            {
                this.auditSortField = 1;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按总数量"u8, this.auditSortField == 2))
            {
                this.auditSortField = 2;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按名称顺序"u8, this.auditSortField == 3))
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
        if (ImGui.Checkbox("允许老版本材料降低品质后合并（不可逆，需二次确认）##mergeAllowLowerQ"u8, ref this.allowLowerQualityMerge))
        {
            if (!this.allowLowerQualityMerge)
            {
                this.selectedMergeKeys.RemoveWhere(static k => !k.IsHq.HasValue);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(
                "默认关闭。开启后可勾选符合版本范围且未加入白名单永久保护的「NQ+HQ 双占格」老版本材料，\n"
                + "将未满 HQ 堆叠降为 NQ 再合并，直接把双占格减半。\n"
                + "• 永久保护白名单物品硬拦截禁止降质；\n"
                + "• 单格已满 999 的 HQ 满组绝不降质；\n"
                + "• 点击合并执行前必定弹出二次确认清单并要求手动勾选确认。");
        }

        if (this.allowLowerQualityMerge)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(12f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("降质范围：");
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
                ImGui.SetTooltip("默认仅允许 2.x~6.x 老版本材料参与降质，排除当前 7.x 材料与无配方版本信息项。");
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
        if (ImGui.SmallButton("全选当前可合并##mergeSelectAll"u8))
        {
            foreach (var g in visibleMergeable)
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅选跨处分散##mergeSelectCross"u8))
        {
            this.selectedMergeKeys.Clear();
            foreach (var g in visibleMergeable.Where(static x => x.IssueKind == StackAuditIssueKind.CrossLocationFragmented))
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅选同容器碎格##mergeSelectSame"u8))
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
            if (ImGui.SmallButton($"勾选可降质老材料 ({visibleEligibleMixed.Count})##mergeSelectMixed"))
            {
                foreach (var g in visibleEligibleMixed)
                {
                    this.selectedMergeKeys.Add((g.ItemId, null));
                }
            }

            ImGui.EndDisabled();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("清空勾选##mergeClear"u8))
        {
            this.selectedMergeKeys.Clear();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        var lowerCountText = selectedLowerPreviewRows.Count > 0
            ? $"，含降质 {selectedLowerPreviewRows.Count} 种"
            : string.Empty;
        UiFormat.DrawColoredText(
            selectedRequests.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            $"已选 {selectedRequests.Count} 项（预计立省 {selectedSaveSlots} 格{lowerCountText}） | 当前背包空位：{bagEmptySlots} 格");

        // 合并助手执行按钮与半自动选项行
        var canStartMerge = stackMerge.CanStart(selectedRequests, out var mergeBlockedReason);
        ImGui.BeginDisabled(!canStartMerge);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("一键自动合并选中项##mergeFullBtn"u8))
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
                ? "全自动合并：先原地整理背包碎格，再依次从源雇员取回零散未满堆叠并自动汇入目标雇员（背包满时自动分批中转；若勾选了降质项将先弹二次确认清单）。"
                : mergeBlockedReason);
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.BeginDisabled(!canStartMerge);
        if (ImGui.Button("仅取回至背包（半自动）##mergeRetrieveBtn"u8))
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
                ? "半自动分步模式：只把各源雇员上的零散堆叠取回并合并到玩家背包（若勾选降质项将先弹二次确认），不自动存入目标雇员。"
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
        if (ImGui.Checkbox("取回后打开主存雇员##mergeOpenTarget"u8, ref openTarget))
        {
            this.plugin.Configuration.MergeOpenTargetAfterRetrieve = openTarget;
            this.plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("仅在“仅取回至背包（半自动）”模式下生效：取回完成后自动打开待存入材料最多的主存雇员仓库并停在那里由你核对。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        var includeBag = this.plugin.Configuration.MergeIncludePlayerBagPartials;
        if (ImGui.Checkbox("同步汇入背包碎格##mergeIncludeBag"u8, ref includeBag))
        {
            this.plugin.Configuration.MergeIncludePlayerBagPartials = includeBag;
            this.plugin.SaveConfiguration();
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("当目标为雇员且玩家背包中也持有该材料的未满零散堆叠时，一并汇入目标雇员（背包原有满组始终受保护不会被误存）。");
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
                ? $"已降质 {stackMerge.LoweredStacksCount} 组，已移动 {stackMerge.CompletedMoves} 次，已腾出 {stackMerge.ActualSlotsSaved} 格"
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
                    $"提示 / 跳过（{stackMerge.SkippedDetails.Count}）：{string.Join("；", stackMerge.SkippedDetails.Take(3))}{(stackMerge.SkippedDetails.Count > 3 ? "……（完整明细见“批量任务状态”页）" : string.Empty)}");
            }
        }

        ImGui.Separator();

        if (visible.Count == 0)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorSuccess,
                baseIssues.Count == 0
                    ? "太整洁了！当前范围内未发现可合并省格的分散堆叠或 NQ+HQ 双占格物品。"
                    : "当前筛选条件下没有匹配的分散堆叠体检项。");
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
