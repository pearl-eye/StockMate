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

internal sealed partial class OrganizationView
{
    private void DrawRulesAndAssignmentTab(
        string charKey,
        IReadOnlyList<RetainerScanInfo> retainers,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var orgStore = this.plugin.OrganizationRules;
        var orgRunning = this.plugin.RetainerOrganization.IsRunning;

        var avail = ImGui.GetContentRegionAvail();
        var rightPaneWidth = Math.Clamp(avail.X * 0.36f, UiTheme.Scaled(290f), UiTheme.Scaled(380f));
        var leftPaneWidth = MathF.Max(UiTheme.Scaled(360f), avail.X - rightPaneWidth - UiTheme.Scaled(10f));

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

            ImGui.SameLine(0f, UiTheme.Scaled(10f));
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

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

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
            cardDrawList.ChannelsSplit(2);
            cardDrawList.ChannelsSetCurrent(1);
            ImGui.BeginGroup();
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(4f)));
            ImGui.Indent(UiTheme.Scaled(8f));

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

            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            var enabled = rule.Enabled;
            if (ImGui.Checkbox("##rEn"u8, ref enabled))
            {
                rule.Enabled = enabled;
                orgStore.TouchRevision();
                configChanged = true;
            }

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"#{i + 1}");

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var ruleName = rule.Name;
            ImGui.SetNextItemWidth(UiTheme.Scaled(210f));
            if (ImGui.InputTextWithHint("##rName"u8, rule.FormatConditionSummary(), ref ruleName, 48))
            {
                rule.Name = ruleName;
                orgStore.TouchRevision();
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

            ImGui.SameLine(0f, UiTheme.Scaled(4f));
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

            ImGui.Unindent(UiTheme.Scaled(8f));
            ImGui.Dummy(new Vector2(MathF.Max(0f, cardWidth - UiTheme.Scaled(2f)), UiTheme.Scaled(6f)));
            ImGui.EndGroup();

            var cardMax = new Vector2(cardMin.X + MathF.Max(cardWidth, ImGui.GetItemRectSize().X), ImGui.GetItemRectMax().Y);
            cardDrawList.ChannelsSetCurrent(0);
            UiFormat.DrawStripeCardFrame(cardMin, cardMax, stripe, hasOverflow ? UiFormat.ColorDanger : null);
            cardDrawList.ChannelsMerge();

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

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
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
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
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
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
            }

            var isOver = proj is not null && proj.IsOverCapacity;
            if (isOver)
            {
                UiFormat.PushDangerButtonStyle();
            }
            else
            {
                UiFormat.PushGoldButtonStyle();
            }

            ImGui.SmallButton($"#{idx + 1} {retName}{capLabel}##retChip");
            UiFormat.PopButtonStyle();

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

            ImGui.SameLine(0f, UiTheme.Scaled(2f));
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

        var poolHeight = Math.Clamp((Math.Max(1, unassignedRetainers.Count) * UiTheme.Scaled(28f)) + UiTheme.Scaled(18f), UiTheme.Scaled(54f), UiTheme.Scaled(180f));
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
                    ImGui.Button(label, new Vector2(-1f, UiTheme.Scaled(24f)));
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
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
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

        var dashHeight = MathF.Max(UiTheme.Scaled(140f), ImGui.GetContentRegionAvail().Y);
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

        var overlay = proj.OverflowSlotCount > 0
            ? $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（溢出 +{proj.OverflowSlotCount} 格!）"
            : $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（{deltaText}，出-{proj.OutboundSlots} / 新+{proj.InboundNewSlots} / 叠{proj.InboundStackedGroups}）";

        UiFormat.DrawCapacityBar(proj.CurrentUsedSlots, proj.MaxSlots, proj.ProjectedUsedSlots, 5f);
        UiFormat.DrawColoredTextWrapped(proj.IsOverCapacity ? UiFormat.ColorDanger : UiFormat.ColorMuted, overlay);
        ImGui.Spacing();
    }
}
