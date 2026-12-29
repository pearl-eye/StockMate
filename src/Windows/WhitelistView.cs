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
/// 【白名单】页面：包含物品列表（含内置特殊武器保护组与白名单分组管理、筛选排序与批量操作）、
/// 装备与爆发药预设与搜索全部物品三个子页。
/// </summary>
internal sealed partial class WhitelistView
{
    private const string ClearAllPopupId = "清空白名单###StockMateWhitelistClearAll";
    private static Vector2 ModalButtonSize => new(UiTheme.Scaled(160f), 0f);

    private readonly Plugin plugin;
    private readonly UsageDetailModal usageModal;
    private readonly ManualOverrideNoteModal manualNoteModal;
    private readonly WhitelistPresetModal presetModal;
    private readonly WhitelistItemSearchModal itemSearchModal;
    private readonly WhitelistQuantityCache quantities = new();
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
    private bool showAdvancedFilters;

    private bool requestClearAllPopup;
    private bool clearAllPopupOpen;
    private uint rowGroupPopupItemId;
    private bool requestRowGroupPopup;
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

    private IReadOnlyDictionary<uint, int> cachedOwnedMap = new Dictionary<uint, int>();

    private readonly record struct WhitelistFilterSignature(
        long AllRowsVersion,
        string ActiveGroupFilterId,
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
        this.presetModal = new WhitelistPresetModal(plugin, this.ShowToast, this.quantities);
        this.itemSearchModal = new WhitelistItemSearchModal(plugin, this.ShowToast, this.quantities);
    }

    public int SelectedCount => this.selectedItemIds.Count;

    private sealed record WhitelistRow(
        ManualItemOverrideEntry Entry,
        ItemMetadata Meta,
        string DisplayName,
        ItemKnowledgeProfile Profile,
        ItemEvaluationResult AutoEvaluation,
        bool IsKnowledgeReady)
    {
        private string? autoTooltip;
        private string? usageTooltip;
        private string? verdictLabel;
        private string? groupNames;

        public string AutoTooltip => this.autoTooltip ??= this.IsKnowledgeReady
            ? this.AutoEvaluation.FormatDetailedTooltip(this.Profile, this.DisplayName)
            : "整理建议暂不可用。";

        public string UsageTooltip => this.usageTooltip ??= this.IsKnowledgeReady
            ? this.Profile.Usage.FormatUsageTooltip()
            : "材料用途暂不可用。";

        public string VerdictLabel => this.verdictLabel ??= this.FormatVerdictLabel();

        public string GetGroupNames(ManualOverrideStore store) => this.groupNames ??=
            this.Entry.IsProtected && this.Entry.GroupIds.Count > 0
                ? string.Join("、", this.Entry.GroupIds.Select(store.GetGroupName))
                : string.Empty;

        private string FormatVerdictLabel()
        {
            var automatic = this.IsKnowledgeReady ? this.AutoEvaluation.FormatCompactVerdictLabel(this.Profile) : "待确认";
            return this.Entry.VerdictOverride switch
            {
                ManualVerdictOverride.ForceHighDifficulty => $"[手动保留] {automatic}",
                ManualVerdictOverride.ForceLowDifficulty => $"[手动精简] {automatic}",
                _ => automatic,
            };
        }
    }

    public void Draw()
    {
        var store = this.plugin.ManualOverrides;

        UiFormat.DrawColoredText(UiFormat.ColorGold, "白名单与手动标记");
        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"永久保护 {store.ProtectedCount} 种 · 手动标记 {store.VerdictOverrideCount} 种");
        ImGui.Spacing();

        if (!ImGui.BeginTabBar("StockMateWhitelistSubTabs"u8, ImGuiTabBarFlags.None))
        {
            return;
        }

        var listTabFlags = this.requestedSubTab == 0 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        var presetTabFlags = this.requestedSubTab == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        var searchTabFlags = this.requestedSubTab == 2 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        this.requestedSubTab = -1;

        if (ImGui.BeginTabItem($"物品列表 ({store.Count})###WlListTab", listTabFlags))
        {
            ImGui.Spacing();
            this.DrawExistingWhitelistTab(store);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("装备与爆发药预设###WlPresetTab"u8, presetTabFlags))
        {
            ImGui.Spacing();
            this.presetModal.DrawEmbedded();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("搜索全部物品###WlSearchTab"u8, searchTabFlags))
        {
            ImGui.Spacing();
            this.itemSearchModal.DrawEmbedded();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
        this.DrawClearAllModal(store);
        this.DrawGroupCrudModals(store);
    }

