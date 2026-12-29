using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Presentation;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private static readonly string[] MarketLabels = ["全部", "高价建议保留", "市场低价", "售卖或丢弃前高价提醒", "无在售或尚未查询"];
    private string categorySearch = string.Empty;
    private IReadOnlyList<(uint Id, string Name)>? categoryMatches;

    private void DrawFilterAndSortBar()
    {
        ImGui.BeginGroup();
        ImGui.Spacing();
        var rowRightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var itemGap = UiTheme.Scaled(10f);

        var firstInRow = true;
        this.DrawSearchFilter(ref firstInRow, rowRightEdge, itemGap);
        if (this.scope == InventoryScope.Retainer)
        {
            this.DrawRetainerFilter(ref firstInRow, rowRightEdge, itemGap);
        }

        this.DrawQualityFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawCategoryFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawSourceFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawVerdictFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawImportanceScoreFilter(ref firstInRow, rowRightEdge, itemGap);

        ImGui.Spacing();
        firstInRow = true;
        this.DrawExpansionFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawRecipeLevelFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawRecipeFeatureFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawManualMarkFilter(ref firstInRow, rowRightEdge, itemGap);
        this.DrawStackStatusFilter(ref firstInRow, rowRightEdge, itemGap);
        if (this.plugin.Configuration.Market.Enabled)
        {
            this.DrawMarketFeatureFilter(ref firstInRow, rowRightEdge, itemGap);
        }

        ImGui.Spacing();
        firstInRow = true;
        this.DrawSortControls(ref firstInRow, rowRightEdge, itemGap);
        this.DrawFilterSwitches(ref firstInRow, rowRightEdge);

        if (this.model.OnlyCraftingMaterials && this.model.SelectedCategories.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "当前分类只显示制作材料。查看鱼饵、餐食等物品时，请取消勾选“仅显示制作材料”。");
        }

        ImGui.EndGroup();
        ImGui.Spacing();
        ImGui.Separator();
    }

    private static void BeginFlowGroup(ref bool firstInRow, float groupWidth, float rowRightEdge, float spacing)
    {
        if (firstInRow)
        {
            firstInRow = false;
            return;
        }

        var prevRight = ImGui.GetItemRectMax().X;
        if (!InventoryUiHelpers.ShouldWrapFlowItem(prevRight, groupWidth, rowRightEdge, isFirstInRow: false, spacing))
        {
            ImGui.SameLine(0f, spacing);
        }
    }

    private static float MeasureLabeledControl(string label, float controlWidth) =>
        ImGui.CalcTextSize(label).X + UiTheme.Scaled(4f) + controlWidth;

    private static float MeasureRangeControl(string label, float boxWidth) =>
        ImGui.CalcTextSize(label).X + UiTheme.Scaled(12f) + ImGui.CalcTextSize("~").X + (boxWidth * 2f);

    private void DrawSearchFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(138f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("搜索：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        var search = this.model.SearchText;
        if (ImGui.InputTextWithHint("##search"u8, "输入物品名称或 ID…"u8, ref search, 128))
        {
            this.model.SearchText = search;
        }
    }

    private void DrawCategoryFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(120f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("物品分类", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("物品分类");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        var selected = this.model.SelectedCategories;
        var preview = selected.Count switch
        {
            0 => "全部分类",
            1 => this.plugin.Knowledge.GetUiCategoryName(selected.First()),
            _ => $"已选 {selected.Count} 类",
        };
        if (!ImGui.BeginCombo("##inventoryCategory"u8, preview, ImGuiComboFlags.HeightLarge))
        {
            return;
        }

        var categories = this.plugin.Knowledge.GetSelectableUiCategories();
        ImGui.SetNextItemWidth(UiTheme.Scaled(220f));
        if (ImGui.InputTextWithHint("##categorySearch"u8, "搜索分类"u8, ref this.categorySearch, 80)
            || this.categoryMatches is null)
        {
            var term = this.categorySearch.Trim();
            this.categoryMatches = term.Length == 0 ? categories
                : categories.Where(c => c.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        var matches = this.categoryMatches;
        if (ImGui.SmallButton(matches == categories ? "全选分类" : "全选搜索结果"))
        {
            foreach (var category in matches)
            {
                this.model.SetCategorySelected(category.Id, true);
            }
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("清除筛选##category"u8))
        {
            this.model.ClearCategories();
            this.categorySearch = string.Empty;
            this.categoryMatches = categories;
        }

        if (matches.Count == 0)
        {
            ImGui.TextUnformatted("没有找到分类");
        }

        if (ImGui.BeginChild("CategoryList"u8, new(UiTheme.Scaled(230f), ImGui.GetFrameHeightWithSpacing() * 8)))
        {
            foreach (var (id, name) in matches)
            {
                var check = selected.Contains(id);
                if (ImGui.Checkbox($"{name}###category{id}", ref check))
                {
                    this.model.SetCategorySelected(id, check);
                }
            }
        }

        ImGui.EndChild();
        ImGui.EndCombo();
    }

    private void DrawRetainerFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var retainers = this.model.RetainerOptions;
        var currentRetainerKey = this.model.SelectedRetainerKey;
        var currentRetainerLabel = string.IsNullOrEmpty(currentRetainerKey)
            ? "全部雇员"
            : retainers.FirstOrDefault(r => string.Equals(r.Key, currentRetainerKey, StringComparison.Ordinal)).Name
                ?? "全部雇员";

        var width = UiTheme.Scaled(100f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("雇员：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("雇员：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##retainerFilter"u8, currentRetainerLabel))
        {
            if (ImGui.Selectable("全部雇员"u8, string.IsNullOrEmpty(currentRetainerKey)))
            {
                this.model.SelectedRetainerKey = string.Empty;
            }

            foreach (var retainer in retainers)
            {
                var selected = string.Equals(currentRetainerKey, retainer.Key, StringComparison.Ordinal);
                if (ImGui.Selectable($"{retainer.Name}###ret_{retainer.Key}", selected))
                {
                    this.model.SelectedRetainerKey = retainer.Key;
                }
            }

            ImGui.EndCombo();
        }
    }

    private void DrawQualityFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(70f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("品质：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("品质：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        var qualityLabel = this.model.QualityFilter switch
        {
            QualityFilter.NormalOnly => "仅看 NQ",
            QualityFilter.HqOnly => "仅看 HQ",
            _ => "全部",
        };
        if (ImGui.BeginCombo("##quality"u8, qualityLabel))
        {
            if (ImGui.Selectable("全部"u8, this.model.QualityFilter == QualityFilter.All))
            {
                this.model.QualityFilter = QualityFilter.All;
            }

            if (ImGui.Selectable("仅看 NQ"u8, this.model.QualityFilter == QualityFilter.NormalOnly))
            {
                this.model.QualityFilter = QualityFilter.NormalOnly;
            }

            if (ImGui.Selectable("仅看 HQ"u8, this.model.QualityFilter == QualityFilter.HqOnly))
            {
                this.model.QualityFilter = QualityFilter.HqOnly;
            }

            ImGui.EndCombo();
        }
    }

    private void DrawSourceFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(104f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("来源：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##sourceFilter"u8, InventoryPageModel.GetSourceFilterLabel(this.model.SourceFilterCode)))
        {
            if (ImGui.Selectable("全部来源"u8, this.model.SourceFilterCode == -1))
            {
                this.model.SourceFilterCode = -1;
            }

            foreach (var srcType in Enum.GetValues<AcquisitionSourceType>())
            {
                var code = (int)srcType;
                if (ImGui.Selectable($"{RulePolicy.GetDisplayName(srcType)}###src_{code}", this.model.SourceFilterCode == code))
                {
                    this.model.SourceFilterCode = code;
                }
            }

            ImGui.Separator();
            if (ImGui.Selectable("特殊武器"u8, this.model.SourceFilterCode == InventoryPageModel.SourceFilterSpecialWeapon))
            {
                this.model.SourceFilterCode = InventoryPageModel.SourceFilterSpecialWeapon;
            }

            if (ImGui.Selectable("绝版物品"u8, this.model.SourceFilterCode == InventoryPageModel.SourceFilterUnobtainable))
            {
                this.model.SourceFilterCode = InventoryPageModel.SourceFilterUnobtainable;
            }

            if (ImGui.Selectable("来源未知"u8, this.model.SourceFilterCode == InventoryPageModel.SourceFilterUnidentified))
            {
                this.model.SourceFilterCode = InventoryPageModel.SourceFilterUnidentified;
            }

            ImGui.EndCombo();
        }
    }

    private void DrawVerdictFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(90f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("整理建议：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("整理建议：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        var verdictLabel = UiFormat.GetVerdictFilterLabel(this.model.VerdictFilter);
        if (ImGui.BeginCombo("##verdict"u8, verdictLabel))
        {
            if (ImGui.Selectable("全部"u8, this.model.VerdictFilter == VerdictFilter.All))
            {
                this.model.VerdictFilter = VerdictFilter.All;
            }

            if (ImGui.Selectable("可精简"u8, this.model.VerdictFilter == VerdictFilter.LowDifficulty))
            {
                this.model.VerdictFilter = VerdictFilter.LowDifficulty;
            }

            if (ImGui.Selectable("建议保留"u8, this.model.VerdictFilter == VerdictFilter.HighDifficulty))
            {
                this.model.VerdictFilter = VerdictFilter.HighDifficulty;
            }

            if (ImGui.Selectable("优先保留"u8, this.model.VerdictFilter == VerdictFilter.PriorityKeep))
            {
                this.model.VerdictFilter = VerdictFilter.PriorityKeep;
            }

            if (ImGui.Selectable("待确认"u8, this.model.VerdictFilter == VerdictFilter.PendingReview))
            {
                this.model.VerdictFilter = VerdictFilter.PendingReview;
            }

            ImGui.EndCombo();
        }
    }

    private void DrawImportanceScoreFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var boxWidth = UiTheme.Scaled(42f);
        BeginFlowGroup(ref firstInRow, MeasureRangeControl("重要值：", boxWidth), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("重要值：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        var min = this.model.MinDifficultyScoreText;
        var max = this.model.MaxDifficultyScoreText;
        var range = InventoryUiHelpers.ParseScoreRange(min, max);
        if (range.IsInvalid)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorDanger);
        }

        ImGui.SetNextItemWidth(boxWidth);
        if (ImGui.InputTextWithHint("##minDifficulty"u8, "下限"u8, ref min, 16, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.MinDifficultyScoreText = min;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("可只填上限或下限，留空则不限。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        ImGui.SetNextItemWidth(boxWidth);
        if (ImGui.InputTextWithHint("##maxDifficulty"u8, "上限"u8, ref max, 16, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.MaxDifficultyScoreText = max;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("可只填上限或下限，留空则不限。");
        }

        if (range.IsInvalid)
        {
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(UiFormat.ColorDanger, "!");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"重要值下限（{range.Min}）超过上限（{range.Max}），请调整范围。");
            }
        }
    }

    private void DrawExpansionFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(94f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("版本：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("版本：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        var expansionPreview = InventoryRowViewModel.FormatSelectedExpansionsLabel(this.model.SelectedExpansions);
        if (ImGui.BeginCombo("##expansionFilter"u8, expansionPreview))
        {
            if (ImGui.SmallButton("全选##expAll"u8))
            {
                this.model.SelectAllExpansions();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("清空##expClear"u8))
            {
                this.model.ClearExpansions();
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
            ImGui.SetTooltip("按直接使用该材料的最高等级配方所属版本筛选。可多选，留空则不限。");
        }
    }

    private void DrawRecipeLevelFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var boxWidth = UiTheme.Scaled(42f);
        BeginFlowGroup(ref firstInRow, MeasureRangeControl("配方等级：", boxWidth), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方等级：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        var lvMinText = this.model.UsageLevelMinText;
        var lvMaxText = this.model.UsageLevelMaxText;
        var parsedMin = InventoryRowViewModel.ParseOptionalLevel(lvMinText);
        var parsedMax = InventoryRowViewModel.ParseOptionalLevel(lvMaxText);
        var invalidLevelRange = parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value;
        if (invalidLevelRange)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorDanger);
        }

        ImGui.SetNextItemWidth(boxWidth);
        if (ImGui.InputTextWithHint("##usageLvMin"u8, "下限"u8, ref lvMinText, 4, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.UsageLevelMinText = lvMinText;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按直接使用该材料的最高配方等级筛选。留空则不限。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        ImGui.SetNextItemWidth(boxWidth);
        if (ImGui.InputTextWithHint("##usageLvMax"u8, "上限"u8, ref lvMaxText, 4, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.UsageLevelMaxText = lvMaxText;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按直接使用该材料的最高配方等级筛选。留空则不限。");
        }

        if (invalidLevelRange)
        {
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(UiFormat.ColorDanger, "!");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"等级下限（{parsedMin}）超过上限（{parsedMax}），请调整等级范围。");
            }
        }
    }

    private void DrawRecipeFeatureFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(98f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("配方特征：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方特征：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##recipeFeatureFilter"u8, InventoryRowViewModel.GetRecipeFeatureFilterLabel(this.model.RecipeFeatureFilter)))
        {
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.All, "全部特征");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.NormalOnly, "仅常规配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasMasterBook, "含秘籍配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasExpert, "含高难配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasMasterOrExpert, "含秘籍或高难配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.QuestOnly, "仅任务配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.NoRecipeUsage, "暂无制作用途");
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按使用该材料的配方类型筛选，可选择秘籍、高难或任务配方等。");
        }
    }

    private void DrawManualMarkFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(98f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("个人标记：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("个人标记：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##manualMarkFilter"u8, InventoryRowViewModel.GetManualMarkFilterLabel(this.model.ManualMarkFilter)))
        {
            this.DrawManualMarkOption(ManualMarkFilter.All, "全部标记");
            this.DrawManualMarkOption(ManualMarkFilter.ExcludeProtected, "隐藏永久保护物品");
            this.DrawManualMarkOption(ManualMarkFilter.ProtectedOnly, "仅看永久保护物品");
            this.DrawManualMarkOption(ManualMarkFilter.ManualVerdictOnly, "仅看手动设置的建议");
            this.DrawManualMarkOption(ManualMarkFilter.ForceLowOnly, "手动标记为可精简");
            this.DrawManualMarkOption(ManualMarkFilter.ForceHighOnly, "手动标记为建议保留");
            this.DrawManualMarkOption(ManualMarkFilter.HasNoteOnly, "仅看有备注的物品");
            this.DrawManualMarkOption(ManualMarkFilter.UnmarkedOnly, "仅看未标记的物品");
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按永久保护、手动设置的整理建议或个人备注筛选。");
        }
    }

    private void DrawStackStatusFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(100f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("堆叠：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("堆叠：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##stackStatusFilter"u8, InventoryRowViewModel.GetStackStatusFilterLabel(this.model.StackStatusFilter)))
        {
            this.DrawStackStatusOption(StackStatusFilter.All, "全部物品");
            this.DrawStackStatusOption(StackStatusFilter.CanMergeAny, "合并后可节省空间");
            this.DrawStackStatusOption(StackStatusFilter.CrossLocation, "分散在多个存放位置");
            this.DrawStackStatusOption(StackStatusFilter.SameLocation, "在同一位置分成多组");
            this.DrawStackStatusOption(StackStatusFilter.MixedQuality, "同时存有 NQ 和 HQ");
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("在“功能”页选择“合并物品”，可查看推荐存放位置。");
        }
    }

    private void DrawMarketFeatureFilter(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var width = UiTheme.Scaled(126f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("市场特征：", width), rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("市场特征：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##marketFilter"u8, MarketLabels[(int)this.model.MarketFilter]))
        {
            for (var i = 0; i < MarketLabels.Length; i++)
            {
                if (ImGui.Selectable(MarketLabels[i], (int)this.model.MarketFilter == i))
                {
                    this.model.MarketFilter = (MarketRowFilter)i;
                }
            }

            ImGui.EndCombo();
        }
    }

    private void DrawSortControls(ref bool firstInRow, float rowRightEdge, float gap)
    {
        var comboWidth = UiTheme.Scaled(136f);
        var dirLabel = this.model.SortDescending ? "降序 ▼" : "升序 ▲";
        var dirWidth = ImGui.CalcTextSize(dirLabel).X + (ImGui.GetStyle().FramePadding.X * 2f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("排序：", comboWidth) + UiTheme.Scaled(6f) + dirWidth, rowRightEdge, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(comboWidth);
        if (ImGui.BeginCombo("##sortField"u8, this.GetSortFieldLabel(this.model.SortField)))
        {
            this.DrawSortOption(InventorySortField.RetainerOrPageOrder);
            this.DrawSortOption(InventorySortField.ItemName);
            this.DrawSortOption(InventorySortField.Importance);
            this.DrawSortOption(InventorySortField.SaveableSlots);
            this.DrawSortOption(InventorySortField.MaxUsageLevel);
            this.DrawSortOption(InventorySortField.UsageRecipeCount);
            this.DrawSortOption(InventorySortField.Quantity);
            this.DrawSortOption(InventorySortField.NpcSellPrice);
            if (this.plugin.Configuration.Market.Enabled)
            {
                this.DrawSortOption(InventorySortField.MarketUnitPrice);
                this.DrawSortOption(InventorySortField.MarketTotalValue);
                this.DrawSortOption(InventorySortField.MarketOverNpcDiff);
                this.DrawSortOption(InventorySortField.DailySaleVelocity);
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button(this.model.SortDescending ? "降序 ▼"u8 : "升序 ▲"u8))
        {
            this.model.SortDescending = !this.model.SortDescending;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("点击切换升序或降序");
        }
    }

    private void DrawFilterSwitches(ref bool firstInRow, float rowRightEdge)
    {
        var frameHeight = ImGui.GetFrameHeight();
        var innerSpacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var onlyMatWidth = frameHeight + innerSpacing + ImGui.CalcTextSize("仅显示制作材料").X;
        BeginFlowGroup(ref firstInRow, onlyMatWidth, rowRightEdge, UiTheme.Scaled(14f));
        var onlyMat = this.model.OnlyCraftingMaterials;
        if (ImGui.Checkbox("仅显示制作材料##onlyMaterials"u8, ref onlyMat))
        {
            this.model.OnlyCraftingMaterials = onlyMat;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("包括可用于制作的水产品。取消勾选可查看其他物品。");
        }

        var onlySelLabel = $"仅看已勾选 ({this.model.SelectedCount})";
        var onlySelWidth = frameHeight + innerSpacing + ImGui.CalcTextSize(onlySelLabel).X;
        BeginFlowGroup(ref firstInRow, onlySelWidth, rowRightEdge, UiTheme.Scaled(12f));
        var onlySel = this.model.OnlySelected;
        if (ImGui.Checkbox($"{onlySelLabel}##onlySelected", ref onlySel))
        {
            this.model.OnlySelected = onlySel;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("其他筛选条件仍然生效。隐藏的已选物品也会列入售卖或丢弃清单。");
        }

        var resetWidth = ImGui.CalcTextSize("重置筛选").X + (ImGui.GetStyle().FramePadding.X * 2f);
        BeginFlowGroup(ref firstInRow, resetWidth, rowRightEdge, UiTheme.Scaled(14f));
        if (ImGui.Button("重置筛选"u8))
        {
            this.model.ResetAllFilters();
            this.categorySearch = string.Empty;
            this.categoryMatches = null;
        }
    }

    private void DrawExpansionCheckbox(UsageExpansionBand band, string label)
    {
        var isChecked = this.model.SelectedExpansions.Contains(band);
        if (ImGui.Checkbox($"{label}###exp_{(int)band}", ref isChecked))
        {
            this.model.SetExpansionSelected(band, isChecked);
        }
    }

    private void DrawRecipeFeatureOption(RecipeFeatureFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###rf_{(int)filter}", this.model.RecipeFeatureFilter == filter))
        {
            this.model.RecipeFeatureFilter = filter;
        }
    }

    private void DrawManualMarkOption(ManualMarkFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###mf_{(int)filter}", this.model.ManualMarkFilter == filter))
        {
            this.model.ManualMarkFilter = filter;
        }
    }

    private void DrawStackStatusOption(StackStatusFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###sf_{(int)filter}", this.model.StackStatusFilter == filter))
        {
            this.model.StackStatusFilter = filter;
        }
    }

    private void DrawSortOption(InventorySortField field)
    {
        if (ImGui.Selectable(this.GetSortFieldLabel(field), this.model.SortField == field))
        {
            this.model.SelectSortField(field);
        }
    }

    private string GetSortFieldLabel(InventorySortField field) => field switch
    {
        InventorySortField.RetainerOrPageOrder => this.scope == InventoryScope.Retainer ? "按雇员顺序" : "按页码顺序",
        InventorySortField.ItemName => "按物品名称",
        InventorySortField.Importance => "按重要程度",
        InventorySortField.SaveableSlots => "按可节省的格数",
        InventorySortField.MaxUsageLevel => "按最高配方等级",
        InventorySortField.UsageRecipeCount => "按配方数量",
        InventorySortField.Quantity => "按物品数量",
        InventorySortField.MarketUnitPrice => "市场最低单价",
        InventorySortField.MarketTotalValue => "市场估算总值",
        InventorySortField.MarketOverNpcDiff => "市场与回收差额",
        InventorySortField.DailySaleVelocity => "日均销量",
        InventorySortField.NpcSellPrice => "按 npc商店售卖单价",
        _ => "默认排序",
    };
}
