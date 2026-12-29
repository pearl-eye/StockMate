using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;
using StockMate.Presentation;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class OrganizationView
{
    private static readonly OrganizationVerdictFilter[] VerdictOptions = Enum.GetValues<OrganizationVerdictFilter>();

    private (bool Changed, bool ShouldSave) DrawFiveBundlesSection(RetainerOrganizationRule rule, float innerWidth)
    {
        var changed = false;
        var shouldSave = false;

        // 1. 制作材料
        var (cChg, cSave) = this.DrawBundleCardBox(
            rule.RuleId,
            "craft",
            "制作材料",
            "匹配制作配方原料；启用后可按原生分类、其他/杂货拆分项、配方版本、获取来源与获取难度细分。",
            rule.EffectiveIncludeCraftingMaterials,
            this.BuildCraftingStatusText(rule),
            innerWidth,
            on =>
            {
                rule.RuleVersion = RetainerOrganizationRule.CurrentRuleVersion;
                rule.IncludeCraftingMaterials = on;
            },
            w => this.DrawCraftingBundleBody(rule, w));
        changed |= cChg;
        shouldSave |= cSave;
        ImGui.Spacing();

        // 2. 白名单与保护组（内置特殊武器 + 自定义白名单组）
        var (wlChg, wlSave) = this.DrawBundleCardBox(
            rule.RuleId,
            "wl",
            "白名单与保护组",
            RetainerOrganizationRule.GetMaterialCategoryTooltip(MaterialCategoryGroup.WhitelistBundle),
            rule.MaterialCategories.Contains(MaterialCategoryGroup.WhitelistBundle),
            this.BuildWhitelistBundleStatusText(rule),
            innerWidth,
            on => ToggleCategoryGroup(rule, MaterialCategoryGroup.WhitelistBundle, !on),
            w => this.DrawWhitelistBundleBody(rule, w));
        changed |= wlChg;
        shouldSave |= wlSave;
        ImGui.Spacing();

        // 3. 收藏道具
        var (colChg, colSave) = this.DrawBundleCardBox(
            rule.RuleId,
            "col",
            "收藏道具",
            RetainerOrganizationRule.GetMaterialCategoryTooltip(MaterialCategoryGroup.Collectibles),
            rule.MaterialCategories.Contains(MaterialCategoryGroup.Collectibles),
            this.BuildCollectiblesStatusText(rule),
            innerWidth,
            on => ToggleCategoryGroup(rule, MaterialCategoryGroup.Collectibles, !on),
            w => this.DrawCollectiblesBundleBody(rule, w));
        changed |= colChg;
        shouldSave |= colSave;
        ImGui.Spacing();

        // 3. 房屋家具
        var (hChg, hSave) = this.DrawBundleCardBox(
            rule.RuleId,
            "house",
            "房屋家具",
            RetainerOrganizationRule.GetMaterialCategoryTooltip(MaterialCategoryGroup.Housing),
            rule.MaterialCategories.Contains(MaterialCategoryGroup.Housing),
            this.BuildHousingStatusText(rule),
            innerWidth,
            on => ToggleCategoryGroup(rule, MaterialCategoryGroup.Housing, !on),
            w => this.DrawHousingBundleBody(rule, w));
        changed |= hChg;
        shouldSave |= hSave;
        ImGui.Spacing();

        // 4. 剩余类型
        var (rChg, rSave) = this.DrawBundleCardBox(
            rule.RuleId,
            "rem",
            "剩余类型",
            RetainerOrganizationRule.GetMaterialCategoryTooltip(MaterialCategoryGroup.Remaining),
            rule.MaterialCategories.Contains(MaterialCategoryGroup.Remaining),
            this.BuildRemainingStatusText(rule),
            innerWidth,
            on => ToggleCategoryGroup(rule, MaterialCategoryGroup.Remaining, !on),
            w => this.DrawRemainingBundleBody(rule, w));
        changed |= rChg;
        shouldSave |= rSave;

        return (changed, shouldSave);
    }

    private (bool Changed, bool ShouldSave) DrawCraftingBundleBody(RetainerOrganizationRule rule, float innerWidth)
    {
        var changed = false;
        var shouldSave = false;

        void Accumulate((bool Changed, bool ShouldSave) r)
        {
            changed |= r.Changed;
            shouldSave |= r.ShouldSave;
        }

        Accumulate(this.DrawUiCategorySubGroupBox("craft_reg", "常规", ItemCategoryTaxonomy.CraftingNativeUiCategoryIds, rule.CraftingSubCategoryIds, "crReg", innerWidth, beforeMutate: rule.MigrateLegacyCraftingCategories));
        ImGui.Spacing();
        Accumulate(this.DrawSpecialSubtypeSubGroupBox("craft_other", "其他", ItemCategoryTaxonomy.CraftingOtherSubtypes, rule.CraftingSpecialSubtypes, "crOth", innerWidth, "来自游戏原生「其他（63）」", beforeMutate: rule.MigrateLegacyCraftingCategories));
        ImGui.Spacing();
        Accumulate(this.DrawSpecialSubtypeSubGroupBox("craft_misc", "杂货", ItemCategoryTaxonomy.CraftingMiscSubtypes, rule.CraftingSpecialSubtypes, "crMsc", innerWidth, "来自游戏原生「杂货（61）」", beforeMutate: rule.MigrateLegacyCraftingCategories));
        ImGui.Spacing();

        Accumulate(this.DrawSubGroupBox(
            "craft_exp",
            "版本",
            FormatSubCount(rule.ExpansionBands.Count, ExpansionButtons.Length),
            innerWidth,
            canClear: rule.ExpansionBands.Count > 0,
            onSelectAll: () => SelectAllItems(ExpansionButtons, rule.ExpansionBands),
            onClear: () => rule.ExpansionBands.Clear(),
            rightEdge =>
            {
                var c = DrawExpansionChips(rule, rightEdge);
                return (c, c);
            }));
        ImGui.Spacing();

        Accumulate(this.DrawSubGroupBox(
            "craft_src",
            "来源",
            FormatSubCount(rule.Sources.Count, SourceButtons.Length),
            innerWidth,
            canClear: rule.Sources.Count > 0,
            onSelectAll: () => SelectAllItems(SourceButtons, rule.Sources),
            onClear: () => rule.Sources.Clear(),
            rightEdge =>
            {
                var c = DrawSourceChips(rule, rightEdge);
                return (c, c);
            }));
        ImGui.Spacing();

        var hasEvalFilter = rule.RequireMasterOrExpert
            || rule.VerdictFilter != OrganizationVerdictFilter.Any
            || rule.MinDifficultyScore.HasValue
            || rule.MaxDifficultyScore.HasValue;
        Accumulate(this.DrawSubGroupBox(
            "craft_eval",
            "评估与难度",
            null,
            innerWidth,
            canClear: hasEvalFilter,
            onSelectAll: null,
            onClear: () =>
            {
                rule.RequireMasterOrExpert = false;
                rule.VerdictFilter = OrganizationVerdictFilter.Any;
                rule.MinDifficultyScore = null;
                rule.MaxDifficultyScore = null;
                this.difficultyDrafts.Remove(rule.RuleId);
            },
            _ => this.DrawCraftingEvalAndDifficulty(rule)));

        return (changed, shouldSave);
    }

    private (bool Changed, bool ShouldSave) DrawCollectiblesBundleBody(RetainerOrganizationRule rule, float innerWidth)
    {
        var (r1, s1) = this.DrawUiCategorySubGroupBox("col_reg", "常规", ItemCategoryTaxonomy.CollectibleNativeUiCategoryIds, rule.CollectibleSubCategoryIds, "clReg", innerWidth);
        ImGui.Spacing();
        var (r2, s2) = this.DrawSpecialSubtypeSubGroupBox("col_other", "其他", ItemCategoryTaxonomy.CollectibleOtherSubtypes, rule.CollectibleSpecialSubtypes, "clOth", innerWidth, "来自游戏原生「其他（63）」");
        ImGui.Spacing();
        var (r3, s3) = this.DrawSpecialSubtypeSubGroupBox("col_misc", "杂货", ItemCategoryTaxonomy.CollectibleMiscSubtypes, rule.CollectibleSpecialSubtypes, "clMsc", innerWidth, "来自游戏原生「杂货（61）」");
        return (r1 || r2 || r3, s1 || s2 || s3);
    }

    private (bool Changed, bool ShouldSave) DrawHousingBundleBody(RetainerOrganizationRule rule, float innerWidth) =>
        this.DrawUiCategorySubGroupBox("house_reg", "常规", ItemCategoryTaxonomy.HousingNativeUiCategoryIds, rule.HousingSubCategoryIds, "hsReg", innerWidth);

    private (bool Changed, bool ShouldSave) DrawRemainingBundleBody(RetainerOrganizationRule rule, float innerWidth)
    {
        var changed = false;
        var shouldSave = false;

        void Accumulate((bool Changed, bool ShouldSave) r)
        {
            changed |= r.Changed;
            shouldSave |= r.ShouldSave;
        }

        Accumulate(this.DrawUiCategorySubGroupBox("rem_reg", "常规", ItemCategoryTaxonomy.RemainingRegularUiCategoryIds, rule.RemainingSubCategoryIds, "rmReg", innerWidth));
        ImGui.Spacing();
        Accumulate(this.DrawSpecialSubtypeSubGroupBox("rem_other", "其他", ItemCategoryTaxonomy.RemainingOtherSubtypes, rule.RemainingSpecialSubtypes, "rmOth", innerWidth, "来自游戏原生「其他（63）」"));
        ImGui.Spacing();
        Accumulate(this.DrawSpecialSubtypeSubGroupBox("rem_misc", "杂货", ItemCategoryTaxonomy.RemainingMiscSubtypes, rule.RemainingSpecialSubtypes, "rmMsc", innerWidth, "来自游戏原生「杂货（61）」"));
        ImGui.Spacing();
        Accumulate(this.DrawUiCategorySubGroupBox("rem_armor", "防具与饰品", ItemCategoryTaxonomy.RemainingArmorAccessoryUiCategoryIds, rule.RemainingSubCategoryIds, "rmArm", innerWidth));
        ImGui.Spacing();
        Accumulate(this.DrawUiCategorySubGroupBox("rem_air", "艇船部件", ItemCategoryTaxonomy.RemainingAirshipSubUiCategoryIds, rule.RemainingSubCategoryIds, "rmAir", innerWidth, defaultCollapsedExpandKey: $"{rule.RuleId}:rem_air"));
        ImGui.Spacing();
        Accumulate(this.DrawUiCategorySubGroupBox("rem_wep", "战斗武器", ItemCategoryTaxonomy.RemainingWeaponUiCategoryIds, rule.RemainingSubCategoryIds, "rmWep", innerWidth, defaultCollapsedExpandKey: $"{rule.RuleId}:rem_wep"));
        ImGui.Spacing();
        Accumulate(this.DrawUiCategorySubGroupBox("rem_tool", "生产与采集工具", ItemCategoryTaxonomy.RemainingToolUiCategoryIds, rule.RemainingSubCategoryIds, "rmTl", innerWidth, defaultCollapsedExpandKey: $"{rule.RuleId}:rem_tool"));

        return (changed, shouldSave);
    }

    private (bool Changed, bool ShouldSave) DrawUiCategorySubGroupBox(
        string idSuffix,
        string title,
        uint[] categoryIds,
        List<uint> selectedIds,
        string chipPrefix,
        float innerWidth,
        string? originHint = null,
        Action? beforeMutate = null,
        string? defaultCollapsedExpandKey = null)
    {
        var count = CountSelected(categoryIds, selectedIds);
        return this.DrawSubGroupBox(
            idSuffix,
            title,
            FormatSubCount(count, categoryIds.Length, originHint),
            innerWidth,
            canClear: count > 0,
            onSelectAll: () =>
            {
                beforeMutate?.Invoke();
                SelectAllItems(categoryIds, selectedIds);
            },
            onClear: () =>
            {
                beforeMutate?.Invoke();
                ClearItems(categoryIds, selectedIds);
            },
            rightEdge =>
            {
                var c = this.DrawUiCategoryChips(categoryIds, selectedIds, chipPrefix, rightEdge, beforeMutate);
                return (c, c);
            },
            defaultCollapsedExpandKey: defaultCollapsedExpandKey);
    }

    private (bool Changed, bool ShouldSave) DrawSpecialSubtypeSubGroupBox(
        string idSuffix,
        string title,
        ItemSpecialSubtype[] subtypes,
        List<ItemSpecialSubtype> selectedSubtypes,
        string chipPrefix,
        float innerWidth,
        string? originHint = null,
        Action? beforeMutate = null)
    {
        var count = CountSelected(subtypes, selectedSubtypes);
        return this.DrawSubGroupBox(
            idSuffix,
            title,
            FormatSubCount(count, subtypes.Length, originHint),
            innerWidth,
            canClear: count > 0,
            onSelectAll: () =>
            {
                beforeMutate?.Invoke();
                SelectAllItems(subtypes, selectedSubtypes);
            },
            onClear: () =>
            {
                beforeMutate?.Invoke();
                ClearItems(subtypes, selectedSubtypes);
            },
            rightEdge =>
            {
                var c = DrawSpecialSubtypeChips(subtypes, selectedSubtypes, chipPrefix, rightEdge, beforeMutate);
                return (c, c);
            });
    }

    private bool DrawUiCategoryChips(
        uint[] categoryIds,
        List<uint> selectedIds,
        string idPrefix,
        float rowRightEdge,
        Action? beforeMutate = null)
    {
        var changed = false;
        var chipGap = UiTheme.Scaled(4f);
        var chipPadX = ImGui.GetStyle().FramePadding.X * 2f;

        for (var i = 0; i < categoryIds.Length; i++)
        {
            var catId = categoryIds[i];
            var label = this.ResolveUiCategoryLabel(catId);
            var chipWidth = ImGui.CalcTextSize(label).X + chipPadX;
            if (i > 0 && !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, chipWidth, rowRightEdge, isFirstInRow: false, chipGap))
            {
                ImGui.SameLine(0f, chipGap);
            }

            var active = selectedIds.Contains(catId);
            if (DrawToggleChip($"{label}##{idPrefix}_{catId}", active))
            {
                beforeMutate?.Invoke();
                if (active)
                {
                    selectedIds.Remove(catId);
                }
                else if (!selectedIds.Contains(catId))
                {
                    selectedIds.Add(catId);
                    selectedIds.Sort();
                }

                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"{catId} · {label}");
            }
        }

        return changed;
    }

    private static bool DrawSpecialSubtypeChips(
        ItemSpecialSubtype[] subtypes,
        List<ItemSpecialSubtype> selectedSubtypes,
        string idPrefix,
        float rowRightEdge,
        Action? beforeMutate = null)
    {
        var changed = false;
        var chipGap = UiTheme.Scaled(4f);
        var chipPadX = ImGui.GetStyle().FramePadding.X * 2f;

        for (var i = 0; i < subtypes.Length; i++)
        {
            var sub = subtypes[i];
            var label = ItemCategoryTaxonomy.GetSpecialSubtypeDisplayName(sub);
            var chipWidth = ImGui.CalcTextSize(label).X + chipPadX;
            if (i > 0 && !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, chipWidth, rowRightEdge, isFirstInRow: false, chipGap))
            {
                ImGui.SameLine(0f, chipGap);
            }

            var active = selectedSubtypes.Contains(sub);
            if (DrawToggleChip($"{label}##{idPrefix}_{(int)sub}", active))
            {
                beforeMutate?.Invoke();
                if (active)
                {
                    selectedSubtypes.Remove(sub);
                }
                else if (!selectedSubtypes.Contains(sub))
                {
                    selectedSubtypes.Add(sub);
                    selectedSubtypes.Sort();
                }

                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(ItemCategoryTaxonomy.GetSpecialSubtypeTooltip(sub));
            }
        }

        return changed;
    }

    private static bool DrawExpansionChips(RetainerOrganizationRule rule, float rowRightEdge)
    {
        var changed = false;
        var chipGap = UiTheme.Scaled(4f);
        var chipPadX = ImGui.GetStyle().FramePadding.X * 2f;

        for (var i = 0; i < ExpansionButtons.Length; i++)
        {
            var band = ExpansionButtons[i];
            var label = MaterialUsageSummary.GetExpansionShortLabel(band);
            var chipWidth = ImGui.CalcTextSize(label).X + chipPadX;
            if (i > 0 && !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, chipWidth, rowRightEdge, isFirstInRow: false, chipGap))
            {
                ImGui.SameLine(0f, chipGap);
            }

            var active = rule.ExpansionBands.Contains(band);
            if (DrawToggleChip($"{label}##exp_{(int)band}", active))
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
            var isIntro = rule.ExpansionMode == ExpansionMatchMode.IntroducedInBand;
            var modeText = isIntro ? "本版本新增材料" : "包含旧版本材料";
            var modeWidth = ImGui.CalcTextSize(modeText).X + chipPadX;
            if (!InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, modeWidth, rowRightEdge, isFirstInRow: false, UiTheme.Scaled(8f)))
            {
                ImGui.SameLine(0f, UiTheme.Scaled(8f));
            }

            if (ImGui.SmallButton($"{modeText}##expMode"))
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

        return changed;
    }

    private static bool DrawSourceChips(RetainerOrganizationRule rule, float rowRightEdge)
    {
        var changed = false;
        var chipGap = UiTheme.Scaled(4f);
        var chipPadX = ImGui.GetStyle().FramePadding.X * 2f;

        for (var i = 0; i < SourceButtons.Length; i++)
        {
            var src = SourceButtons[i];
            var shortName = RulePolicy.GetShortName(src);
            var chipWidth = ImGui.CalcTextSize(shortName).X + chipPadX;
            if (i > 0 && !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, chipWidth, rowRightEdge, isFirstInRow: false, chipGap))
            {
                ImGui.SameLine(0f, chipGap);
            }

            var active = rule.Sources.Contains(src);
            if (DrawToggleChip($"{shortName}##src_{(int)src}", active))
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

        return changed;
    }

    private (bool Changed, bool ShouldSave) DrawCraftingEvalAndDifficulty(RetainerOrganizationRule rule)
    {
        var changed = false;
        var shouldSave = false;
        var chipGap = UiTheme.Scaled(4f);

        if (DrawToggleChip("秘籍或高难配方##tagMaster", rule.RequireMasterOrExpert))
        {
            rule.RequireMasterOrExpert = !rule.RequireMasterOrExpert;
            changed = true;
            shouldSave = true;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "整理建议：");
        ImGui.SameLine(0f, chipGap);
        ImGui.SetNextItemWidth(UiTheme.Scaled(156f));
        if (ImGui.BeginCombo("##rVerdict"u8, GetOrganizationVerdictLabel(rule.VerdictFilter)))
        {
            foreach (var filter in VerdictOptions)
            {
                if (ImGui.Selectable(GetOrganizationVerdictLabel(filter), rule.VerdictFilter == filter))
                {
                    rule.VerdictFilter = filter;
                    changed = true;
                    shouldSave = true;
                }
            }

            ImGui.EndCombo();
        }

        var (scoreChanged, scoreSave) = this.DrawDifficultyRange(rule);
        changed |= scoreChanged;
        shouldSave |= scoreSave;
        return (changed, shouldSave);
    }

    private string BuildCraftingStatusText(RetainerOrganizationRule rule)
    {
        var subCount = rule.CraftingSubCategoryIds.Count + rule.CraftingSpecialSubtypes.Count;
        var parts = new List<string>();
        if (subCount > 0) parts.Add($"已选 {subCount} 个子分类");
        if (rule.ExpansionBands.Count > 0)
        {
            parts.Add(string.Join("、", rule.ExpansionBands.Distinct().OrderByDescending(static b => (int)b).Select(MaterialUsageSummary.GetExpansionShortLabel)));
        }

        if (rule.Sources.Count > 0) parts.Add($"{rule.Sources.Count} 项来源");
        if (rule.RequireMasterOrExpert) parts.Add("秘籍/高难");
        if (rule.VerdictFilter != OrganizationVerdictFilter.Any) parts.Add(GetOrganizationVerdictLabel(rule.VerdictFilter));
        if (rule.MinDifficultyScore.HasValue || rule.MaxDifficultyScore.HasValue) parts.Add("已限难度");
        return parts.Count > 0 ? string.Join(" · ", parts) : "未细选子项，匹配全部制作材料";
    }

    private string BuildCollectiblesStatusText(RetainerOrganizationRule rule)
    {
        var count = rule.CollectibleSubCategoryIds.Count + rule.CollectibleSpecialSubtypes.Count;
        return count > 0 ? $"已细选 {count} 项" : "未细选子项，匹配全部收藏道具";
    }

    private string BuildHousingStatusText(RetainerOrganizationRule rule) =>
        rule.HousingSubCategoryIds.Count > 0
            ? $"已细选 {rule.HousingSubCategoryIds.Count} 项"
            : "未细选子项，匹配全部房屋家具";

    private string BuildRemainingStatusText(RetainerOrganizationRule rule)
    {
        var count = rule.RemainingSubCategoryIds.Count + rule.RemainingSpecialSubtypes.Count;
        return count > 0 ? $"已细选 {count} 项" : "未细选子项，匹配全部剩余类型物品";
    }

    private static string FormatSubCount(int selected, int total, string? originHint = null)
    {
        var countPart = selected > 0 ? $"已选 {selected}/{total}" : $"共 {total} 项";
        return string.IsNullOrEmpty(originHint) ? countPart : $"{originHint} · {countPart}";
    }

    private static int CountSelected<T>(IReadOnlyList<T> groupItems, List<T> selected)
    {
        var count = 0;
        for (var i = 0; i < groupItems.Count; i++)
        {
            if (selected.Contains(groupItems[i]))
            {
                count++;
            }
        }

        return count;
    }

    private static void SelectAllItems<T>(IReadOnlyList<T> groupItems, List<T> target)
    {
        for (var i = 0; i < groupItems.Count; i++)
        {
            if (!target.Contains(groupItems[i]))
            {
                target.Add(groupItems[i]);
            }
        }

        target.Sort();
    }

    private static void ClearItems<T>(IReadOnlyList<T> groupItems, List<T> target)
    {
        for (var i = 0; i < groupItems.Count; i++)
        {
            target.Remove(groupItems[i]);
        }
    }

    private static string GetOrganizationVerdictLabel(OrganizationVerdictFilter filter) => filter switch
    {
        OrganizationVerdictFilter.LowDifficultyOnly => "仅可精简",
        OrganizationVerdictFilter.HighDifficultyOnly => "仅建议保留",
        OrganizationVerdictFilter.PriorityKeepOnly => "仅优先保留",
        OrganizationVerdictFilter.KeepAndPriorityOnly => "建议保留及优先保留",
        _ => "全部",
    };

    private (bool Changed, bool ShouldSave) DrawDifficultyRange(RetainerOrganizationRule rule)
    {
        if (!this.difficultyDrafts.TryGetValue(rule.RuleId, out var draft)
            || draft.SyncedMin != rule.MinDifficultyScore
            || draft.SyncedMax != rule.MaxDifficultyScore)
        {
            draft = (
                rule.MinDifficultyScore?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                rule.MaxDifficultyScore?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                rule.MinDifficultyScore,
                rule.MaxDifficultyScore);
        }

        var minText = draft.MinText;
        var maxText = draft.MaxText;

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "获取难度：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(72f));
        ImGui.InputTextWithHint("##rMinScore"u8, "下限"u8, ref minText, 32, ImGuiInputTextFlags.CharsDecimal);
        var minCommitted = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.TextUnformatted("~"u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(72f));
        ImGui.InputTextWithHint("##rMaxScore"u8, "上限"u8, ref maxText, 32, ImGuiInputTextFlags.CharsDecimal);
        var maxCommitted = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine(0f, UiTheme.Scaled(6f));

        var cleared = ImGui.SmallButton("清空##rScoreClear"u8);
        if (cleared)
        {
            minText = string.Empty;
            maxText = string.Empty;
        }

        var validMin = TryParseOptionalScore(minText, out var parsedMin);
        var validMax = TryParseOptionalScore(maxText, out var parsedMax);
        var inverted = validMin && validMax && parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value;

        if (!validMin || !validMax || inverted)
        {
            this.difficultyDrafts[rule.RuleId] = (minText, maxText, draft.SyncedMin, draft.SyncedMax);
            UiFormat.DrawColoredText(UiFormat.ColorWarning, !validMin || !validMax
                ? "获取难度请输入非负数字，留空表示不限。" : "获取难度下限不能超过上限。");
            return (false, false);
        }

        this.difficultyDrafts[rule.RuleId] = (minText, maxText, parsedMin, parsedMax);
        var changed = parsedMin != rule.MinDifficultyScore || parsedMax != rule.MaxDifficultyScore;
        if (changed)
        {
            rule.MinDifficultyScore = parsedMin;
            rule.MaxDifficultyScore = parsedMax;
        }

        return (changed, cleared || minCommitted || maxCommitted);
    }

    private static bool TryParseOptionalScore(string text, out double? value)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            value = null;
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }
}