    private void DrawExistingWhitelistTab(ManualOverrideStore store)
    {
        this.RefreshOwnedItems();

        var avail = ImGui.GetContentRegionAvail();
        var leftWidth = Math.Clamp(avail.X * 0.21f, UiTheme.Scaled(168f), UiTheme.Scaled(240f));
        var rightWidth = MathF.Max(UiTheme.Scaled(320f), avail.X - leftWidth - UiTheme.Scaled(10f));

        if (ImGui.BeginChild("StockMateWlGroupsLeftPane"u8, new Vector2(leftWidth, 0f), true, ImGuiWindowFlags.None))
        {
            this.DrawWhitelistGroupsSidebar(store);
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        if (ImGui.BeginChild("StockMateWlItemsRightPane"u8, new Vector2(rightWidth, 0f), false, ImGuiWindowFlags.None))
        {
            if (this.IsViewingSpecialWeaponsGroup)
            {
                this.DrawBuiltInSpecialWeaponsPane();
            }
            else
            {
                if (!this.plugin.Knowledge.IsReady)
                {
                    UiFormat.DrawKnowledgeStatus(this.plugin.Knowledge);
                }

                this.EnsureRowsCache(store);
                if (this.IsViewingCustomGroup)
                {
                    this.DrawActiveCustomGroupHeader(store);
                }

                this.DrawFilterAndSortBar();
                var visibleRows = this.GetVisibleRows();
                var scopeCount = this.IsViewingCustomGroup
                    ? store.GetGroupItemCount(this.activeGroupFilterId)
                    : this.cachedAllRows.Count;

                this.DrawSelectionAndActionBar(store, scopeCount, visibleRows);
                ImGui.Separator();

                if (scopeCount == 0)
                {
                    ImGui.TextWrapped(this.IsViewingCustomGroup
                        ? "本组暂无物品。点击「+ 添加物品」可搜索并加入本组。"
                        : "可按预设批量添加制作材料，或按名称、ID 搜索物品。");
                    ImGui.Spacing();
                    UiFormat.PushGoldButtonStyle();
                    if (ImGui.Button("查看装备与爆发药预设"u8))
                    {
                        this.requestedSubTab = 1;
                    }

                    UiFormat.PopButtonStyle();
                    ImGui.SameLine(0f, UiTheme.Scaled(8f));
                    if (ImGui.Button("搜索全部物品"u8))
                    {
                        if (this.IsViewingCustomGroup)
                        {
                            this.itemSearchModal.SetTargetGroup(this.activeGroupFilterId);
                        }

                        this.requestedSubTab = 2;
                    }
                }
                else if (visibleRows.Count == 0)
                {
                    ImGui.TextWrapped(this.onlySelected && this.selectedItemIds.Count == 0
                        ? "尚未勾选物品。请在「更多」中取消「仅看已勾选」。"
                        : "没有符合筛选条件的物品。");
                }
                else
                {
                    this.DrawWhitelistTable(store, visibleRows);
                }
            }
        }

        ImGui.EndChild();
    }

    private void DrawFilterAndSortBar()
    {
        var activeAdvCount = this.CountActiveAdvancedFilters();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(184f));
        ImGui.InputTextWithHint("##wlSearch"u8, "名称、备注或 ID…"u8, ref this.searchText, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(134f));
        if (ImGui.BeginCombo("##wlSort"u8, GetSortFieldLabel(this.sortField)))
        {
            this.DrawSortOption(WhitelistSortField.UpdatedAt);
            this.DrawSortOption(WhitelistSortField.ItemName);
            this.DrawSortOption(WhitelistSortField.MaxUsageLevel);
            this.DrawSortOption(WhitelistSortField.UsageRecipeCount);
            this.DrawSortOption(WhitelistSortField.AutoImportance);
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        if (ImGui.Button(this.sortDescending ? "▼##wlSortDir"u8 : "▲##wlSortDir"u8))
        {
            this.sortDescending = !this.sortDescending;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(this.sortDescending ? "点击改为升序" : "点击改为降序");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        var advLabel = activeAdvCount > 0
            ? $"高级筛选 ({activeAdvCount}) {(this.showAdvancedFilters ? "▲" : "▼")}##wlAdvToggle"
            : $"高级筛选 {(this.showAdvancedFilters ? "▲" : "▼")}##wlAdvToggle";
        if (activeAdvCount > 0)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.Button(advLabel))
        {
            this.showAdvancedFilters = !this.showAdvancedFilters;
        }

        if (activeAdvCount > 0)
        {
            UiFormat.PopButtonStyle();
        }

        var hasAnyFilter = activeAdvCount > 0 || !string.IsNullOrWhiteSpace(this.searchText) || this.onlySelected;
        if (hasAnyFilter)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            if (ImGui.Button("重置##wlReset"u8))
            {
                this.ResetAllFilters();
            }
        }

        if (this.showAdvancedFilters)
        {
            ImGui.Spacing();
            this.DrawAdvancedFiltersPanel();
        }
    }

