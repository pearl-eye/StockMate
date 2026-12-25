using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal enum WhitelistSortField
{
    UpdatedAt = 0,
    ItemName = 1,
    MaxUsageLevel = 2,
    UsageRecipeCount = 3,
    AutoImportance = 4,
}

/// <summary>
/// 左侧【工具与策略】下与【功能】【指令】同级的独立【白名单】页。
/// 支持全套独立筛选（搜索/标记类型/自动结论/来源/版本多选/等级上下限/配方特征）、排序、复选框批量移除与一键清空。
/// </summary>
internal sealed partial class WhitelistView
{
    private const string ClearAllPopupId = "确认清空白名单？###StockMateWhitelistClearAll";
    private static Vector2 ModalButtonSize => new(UiTheme.Scaled(160f), 0f);

    private readonly Plugin plugin;
    private readonly UsageDetailModal usageModal;
    private readonly ManualOverrideNoteModal manualNoteModal;
    private readonly WhitelistPresetModal presetModal;
    private readonly WhitelistItemSearchModal itemSearchModal;
    private readonly HashSet<uint> selectedItemIds = [];

    private string searchText = string.Empty;
    private ManualMarkFilter markFilter = ManualMarkFilter.All;
    private VerdictFilter autoVerdictFilter = VerdictFilter.All;
    private int sourceFilterCode = -1;
    private readonly HashSet<UsageExpansionBand> selectedExpansions = [];
    private string usageLevelMinText = string.Empty;
    private string usageLevelMaxText = string.Empty;
    private RecipeFeatureFilter recipeFeatureFilter = RecipeFeatureFilter.All;
    private WhitelistSortField sortField = WhitelistSortField.UpdatedAt;
    private bool sortDescending = true;
    private bool onlySelected;

    private bool requestClearAllPopup;
    private bool clearAllPopupOpen;
    private int requestedSubTab = -1;
    private string? toastMessage;
    private long toastTick;

    // 1 级缓存：随白名单/规则/知识索引版本变更才重建全量行
    private long cachedOverrideRev = -1;
    private int cachedPolicyRev = -1;
    private long cachedKnowledgeRev = -1;
    private long cachedAllRowsVersion;
    private List<WhitelistRow> cachedAllRows = [];

    // 2 级缓存：随筛选与排序签名变更才重算可见行
    private long selectionRevision;
    private bool hasVisibleCache;
    private WhitelistFilterSignature cachedFilterSig;
    private List<WhitelistRow> cachedVisibleRows = [];

    // 库存持有量映射缓存：随快照版本刷新
    private string? cachedOwnedCharKey;
    private long cachedOwnedSnapshotRev = -1;
    private IReadOnlyDictionary<uint, int> cachedOwnedMap = new Dictionary<uint, int>();

    private readonly record struct WhitelistFilterSignature(
        long AllRowsVersion,
        string SearchText,
        ManualMarkFilter MarkFilter,
        VerdictFilter AutoVerdictFilter,
        int SourceFilterCode,
        int ExpansionsMask,
        string UsageLevelMinText,
        string UsageLevelMaxText,
        RecipeFeatureFilter RecipeFeatureFilter,
        WhitelistSortField SortField,
        bool SortDescending,
        bool OnlySelected,
        long SelectionRevision);

    public WhitelistView(Plugin plugin, UsageDetailModal usageModal, ManualOverrideNoteModal manualNoteModal)
    {
        this.plugin = plugin;
        this.usageModal = usageModal;
        this.manualNoteModal = manualNoteModal;
        this.presetModal = new WhitelistPresetModal(plugin, this.ShowToast);
        this.itemSearchModal = new WhitelistItemSearchModal(plugin, this.ShowToast);
    }

    public int SelectedCount => this.selectedItemIds.Count;

    private sealed record WhitelistRow(
        ManualItemOverrideEntry Entry,
        ItemMetadata Meta,
        string DisplayName,
        ItemKnowledgeProfile Profile,
        ItemEvaluationResult AutoEvaluation,
        string AutoCompactLabel,
        string AutoTooltip,
        string UsageTooltip);

