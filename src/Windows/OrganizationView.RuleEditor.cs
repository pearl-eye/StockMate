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
    private bool DrawRuleBlocksEditor(RetainerOrganizationRule rule, RetainerOrganizationStore orgStore)
    {
        var changed = false;

        // 1. 版本块
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "版本：");
        foreach (var band in ExpansionButtons)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            var active = rule.ExpansionBands.Contains(band);
            if (DrawToggleChip($"{MaterialUsageSummary.GetExpansionShortLabel(band)}##exp_{(int)band}", active))
            {
                if (active)
                {
                    rule.ExpansionBands.Remove(band);
                }
                else
                {
                    rule.ExpansionBands.Add(band);
                }

                changed = true;
            }
        }

        if (rule.ExpansionBands.Count > 0)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            var isIntro = rule.ExpansionMode == ExpansionMatchMode.IntroducedInBand;
            if (ImGui.SmallButton(isIntro ? "本版本新增材料##expMode"u8 : "包含旧版本材料##expMode"u8))
            {
                rule.ExpansionMode = isIntro ? ExpansionMatchMode.MaxUsageInBand : ExpansionMatchMode.IntroducedInBand;
                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(isIntro
                    ? "按首次使用该材料的配方等级筛选。例如选择 7.x 时，匹配从 91 至 100 级配方开始使用的材料。点击可切换筛选方式。"
                    : "按使用该材料的最高配方等级筛选，包括旧版本就有的材料。点击可切换筛选方式。");
            }
        }

        // 2. 来源块（两行紧凑排布，保证不横向撑爆）
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "来源：");
        for (var idx = 0; idx < SourceButtons.Length; idx++)
        {
            var src = SourceButtons[idx];
            if (idx == 5)
            {
                ImGui.Dummy(new Vector2(UiTheme.Scaled(40f), 0f));
                ImGui.SameLine(0f, UiTheme.Scaled(4f));
            }
            else
            {
                ImGui.SameLine(0f, UiTheme.Scaled(4f));
            }

            var active = rule.Sources.Contains(src);
            if (DrawToggleChip($"{RulePolicy.GetShortName(src)}##src_{(int)src}", active))
            {
                if (active)
                {
                    rule.Sources.Remove(src);
                }
                else
                {
                    rule.Sources.Add(src);
                }

                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(RulePolicy.GetDisplayName(src));
            }
        }

        // 3. 材料分类块
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "分类：");
        foreach (var cat in CategoryButtons)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            var active = rule.MaterialCategories.Contains(cat);
            if (DrawToggleChip($"{RetainerOrganizationRule.GetMaterialCategoryDisplayName(cat)}##cat_{(int)cat}", active))
            {
                if (active)
                {
                    rule.MaterialCategories.Remove(cat);
                }
                else
                {
                    rule.MaterialCategories.Add(cat);
                }

                changed = true;
            }
        }

        // 4. 状态与白名单块
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "标签：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        if (DrawToggleChip("白名单##tagWl", rule.RequireWhitelisted))
        {
            rule.RequireWhitelisted = !rule.RequireWhitelisted;
            changed = true;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        if (DrawToggleChip("秘籍或高难配方##tagMaster", rule.RequireMasterOrExpert))
        {
            rule.RequireMasterOrExpert = !rule.RequireMasterOrExpert;
            changed = true;
        }

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "整理建议");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(186f));
        if (ImGui.BeginCombo("##rVerdict"u8, GetOrganizationVerdictLabel(rule.VerdictFilter)))
        {
            foreach (var filter in VerdictOptions)
            {
                if (ImGui.Selectable(GetOrganizationVerdictLabel(filter), rule.VerdictFilter == filter))
                {
                    rule.VerdictFilter = filter;
                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        var noteKw = rule.WhitelistNoteKeyword;
        ImGui.SetNextItemWidth(UiTheme.Scaled(136f));
        if (ImGui.InputTextWithHint("##rNoteKw"u8, "备注关键词，例如宫廷"u8, ref noteKw, 48))
        {
            rule.WhitelistNoteKeyword = noteKw;
            changed = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("输入关键词后，只选择白名单备注中含有该关键词的材料。");
        }

        changed |= DrawDifficultyRange(rule);

        if (changed)
        {
            orgStore.TouchRevision();
        }

        return changed;
    }

    private static readonly OrganizationVerdictFilter[] VerdictOptions = Enum.GetValues<OrganizationVerdictFilter>();

    private static string GetOrganizationVerdictLabel(OrganizationVerdictFilter filter) => filter switch
    {
        OrganizationVerdictFilter.LowDifficultyOnly => "仅可精简",
        OrganizationVerdictFilter.HighDifficultyOnly => "仅建议保留",
        OrganizationVerdictFilter.PriorityKeepOnly => "仅优先保留",
        OrganizationVerdictFilter.KeepAndPriorityOnly => "建议保留及优先保留",
        _ => "全部",
    };

    private static bool DrawDifficultyRange(RetainerOrganizationRule rule)
    {
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "获取难度范围");
        ImGui.SameLine();
        var min = rule.MinDifficultyScore;
        var max = rule.MaxDifficultyScore;
        var validMin = DrawScoreBound("##rMinScore", "下限不限", ref min);
        ImGui.SameLine();
        ImGui.TextUnformatted("至"u8);
        ImGui.SameLine();
        var validMax = DrawScoreBound("##rMaxScore", "上限不限", ref max);
        ImGui.SameLine();
        if (ImGui.Button("清空##rScoreClear"u8))
        {
            min = max = null;
        }
        else if (!validMin || !validMax || min > max)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, !validMin || !validMax
                ? "请输入非负数字，留空表示不限。" : "下限不能超过上限。");
            return false;
        }

        if (min == rule.MinDifficultyScore && max == rule.MaxDifficultyScore)
        {
            return false;
        }

        rule.MinDifficultyScore = min;
        rule.MaxDifficultyScore = max;
        return true;
    }

    private static bool DrawScoreBound(string id, string hint, ref double? score)
    {
        var text = score?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ImGui.SetNextItemWidth(UiTheme.Scaled(96f));
        if (!ImGui.InputTextWithHint(id, hint, ref text, 32))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            score = null;
            return true;
        }

        if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value))
        {
            return false;
        }

        score = value;
        return true;
    }

    private static bool DrawToggleChip(string label, bool active)
    {
        if (active)
        {
            UiFormat.PushGoldButtonStyle();
        }
        else
        {
            var palette = UiTheme.Current;
            ImGui.PushStyleColor(ImGuiCol.Button, palette.Field);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, palette.Edge);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, palette.Active);
        }

        var clicked = ImGui.SmallButton(label);
        if (active)
        {
            UiFormat.PopButtonStyle();
        }
        else
        {
            ImGui.PopStyleColor(3);
        }

        return clicked;
    }
}
