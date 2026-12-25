using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Presentation;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private static readonly string[] MarketLabels = ["全部", "市场高价升档", "市场廉价可直购", "处置前高价提醒", "无在售或尚未查询"];

    private void DrawFilterAndSortBar()
    {
        ImGui.BeginGroup();
        ImGui.Spacing();
        // 第 1 行：基础筛选（统一带中文标签）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(164f));
        var search = this.model.SearchText;
        if (ImGui.InputTextWithHint("##search"u8, "输入物品名称或 ID…"u8, ref search, 128))
        {
            this.model.SearchText = search;
        }

        if (this.scope == InventoryScope.Retainer)
        {
            var retainers = this.model.RetainerOptions;
            var currentRetainerKey = this.model.SelectedRetainerKey;
            var currentRetainerLabel = string.IsNullOrEmpty(currentRetainerKey)
                ? "全部雇员"
                : retainers.FirstOrDefault(r => string.Equals(r.Key, currentRetainerKey, StringComparison.Ordinal)).Name
                    ?? "全部雇员";

            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("雇员：");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(120f));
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

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("品质：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(80f));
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

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("整理建议：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(104f));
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

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(132f));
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

        // 第 2 行：逐项独立筛选（版本多选 / 用途等级上下限 / 配方特征 / 人工标记）
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("版本：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(122f));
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
            ImGui.SetTooltip("按直接使用该材料的最高等级配方所属版本筛选。可以选择多个版本，全部勾选或全部留空可查看所有版本。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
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

        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        if (ImGui.InputTextWithHint("##usageLvMin"u8, "下限"u8, ref lvMinText, 4, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.UsageLevelMinText = lvMinText;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按最高配方等级筛选。输入 10 表示至少 10 级，留空则不限。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));

        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        if (ImGui.InputTextWithHint("##usageLvMax"u8, "上限"u8, ref lvMaxText, 4, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.UsageLevelMaxText = lvMaxText;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按最高配方等级筛选。输入 80 表示最多 80 级，留空则不限。");
        }

        if (invalidLevelRange)
        {
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            UiFormat.DrawColoredText(UiFormat.ColorDanger, "!");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"等级下限（{parsedMin}）超过上限（{parsedMax}），请调整等级范围。");
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方特征：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(122f));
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

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("个人标记：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(116f));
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

        // 第三行：堆叠体检独立筛选 + 自定义排序 + 范围与已勾选开关 + 重置筛选
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("堆叠：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(134f));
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
            ImGui.SetTooltip("查看分散存放或同时存有 NQ 和 HQ 的物品。可在“功能”页查看合并建议和推荐存放位置。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(140f));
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

        ImGui.SameLine();
        if (ImGui.Button(this.model.SortDescending ? "降序 ▼"u8 : "升序 ▲"u8))
        {
            this.model.SortDescending = !this.model.SortDescending;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("点击切换升序或降序");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(16f));
        var onlyMat = this.model.OnlyCraftingMaterials;
        if (ImGui.Checkbox("仅显示制作材料##onlyMaterials"u8, ref onlyMat))
        {
            this.model.OnlyCraftingMaterials = onlyMat;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("默认显示制作材料，包括可用于制作的水产品。取消勾选可查看全部物品。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        var onlySel = this.model.OnlySelected;
        if (ImGui.Checkbox($"仅看已勾选 ({this.model.SelectedCount})##onlySelected", ref onlySel))
        {
            this.model.OnlySelected = onlySel;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("只显示本页已勾选的物品，方便核对清单。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(16f));
        if (ImGui.Button("重置筛选"u8))
        {
            this.model.ResetAllFilters();
        }

        ImGui.TextUnformatted("难度范围");
        ImGui.SameLine();
        var min = this.model.MinDifficultyScoreText;
        var max = this.model.MaxDifficultyScoreText;
        ImGui.SetNextItemWidth(UiTheme.Scaled(80f));
        if (ImGui.InputTextWithHint("##minDifficulty", "下限", ref min, 16, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.MinDifficultyScoreText = min;
        }

        ImGui.SameLine();
        ImGui.TextUnformatted("–");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(80f));
        if (ImGui.InputTextWithHint("##maxDifficulty", "上限", ref max, 16, ImGuiInputTextFlags.CharsDecimal))
        {
            this.model.MaxDifficultyScoreText = max;
        }

        if (this.plugin.Configuration.Market.Enabled)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(UiTheme.Scaled(170f));
            if (ImGui.BeginCombo("市场特征", MarketLabels[(int)this.model.MarketFilter]))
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

        ImGui.EndGroup();
        ImGui.Spacing();
        ImGui.Separator();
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
