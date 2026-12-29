using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;

namespace StockMate.Windows;

internal sealed partial class OrganizationView
{
    private static void DrawConflictSummary(OrganizationConflictReport report, string source)
    {
        if (report.RuleCount == 0)
        {
            return;
        }

        var inventory = report.InventoryKinds > 0
            ? $"{source}中有 {report.InventoryKinds} 种物品（{report.Quantity} 件）匹配多条规则。"
            : string.Empty;
        var configured = report.ConfiguredOnlyKinds > 0
            ? $"配置中{(inventory.Length > 0 ? "另" : string.Empty)}有 {report.ConfiguredOnlyKinds} 种重复物品未出现在本次预览中。"
            : string.Empty;
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorTextSoft, $"{inventory}{configured}共涉及 {report.RuleCount} 条规则。");
        if (ImGui.IsItemHovered())
        {
            var hint = report.ConfiguredOnlyKinds > 0 ? "\n配置重复只检查指定物品、白名单和特殊武器。" : string.Empty;
            ImGui.SetTooltip("同一种物品只统计一次，件数合计各来源和品质，包含已归位和仓库放不下的物品。" + hint);
        }
    }

    private void DrawRuleStatus(int index, string summary, IReadOnlyDictionary<string, OrganizationStorageTarget> targets)
    {
        var states = this.ruleAnalysis.RuleSet.States;
        if (index >= states.Count)
        {
            // 本帧新建的规则将在下一帧参与预演。
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, summary);
            return;
        }

        var state = states[index];
        var ready = this.ruleAnalysis.KnowledgeReady;
        var (text, tone) = OrganizationRuleHints.Status(state, ready, summary);
        var color = tone switch
        {
            OrganizationRuleTone.Active => UiFormat.ColorAccent,
            OrganizationRuleTone.Warning => UiFormat.ColorWarning,
            _ => UiFormat.ColorMuted,
        };
        UiFormat.DrawColoredTextWrapped(color, text);
        if (ImGui.IsItemHovered())
        {
            var tooltip = OrganizationRuleHints.StatusTooltip(state, ready, targets);
            if (tooltip.Length > 0)
            {
                ImGui.SetTooltip(tooltip);
            }
        }
    }

    private void DrawRuleConflicts(string ruleId)
    {
        if (!this.cachedDashConflicts.ByLowerRule.TryGetValue(ruleId, out var conflicts))
        {
            return;
        }

        foreach (var conflict in conflicts)
        {
            var higher = conflict.Higher;
            var configured = conflict.OverlappingItemIds.Count - conflict.InventoryKinds;
            var label = conflict.InventoryKinds > 0 ? $"{conflict.InventoryKinds} 种物品" : $"配置中有 {configured} 种物品";
            var extra = configured > 0 && conflict.InventoryKinds > 0 ? $"，配置中另有 {configured} 种" : string.Empty;
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold,
                $"{label}优先匹配规则 {higher.Index + 1}「{this.FormatRuleTitle(higher.Rule)}」{extra}。");
            if (!ImGui.IsItemHovered())
            {
                continue;
            }

            var details = new List<string>();
            if (conflict.InventoryKinds > 0)
            {
                details.Add($"本次预览共 {conflict.InventoryKinds} 种（{conflict.Quantity} 件）");
                details.Add(this.FormatConflictItems(conflict, 0, conflict.InventoryKinds));
            }

            if (configured > 0)
            {
                details.Add($"仅配置重复的物品共 {configured} 种");
                details.Add(this.FormatConflictItems(conflict, conflict.InventoryKinds, configured));
            }

            details.Add($"如需优先使用本规则，请将它移到规则 {higher.Index + 1} 上方，或缩小上方规则的范围。");
            ImGui.SetTooltip(string.Join("\n", details));
        }
    }

    private string FormatConflictItems(OrganizationRuleConflict conflict, int start, int count)
    {
        const int limit = 12;
        var names = conflict.OverlappingItemIds.Skip(start).Take(Math.Min(count, limit))
            .Select(id => this.ruleAnalysis.ResolveFact(id).DisplayName);
        return string.Join("\n", names.Chunk(3).Select(row => string.Join("、", row))) + (count > limit ? "……" : string.Empty);
    }

    private void DrawPreviewRule(OrganizationMoveEntry move)
    {
        var match = this.ruleAnalysis.RuleSet.GetResolved(move.ItemId);
        var number = match.Winner!.Index + 1;
        var prefix = match.Overlaps ? "优先 " : string.Empty;
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{prefix}#{number} {move.MatchedRuleName}");
        if (!ImGui.IsItemHovered())
        {
            return;
        }

        var title = $"规则 {number}「{move.MatchedRuleName}」";
        if (!match.Overlaps)
        {
            ImGui.SetTooltip(title);
            return;
        }

        var others = string.Join("、", match.Others.Select(s => (s.Index + 1).ToString()));
        ImGui.SetTooltip($"「{move.DisplayName}」优先匹配{title}，也符合规则 {others}。\n仓库满时只尝试同一规则中的其他仓库。");
    }
}