    private int CountActiveAdvancedFilters()
    {
        var count = 0;
        if (this.markFilter != ManualMarkFilter.All) count++;
        if (this.autoVerdictFilter != VerdictFilter.All) count++;
        if (this.sourceFilterCode != -1) count++;
        if (this.selectedExpansions.Count > 0 && this.selectedExpansions.Count < InventoryRowViewModel.AllExpansionBands.Length) count++;
        if (!string.IsNullOrWhiteSpace(this.usageLevelMinText) || !string.IsNullOrWhiteSpace(this.usageLevelMaxText)) count++;
        if (this.recipeFeatureFilter != RecipeFeatureFilter.All) count++;
        return count;
    }

    private void ResetAllFilters()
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

    private void DrawAdvancedFiltersPanel()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("标记：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(112f));
        if (ImGui.BeginCombo("##wlMarkFilter"u8, InventoryRowViewModel.GetManualMarkFilterLabel(this.markFilter)))
        {
            this.DrawMarkFilterOption(ManualMarkFilter.All, "全部标记");
            this.DrawMarkFilterOption(ManualMarkFilter.ProtectedOnly, "永久保护");
            this.DrawMarkFilterOption(ManualMarkFilter.ManualVerdictOnly, "手动标记");
            this.DrawMarkFilterOption(ManualMarkFilter.ForceLowOnly, "手动标记为可精简");
            this.DrawMarkFilterOption(ManualMarkFilter.ForceHighOnly, "手动标记为保留");
            this.DrawMarkFilterOption(ManualMarkFilter.HasNoteOnly, "已有备注");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("自动建议：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(102f));
        var verdictLabel = UiFormat.GetVerdictFilterLabel(this.autoVerdictFilter);
        if (ImGui.BeginCombo("##wlAutoVerdict"u8, verdictLabel))
        {
            if (ImGui.Selectable("全部"u8, this.autoVerdictFilter == VerdictFilter.All)) this.autoVerdictFilter = VerdictFilter.All;
            if (ImGui.Selectable("可精简"u8, this.autoVerdictFilter == VerdictFilter.LowDifficulty)) this.autoVerdictFilter = VerdictFilter.LowDifficulty;
            if (ImGui.Selectable("建议保留"u8, this.autoVerdictFilter == VerdictFilter.HighDifficulty)) this.autoVerdictFilter = VerdictFilter.HighDifficulty;
            if (ImGui.Selectable("优先保留"u8, this.autoVerdictFilter == VerdictFilter.PriorityKeep)) this.autoVerdictFilter = VerdictFilter.PriorityKeep;
            if (ImGui.Selectable("待确认"u8, this.autoVerdictFilter == VerdictFilter.PendingReview)) this.autoVerdictFilter = VerdictFilter.PendingReview;
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(128f));
        if (ImGui.BeginCombo("##wlSource"u8, GetSourceFilterLabel(this.sourceFilterCode)))
        {
            if (ImGui.Selectable("全部来源"u8, this.sourceFilterCode == -1)) this.sourceFilterCode = -1;
            foreach (var srcType in Enum.GetValues<AcquisitionSourceType>())
            {
                var code = (int)srcType;
                if (ImGui.Selectable($"{RulePolicy.GetDisplayName(srcType)}###wlSrc_{code}", this.sourceFilterCode == code))
                {
                    this.sourceFilterCode = code;
                }
            }

            ImGui.Separator();
            if (ImGui.Selectable("绝版物品"u8, this.sourceFilterCode == 100)) this.sourceFilterCode = 100;
            if (ImGui.Selectable("来源未知"u8, this.sourceFilterCode == 101)) this.sourceFilterCode = 101;
            ImGui.EndCombo();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("版本：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(122f));
        var expansionPreview = InventoryRowViewModel.FormatSelectedExpansionsLabel(this.selectedExpansions);
        if (ImGui.BeginCombo("##wlExpFilter"u8, expansionPreview))
        {
            if (ImGui.SmallButton("全选##wlExpAll"u8))
            {
                foreach (var band in InventoryRowViewModel.AllExpansionBands) this.selectedExpansions.Add(band);
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("清空##wlExpClear"u8)) this.selectedExpansions.Clear();
            ImGui.Separator();
            this.DrawExpansionCheckbox(UsageExpansionBand.Arr2x, "2.x 重生之境（1-50 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Hw3x, "3.x 苍穹之禁城（51-60 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Sb4x, "4.x 红莲之狂潮（61-70 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Shb5x, "5.x 暗影之逆焰（71-80 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Ew6x, "6.x 晓月之终途（81-90 级）");
            this.DrawExpansionCheckbox(UsageExpansionBand.Dt7x, "7.x 金曦之遗辉（91-100 级）");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方等级：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        var parsedMin = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMinText);
        var parsedMax = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMaxText);
        var invalidLevelRange = parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value;
        if (invalidLevelRange) ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorDanger);

        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        ImGui.InputTextWithHint("##wlLvMin"u8, "下限"u8, ref this.usageLevelMinText, 4, ImGuiInputTextFlags.CharsDecimal);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(48f));
        ImGui.InputTextWithHint("##wlLvMax"u8, "上限"u8, ref this.usageLevelMaxText, 4, ImGuiInputTextFlags.CharsDecimal);
        if (invalidLevelRange) ImGui.PopStyleColor();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方类型：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(122f));
        if (ImGui.BeginCombo("##wlFeature"u8, InventoryRowViewModel.GetRecipeFeatureFilterLabel(this.recipeFeatureFilter)))
        {
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.All, "全部类型");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.NormalOnly, "仅常规配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasMasterBook, "含秘籍配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasExpert, "含高难配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.HasMasterOrExpert, "含秘籍或高难配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.QuestOnly, "仅任务配方");
            this.DrawRecipeFeatureOption(RecipeFeatureFilter.NoRecipeUsage, "没有相关配方");
            ImGui.EndCombo();
        }
    }

    private void DrawSelectionAndActionBar(
        ManualOverrideStore store,
        int scopeTotalCount,
        IReadOnlyList<WhitelistRow> visibleRows)
    {
        if (ImGui.Button("全选当前列表##wlSelAll"u8))
        {
            var changed = false;
            foreach (var row in visibleRows)
            {
                changed |= this.selectedItemIds.Add(row.Entry.ItemId);
            }

            if (changed) this.selectionRevision++;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button("取消勾选##wlSelClr"u8))
        {
            if (this.selectedItemIds.Count > 0)
            {
                this.selectedItemIds.Clear();
                this.selectionRevision++;
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        var countSummary = visibleRows.Count == scopeTotalCount
            ? $"已选 {this.selectedItemIds.Count} 项"
            : $"已选 {this.selectedItemIds.Count} 项 · 显示 {visibleRows.Count}/{scopeTotalCount}";
        UiFormat.DrawColoredText(this.selectedItemIds.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted, countSummary);

        UiFormat.DrawInlineVerticalDivider(UiTheme.Scaled(10f));

        var hasSelection = this.selectedItemIds.Count > 0;
        ImGui.BeginDisabled(!hasSelection);
        if (this.IsViewingCustomGroup)
        {
            UiFormat.PushAmberButtonStyle();
            if (ImGui.Button("移出本组##wlRmFromGrp"u8))
            {
                var removed = store.RemoveRangeFromGroup(this.selectedItemIds.ToList(), this.activeGroupFilterId);
                if (removed > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast($"已从当前分组移出 {removed} 种物品。");
            }

            UiFormat.PopButtonStyle();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("移出后，仍在其他分组的物品继续受保护。");
            }

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
        }

        if (ImGui.Button("加入分组…##wlCopyToGrp"u8))
        {
            ImGui.OpenPopup("##wlBatchAssignGrpPop"u8);
        }

        if (ImGui.BeginPopup("##wlBatchAssignGrpPop"u8))
        {
            foreach (var grp in store.Groups)
            {
                if (ImGui.Selectable($"{grp.Name} ({store.GetGroupItemCount(grp.GroupId)})##bGrp_{grp.GroupId}"))
                {
                    var result = this.plugin.AddToWhitelist(this.selectedItemIds, grp.GroupId);
                    this.ShowToast(result.FormatSummary(grp.Name));
                }
            }

            ImGui.EndPopup();
        }

        if (!this.IsViewingCustomGroup)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.PushAmberButtonStyle();
            if (ImGui.Button("删除所选记录##wlClearAllSel"u8))
            {
                var removed = store.ClearRange(this.selectedItemIds.ToList());
                if (removed > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast($"已删除 {removed} 条记录。");
            }

            UiFormat.PopButtonStyle();
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("将所选物品移出所有分组，并清除手动标记和备注。");
            }
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button("更多 ▼##wlMoreOps"u8))
        {
            ImGui.OpenPopup("##wlMoreOpsPop"u8);
        }

        if (ImGui.BeginPopup("##wlMoreOpsPop"u8))
        {
            if (ImGui.MenuItem("反选当前列表##moInv"u8, ""u8, false, visibleRows.Count > 0))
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

            if (ImGui.MenuItem($"仅看已勾选 ({this.selectedItemIds.Count})##moOnlySel", string.Empty, this.onlySelected))
            {
                this.onlySelected = !this.onlySelected;
            }

            ImGui.Separator();

            if (this.IsViewingCustomGroup && ImGui.MenuItem("删除所选记录（移出所有分组并清除标记和备注）##moClearAll", string.Empty, false, hasSelection))
            {
                var removed = store.ClearRange(this.selectedItemIds.ToList());
                if (removed > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast($"已删除 {removed} 条记录。");
            }

            if (ImGui.MenuItem("移出所有分组（保留标记和备注）##moUnlock", string.Empty, false, hasSelection))
            {
                var unlocked = store.RemoveProtectionRange(this.selectedItemIds.ToList());
                if (unlocked > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast(unlocked > 0 ? $"已取消 {unlocked} 种物品的永久保护。" : "所选物品均未加入白名单。");
            }

            ImGui.Separator();

            if (ImGui.MenuItem("清空白名单…##moClearEverything", string.Empty, false, store.Count > 0))
            {
                this.requestClearAllPopup = true;
                this.clearAllPopupOpen = true;
            }

            ImGui.EndPopup();
        }

        if (!string.IsNullOrEmpty(this.toastMessage))
        {
            if (Environment.TickCount64 - this.toastTick < 4000)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(12f));
                ImGui.AlignTextToFramePadding();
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

        UiFormat.DrawColoredText(UiFormat.ColorDanger, "操作无法撤销");
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextWrapped("取消永久保护会将所有物品移出各组，保留手动标记和备注。");
        ImGui.TextWrapped("删除全部记录还会清除所有手动标记和备注。");
        ImGui.Spacing();

        ImGui.BeginDisabled(store.ProtectedCount == 0);
        UiFormat.PushAmberButtonStyle();
        if (UiControls.HoldButton(
                $"长按取消永久保护 ({store.ProtectedCount})##clrProtOnly",
                new Vector2(UiTheme.Scaled(210f), 0f),
                duration: 0.9f,
                holdTooltip: "按住鼠标左键 0.9 秒，提前松开可取消。"))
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

            this.ShowToast($"已取消 {unlocked} 种物品的永久保护。");
            this.clearAllPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        UiFormat.PushDangerButtonStyle();
        if (UiControls.HoldButton(
                $"长按删除全部记录 ({store.Count})##clrAllMarks",
                new Vector2(UiTheme.Scaled(198f), 0f),
                duration: 1.0f,
                holdTooltip: "按住鼠标左键 1 秒，提前松开可取消。"))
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
            this.ShowToast($"已清空白名单，共删除 {cleared} 条记录。");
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
