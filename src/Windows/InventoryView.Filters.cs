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

internal sealed partial class InventoryView
{
    private void DrawFilterAndSortBar()
    {
        ImGui.BeginGroup();
        ImGui.Spacing();
        // 第 1 行：基础筛选（统一带中文标签）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(164f));
        ImGui.InputTextWithHint("##search"u8, "名称或 ID..."u8, ref this.searchText, 128);

        if (this.scope == InventoryScope.Retainer)
        {
            var retainers = this.cachedRetainerOptions;

            var currentRetainerLabel = string.IsNullOrEmpty(this.selectedRetainerKey)
                ? "全部雇员"
                : retainers.FirstOrDefault(r => string.Equals(r.Key, this.selectedRetainerKey, StringComparison.Ordinal)).Name
                    ?? "全部雇员";

            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("雇员：");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(120f));
            if (ImGui.BeginCombo("##retainerFilter"u8, currentRetainerLabel))
            {
                if (ImGui.Selectable("全部雇员"u8, string.IsNullOrEmpty(this.selectedRetainerKey)))
                {
                    this.selectedRetainerKey = string.Empty;
                }

                foreach (var retainer in retainers)
                {
                    var selected = string.Equals(this.selectedRetainerKey, retainer.Key, StringComparison.Ordinal);
                    if (ImGui.Selectable($"{retainer.Name}###ret_{retainer.Key}", selected))
                    {
                        this.selectedRetainerKey = retainer.Key;
                    }
                }

                ImGui.EndCombo();
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("品质：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(80f));
        var qualityLabel = this.qualityFilter switch
        {
            QualityFilter.NormalOnly => "仅 NQ",
            QualityFilter.HqOnly => "仅 HQ",
            _ => "全部",
        };
        if (ImGui.BeginCombo("##quality"u8, qualityLabel))
        {
            if (ImGui.Selectable("全部"u8, this.qualityFilter == QualityFilter.All))
            {
                this.qualityFilter = QualityFilter.All;
            }

            if (ImGui.Selectable("仅 NQ"u8, this.qualityFilter == QualityFilter.NormalOnly))
            {
                this.qualityFilter = QualityFilter.NormalOnly;
            }

            if (ImGui.Selectable("仅 HQ"u8, this.qualityFilter == QualityFilter.HqOnly))
            {
                this.qualityFilter = QualityFilter.HqOnly;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("结论：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(104f));
        var verdictLabel = UiFormat.GetVerdictFilterLabel(this.verdictFilter);
        if (ImGui.BeginCombo("##verdict"u8, verdictLabel))
        {
            if (ImGui.Selectable("全部"u8, this.verdictFilter == VerdictFilter.All))
            {
                this.verdictFilter = VerdictFilter.All;
            }

            if (ImGui.Selectable("可精简"u8, this.verdictFilter == VerdictFilter.LowDifficulty))
            {
                this.verdictFilter = VerdictFilter.LowDifficulty;
            }

            if (ImGui.Selectable("建议保留"u8, this.verdictFilter == VerdictFilter.HighDifficulty))
            {
                this.verdictFilter = VerdictFilter.HighDifficulty;
            }

            if (ImGui.Selectable("待人工确认"u8, this.verdictFilter == VerdictFilter.PendingReview))
            {
                this.verdictFilter = VerdictFilter.PendingReview;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(132f));
        if (ImGui.BeginCombo("##sourceFilter"u8, GetSourceFilterLabel(this.sourceFilterCode)))
        {
            if (ImGui.Selectable("全部来源"u8, this.sourceFilterCode == -1))
            {
                this.sourceFilterCode = -1;
            }

            foreach (var srcType in Enum.GetValues<AcquisitionSourceType>())
            {
                var code = (int)srcType;
                if (ImGui.Selectable($"{RulePolicy.GetDisplayName(srcType)}###src_{code}", this.sourceFilterCode == code))
                {
                    this.sourceFilterCode = code;
                }
            }

            ImGui.Separator();
            if (ImGui.Selectable("绝版物品"u8, this.sourceFilterCode == 100))
            {
                this.sourceFilterCode = 100;
            }

            if (ImGui.Selectable("未识别来源"u8, this.sourceFilterCode == 101))
            {
                this.sourceFilterCode = 101;
            }

            ImGui.EndCombo();
        }

        // 第 2 行：逐项独立筛选（版本多选 / 用途等级上下限 / 配方特征 / 人工标记）
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("版本：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(122f));
        var expansionPreview = InventoryRowViewModel.FormatSelectedExpansionsLabel(this.selectedExpansions);
        if (ImGui.BeginCombo("##expansionFilter"u8, expansionPreview))
        {
            if (ImGui.SmallButton("全选##expAll"u8))
            {
                foreach (var band in InventoryRowViewModel.AllExpansionBands)
                {
                    this.selectedExpansions.Add(band);
                }
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("清空##expClear"u8))
            {
                this.selectedExpansions.Clear();
            }

            ImGui.Separator();
            this.DrawExpansionCheckbox(UsageExpansionBand.Arr2x, "2.x 重生之境（1-50 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Hw3x, "3.x 苍穹之禁城（51-60 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Sb4x, "4.x 红莲之狂潮（61-70 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Shb5x, "5.x 暗影之逆焰（71-80 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Ew6x, "6.x 晓月之终途（81-90 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Dt7x, "7.x 金曦之遗辉（91-100 级）");

            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("支持多选（例如同时勾选 2.x 与 3.x），按材料直接参与制作的最高配方所属资料片筛选；留空或全选表示不限。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("等级：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        var parsedMin = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMinText);
        var parsedMax = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMaxText);
        var invalidLevelRange = parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value;
        if (invalidLevelRange)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorDanger);
        }

        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        ImGui.InputTextWithHint("##usageLvMin"u8, "下限"u8, ref this.usageLevelMinText, 4, ImGuiInputTextFlags.CharsDecimal);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("用途最高配方等级下限（留空不限，例如填 10 表示 ≥ 10 级）。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        ImGui.InputTextWithHint("##usageLvMax"u8, "上限"u8, ref this.usageLevelMaxText, 4, ImGuiInputTextFlags.CharsDecimal);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("用途最高配方等级上限（留空不限，例如填 80 表示 ≤ 80 级）。");
        }

        if (invalidLevelRange)
        {
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            UiFormat.DrawColoredText(UiFormat.ColorDanger, "!");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"等级下限（{parsedMin}）大于上限（{parsedMax}），当前无匹配项。");
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方特征：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(122f));
        if (ImGui.BeginCombo("##recipeFeatureFilter"u8, InventoryRowViewModel.GetRecipeFeatureFilterLabel(this.recipeFeatureFilter)))
        {
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.All, "全部特征");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.NormalOnly, "仅常规配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasMasterBook, "含秘籍配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasExpert, "含高难配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasMasterOrExpert, "含秘籍 / 高难");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.QuestOnly, "仅任务配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.NoRecipeUsage, "无配方用途");
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按材料参与制作配方的特殊属性（秘籍、高难、任务等）独立筛选。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("人工标记：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(116f));
        if (ImGui.BeginCombo("##manualMarkFilter"u8, InventoryRowViewModel.GetManualMarkFilterLabel(this.manualMarkFilter)))
        {
            this.DrawManualMarkOption(ManualMarkFilter.All, "全部标记");
            this.DrawManualMarkOption(ManualMarkFilter.ExcludeProtected, "排除永久保护");
            this.DrawManualMarkOption(ManualMarkFilter.ProtectedOnly, "仅看永久保护");
            this.DrawManualMarkOption(ManualMarkFilter.ManualVerdictOnly, "仅看人工结论");
            this.DrawManualMarkOption(ManualMarkFilter.ForceLowOnly, "仅人工可精简");
            this.DrawManualMarkOption(ManualMarkFilter.ForceHighOnly, "仅人工保留");
            this.DrawManualMarkOption(ManualMarkFilter.HasNoteOnly, "仅看有备注");
            this.DrawManualMarkOption(ManualMarkFilter.UnmarkedOnly, "仅看未标记");
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按个人永久保护白名单、人工结论覆盖或个人备注独立筛选；选“排除永久保护”可只看可清理候选项。");
        }

        // 第三行：堆叠体检独立筛选 + 自定义排序 + 范围与已勾选开关 + 重置筛选
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("堆叠：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(134f));
        if (ImGui.BeginCombo("##stackStatusFilter"u8, InventoryRowViewModel.GetStackStatusFilterLabel(this.stackStatusFilter)))
        {
            this.DrawStackStatusOption(StackStatusFilter.All, "全部堆叠");
            this.DrawStackStatusOption(StackStatusFilter.CanMergeAny, "可合并省格（全部）");
            this.DrawStackStatusOption(StackStatusFilter.CrossLocation, "跨容器/跨雇员分散");
            this.DrawStackStatusOption(StackStatusFilter.SameLocation, "同容器内碎格");
            this.DrawStackStatusOption(StackStatusFilter.MixedQuality, "NQ+HQ 双占格");
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按跨雇员/跨容器分散堆叠与 NQ+HQ 双占格体检状态筛选；完整汇总与建议汇入目标可在【功能 → 分散堆叠体检】查看。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(140f));
        if (ImGui.BeginCombo("##sortField"u8, this.GetSortFieldLabel(this.sortField)))
        {
            this.DrawSortOption(InventorySortField.RetainerOrPageOrder);
            this.DrawSortOption(InventorySortField.ItemName);
            this.DrawSortOption(InventorySortField.Importance);
            this.DrawSortOption(InventorySortField.SaveableSlots);
            this.DrawSortOption(InventorySortField.MaxUsageLevel);
            this.DrawSortOption(InventorySortField.UsageRecipeCount);
            this.DrawSortOption(InventorySortField.Quantity);
            this.DrawSortOption(InventorySortField.NpcSellPrice);
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button(this.sortDescending ? "降序 ▼"u8 : "升序 ▲"u8))
        {
            this.sortDescending = !this.sortDescending;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("点击切换升序 / 降序");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(16f));
        ImGui.Checkbox("仅显示制作材料##onlyMaterials"u8, ref this.onlyCraftingMaterials);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("默认仅显示制作配方原料（含捕鱼产物），排除水晶、装备与消耗品；取消勾选可查看全部物品。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox($"仅看已勾选 ({this.selectedKeys.Count})##onlySelected", ref this.onlySelected);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("开启后只显示当前页面已勾选的条目，方便核对准备加白名单、卖店或丢弃的清单。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(16f));
        if (ImGui.Button("重置筛选"u8))
        {
            this.searchText = string.Empty;
            this.ResetRowFilters();
            this.onlyCraftingMaterials = true;
        }

        ImGui.EndGroup();
        ImGui.Spacing();
        ImGui.Separator();
    }

    private void DrawExpansionCheckbox(UsageExpansionBand band, string label)
    {
        var isChecked = this.selectedExpansions.Contains(band);
        if (ImGui.Checkbox($"{label}###exp_{(int)band}", ref isChecked))
        {
            if (isChecked)
            {
                this.selectedExpansions.Add(band);
            }
            else
            {
                this.selectedExpansions.Remove(band);
            }
        }
    }

    private void DrawRecipeFeatureOption(RecipeFeatureFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###rf_{(int)filter}", this.recipeFeatureFilter == filter))
        {
            this.recipeFeatureFilter = filter;
        }
    }

    private void DrawManualMarkOption(ManualMarkFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###mf_{(int)filter}", this.manualMarkFilter == filter))
        {
            this.manualMarkFilter = filter;
        }
    }

    private void DrawStackStatusOption(StackStatusFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###sf_{(int)filter}", this.stackStatusFilter == filter))
        {
            this.stackStatusFilter = filter;
        }
    }

    private void DrawSortOption(InventorySortField field)
    {
        if (ImGui.Selectable(this.GetSortFieldLabel(field), this.sortField == field))
        {
            this.sortField = field;
            this.sortDescending = field is InventorySortField.Importance
                or InventorySortField.Quantity
                or InventorySortField.NpcSellPrice
                or InventorySortField.MaxUsageLevel
                or InventorySortField.UsageRecipeCount
                or InventorySortField.SaveableSlots;
        }
    }

    private string GetSortFieldLabel(InventorySortField field) => field switch
    {
        InventorySortField.RetainerOrPageOrder => this.scope == InventoryScope.Retainer ? "按雇员顺序" : "按页码顺序",
        InventorySortField.ItemName => "按名称顺序",
        InventorySortField.Importance => "按重要度排序",
        InventorySortField.SaveableSlots => "按可省格数",
        InventorySortField.MaxUsageLevel => "按最高用途等级",
        InventorySortField.UsageRecipeCount => "按用途配方数",
        InventorySortField.Quantity => "按数量排序",
        InventorySortField.NpcSellPrice => "按卖店单价",
        _ => "默认排序",
    };
}
