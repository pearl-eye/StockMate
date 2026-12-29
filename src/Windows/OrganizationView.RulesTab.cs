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
        IReadOnlyList<OrganizationStorageTarget> storageTargets,
        IReadOnlyList<RetainerOrganizationRule> rules)
    {
        var orgStore = this.plugin.OrganizationRules;
        var orgRunning = this.plugin.RetainerOrganization.IsRunning;

        var avail = ImGui.GetContentRegionAvail();
        var rightPaneWidth = Math.Clamp(avail.X * 0.36f, UiTheme.Scaled(290f), UiTheme.Scaled(380f));
        var leftPaneWidth = MathF.Max(UiTheme.Scaled(360f), avail.X - rightPaneWidth - UiTheme.Scaled(10f));

        // 左侧：可组合规则块列表与仓库接收槽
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
                "从上到下依次匹配规则。每类条件都要满足，同一类中符合任意一项即可。将右侧雇员或陆行鸟鞍囊拖入规则，仓库装满后会按顺序使用下一个仓库。");

            ImGui.Separator();

            if (this.cachedWhitelistConflicts.Count > 0)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"白名单组重叠提醒：检测到 {this.cachedWhitelistConflicts.Count} 处不同规则包含相同白名单物品，执行分仓时将优先归入排在前面的规则。详见下方对应规则卡提示。");
                ImGui.Spacing();
            }

            if (rules.Count == 0)
            {
                ImGui.Spacing();
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorTextSoft,
                    "点击「+ 新建分仓规则」，选择版本、来源等条件，再将右侧雇员或陆行鸟鞍囊拖入规则，即可预览仓库用量。");
            }
            else
            {
                this.DrawRuleCardsList(charKey, storageTargets, rules, orgRunning);
            }
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        // 右侧：未分配仓库池 + 仓库预期占位看板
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
            cardDrawList.ChannelsSplit(5);
            cardDrawList.ChannelsSetCurrent(4);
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
                ImGui.SetTooltip("拖到另一条规则上调整顺序，排在前面的规则优先匹配。");
            }

            var ruleSummary = this.FormatRuleSummary(rule);
            var ruleTitle = string.IsNullOrWhiteSpace(rule.Name) ? ruleSummary : rule.Name.Trim();

            if (ImGui.BeginDragDropSource())
            {
                ImGuiDragDrop.SetOrgRulePayload(i);
                ImGui.TextUnformatted($"调整优先级：#{i + 1} {ruleTitle}");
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
            if (ImGui.InputTextWithHint("##rName"u8, "自定义规则名称（留空自动生成）"u8, ref ruleName, 48))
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

            // 右上角规则折叠按钮（折叠后仅展示名称、摘要与仓库简介）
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
                ImGui.SetTooltip(isCollapsed ? "展开规则条件与仓库设置" : "折叠规则，仅显示名称、摘要与仓库");
            }

            // 规则条件摘要
            var summaryColor = rule.HasAnyCondition ? UiFormat.ColorAccent : UiFormat.ColorWarning;
            UiFormat.DrawColoredTextWrapped(summaryColor, rule.HasAnyCondition ? $"摘要：{ruleSummary}" : ruleSummary);

            if (isCollapsed)
            {
                var storageSummary = FormatAssignedStoragesSummary(rule, targetMap);
                var storageColor = rule.AssignedRetainerKeys.Count == 0
                    ? UiFormat.ColorMuted
                    : hasOverflow
                        ? UiFormat.ColorDanger
                        : UiFormat.ColorTextSoft;
                UiFormat.DrawColoredTextWrapped(storageColor, $"仓库：{storageSummary}");
            }
            else
            {
                ImGui.Spacing();
                ImGui.BeginDisabled(orgRunning);
                configChanged |= this.DrawRuleBlocksEditor(charKey, rule, orgStore);
                ImGui.EndDisabled();

                ImGui.Spacing();

                // 仓库接收槽（可直接拖入雇员或陆行鸟鞍囊卡片）
                this.DrawRuleRetainerDropZone(
                    rule,
                    storageTargets,
                    targetMap,
                    projMap,
                    orgRunning,
                    ref pendingAssign,
                    ref pendingUnassignRetainer);
            }

            if (hasOverflow)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorDanger,
                    $"这条规则下的仓库预计还缺 {overflowSlots} 格，请为这条规则添加更多仓库。");
            }

            this.DrawRuleWhitelistConflictWarnings(rule.RuleId);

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
            this.collapsedBundleKeys.RemoveWhere(k => k.StartsWith($"{pendingRemoveRuleId}:", StringComparison.Ordinal));
            this.expandedSubBoxKeys.RemoveWhere(k => k.StartsWith($"{pendingRemoveRuleId}:", StringComparison.Ordinal));
            this.expandedNarrowRuleIds.Remove(pendingRemoveRuleId);
            this.itemLevelDrafts.Remove(pendingRemoveRuleId);
            this.difficultyDrafts.Remove(pendingRemoveRuleId);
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

    private void DrawRuleWhitelistConflictWarnings(string ruleId)
    {
        for (var c = 0; c < this.cachedWhitelistConflicts.Count; c++)
        {
            var conflict = this.cachedWhitelistConflicts[c];
            if (!string.Equals(conflict.LowerRuleId, ruleId, StringComparison.Ordinal))
            {
                continue;
            }

            var previewCount = Math.Min(3, conflict.OverlappingItemIds.Count);
            var sampleNames = new List<string>(previewCount);
            for (var k = 0; k < previewCount; k++)
            {
                sampleNames.Add(this.ResolveRuleItemDisplayName(conflict.OverlappingItemIds[k]));
            }

            var sampleText = conflict.OverlappingItemIds.Count > 3
                ? $"{string.Join("、", sampleNames)} 等 {conflict.OverlappingItemIds.Count} 种"
                : string.Join("、", sampleNames);
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                $"白名单冲突提醒：与上方规则 #{conflict.HigherRuleIndex + 1}（{conflict.HigherRuleTitle}）重叠 {conflict.OverlappingItemIds.Count} 种物品（{sampleText}），执行时将优先归入规则 #{conflict.HigherRuleIndex + 1}。");

            if (ImGui.IsItemHovered())
            {
                var detailCount = Math.Min(12, conflict.OverlappingItemIds.Count);
                var details = new List<string>(detailCount);
                for (var k = 0; k < detailCount; k++)
                {
                    details.Add(this.ResolveRuleItemDisplayName(conflict.OverlappingItemIds[k]));
                }

                var moreText = conflict.OverlappingItemIds.Count > detailCount
                    ? $" 等共 {conflict.OverlappingItemIds.Count} 种"
                    : string.Empty;
                ImGui.SetTooltip(
                    $"规则 #{conflict.HigherRuleIndex + 1} 涉及分组：{string.Join("、", conflict.HigherGroupNames)}\n"
                    + $"当前规则涉及分组：{string.Join("、", conflict.LowerGroupNames)}\n"
                    + $"重叠物品：{string.Join("、", details)}{moreText}\n"
                    + "如需优先按当前规则分仓，请将本规则拖到上方，或从对应白名单组移出重叠物品。");
            }
        }
    }

    private static string FormatAssignedStoragesSummary(
        RetainerOrganizationRule rule,
        Dictionary<string, OrganizationStorageTarget> targetMap)
    {
        if (rule.AssignedRetainerKeys.Count == 0)
        {
            return "未分配";
        }

        var names = new List<string>(rule.AssignedRetainerKeys.Count);
        for (var i = 0; i < rule.AssignedRetainerKeys.Count; i++)
        {
            var key = rule.AssignedRetainerKeys[i];
            if (targetMap.TryGetValue(key, out var info))
            {
                names.Add(info.IsAvailable ? info.Name : $"{info.Name}（不可用）");
            }
            else
            {
                names.Add($"{OrganizationStorageKeys.GetDisplayName(key)}（不可用）");
            }
        }

        return string.Join("、", names);
    }

    private void DrawRuleRetainerDropZone(
        RetainerOrganizationRule rule,
        IReadOnlyList<OrganizationStorageTarget> allTargets,
        Dictionary<string, OrganizationStorageTarget> targetMap,
        Dictionary<string, RetainerCapacityProjection> projMap,
        bool orgRunning,
        ref (string RetainerKey, string TargetRuleId, int InsertIndex)? pendingAssign,
        ref string? pendingUnassignRetainer)
    {
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"已分配仓库 ({rule.AssignedRetainerKeys.Count})：");

        var unassigned = allTargets
            .Where(t => !rule.AssignedRetainerKeys.Contains(t.StorageKey, StringComparer.Ordinal))
            .ToList();

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.BeginDisabled(orgRunning || unassigned.Count == 0);
        if (ImGui.SmallButton("+ 添加仓库##addRetBtn"u8))
        {
            ImGui.OpenPopup($"addRetPop_{rule.RuleId}");
        }

        ImGui.EndDisabled();

        if (ImGui.BeginPopup($"addRetPop_{rule.RuleId}"))
        {
            foreach (var target in unassigned)
            {
                var currentRule = this.plugin.OrganizationRules.FindAssignedRule(this.cachedCharKey ?? string.Empty, target.StorageKey);
                var kindTag = target.IsSaddleBag ? "[鞍囊] " : string.Empty;
                var availTag = target.IsAvailable ? string.Empty : "（不可用）";
                var suffix = currentRule is not null ? $"（当前规则：{this.FormatRuleTitle(currentRule)}）" : "（未分配）";
                if (ImGui.Selectable($"{kindTag}{target.Name} ({target.CachedItemCount}/{target.MaxSlots}){availTag}{suffix}##opt_{target.StorageKey}"))
                {
                    pendingAssign = (target.StorageKey, rule.RuleId, -1);
                }
            }

            ImGui.EndPopup();
        }

        if (rule.AssignedRetainerKeys.Count == 0)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "从右侧拖入雇员或陆行鸟鞍囊，或点击「+ 添加仓库」。");
            return;
        }

        // 展示已拖入的仓库芯片（支持继续拖到别的规则、组内拖拽排序或点击 × 移除）
        var wrapRight = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - UiTheme.Scaled(8f);
        var style = ImGui.GetStyle();
        for (var idx = 0; idx < rule.AssignedRetainerKeys.Count; idx++)
        {
            var storageKey = rule.AssignedRetainerKeys[idx];
            var hasInfo = targetMap.TryGetValue(storageKey, out var info);
            var isSaddleBag = info?.IsSaddleBag ?? OrganizationStorageKeys.IsAnySaddleBagKey(storageKey);
            var isAvailable = info?.IsAvailable ?? false;
            var targetName = info?.Name ?? OrganizationStorageKeys.GetDisplayName(storageKey);
            var maxSlots = projMap.TryGetValue(storageKey, out var proj)
                ? proj.MaxSlots
                : info?.MaxSlots ?? OrganizationStorageKeys.GetMaxSlots(storageKey);
            var capLabel = proj is not null
                ? $" {proj.CurrentUsedSlots}→{proj.ProjectedUsedSlots}/{maxSlots}"
                : string.Empty;
            var prefix = isSaddleBag ? "[鞍囊] " : string.Empty;
            var availSuffix = !isAvailable ? "（不可用）" : string.Empty;
            var chipText = $"#{idx + 1} {prefix}{targetName}{capLabel}{availSuffix}";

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

            var isOver = proj is not null && proj.IsOverCapacity;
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
                var tip = !hasInfo || !isAvailable
                    ? "该仓库当前不可用。拖到其他规则可更换规则，拖回右侧可取消分配。"
                    : "拖到其他规则可更换规则，拖到同一规则的其他仓库上可调整顺序，拖回右侧可取消分配。";
                ImGui.SetTooltip(tip);
            }

            if (!orgRunning && ImGui.BeginDragDropSource())
            {
                ImGuiDragDrop.SetRetainerPayload(storageKey);
                ImGui.TextUnformatted($"移动仓库：{targetName}");
                ImGui.EndDragDropSource();
            }

            if (!orgRunning && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptRetainerPayload(out var droppedKey)
                    && !string.Equals(droppedKey, storageKey, StringComparison.Ordinal))
                {
                    pendingAssign = (droppedKey, rule.RuleId, idx);
                }

                ImGui.EndDragDropTarget();
            }

            ImGui.SameLine(0f, UiTheme.Scaled(2f));
            ImGui.BeginDisabled(orgRunning);
            if (ImGui.SmallButton("×##rmRet"u8))
            {
                pendingUnassignRetainer = storageKey;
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
        var assignedSet = rules.SelectMany(static r => r.AssignedRetainerKeys).ToHashSet(StringComparer.Ordinal);
        var unassignedTargets = storageTargets.Where(t => !assignedSet.Contains(t.StorageKey)).ToList();

        UiFormat.DrawColoredText(UiFormat.ColorGold, $"未分配的仓库 ({unassignedTargets.Count})");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "将雇员或陆行鸟鞍囊拖入左侧规则即可分配，拖回这里可取消分配。");
        ImGui.Spacing();

        var poolHeight = Math.Clamp((Math.Max(1, unassignedTargets.Count) * UiTheme.Scaled(28f)) + UiTheme.Scaled(18f), UiTheme.Scaled(54f), UiTheme.Scaled(210f));
        if (ImGui.BeginChild("StockMateUnassignedRetainerPool"u8, new Vector2(0f, poolHeight), true, ImGuiWindowFlags.None))
        {
            if (unassignedTargets.Count == 0)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "全部仓库均已分配。");
            }
            else
            {
                foreach (var target in unassignedTargets)
                {
                    ImGui.PushID(target.StorageKey);
                    var kindTag = target.IsSaddleBag ? "[鞍囊] " : string.Empty;
                    var availTag = target.IsAvailable ? string.Empty : "（不可用）";
                    var label = $":: {kindTag}{target.Name}   （已用 {target.CachedItemCount} / {target.MaxSlots} 格）{availTag}##poolCard";
                    var pushedTextColor = false;
                    if (!target.IsAvailable)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorMuted);
                        pushedTextColor = true;
                    }
                    else if (target.IsSaddleBag)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorSuccess);
                        pushedTextColor = true;
                    }

                    ImGui.Button(label, new Vector2(-1f, UiTheme.Scaled(24f)));
                    if (pushedTextColor)
                    {
                        ImGui.PopStyleColor();
                    }

                    if (!orgRunning && ImGui.BeginDragDropSource())
                    {
                        ImGuiDragDrop.SetRetainerPayload(target.StorageKey);
                        ImGui.TextUnformatted($"拖入规则：{target.Name}");
                        ImGui.EndDragDropSource();
                    }

                    ImGui.PopID();
                }
            }
        }

        ImGui.EndChild();

        // 仓库池接受来自规则的回拖（取消分配）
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
        UiFormat.DrawColoredText(UiFormat.ColorGold, "仓库预计用量");
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.SmallButton(this.dashboardPreviewMode == OrganizationPlanMode.CrossRetainerReorganize
                ? "当前预览：整理全部仓库##dashMode"u8
                : "当前预览：存入背包物品##dashMode"u8))
        {
            this.dashboardPreviewMode = this.dashboardPreviewMode == OrganizationPlanMode.CrossRetainerReorganize
                ? OrganizationPlanMode.BagToRetainers
                : OrganizationPlanMode.CrossRetainerReorganize;
        }

        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"待移动 {this.cachedDashPlan.TotalActionableMoves} 项 | 空位不足 {this.cachedDashPlan.TotalOverflowMoves} 项 | 未匹配规则 {this.cachedDashPlan.UnmatchedMaterialCount} 项");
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
        var kindTag = proj.IsSaddleBag ? "[鞍囊] " : string.Empty;
        var availTag = proj.IsAvailable ? string.Empty : "（不可用）";
        var delta = proj.NetSlotDelta;
        var deltaText = delta switch
        {
            > 0 => $"+{delta}",
            < 0 => delta.ToString(CultureInfo.InvariantCulture),
            _ => "±0",
        };

        var headerColor = proj.IsOverCapacity
            ? UiFormat.ColorDanger
            : !proj.IsAvailable
                ? UiFormat.ColorMuted
                : proj.IsSaddleBag
                    ? (string.IsNullOrEmpty(proj.AssignedRuleName) ? UiFormat.ColorMuted : UiFormat.ColorSuccess)
                    : (string.IsNullOrEmpty(proj.AssignedRuleName) ? UiFormat.ColorMuted : UiFormat.ColorTextSoft);

        UiFormat.DrawColoredText(headerColor, $"{kindTag}{proj.RetainerName}  [{roleLabel}]{availTag}");

        var overlay = proj.OverflowSlotCount > 0
            ? $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（缺少 {proj.OverflowSlotCount} 格）"
            : $"{proj.CurrentUsedSlots} → {proj.ProjectedUsedSlots}/{proj.MaxSlots}（{deltaText}，腾出 {proj.OutboundSlots} 格，新增 {proj.InboundNewSlots} 格，合并 {proj.InboundStackedGroups} 项）";

        UiFormat.DrawCapacityBar(proj.CurrentUsedSlots, proj.MaxSlots, proj.ProjectedUsedSlots, 5f);
        UiFormat.DrawColoredTextWrapped(proj.IsOverCapacity ? UiFormat.ColorDanger : UiFormat.ColorMuted, overlay);
        ImGui.Spacing();
    }
}