    public void Draw()
    {
        var store = this.plugin.ManualOverrides;

        UiFormat.DrawColoredText(UiFormat.ColorGold, "白名单与人工覆盖");
        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"共 {store.Count} 种物品  |  永久保护 {store.ProtectedCount} 种  |  人工结论覆盖 {store.VerdictOverrideCount} 种");
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorWarning,
                "材料知识索引正在后台加载，完成后将自动刷新自动结论与用途…");
        }

        ImGui.Spacing();

        if (!ImGui.BeginTabBar("StockMateWhitelistSubTabs"u8, ImGuiTabBarFlags.None))
        {
            return;
        }

        var listTabFlags = this.requestedSubTab == 0 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        var presetTabFlags = this.requestedSubTab == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        var searchTabFlags = this.requestedSubTab == 2 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        this.requestedSubTab = -1;

        if (ImGui.BeginTabItem($"已有白名单 ({store.Count})###WlListTab", listTabFlags))
        {
            ImGui.Spacing();
            this.DrawExistingWhitelistTab(store);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("版本装备 / 爆发药预设###WlPresetTab"u8, presetTabFlags))
        {
            ImGui.Spacing();
            this.presetModal.DrawEmbedded();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("全物品搜索添加###WlSearchTab"u8, searchTabFlags))
        {
            ImGui.Spacing();
            this.itemSearchModal.DrawEmbedded();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
        this.DrawClearAllModal(store);
    }

    private void DrawExistingWhitelistTab(ManualOverrideStore store)
    {
        this.EnsureRowsCache(store);

        this.DrawFilterAndSortBar();
        var visibleRows = this.GetVisibleRows();

        this.DrawSelectionAndActionBar(store, this.cachedAllRows, visibleRows);
        ImGui.Separator();

        if (this.cachedAllRows.Count == 0)
        {
            ImGui.TextWrapped(
                "当前白名单为空。你可以切换到上方「版本装备 / 爆发药预设」一键导入目标装备与爆发药的全部递归材料，或在「全物品搜索添加」中检索任意食物与材料提前锁定。");
            ImGui.Spacing();
            UiFormat.PushGoldButtonStyle();
            if (ImGui.Button("前往「版本装备 / 爆发药预设」"u8))
            {
                this.requestedSubTab = 1;
            }

            UiFormat.PopButtonStyle();
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            if (ImGui.Button("前往「全物品搜索添加」"u8))
            {
                this.requestedSubTab = 2;
            }

            return;
        }

        if (visibleRows.Count == 0)
        {
            ImGui.TextWrapped(this.onlySelected && this.selectedItemIds.Count == 0
                ? "当前没有已勾选的条目。取消勾选“仅看已勾选”即可返回查看全部白名单条目。"
                : "没有符合当前筛选条件的白名单条目。");
            return;
        }

        this.DrawWhitelistTable(store, visibleRows);
    }

    private void DrawFilterAndSortBar()
    {
        // 第 1 行：基础筛选
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("筛选已有：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(174f));
        ImGui.InputTextWithHint("##wlSearch"u8, "名称、备注或 ID..."u8, ref this.searchText, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("标记类型：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(116f));
        if (ImGui.BeginCombo("##wlMarkFilter"u8, InventoryRowViewModel.GetManualMarkFilterLabel(this.markFilter)))
        {
            this.DrawMarkFilterOption(ManualMarkFilter.All, "全部标记");
            this.DrawMarkFilterOption(ManualMarkFilter.ProtectedOnly, "仅看永久保护");
            this.DrawMarkFilterOption(ManualMarkFilter.ManualVerdictOnly, "仅看人工结论");
            this.DrawMarkFilterOption(ManualMarkFilter.ForceLowOnly, "仅人工可精简");
            this.DrawMarkFilterOption(ManualMarkFilter.ForceHighOnly, "仅人工保留");
            this.DrawMarkFilterOption(ManualMarkFilter.HasNoteOnly, "仅看有备注");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("自动结论：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(104f));
        var verdictLabel = UiFormat.GetVerdictFilterLabel(this.autoVerdictFilter);
        if (ImGui.BeginCombo("##wlAutoVerdict"u8, verdictLabel))
        {
            if (ImGui.Selectable("全部"u8, this.autoVerdictFilter == VerdictFilter.All))
            {
                this.autoVerdictFilter = VerdictFilter.All;
            }

            if (ImGui.Selectable("可精简"u8, this.autoVerdictFilter == VerdictFilter.LowDifficulty))
            {
                this.autoVerdictFilter = VerdictFilter.LowDifficulty;
            }

            if (ImGui.Selectable("建议保留"u8, this.autoVerdictFilter == VerdictFilter.HighDifficulty))
            {
                this.autoVerdictFilter = VerdictFilter.HighDifficulty;
            }

            if (ImGui.Selectable("待人工确认"u8, this.autoVerdictFilter == VerdictFilter.PendingReview))
            {
                this.autoVerdictFilter = VerdictFilter.PendingReview;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(132f));
        if (ImGui.BeginCombo("##wlSource"u8, GetSourceFilterLabel(this.sourceFilterCode)))
        {
            if (ImGui.Selectable("全部来源"u8, this.sourceFilterCode == -1))
            {
                this.sourceFilterCode = -1;
            }

            foreach (var srcType in Enum.GetValues<AcquisitionSourceType>())
            {
                var code = (int)srcType;
                if (ImGui.Selectable($"{RulePolicy.GetDisplayName(srcType)}###wlSrc_{code}", this.sourceFilterCode == code))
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

        // 第 2 行：版本多选 / 等级上下限 / 配方特征（与库存页完全一致）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("版本：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(128f));
        var expansionPreview = InventoryRowViewModel.FormatSelectedExpansionsLabel(this.selectedExpansions);
        if (ImGui.BeginCombo("##wlExpFilter"u8, expansionPreview))
        {
            if (ImGui.SmallButton("全选##wlExpAll"u8))
            {
                foreach (var band in InventoryRowViewModel.AllExpansionBands)
                {
                    this.selectedExpansions.Add(band);
                }
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("清空##wlExpClear"u8))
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
            ImGui.SetTooltip("支持多选（例如勾选 2.x;3.x;4.x），大版本更新时可快速筛出旧版本白名单材料并批量移出。");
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
        ImGui.InputTextWithHint("##wlLvMin"u8, "下限"u8, ref this.usageLevelMinText, 4, ImGuiInputTextFlags.CharsDecimal);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        ImGui.InputTextWithHint("##wlLvMax"u8, "上限"u8, ref this.usageLevelMaxText, 4, ImGuiInputTextFlags.CharsDecimal);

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

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方特征：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(128f));
        if (ImGui.BeginCombo("##wlFeature"u8, InventoryRowViewModel.GetRecipeFeatureFilterLabel(this.recipeFeatureFilter)))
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

        // 第 3 行：排序、已勾选开关与重置筛选
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(144f));
        if (ImGui.BeginCombo("##wlSort"u8, GetSortFieldLabel(this.sortField)))
        {
            this.DrawSortOption(WhitelistSortField.UpdatedAt);
            this.DrawSortOption(WhitelistSortField.ItemName);
            this.DrawSortOption(WhitelistSortField.MaxUsageLevel);
            this.DrawSortOption(WhitelistSortField.UsageRecipeCount);
            this.DrawSortOption(WhitelistSortField.AutoImportance);
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button(this.sortDescending ? "降序 ▼##wlSortDir"u8 : "升序 ▲##wlSortDir"u8))
        {
            this.sortDescending = !this.sortDescending;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        ImGui.Checkbox($"仅看已勾选 ({this.selectedItemIds.Count})##wlOnlySel", ref this.onlySelected);

        ImGui.SameLine(0f, UiTheme.Scaled(16f));
        if (ImGui.Button("重置筛选##wlReset"u8))
        {
            this.searchText = string.Empty;
            this.markFilter = ManualMarkFilter.All;
            this.autoVerdictFilter = VerdictFilter.All;
            this.sourceFilterCode = -1;
            this.selectedExpansions.Clear();
            this.usageLevelMinText = string.Empty;
            this.usageLevelMaxText = string.Empty;
            this.recipeFeatureFilter = RecipeFeatureFilter.All;
            this.onlySelected = false;
        }

        ImGui.Separator();
    }

    private void DrawSelectionAndActionBar(
        ManualOverrideStore store,
        IReadOnlyList<WhitelistRow> allRows,
        IReadOnlyList<WhitelistRow> visibleRows)
    {
        // 第 4 行：勾选工具
        if (ImGui.SmallButton("全选当前##wlSelAll"u8))
        {
            var changed = false;
            foreach (var row in visibleRows)
            {
                changed |= this.selectedItemIds.Add(row.Entry.ItemId);
            }

            if (changed)
            {
                this.selectionRevision++;
            }
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("反选##wlSelInv"u8))
        {
            if (visibleRows.Count > 0)
            {
                foreach (var row in visibleRows)
                {
                    if (!this.selectedItemIds.Add(row.Entry.ItemId))
                    {
                        this.selectedItemIds.Remove(row.Entry.ItemId);
                    }
                }

                this.selectionRevision++;
            }
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("清空勾选##wlSelClr"u8))
        {
            if (this.selectedItemIds.Count > 0)
            {
                this.selectedItemIds.Clear();
                this.selectionRevision++;
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            this.selectedItemIds.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            $"已选 {this.selectedItemIds.Count} 项（当前筛选 {visibleRows.Count} / 总计 {allRows.Count}）");

        // 第 5 行：批量移出与一键清空
        var hasSelection = this.selectedItemIds.Count > 0;
        ImGui.BeginDisabled(!hasSelection);

        UiFormat.PushAmberButtonStyle();
        if (ImGui.Button("移出白名单（移除选中项）"u8))
        {
            var removed = store.ClearRange(this.selectedItemIds.ToList());
            if (removed > 0)
            {
                this.plugin.SaveConfiguration();
            }

            this.selectedItemIds.Clear();
            this.selectionRevision++;
            this.ShowToast($"已将 {removed} 种物品彻底移出白名单与人工覆盖。");
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("移除当前勾选物品的全部永久保护、人工结论覆盖与备注（恢复为自动规则判断）。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.Button("仅取消保护（保留备注/结论）"u8))
        {
            var unlocked = store.RemoveProtectionRange(this.selectedItemIds.ToList());
            if (unlocked > 0)
            {
                this.plugin.SaveConfiguration();
            }

            this.selectedItemIds.Clear();
            this.selectionRevision++;
            this.ShowToast(unlocked > 0
                ? $"已取消 {unlocked} 种物品的永久保护锁（保留其备注或人工结论）。"
                : "选中项中没有开启永久保护的条目。");
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("仅解除选中项的“永久保护”锁定，若物品还带有备注或人工结论则予以保留；无其他标记的条目会自动移除。");
        }

        ImGui.EndDisabled();

        UiFormat.DrawInlineVerticalDivider(UiTheme.Scaled(12f));

        ImGui.BeginDisabled(store.Count == 0);
        UiFormat.PushDangerButtonStyle();
        if (ImGui.Button("一键清空白名单"u8))
        {
            this.requestClearAllPopup = true;
            this.clearAllPopupOpen = true;
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("一键清空全部永久保护白名单（点击后先弹出二次确认，可选择仅清空永久保护或清空全部标记）。");
        }

        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(this.toastMessage))
        {
            if (Environment.TickCount64 - this.toastTick < 4000)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(12f));
                UiFormat.DrawColoredText(UiFormat.ColorGold, this.toastMessage);
            }
            else
            {
                this.toastMessage = null;
            }
        }
    }

    private void DrawClearAllModal(ManualOverrideStore store)
    {
        if (this.requestClearAllPopup)
        {
            ImGui.OpenPopup(ClearAllPopupId);
            this.requestClearAllPopup = false;
        }

        if (!ImGui.BeginPopupModal(ClearAllPopupId, ref this.clearAllPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorDanger, "确认执行一键清空操作？");
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextWrapped(
            $"当前共有 {store.Count} 条人工记录（其中永久保护 {store.ProtectedCount} 项、人工结论覆盖 {store.VerdictOverrideCount} 项）。");
        ImGui.TextWrapped("清空后，相关物品将解除防误删保护并恢复由自动规则引擎判定，此操作不可撤销。");
        ImGui.Spacing();

        ImGui.BeginDisabled(store.ProtectedCount == 0);
        UiFormat.PushAmberButtonStyle();
        if (UiControls.HoldButton(
                $"长按仅清空全部保护 ({store.ProtectedCount})##clrProtOnly",
                new Vector2(UiTheme.Scaled(210f), 0f),
                duration: 0.9f,
                holdTooltip: "按住鼠标左键约 0.9 秒蓄力确认，仅解除永久保护（保留备注与人工结论），松手即取消。"))
        {
            var unlocked = store.ClearAllProtection();
            if (unlocked > 0)
            {
                this.plugin.SaveConfiguration();
            }

            if (this.selectedItemIds.Count > 0)
            {
                this.selectedItemIds.Clear();
                this.selectionRevision++;
            }

            this.ShowToast($"已清空全部 {unlocked} 项永久保护白名单（保留其余备注/人工结论）。");
            this.clearAllPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        UiFormat.PushDangerButtonStyle();
        if (UiControls.HoldButton(
                $"长按清空全部标记 ({store.Count})##clrAllMarks",
                new Vector2(UiTheme.Scaled(198f), 0f),
                duration: 1.0f,
                holdTooltip: "按住鼠标左键约 1 秒蓄力确认，将清空全部白名单、备注与人工覆盖（不可撤销），松手即取消。"))
        {
            var cleared = store.ClearAll();
            if (cleared > 0)
            {
                this.plugin.SaveConfiguration();
            }

            if (this.selectedItemIds.Count > 0)
            {
                this.selectedItemIds.Clear();
                this.selectionRevision++;
            }
            this.ShowToast($"已清空全部 {cleared} 条白名单与人工覆盖记录。");
            this.clearAllPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.Button("取消"u8, ModalButtonSize))
        {
            this.clearAllPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        ImGui.EndPopup();
    }

    private void ShowToast(string message)
    {
        this.toastMessage = message;
        this.toastTick = Environment.TickCount64;
    }
}
