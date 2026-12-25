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

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(104f));
        var verdictLabel = rule.VerdictFilter switch
        {
            OrganizationVerdictFilter.LowDifficultyOnly => "可精简",
            OrganizationVerdictFilter.HighDifficultyOnly => "建议保留",
            _ => "全部处理建议",
        };
        if (ImGui.BeginCombo("##rVerdict"u8, verdictLabel))
        {
            if (ImGui.Selectable("全部处理建议"u8, rule.VerdictFilter == OrganizationVerdictFilter.Any))
            {
                rule.VerdictFilter = OrganizationVerdictFilter.Any;
                changed = true;
            }

            if (ImGui.Selectable("可精简"u8, rule.VerdictFilter == OrganizationVerdictFilter.LowDifficultyOnly))
            {
                rule.VerdictFilter = OrganizationVerdictFilter.LowDifficultyOnly;
                changed = true;
            }

            if (ImGui.Selectable("建议保留"u8, rule.VerdictFilter == OrganizationVerdictFilter.HighDifficultyOnly))
            {
                rule.VerdictFilter = OrganizationVerdictFilter.HighDifficultyOnly;
                changed = true;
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

        if (changed)
        {
            orgStore.TouchRevision();
        }

        return changed;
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
