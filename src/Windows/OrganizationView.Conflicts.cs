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
    private static void DrawConflictSummary(OrganizationConflictReport report, string source,
        string tooltip = OrganizationRuleHints.PreviewSummaryHelp)
    {
        var summary = OrganizationRuleHints.ConflictSummary(report, source);
        if (summary.Length == 0)
        {
            return;
        }

        UiFormat.DrawColoredTextWrapped(UiFormat.ColorTextSoft, summary);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(tooltip);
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
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold,
                OrganizationRuleHints.RuleConflict(conflict, this.FormatRuleTitle(higher.Rule)));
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

            var configured = conflict.OverlappingItemIds.Count - conflict.InventoryKinds;
            if (configured > 0)
            {
                details.Add($"仅在配置中重复，未参与本次预览（{configured} 种）");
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
        ImGui.SetTooltip($"「{move.DisplayName}」优先匹配{title}，也符合规则 {others}。\n{OrganizationRuleHints.FullStorage}");
    }
}
