using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class OrganizationView
{
    private void DrawExecutionTab(
        string charKey,
        CharacterInventorySnapshot snapshot,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        this.autoBell.Draw(this.plugin);
        var exec = this.plugin.RetainerOrganization;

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
            this.ResetSelection();
        }

        if (isBagMode)
        {
            UiFormat.PopButtonStyle();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (!isBagMode)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.Button("跨雇员自动重整（定期）##orgModeCross"u8))
        {
            this.activeMode = OrganizationPlanMode.CrossRetainerReorganize;
            this.ResetSelection();
        }

        if (!isBagMode)
        {
            UiFormat.PopButtonStyle();
        }

        if (!isBagMode)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(14f));
            ImGui.Checkbox("同时归位背包材料##orgIncBag"u8, ref this.includeBagInCrossRetainer);
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            isBagMode
                ? "仅处理玩家背包中的制作材料；未命中任何规则的材料默认留在背包不动。"
                : "找出全部雇员中放错规则的错位制作材料，按分仓规则分批安全搬家（已在正确规则雇员内的材料不动）。");

        if (!this.hasAssignedRules)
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

        this.EnsureSelectionFresh(snapshot, retainers, rules);
        var selectedMoves = this.cachedSelectedMoves;

        // 顶部紧凑预期占位预览条（随勾选实时变化！）
        ImGui.Separator();
        this.DrawCompactCapacityStrip();
        ImGui.Separator();

        // 筛选与勾选行
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("筛选：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(164f));
        ImGui.InputTextWithHint("##orgMoveSearch"u8, "物品名称或 ID..."u8, ref this.moveSearchText, 64);

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(150f));
        var ruleFilterLabel = "全部命中规则";
        for (var i = 0; this.moveRuleFilterId.Length > 0 && i < rules.Count; i++)
        {
            if (rules[i].RuleId == this.moveRuleFilterId)
            {
                ruleFilterLabel = rules[i].GetEffectiveTitle();
                break;
            }
        }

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

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(130f));
        var targetFilterLabel = "全部目标雇员";
        for (var i = 0; this.moveTargetFilterKey.Length > 0 && i < retainers.Count; i++)
        {
            if (retainers[i].RetainerKey == this.moveTargetFilterKey)
            {
                targetFilterLabel = retainers[i].Name;
                break;
            }
        }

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

        var filter = (this.cachedPlanVersion, this.moveSearchText, this.moveRuleFilterId, this.moveTargetFilterKey);
        if (this.cachedFilter != filter)
        {
            this.cachedVisibleMoves = this.FilterMoves(this.cachedFullPlan.Moves);
            this.cachedFilter = filter;
        }

        var visibleMoves = this.cachedVisibleMoves;

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.BeginDisabled(exec.IsRunning);
        if (ImGui.SmallButton("全选当前##orgSelAll"u8))
        {
            foreach (var move in visibleMoves)
            {
                if (move.CanExecute)
                {
                    this.SetSelected(move.EntryKey, true);
                }
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        if (ImGui.SmallButton("取消当前##orgSelNone"u8))
        {
            foreach (var move in visibleMoves)
            {
                if (move.CanExecute)
                {
                    this.SetSelected(move.EntryKey, false);
                }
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
        if (ImGui.Button(this.cachedStartLabel))
        {
            this.lastExecError = exec.TryStart(this.activeMode, selectedMoves, out var err, this.orgAutoSortOption) ? null : err;
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStart
                ? "在传唤铃界面自动执行安全移动（优先叠加已有未满组，满仓自动顺延同规则下一雇员；绝不丢弃、进行npc商店售卖或降质）。"
                : blockedReason);
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.BeginDisabled(!exec.IsRunning);
        if (ImGui.Button("停止整理##orgStopBtn"u8))
        {
            exec.Stop();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"当前背包空位：{bagEmpty} 格 | {this.cachedPlanSummary}");

        if (!string.IsNullOrEmpty(this.lastExecError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastExecError);
        }

        if (exec.IsRunning)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, exec.CurrentStepDescription);
            ImGui.ProgressBar(
                exec.Progress,
                new Vector2(-1f, UiTheme.Scaled(18f)),
                $"已移动 {exec.CompletedMoves} 次（叠加省格 {exec.StackedSaves} 次）");
        }
        else if (exec.Status != OrganizationExecStatus.Idle)
        {
            var color = UiFormat.GetTaskStatusColor(exec.Status);
            UiFormat.DrawColoredTextWrapped(color, $"上次结果：{exec.LastSummaryMessage}");
            UiFormat.DrawSkippedDetailsPanel("跳过 / 提示", exec.SkippedDetails, "StockMateOrgExecSkipped", UiFormat.ColorWarning);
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

    private void DrawCompactCapacityStrip()
    {
        var active = this.cachedCapacity;
        if (active.Count == 0)
        {
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, "雇员预期占位");
        var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / UiTheme.Scaled(240f)), 1, Math.Min(4, active.Count));
        if (!ImGui.BeginTable("##orgCapacity"u8, columns, ImGuiTableFlags.SizingStretchSame))
        {
            return;
        }

        foreach (var (p, text) in active)
        {
            ImGui.TableNextColumn();
            var color = p.IsOverCapacity
                ? UiFormat.ColorDanger
                : (p.ProjectedUsedSlots >= 160 ? UiFormat.ColorWarning : UiFormat.ColorTextSoft);
            UiFormat.DrawColoredText(color, text);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(
                    $"雇员：{p.RetainerName}\n归属规则：{p.AssignedRuleName ?? "未分配"}\n当前占格：{p.CurrentUsedSlots} / {p.MaxSlots}\n预计迁出：-{p.OutboundSlots} 格\n预计新占：+{p.InboundNewSlots} 格（另有 {p.InboundStackedGroups} 项直接叠加零新占）\n预期最终：{p.ProjectedUsedSlots} / {p.MaxSlots}");
            }

            UiFormat.DrawCapacityBar(p.CurrentUsedSlots, p.MaxSlots, p.ProjectedUsedSlots, 5f);
        }

        ImGui.EndTable();
    }

    private void DrawMovePreviewTable(IReadOnlyList<OrganizationMoveEntry> moves, bool orgRunning)
    {
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), ImGui.GetContentRegionAvail().Y);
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
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(50f));
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(196f));
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(48f));
        ImGui.TableSetupColumn("数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(72f));
        ImGui.TableSetupColumn("命中规则"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(168f));
        ImGui.TableSetupColumn("搬运路线（当前 → 目标）"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(210f));
        ImGui.TableSetupColumn("预计状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(128f));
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
                    this.SetSelected(move.EntryKey, isChecked);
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
            UiFormat.TryCopyItemNameOnClick(move.DisplayName);
            var iconHovered = ImGui.IsItemHovered();
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(move.DisplayName);
            UiFormat.TryCopyItemNameOnClick(move.DisplayName);
            if (iconHovered || ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"左键点击复制：{move.DisplayName}");
            }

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
}
