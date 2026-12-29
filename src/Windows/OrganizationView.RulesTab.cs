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

internal sealed partial class OrganizationView
{
    private void DrawRulesAndAssignmentTab(
        string charKey,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var orgStore = this.plugin.OrganizationRules;
        var orgRunning = this.plugin.RetainerOrganization.IsRunning;

        var avail = ImGui.GetContentRegionAvail();
        var rightPaneWidth = Math.Clamp(avail.X * 0.36f, UiTheme.Scaled(290f), UiTheme.Scaled(380f));
        var leftPaneWidth = MathF.Max(UiTheme.Scaled(360f), avail.X - rightPaneWidth - UiTheme.Scaled(10f));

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

            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, OrganizationRuleHints.Priority);
            if (this.cachedDashConflicts.RuleCount == 0 && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(OrganizationRuleHints.ConfigurationHelp);
            }

            ImGui.Separator();

            DrawConflictSummary(this.cachedDashConflicts,
                this.cachedDashMode == OrganizationPlanMode.BagToRetainers ? "玩家背包" : "全部可用来源",
                OrganizationRuleHints.RuleSummaryHelp);

            if (rules.Count == 0)
            {
                ImGui.Spacing();
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorTextSoft,
                    "新建规则，选择要整理的物品，再从右侧拖入仓库。完成后可在「预览与整理」中查看搬运计划。");
            }
            else
            {
                this.DrawRuleCardsList(charKey, storageTargets, rules, orgRunning);
            }
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        if (ImGui.BeginChild("StockMateOrgRightPane"u8, new Vector2(0f, 0f), true, ImGuiWindowFlags.None))
        {
            this.DrawRightRetainerPoolAndDashboard(charKey, storageTargets, rules, orgRunning);
        }

        ImGui.EndChild();

        this.DrawRuleItemPickerModal();
    }

    private void DrawRuleCardsList(
        string charKey,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules,
        bool orgRunning)
    {
        var orgStore = this.plugin.OrganizationRules;
        var targetMap = storageTargets.ToDictionary(static t => t.StorageKey, StringComparer.Ordinal);
        var projMap = this.cachedDashPlan.RetainerProjections.ToDictionary(static p => p.RetainerKey, StringComparer.Ordinal);

        var configChanged = false;
        (int From, int To)? pendingRuleMove = null;
        string? pendingRemoveRuleId = null;
        RetainerOrganizationRule? pendingCloneRule = null;
        (string RetainerKey, string? SourceRuleId, string TargetRuleId, int InsertIndex)? pendingAssign = null;
        (string RetainerKey, string RuleId)? pendingUnassign = null;

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            ImGui.PushID(rule.RuleId);

            var capacityWarning = this.cachedDashPlan.CapacityWarning(rule.RuleId);
            var hasOverflow = capacityWarning != null;
            var stripe = hasOverflow ? UiFormat.ColorDanger : !rule.Enabled ? UiFormat.ColorMuted : (i % 4) switch
            {
                0 => UiFormat.ColorGold,
                1 => UiFormat.ColorAccent,
                2 => UiFormat.ColorSuccess,
                _ => UiFormat.ColorHq,
            };

            var cardDrawList = ImGui.GetWindowDrawList();
            var cardMin = ImGui.GetCursorScreenPos();
            var cardWidth = ImGui.GetContentRegionAvail().X;
            cardDrawList.ChannelsSplit(5);
            cardDrawList.ChannelsSetCurrent(4);
            ImGui.BeginGroup();
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(4f)));
            ImGui.Indent(UiTheme.Scaled(8f));

            ImGui.BeginDisabled(orgRunning);
            if (ImGui.SmallButton("::##rDrag"u8))
            {
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("拖动调整顺序。上方规则优先。");
            }

            var ruleSummary = this.FormatRuleSummary(rule);
            if (ImGui.BeginDragDropSource())
            {
                ImGuiDragDrop.SetOrgRulePayload(i);
                ImGui.TextUnformatted($"调整优先级：#{i + 1} {this.FormatRuleTitle(rule)}");
                ImGui.EndDragDropSource();
            }

            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            var enabled = rule.Enabled;
            if (ImGui.Checkbox("##rEn"u8, ref enabled))
            {
                rule.Enabled = enabled;
                orgStore.TouchRevision();
                configChanged = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(enabled ? "取消勾选可暂停使用这条规则。" : "勾选后启用这条规则。");
            }

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"#{i + 1}");

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var padX = ImGui.GetStyle().FramePadding.X * 2f;
            var arrowSize = ImGui.GetFrameHeight();
            var trailingWidth = UiTheme.Scaled(24f)
                + ImGui.CalcTextSize("↑").X + padX
                + ImGui.CalcTextSize("↓").X + padX
                + ImGui.CalcTextSize("复制").X + padX
                + ImGui.CalcTextSize("删除").X + padX
                + arrowSize;
            var availableNameWidth = (cardMin.X + cardWidth - UiTheme.Scaled(8f)) - ImGui.GetCursorScreenPos().X - trailingWidth;
            var ruleName = rule.Name;
            ImGui.SetNextItemWidth(Math.Clamp(availableNameWidth, UiTheme.Scaled(80f), UiTheme.Scaled(220f)));
            if (ImGui.InputTextWithHint("##rName"u8, "规则名称（选填）"u8, ref ruleName, 48))
            {
                rule.Name = ruleName;
                orgStore.TouchRevision();
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                configChanged = true;
            }

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.BeginDisabled(i == 0);
            if (ImGui.SmallButton("↑##rUp"u8))
            {
                pendingRuleMove = (i, i - 1);
            }

            ImGui.EndDisabled();

            ImGui.SameLine(0f, UiTheme.Scaled(2f));
            ImGui.BeginDisabled(i == rules.Count - 1);
            if (ImGui.SmallButton("↓##rDn"u8))
            {
                pendingRuleMove = (i, i + 1);
            }

            ImGui.EndDisabled();

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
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

            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            UiFormat.PushDangerButtonStyle();
            if (ImGui.SmallButton("删除##rDel"u8))
            {
                pendingRemoveRuleId = rule.RuleId;
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();

            var isCollapsed = this.collapsedRuleIds.Contains(rule.RuleId);
            var rightTargetX = cardMin.X + cardWidth - UiTheme.Scaled(8f) - arrowSize;
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var curPos = ImGui.GetCursorScreenPos();
            if (rightTargetX > curPos.X)
            {
                ImGui.SetCursorScreenPos(new Vector2(rightTargetX, curPos.Y));
            }

            if (ImGui.ArrowButton("##rCol"u8, isCollapsed ? ImGuiDir.Right : ImGuiDir.Down))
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

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(isCollapsed ? "展开规则" : "收起规则");
            }

            this.DrawRuleStatus(i, ruleSummary, targetMap);
            this.DrawRuleConflicts(rule.RuleId);

            if (isCollapsed && rule.AssignedRetainerKeys.Count > 0)
            {
                var storageSummary = FormatAssignedStoragesSummary(rule, targetMap);
                var storageColor = hasOverflow ? UiFormat.ColorDanger : UiFormat.ColorTextSoft;
                UiFormat.DrawColoredTextWrapped(storageColor, $"仓库：{storageSummary}");
            }
            else if (!isCollapsed)
            {
                ImGui.Spacing();
                ImGui.BeginDisabled(orgRunning);
                configChanged |= this.DrawRuleBlocksEditor(charKey, rule, orgStore);
                ImGui.EndDisabled();

                ImGui.Spacing();

                this.DrawRuleRetainerDropZone(
                    charKey,
                    rule,
                    storageTargets,
                    targetMap,
                    projMap,
                    orgRunning,
                    ref pendingAssign,
                    ref pendingUnassign);
            }

            if (capacityWarning != null)
            {
                UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, capacityWarning);
            }

            ImGui.Unindent(UiTheme.Scaled(8f));
            ImGui.Dummy(new Vector2(MathF.Max(0f, cardWidth - UiTheme.Scaled(2f)), UiTheme.Scaled(6f)));
            ImGui.EndGroup();

            var cardMax = new Vector2(cardMin.X + MathF.Max(cardWidth, ImGui.GetItemRectSize().X), ImGui.GetItemRectMax().Y);
            cardDrawList.ChannelsSetCurrent(0);
            UiFormat.DrawStripeCardFrame(cardMin, cardMax, stripe, hasOverflow ? UiFormat.ColorDanger : null);
            cardDrawList.ChannelsMerge();

            // 整个规则卡片同时接受规则排序和雇员或陆行鸟鞍囊仓库的拖入。
            if (!orgRunning && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptOrgRulePayload(out var fromIdx) && fromIdx != i)
                {
                    pendingRuleMove = (fromIdx, i);
                }

                if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedRetKey, out var droppedSourceRuleId))
                {
                    pendingAssign = (droppedRetKey, droppedSourceRuleId, rule.RuleId, -1);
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
            this.collapsedBundleKeys.RemoveWhere(k => k.StartsWith($"{pendingRemoveRuleId}:", StringComparison.Ordinal));
            this.expandedSubBoxKeys.RemoveWhere(k => k.StartsWith($"{pendingRemoveRuleId}:", StringComparison.Ordinal));
            this.expandedNarrowRuleIds.Remove(pendingRemoveRuleId);
            this.itemLevelDrafts.Remove(pendingRemoveRuleId);
            this.difficultyDrafts.Remove(pendingRemoveRuleId);
        }

        if (pendingAssign.HasValue)
        {
            var assign = pendingAssign.Value;
            configChanged |= string.IsNullOrEmpty(assign.SourceRuleId)
                ? orgStore.AssignRetainerToRule(charKey, assign.RetainerKey, assign.TargetRuleId, assign.InsertIndex)
                : orgStore.MoveRetainerBetweenRules(charKey, assign.RetainerKey, assign.SourceRuleId, assign.TargetRuleId, assign.InsertIndex);
        }

        if (pendingUnassign.HasValue)
        {
            configChanged |= orgStore.UnassignRetainerFromRule(
                charKey,
                pendingUnassign.Value.RetainerKey,
                pendingUnassign.Value.RuleId);
        }

        if (configChanged)
        {
            this.plugin.SaveConfiguration();
        }
    }

    private static string FormatAssignedStoragesSummary(
        RetainerOrganizationRule rule,
        Dictionary<string, OrganizationStorageTarget> targetMap)
    {
        var names = new List<string>(rule.AssignedRetainerKeys.Count);
        for (var i = 0; i < rule.AssignedRetainerKeys.Count; i++)
        {
            var key = rule.AssignedRetainerKeys[i];
            targetMap.TryGetValue(key, out var info);
            var name = info?.Name ?? OrganizationStorageKeys.GetDisplayName(key, "雇员仓库");
            names.Add(info?.CanExecute == true ? name : $"{name}（{OrganizationRuleHints.StorageLabel(info)}）");
        }

        return string.Join("、", names);
    }

    private void DrawRuleRetainerDropZone(
        string charKey,
        RetainerOrganizationRule rule,
        IReadOnlyList<OrganizationStorageTarget> allTargets,
        Dictionary<string, OrganizationStorageTarget> targetMap,
        Dictionary<string, RetainerCapacityProjection> projMap,
        bool orgRunning,
        ref (string RetainerKey, string? SourceRuleId, string TargetRuleId, int InsertIndex)? pendingAssign,
        ref (string RetainerKey, string RuleId)? pendingUnassign)
    {
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"目标仓库（{rule.AssignedRetainerKeys.Count}）");

        var addable = allTargets
            .Where(t => !rule.AssignedRetainerKeys.Contains(t.StorageKey, StringComparer.Ordinal))
            .ToList();

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.BeginDisabled(orgRunning || addable.Count == 0);
        if (ImGui.SmallButton("+ 添加仓库##addRetBtn"u8))
        {
            ImGui.OpenPopup($"addRetPop_{rule.RuleId}");
        }

        ImGui.EndDisabled();

        if (ImGui.BeginPopup($"addRetPop_{rule.RuleId}"))
        {
            foreach (var target in addable)
            {
                var otherRules = this.plugin.OrganizationRules.FindAssignedRules(charKey, target.StorageKey);
                var capacity = target.CanExecute
                    ? $"{target.CachedItemCount}/{target.MaxSlots} 格"
                    : OrganizationRuleHints.StorageLabel(target);
                var suffix = otherRules.Count switch
                {
                    0 => "（未分配）",
                    1 => $"（同时用于「{this.FormatRuleTitle(otherRules[0])}」）",
                    _ => $"（同时用于 {otherRules.Count} 条规则）",
                };
                if (ImGui.Selectable($"{target.Name}（{capacity}）{suffix}##opt_{target.StorageKey}"))
                {
                    pendingAssign = (target.StorageKey, null, rule.RuleId, -1);
                }

                if (ImGui.IsItemHovered())
                {
                    if (!target.CanExecute)
                    {
                        ImGui.SetTooltip(OrganizationRuleHints.StorageIssue(target));
                    }
                    else if (otherRules.Count > 0)
                    {
                        var names = string.Join("、", otherRules.Select(this.FormatRuleTitle));
                        ImGui.SetTooltip($"已关联规则：{names}\n点击将以共享方式加入当前规则，保留原有规则关联。");
                    }
                }
            }

            ImGui.EndPopup();
        }

        if (rule.AssignedRetainerKeys.Count == 0)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "或从右侧拖入仓库。");
            return;
        }

        // 展示已加入的仓库芯片（支持组内排序、拖到其他规则移动、拖回右侧或点 × 仅移出当前规则）
        var wrapRight = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - UiTheme.Scaled(8f);
        var style = ImGui.GetStyle();
        for (var idx = 0; idx < rule.AssignedRetainerKeys.Count; idx++)
        {
            var storageKey = rule.AssignedRetainerKeys[idx];
            targetMap.TryGetValue(storageKey, out var info);
            var isSaddleBag = info?.IsSaddleBag ?? OrganizationStorageKeys.IsAnySaddleBagKey(storageKey);
            var isAvailable = info?.CanExecute ?? false;
            var targetName = info?.Name ?? OrganizationStorageKeys.GetDisplayName(storageKey, "雇员仓库");
            projMap.TryGetValue(storageKey, out var proj);
            var capLabel = !isAvailable
                ? $"（{OrganizationRuleHints.StorageLabel(info)}）"
                : proj is not null ? $" {proj.CurrentUsedSlots}→{proj.ProjectedUsedSlots}/{proj.MaxSlots}" : string.Empty;
            var chipText = $"#{idx + 1} {targetName}{capLabel}";

            ImGui.PushID(storageKey);
            if (idx > 0)
            {
                var estimatedWidth = ImGui.CalcTextSize(chipText).X + ImGui.CalcTextSize("×").X
                    + (style.FramePadding.X * 4f) + UiTheme.Scaled(8f);
                if (ImGui.GetItemRectMax().X + UiTheme.Scaled(6f) + estimatedWidth <= wrapRight)
                {
                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
                }
            }

            var isOver = isAvailable && proj is not null && proj.IsOverCapacity;
            if (isOver)
            {
                UiFormat.PushDangerButtonStyle();
            }
            else if (!isAvailable)
            {
                UiFormat.PushMutedButtonStyle();
            }
            else if (isSaddleBag)
            {
                UiFormat.PushSuccessButtonStyle();
            }
            else
            {
                UiFormat.PushGoldButtonStyle();
            }

            ImGui.SmallButton($"{chipText}##retChip");
            UiFormat.PopButtonStyle();

            if (ImGui.IsItemHovered())
            {
                var tip = !isAvailable
                    ? OrganizationRuleHints.StorageIssue(info)
                    : proj is { AssignedRuleNames.Count: > 1 }
                        ? $"共享仓库（{proj.AssignedRuleNames.Count} 条规则：{string.Join("、", proj.AssignedRuleNames)}）\n拖动可调整存入顺序；拖到其他规则可移过去，拖回右侧可从本规则移出。"
                        : "拖动可调整存入顺序；拖到其他规则可移过去，拖回右侧可从本规则移出。";
                ImGui.SetTooltip(tip);
            }

            if (!orgRunning && ImGui.BeginDragDropSource())
            {
                ImGuiDragDrop.SetRetainerPayload(storageKey, rule.RuleId);
                ImGui.TextUnformatted($"移动仓库：{targetName}");
                ImGui.EndDragDropSource();
            }

            if (!orgRunning && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedKey, out var droppedSourceRuleId)
                    && (!string.Equals(droppedKey, storageKey, StringComparison.Ordinal)
                        || !string.Equals(droppedSourceRuleId, rule.RuleId, StringComparison.Ordinal)))
                {
                    pendingAssign = (droppedKey, droppedSourceRuleId, rule.RuleId, idx);
                }

                ImGui.EndDragDropTarget();
            }

            ImGui.SameLine(0f, UiTheme.Scaled(2f));
            ImGui.BeginDisabled(orgRunning);
            if (ImGui.SmallButton("×##rmRet"u8))
            {
                pendingUnassign = (storageKey, rule.RuleId);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("仅从当前规则移出该仓库。");
            }

            ImGui.EndDisabled();
            ImGui.PopID();
        }
    }

    private void DrawRightRetainerPoolAndDashboard(
        string charKey,
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules,
        bool orgRunning)
    {
        var orgStore = this.plugin.OrganizationRules;
        var assignedRulesByKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < rules.Count; i++)
        {
            var title = this.FormatRuleTitle(rules[i]);
            foreach (var key in rules[i].AssignedRetainerKeys)
            {
                if (!assignedRulesByKey.TryGetValue(key, out var list))
                {
                    list = [];
                    assignedRulesByKey[key] = list;
                }

                list.Add(title);
            }
        }

        var displayedTargets = this.onlyShowUnassignedStorages
            ? storageTargets.Where(t => !assignedRulesByKey.ContainsKey(t.StorageKey)).ToList()
            : storageTargets;

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"全部仓库（{storageTargets.Count}）");
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.Checkbox("仅看未分配##onlyUnassignedPool"u8, ref this.onlyShowUnassignedStorages);
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "拖入左侧新增共享，拖回此处移出对应规则。");
        ImGui.Spacing();

        var poolStyle = ImGui.GetStyle();
        var poolContentHeight = displayedTargets.Count == 0
            ? ImGui.GetTextLineHeight()
            : (displayedTargets.Count * ImGui.GetFrameHeight()) + (Math.Max(0, displayedTargets.Count - 1) * poolStyle.ItemSpacing.Y);
        var poolHeight = Math.Clamp(
            poolContentHeight + (poolStyle.WindowPadding.Y * 2f) + UiTheme.Scaled(2f),
            UiTheme.Scaled(52f),
            UiTheme.Scaled(220f));
        if (ImGui.BeginChild("StockMateAllRetainerPool"u8, new Vector2(0f, poolHeight), true, ImGuiWindowFlags.None))
        {
            if (displayedTargets.Count == 0)
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorMuted,
                    this.onlyShowUnassignedStorages ? "全部仓库均已关联规则。" : "暂无可用仓库。");
            }
            else
            {
                foreach (var target in displayedTargets)
                {
                    ImGui.PushID(target.StorageKey);
                    var capacity = target.CanExecute
                        ? $"{target.CachedItemCount}/{target.MaxSlots} 格"
                        : OrganizationRuleHints.StorageLabel(target);
                    assignedRulesByKey.TryGetValue(target.StorageKey, out var linkedRules);
                    var linkedCount = linkedRules?.Count ?? 0;
                    var linkBadge = linkedCount == 0 ? "未分配" : $"已关联 {linkedCount} 条";
                    var label = $":: {target.Name}（{capacity} · {linkBadge}）##poolCard";
                    var pushedTextColor = false;
                    if (!target.CanExecute)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorMuted);
                        pushedTextColor = true;
                    }
                    else if (target.IsSaddleBag)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorSuccess);
                        pushedTextColor = true;
                    }

                    ImGui.Button(label, new Vector2(-1f, ImGui.GetFrameHeight()));
                    if (pushedTextColor)
                    {
                        ImGui.PopStyleColor();
                    }

                    if (ImGui.IsItemHovered())
                    {
                        var lines = new List<string>(3);
                        if (!target.CanExecute)
                        {
                            lines.Add(OrganizationRuleHints.StorageIssue(target));
                        }

                        if (linkedCount > 0)
                        {
                            lines.Add($"已关联规则（{linkedCount} 条）：{string.Join("、", linkedRules!)}");
                            lines.Add("拖入左侧任意规则可继续共享使用。");
                        }
                        else if (target.CanExecute)
                        {
                            lines.Add("尚未分配给任何规则，拖入左侧规则即可使用。");
                        }

                        if (lines.Count > 0)
                        {
                            ImGui.SetTooltip(string.Join("\n", lines));
                        }
                    }

                    if (!orgRunning && ImGui.BeginDragDropSource())
                    {
                        ImGuiDragDrop.SetRetainerPayload(target.StorageKey, sourceRuleId: null);
                        ImGui.TextUnformatted(linkedCount > 0 ? $"共享加入规则：{target.Name}" : $"拖入规则：{target.Name}");
                        ImGui.EndDragDropSource();
                    }

                    ImGui.PopID();
                }
            }
        }

        ImGui.EndChild();

        // 仓库池接受来自左侧规则芯片的回拖，仅移出对应源规则。
        if (!orgRunning && ImGui.BeginDragDropTarget())
        {
            if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedKey, out var droppedSourceRuleId)
                && !string.IsNullOrEmpty(droppedSourceRuleId)
                && orgStore.UnassignRetainerFromRule(charKey, droppedKey, droppedSourceRuleId))
            {
                this.plugin.SaveConfiguration();
            }

            ImGui.EndDragDropTarget();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (!this.ruleAnalysis.KnowledgeReady)
        {
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, "仓库预计用量");
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.SmallButton(this.dashboardPreviewMode == OrganizationPlanMode.CrossRetainerReorganize
                ? "来源：全部##dashMode"u8
                : "来源：仅背包##dashMode"u8))
        {
            this.dashboardPreviewMode = this.dashboardPreviewMode == OrganizationPlanMode.CrossRetainerReorganize
                ? OrganizationPlanMode.BagToRetainers
                : OrganizationPlanMode.CrossRetainerReorganize;
        }

        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorMuted,
            $"待移动 {this.cachedDashPlan.TotalActionableMoves} 项 | 无法搬运 {this.cachedDashPlan.Moves.Count - this.cachedDashPlan.TotalActionableMoves} 项 | 无匹配规则 {this.cachedDashPlan.UnmatchedMaterialCount} 项");
        ImGui.Spacing();

        var dashHeight = MathF.Max(UiTheme.Scaled(140f), ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginChild("StockMateCapacityDashboardScroll"u8, new Vector2(0f, dashHeight), false, ImGuiWindowFlags.None))
        {
            List<string>? pendingRetainers = null;
            List<string>? pendingSaddleBags = null;
            List<string>? otherIssues = null;

            foreach (var proj in this.cachedDashPlan.RetainerProjections)
            {
                if (proj.IsAvailable)
                {
                    this.DrawRetainerCapacityCard(proj);
                    continue;
                }

                var target = storageTargets.FirstOrDefault(t => t.StorageKey == proj.RetainerKey);
                if (target is { IsAvailable: true, CanExecute: false })
                {
                    if (target.IsSaddleBag)
                    {
                        (pendingSaddleBags ??= []).Add(target.Name);
                    }
                    else
                    {
                        (pendingRetainers ??= []).Add(target.Name);
                    }
                }
                else
                {
                    (otherIssues ??= []).Add(OrganizationRuleHints.StorageIssue(target));
                }
            }

            if (pendingRetainers is { Count: > 0 })
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorMuted,
                    $"{pendingRetainers.Count} 名雇员待扫描（{string.Join("、", pendingRetainers)}），请打开传唤铃并扫描雇员仓库。");
                ImGui.Spacing();
            }

            if (pendingSaddleBags is { Count: > 0 })
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorMuted,
                    $"{string.Join("、", pendingSaddleBags)}库存待刷新，请点击「刷新背包鸟包库存」。");
                ImGui.Spacing();
            }

            if (otherIssues is not null)
            {
                foreach (var issue in otherIssues)
                {
                    UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, issue);
                    ImGui.Spacing();
                }
            }
        }

        ImGui.EndChild();
    }

    private static string FormatAssignedRuleLabel(RetainerCapacityProjection proj)
    {
        if (proj.AssignedRuleNames.Count == 0)
        {
            return string.IsNullOrEmpty(proj.AssignedRuleName) ? "未分配" : proj.AssignedRuleName;
        }

        return proj.AssignedRuleNames.Count <= 2
            ? string.Join("、", proj.AssignedRuleNames)
            : $"{proj.AssignedRuleNames[0]}、{proj.AssignedRuleNames[1]} 等 {proj.AssignedRuleNames.Count} 条规则";
    }

    private void DrawRetainerCapacityCard(RetainerCapacityProjection proj)
    {
        var roleLabel = FormatAssignedRuleLabel(proj);
        var delta = proj.NetSlotDelta;
        var deltaText = delta switch
        {
            > 0 => $"+{delta}",
            < 0 => delta.ToString(CultureInfo.InvariantCulture),
            _ => "±0",
        };

        var headerColor = proj.IsOverCapacity
            ? UiFormat.ColorDanger
            : !proj.IsAssigned
                ? UiFormat.ColorMuted
                : proj.IsSaddleBag ? UiFormat.ColorSuccess : UiFormat.ColorTextSoft;

        UiFormat.DrawColoredTextWrapped(headerColor, $"{proj.RetainerName}  [{roleLabel}]");
        if (proj.AssignedRuleNames.Count > 2 && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(
                $"所属规则（{proj.AssignedRuleNames.Count} 条）：\n{string.Join("、", proj.AssignedRuleNames)}\n当前已用：{proj.CurrentUsedSlots} / {proj.MaxSlots}，预计：{proj.ProjectedUsedSlots} / {proj.MaxSlots}");
        }

        var overlay = proj.OverflowSlotCount > 0
            ? $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（缺少 {proj.OverflowSlotCount} 格）"
            : $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（{deltaText}，腾出 {proj.OutboundSlots} 格，新增 {proj.InboundNewSlots} 格，合并 {proj.InboundStackedGroups} 项）";

        UiFormat.DrawCapacityBar(proj.CurrentUsedSlots, proj.MaxSlots, proj.ProjectedUsedSlots, 5f);
        UiFormat.DrawColoredTextWrapped(proj.IsOverCapacity ? UiFormat.ColorDanger : UiFormat.ColorMuted, overlay);
        ImGui.Spacing();
    }
}
