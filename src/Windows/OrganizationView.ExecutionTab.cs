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
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        this.autoBell.Draw(this.plugin);
        var exec = this.plugin.RetainerOrganization;

        // 第 1 行：独立整理来源复选框 + 快捷预设
        var availableMask = GetAvailableSourceMask(storageTargets);
        var effectiveSources = this.activeSourceScopes & availableMask;

        ImGui.BeginDisabled(exec.IsRunning);
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, "整理来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(6f));

        this.DrawSourceScopeCheckbox("玩家背包##orgSrcBag", OrganizationSourceScopes.PlayerBag, availableMask, ref effectiveSources);
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        this.DrawSourceScopeCheckbox("陆行鸟鞍囊##orgSrcSaddle", OrganizationSourceScopes.SaddleBag, availableMask, ref effectiveSources, "尚未读取到陆行鸟鞍囊。");
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        this.DrawSourceScopeCheckbox("高级陆行鸟鞍囊##orgSrcPremSaddle", OrganizationSourceScopes.PremiumSaddleBag, availableMask, ref effectiveSources, "当前角色未开通高级陆行鸟鞍囊。");
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        this.DrawSourceScopeCheckbox("雇员仓库##orgSrcRetainer", OrganizationSourceScopes.Retainer, availableMask, ref effectiveSources, "请先通过传唤铃读取或扫描雇员列表。");

        UiFormat.DrawInlineVerticalDivider(UiTheme.Scaled(10f));

        var isBagOnly = effectiveSources == OrganizationSourceScopes.PlayerBag;
        if (isBagOnly)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.SmallButton("仅背包归位##orgModeBag"u8))
        {
            this.activeSourceScopes = OrganizationSourceScopes.PlayerBag;
            effectiveSources = this.activeSourceScopes & availableMask;
            this.ResetSelection();
        }

        if (isBagOnly)
        {
            UiFormat.PopButtonStyle();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        var isAllSelected = availableMask != OrganizationSourceScopes.None && effectiveSources == availableMask;
        if (isAllSelected && !isBagOnly)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.SmallButton("一键全选##orgModeAll"u8))
        {
            this.activeSourceScopes = OrganizationSourceScopes.All;
            effectiveSources = this.activeSourceScopes & availableMask;
            this.ResetSelection();
        }

        if (isAllSelected && !isBagOnly)
        {
            UiFormat.PopButtonStyle();
        }

        ImGui.EndDisabled();

        if (effectiveSources == OrganizationSourceScopes.None)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "请至少勾选一个整理来源以预览待移动物品。");
        }
        else
        {
            var sourceLabel = OrganizationSourceScopesHelper.FormatLabel(effectiveSources);
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                isBagOnly
                    ? "将玩家背包中符合分仓规则的物品存入对应的仓库。"
                    : $"按分仓规则检查{sourceLabel}中的物品，将需要归位或放错位置的物品移到对应的仓库。");
        }

        if (!this.hasAssignedRules)
        {
            ImGui.Separator();
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "请在「分仓规则与仓库分配」中启用分仓规则，并为规则分配可用的仓库。");
            return;
        }

        // 确保按最新模式更新基础计划
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "正在读取材料用途，完成后会自动更新分仓结果。");
        }

        this.EnsurePlansFresh(charKey, snapshot, storageTargets, rules);

        this.EnsureSelectionFresh(snapshot, storageTargets, rules);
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
        var ruleFilterLabel = "全部分仓规则";
        for (var i = 0; this.moveRuleFilterId.Length > 0 && i < rules.Count; i++)
        {
            if (rules[i].RuleId == this.moveRuleFilterId)
            {
                ruleFilterLabel = this.FormatRuleTitle(rules[i]);
                break;
            }
        }

        if (ImGui.BeginCombo("##orgMoveRuleF"u8, ruleFilterLabel))
        {
            if (ImGui.Selectable("全部分仓规则"u8, string.IsNullOrEmpty(this.moveRuleFilterId)))
            {
                this.moveRuleFilterId = string.Empty;
            }

            foreach (var r in rules)
            {
                if (ImGui.Selectable($"{this.FormatRuleTitle(r)}##rf_{r.RuleId}", string.Equals(this.moveRuleFilterId, r.RuleId, StringComparison.Ordinal)))
                {
                    this.moveRuleFilterId = r.RuleId;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(136f));
        var targetFilterLabel = "全部目标仓库";
        for (var i = 0; this.moveTargetFilterKey.Length > 0 && i < storageTargets.Count; i++)
        {
            if (storageTargets[i].StorageKey == this.moveTargetFilterKey)
            {
                targetFilterLabel = storageTargets[i].Name;
                break;
            }
        }

        if (ImGui.BeginCombo("##orgMoveTargetF"u8, targetFilterLabel))
        {
            if (ImGui.Selectable("全部目标仓库"u8, string.IsNullOrEmpty(this.moveTargetFilterKey)))
            {
                this.moveTargetFilterKey = string.Empty;
            }

            foreach (var target in storageTargets)
            {
                var kindTag = target.IsSaddleBag ? "[鞍囊] " : string.Empty;
                if (ImGui.Selectable($"{kindTag}{target.Name}##tf_{target.StorageKey}", string.Equals(this.moveTargetFilterKey, target.StorageKey, StringComparison.Ordinal)))
                {
                    this.moveTargetFilterKey = target.StorageKey;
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
        if (ImGui.SmallButton("全选当前列表##orgSelAll"u8))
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
        if (ImGui.SmallButton("取消勾选当前列表##orgSelNone"u8))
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
        ImGui.Checkbox("完成后自动整理有变动的仓库##orgAutoSortOpt"u8, ref this.orgAutoSortOption);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("移动完成后，按游戏默认顺序整理雇员仓库。");
        }

        ImGui.EndDisabled();
        var bagEmpty = exec.GetLivePlayerBagEmptySlots();
        string blockedReason;
        bool canStart;
        if (effectiveSources == OrganizationSourceScopes.None)
        {
            canStart = false;
            blockedReason = "请至少勾选一个整理来源。";
        }
        else
        {
            canStart = exec.CanStart(selectedMoves, out blockedReason);
        }

        ImGui.BeginDisabled(!canStart);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button(this.cachedStartLabel))
        {
            var execMode = OrganizationSourceScopesHelper.ToPlanMode(effectiveSources);
            this.lastExecError = exec.TryStart(execMode, selectedMoves, out var err, this.orgAutoSortOption) ? null : err;
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStart
                ? "打开雇员列表后开始移动材料。优先合并同类物品，仓库装满后继续存入同一规则下的下一名雇员仓库。"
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
                $"已移动 {exec.CompletedMoves} 次（合并到已有物品 {exec.StackedSaves} 次）");
        }
        else if (exec.Status != OrganizationExecStatus.Idle)
        {
            var color = UiFormat.GetTaskStatusColor(exec.Status);
            UiFormat.DrawColoredTextWrapped(color, $"上次结果：{exec.LastSummaryMessage}");
            UiFormat.DrawSkippedDetailsPanel("跳过详情和提示", exec.SkippedDetails, "StockMateOrgExecSkipped", UiFormat.ColorWarning);
        }

        ImGui.Separator();

        if (visibleMoves.Count == 0)
        {
            if (effectiveSources == OrganizationSourceScopes.None)
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, "请至少勾选一个整理来源以预览待移动物品。");
            }
            else
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorSuccess,
                    this.cachedFullPlan.Moves.Count == 0
                        ? (isBagOnly
                            ? "玩家背包中没有符合分仓规则的制作材料。"
                            : $"所选来源（{OrganizationSourceScopesHelper.FormatLabel(effectiveSources)}）中符合分仓规则的材料都已存放在对应的仓库中。")
                        : "没有符合筛选条件的待移动物品。");
            }

            return;
        }

        this.DrawMovePreviewTable(visibleMoves, exec.IsRunning);
    }

    private void DrawSourceScopeCheckbox(
        string label,
        OrganizationSourceScopes flag,
        OrganizationSourceScopes availableMask,
        ref OrganizationSourceScopes effectiveSources,
        string? unavailableTooltip = null)
    {
        var available = (availableMask & flag) != 0;
        var isChecked = available && (effectiveSources & flag) != 0;
        ImGui.BeginDisabled(!available);
        if (ImGui.Checkbox(label, ref isChecked))
        {
            var next = isChecked ? (effectiveSources | flag) : (effectiveSources & ~flag);
            this.activeSourceScopes = next;
            effectiveSources = next & availableMask;
            this.ResetSelection();
        }

        ImGui.EndDisabled();
        if (!available && !string.IsNullOrEmpty(unavailableTooltip) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(unavailableTooltip);
        }
    }

    private void DrawCompactCapacityStrip()
    {
        var active = this.cachedCapacity;
        if (active.Count == 0)
        {
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, "仓库预计用量");
        var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / UiTheme.Scaled(240f)), 1, Math.Min(4, active.Count));
        if (!ImGui.BeginTable("##orgCapacity"u8, columns, ImGuiTableFlags.SizingStretchSame))
        {
            return;
        }

        foreach (var (p, text) in active)
        {
            ImGui.TableNextColumn();
            var nearFull = p.MaxSlots - p.ProjectedUsedSlots <= Math.Max(7, p.MaxSlots / 12);
            var color = p.IsOverCapacity
                ? UiFormat.ColorDanger
                : nearFull
                    ? UiFormat.ColorWarning
                    : p.IsSaddleBag
                        ? UiFormat.ColorSuccess
                        : UiFormat.ColorTextSoft;
            UiFormat.DrawColoredText(color, p.IsSaddleBag ? $"[鞍囊] {text}" : text);
            if (ImGui.IsItemHovered())
            {
                var kindLabel = p.Scope switch
                {
                    InventoryScope.SaddleBag => "陆行鸟鞍囊",
                    InventoryScope.PremiumSaddleBag => "高级陆行鸟鞍囊",
                    _ => "雇员仓库",
                };
                ImGui.SetTooltip(
                    $"仓库：{p.RetainerName}（{kindLabel}）\n分仓规则：{p.AssignedRuleName ?? "未分配"}\n当前已用：{p.CurrentUsedSlots} / {p.MaxSlots}\n预计腾出：{p.OutboundSlots} 格\n预计新增：{p.InboundNewSlots} 格，另有 {p.InboundStackedGroups} 项直接合并\n整理后预计使用：{p.ProjectedUsedSlots} / {p.MaxSlots}");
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
        ImGui.TableSetupColumn("分仓规则"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(168f));
        ImGui.TableSetupColumn("当前位置 → 存入位置"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(210f));
        ImGui.TableSetupColumn("预计结果"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(128f));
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
                UiFormat.DrawColoredText(UiFormat.ColorDanger, "已满");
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
                ImGui.SetTooltip($"点击鼠标左键复制物品名称：{move.DisplayName}");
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
                    UiFormat.DrawColoredText(UiFormat.ColorSuccess, "直接合并");
                    break;
                case OrganizationMoveEffect.UseEmptySlot:
                    UiFormat.DrawColoredText(UiFormat.ColorAccent, $"新增 {move.EstimatedNewTargetSlots} 格");
                    break;
                default:
                    UiFormat.DrawColoredText(UiFormat.ColorDanger, $"空位不足（需要 {move.EstimatedNewTargetSlots} 格）");
                    break;
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }
}
