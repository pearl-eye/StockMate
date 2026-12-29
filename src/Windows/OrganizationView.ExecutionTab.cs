using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;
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
        var exec = this.plugin.RetainerOrganization;
        var availableMask = this.GetAvailableSourceMask(storageTargets);
        var effectiveSources = this.selection.Sources & availableMask;

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, "整理来源：");

        this.DrawSourceScopeCheckbox("玩家背包##orgSrcBag", OrganizationSourceScopes.PlayerBag, availableMask, ref effectiveSources,
            "请先刷新背包库存。");
        this.DrawSourceScopeCheckbox("陆行鸟鞍囊##orgSrcSaddle", OrganizationSourceScopes.SaddleBag, availableMask, ref effectiveSources,
            storageTargets.FirstOrDefault(static t => t.Scope == InventoryScope.SaddleBag)?.UnavailableReason ?? "请先刷新陆行鸟鞍囊库存。");
        this.DrawSourceScopeCheckbox("高级陆行鸟鞍囊##orgSrcPremSaddle", OrganizationSourceScopes.PremiumSaddleBag, availableMask, ref effectiveSources,
            storageTargets.FirstOrDefault(static t => t.Scope == InventoryScope.PremiumSaddleBag)?.UnavailableReason ?? "当前角色无法使用高级陆行鸟鞍囊。");
        this.DrawSourceScopeCheckbox("雇员仓库##orgSrcRetainer", OrganizationSourceScopes.Retainer, availableMask, ref effectiveSources,
            "请先使用传唤铃扫描雇员仓库。");

        var buttonPadding = 2 * ImGui.GetStyle().FramePadding.X;
        SameLineIfFits(ImGui.CalcTextSize("仅选背包").X + buttonPadding, 10f);

        ImGui.BeginDisabled(!this.planningContext.PlayerBagReady);
        var isBagOnly = effectiveSources == OrganizationSourceScopes.PlayerBag;
        if (isBagOnly)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.SmallButton("仅选背包##orgModeBag"u8))
        {
            this.selection.Sources = OrganizationSourceScopes.PlayerBag;
            effectiveSources = this.selection.Sources & availableMask;
        }

        if (isBagOnly)
        {
            UiFormat.PopButtonStyle();
        }

        ImGui.EndDisabled();
        SameLineIfFits(ImGui.CalcTextSize("全选来源").X + buttonPadding, 6f);
        ImGui.BeginDisabled(availableMask == OrganizationSourceScopes.None);
        var isAllSelected = availableMask != OrganizationSourceScopes.None && effectiveSources == availableMask;
        if (isAllSelected && !isBagOnly)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.SmallButton("全选来源##orgModeAll"u8))
        {
            this.selection.Sources |= availableMask;
            effectiveSources = availableMask;
        }

        if (isAllSelected && !isBagOnly)
        {
            UiFormat.PopButtonStyle();
        }

        ImGui.EndDisabled();

        if (!this.hasAssignedRules)
        {
            ImGui.Separator();
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "请先启用分仓规则，选择物品条件并分配仓库。");
            return;
        }

        if (this.cachedEffectiveSources != effectiveSources)
        {
            this.EnsurePlansFresh(charKey, snapshot, storageTargets, rules);
        }
        else
        {
            this.EnsureSelectionFresh(snapshot, storageTargets);
        }

        if (!this.planningContext.PlayerBagReady)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "请先刷新背包库存。");
        }

        if (this.cachedUnavailableHint.Length > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, this.cachedUnavailableHint);
        }

        if (!this.hasAvailableTarget)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "已启用的规则暂时没有可用的目标仓库。");
            return;
        }

        if (this.needsBell || this.plugin.BellInteract.IsSearching)
        {
            this.autoBell.Draw(this.plugin);
        }

        ImGui.Separator();
        this.DrawCompactCapacityStrip();
        DrawConflictSummary(this.cachedPreviewConflicts, "所选来源");
        ImGui.Separator();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("筛选：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(164f));
        ImGui.InputTextWithHint("##orgMoveSearch"u8, "物品名称或 ID"u8, ref this.moveSearchText, 64);

        SameLineIfFits(UiTheme.Scaled(150f), 8f);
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

        SameLineIfFits(UiTheme.Scaled(136f), 8f);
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
                if (ImGui.Selectable($"{target.Name}##tf_{target.StorageKey}", string.Equals(this.moveTargetFilterKey, target.StorageKey, StringComparison.Ordinal)))
                {
                    this.moveTargetFilterKey = target.StorageKey;
                }
            }

            ImGui.EndCombo();
        }

        var filter = new OrganizationMoveFilter(this.moveSearchText, this.moveRuleFilterId, this.moveTargetFilterKey);
        if (this.cachedFilter != (this.cachedPlanVersion, filter))
        {
            this.cachedVisibleMoves = filter.Apply(this.cachedPreviewMoves);
            this.hiddenSelectedCount = this.cachedSelectedMoves.Count
                - this.cachedVisibleMoves.Count(m => m.CanExecute && !this.selection.IsExcluded(m));
            this.cachedFilter = (this.cachedPlanVersion, filter);
        }

        var visibleMoves = this.cachedVisibleMoves;

        SameLineIfFits(ImGui.CalcTextSize("全选当前列表").X + buttonPadding, 10f);
        ImGui.BeginDisabled(visibleMoves.Count == 0);
        if (ImGui.SmallButton("全选当前列表##orgSelAll"u8))
        {
            foreach (var move in visibleMoves)
            {
                this.SetSelected(move, true);
            }
        }

        SameLineIfFits(ImGui.CalcTextSize("取消勾选当前列表").X + buttonPadding, 4f);
        if (ImGui.SmallButton("取消勾选当前列表##orgSelNone"u8))
        {
            foreach (var move in visibleMoves)
            {
                this.SetSelected(move, false);
            }
        }

        ImGui.EndDisabled();

        SameLineIfFits(ImGui.CalcTextSize("重置物品勾选").X + buttonPadding, 4f);
        ImGui.BeginDisabled(!this.selection.HasExclusions);
        if (ImGui.SmallButton("重置物品勾选##orgSelReset"u8))
        {
            this.selection.Reset();
            this.lastExecError = null;
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("清除所有取消勾选记录，包括被筛选隐藏的物品和暂时不可用的来源。");
        }

        if (this.hasSplitMoves)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "分到多个仓库的同款物品，按来源和品质一并勾选。");
        }

        if (this.hiddenSelectedCount > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"另有 {this.hiddenSelectedCount} 项已勾选的物品被筛选隐藏，仍会参与整理。");
        }

        ImGui.Checkbox("搬运后自动排序##orgAutoSortOpt"u8, ref this.orgAutoSortOption);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("按游戏默认顺序整理本次有物品变动的雇员仓库和陆行鸟鞍囊。");
        }

        var selectedMoves = this.cachedSelectedMoves;
        var now = Environment.TickCount64;
        if (effectiveSources == OrganizationSourceScopes.None)
        {
            this.cachedStartBlock = "请至少勾选一个整理来源。";
        }
        else if (selectedMoves.Count == 0)
        {
            this.cachedStartBlock = "请勾选可搬运的物品。";
        }
        else if (now >= this.nextStartCheck)
        {
            // 查找传唤铃和检查窗口无需逐帧进行。实际点击时 TryStart 会再次检查。
            this.cachedStartBlock = exec.CanStart(selectedMoves, out var reason) ? string.Empty : reason;
            this.nextStartCheck = now + 250;
        }

        // 列表批量勾选时，等下一帧重新计算完搬运数量和占用格数再允许启动。
        var canStart = this.cachedStartBlock.Length == 0;
        ImGui.BeginDisabled(!canStart || this.cachedSelection != (this.cachedPlanVersion, this.selection.Revision));
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button(this.cachedStartLabel))
        {
            var inventory = this.plugin.Inventory;
            if (!inventory.IsCurrentCharacterReady || inventory.SnapshotRevision != this.cachedSnapshotRev
                || !this.selection.IsCurrent(inventory.CurrentSnapshot?.CharacterKey, inventory.SessionStartedAtUtc))
            {
                this.lastExecError = "库存已变化，请核对最新预览后再开始整理。";
            }
            else
            {
                var execMode = OrganizationSourceScopesHelper.ToPlanMode(effectiveSources);
                this.lastExecError = exec.TryStart(execMode, selectedMoves, out var err, this.orgAutoSortOption) ? null : err;
            }

            this.nextStartCheck = 0;
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStart
                ? "筛选不会取消勾选，隐藏的已选物品仍会参与整理。"
                : this.cachedStartBlock);
        }

        SameLineIfFits(ImGui.CalcTextSize(this.cachedPlanSummary).X, 12f);
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, this.cachedPlanSummary);

        if (!string.IsNullOrEmpty(this.lastExecError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastExecError);
        }
        else if (!canStart && selectedMoves.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, this.cachedStartBlock);
        }

        ImGui.Separator();

        if (visibleMoves.Count == 0)
        {
            if (effectiveSources == OrganizationSourceScopes.None)
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, "勾选整理来源后，可预览需要搬运的物品。");
            }
            else
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorMuted,
                    this.cachedFullPlan.Moves.Count == 0
                        ? "所选来源中没有需要搬运的物品。"
                        : "没有符合筛选条件的物品。筛选不会取消已有勾选。");
            }

            return;
        }

        this.DrawMovePreviewTable(visibleMoves);
    }

    private void DrawRunningOrganization()
    {
        var exec = this.plugin.RetainerOrganization;
        if (exec.CurrentRun is not { } run)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "正在结束上一次搬运。");
            return;
        }

        if (ImGui.Button("停止整理##orgStopBtn"u8))
        {
            exec.Stop();
        }

        var progress = run.Progress;
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, progress.Step);
        ImGui.ProgressBar(exec.Progress, new Vector2(-1f, ImGui.GetFrameHeight()),
            $"已完成 {progress.Completed} / {run.Total} 件，跳过 {progress.Skipped} 项");
        UiFormat.DrawSkippedDetailsPanel("跳过原因", run.Log.SkippedDetails, "StockMateOrgExecSkipped", UiFormat.ColorWarning);
        var logs = run.Log.RecentLogs;
        if (logs.Count > 0)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorGold, "最近执行记录");
            if (ImGui.BeginChild("StockMateOrgExecLogs"u8, Vector2.Zero, false, ImGuiWindowFlags.None))
            {
                for (var i = logs.Count - 1; i >= 0; i--)
                {
                    ImGui.TextWrapped(logs[i]);
                }
            }

            ImGui.EndChild();
        }
    }

    private void DrawLastOrganizationResult()
    {
        if (this.plugin.RetainerOrganization.CurrentRun is not { IsRunning: false } run)
        {
            return;
        }

        var label = run.Transfer == null ? "上次分仓整理" : "上次快捷转存";
        UiFormat.DrawColoredTextWrapped(UiFormat.GetTaskStatusColor(run.Progress.Status), $"{label}　{run.Summary}");
        UiFormat.DrawSkippedDetailsPanel("请检查背包中的中转物品", run.Remaining, "StockMateOrgRemaining", UiFormat.ColorDanger);
        UiFormat.DrawSkippedDetailsPanel("跳过原因", run.Log.SkippedDetails, "StockMateOrgExecSkipped", UiFormat.ColorWarning);
        ImGui.Separator();
    }

    private static void SameLineIfFits(float width, float gap)
    {
        var edge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var spacing = UiTheme.Scaled(gap);
        if (!InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, width, edge, isFirstInRow: false, spacing))
        {
            ImGui.SameLine(0f, spacing);
        }
    }

    private void DrawSourceScopeCheckbox(
        string label,
        OrganizationSourceScopes flag,
        OrganizationSourceScopes availableMask,
        ref OrganizationSourceScopes effectiveSources,
        string unavailableTooltip)
    {
        SameLineIfFits(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label, true).X, 10f);
        var available = (availableMask & flag) != 0;
        var isChecked = available && (effectiveSources & flag) != 0;
        ImGui.BeginDisabled(!available);
        if (ImGui.Checkbox(label, ref isChecked))
        {
            this.selection.SetSource(flag, isChecked);
            effectiveSources = this.selection.Sources & availableMask;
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
            UiFormat.DrawColoredTextWrapped(color, text);
            if (ImGui.IsItemHovered())
            {
                var ruleSummary = p.AssignedRuleNames.Count > 1
                    ? $"共关联 {p.AssignedRuleNames.Count} 条规则（{string.Join("、", p.AssignedRuleNames)}）"
                    : p.AssignedRuleName ?? "未分配";
                ImGui.SetTooltip(
                    $"{p.RetainerName} · {ruleSummary}\n当前已用：{p.CurrentUsedSlots} / {p.MaxSlots}\n预计腾出：{p.OutboundSlots} 格\n预计新增占用：{p.InboundNewSlots} 格，合并 {p.InboundStackedGroups} 项\n整理后预计使用：{p.ProjectedUsedSlots} / {p.MaxSlots}");
            }

            UiFormat.DrawCapacityBar(p.CurrentUsedSlots, p.MaxSlots, p.ProjectedUsedSlots, 5f);
        }

        ImGui.EndTable();
    }

    private void DrawMovePreviewTable(IReadOnlyList<OrganizationMoveEntry> moves)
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
        ImGui.TableSetupColumn("数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(104f));
        ImGui.TableSetupColumn("分仓规则"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(168f));
        ImGui.TableSetupColumn("当前位置 → 目标仓库"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(210f));
        ImGui.TableSetupColumn("预计结果"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(182f));
        ImGui.TableHeadersRow();

        foreach (var move in moves)
        {
            ImGui.TableNextRow();
            ImGui.PushID(move.EntryKey);

            ImGui.TableNextColumn();
            var excluded = this.selection.IsExcluded(move);
            if (move.CanExecute || excluded)
            {
                var isChecked = !excluded;
                if (ImGui.Checkbox("##mChk"u8, ref isChecked))
                {
                    this.SetSelected(move, isChecked);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("同一来源的同款、同品质物品会一并勾选。");
                }
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, "跳过");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(move.BlockedReason);
                }
            }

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
                ImGui.SetTooltip($"左键点击复制「{move.DisplayName}」。");
            }

            ImGui.TableNextColumn();
            UiFormat.DrawColoredText(move.IsHq ? UiFormat.ColorHq : UiFormat.ColorMuted, move.IsHq ? "HQ" : "NQ");

            ImGui.TableNextColumn();
            ImGui.TextWrapped($"{move.TotalQuantity} ({move.SourceSlotCount}格)");

            ImGui.TableNextColumn();
            this.DrawPreviewRule(move);

            ImGui.TableNextColumn();
            ImGui.TextWrapped(excluded || !move.CanExecute
                ? move.SourceName
                : $"{move.SourceName} → {move.TargetRetainerName}");

            ImGui.TableNextColumn();
            if (excluded)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "未勾选");
            }
            else if (!move.CanExecute)
            {
                UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, move.BlockedReason);
            }
            else if (move.Effect == OrganizationMoveEffect.StackIntoExisting)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, "直接合并");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorAccent, $"占用 {move.EstimatedNewTargetSlots} 格");
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }
}
