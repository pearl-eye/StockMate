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
    private bool showAdvancedFilters;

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

        UiFormat.DrawColoredText(UiFormat.ColorGold, "白名单与手动设置");
        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"共 {store.Groups.Count} 个自定义组 · {store.Count} 种物品  |  永久保护 {store.ProtectedCount} 种  |  手动标记 {store.VerdictOverrideCount} 种");
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorWarning,
                "正在读取材料用途，完成后会自动更新用途和处理建议。");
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

        if (ImGui.BeginTabItem($"白名单 ({store.Count})###WlListTab", listTabFlags))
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
        this.EnsureRowsCache(store);

        var avail = ImGui.GetContentRegionAvail();
        var leftWidth = Math.Clamp(avail.X * 0.21f, UiTheme.Scaled(168f), UiTheme.Scaled(240f));
        var rightWidth = MathF.Max(UiTheme.Scaled(320f), avail.X - leftWidth - UiTheme.Scaled(10f));

        // 左侧窄栏：全部白名单 + 内置特殊武器保护组 + 自定义白名单组
        if (ImGui.BeginChild("StockMateWlGroupsLeftPane"u8, new Vector2(leftWidth, 0f), true, ImGuiWindowFlags.None))
        {
            this.DrawWhitelistGroupsSidebar(store);
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        // 右侧主区域：选中分组的物品表（或内置特殊武器视图）
        if (ImGui.BeginChild("StockMateWlItemsRightPane"u8, new Vector2(rightWidth, 0f), false, ImGuiWindowFlags.None))
        {
            if (this.IsViewingSpecialWeaponsGroup)
            {
                this.DrawBuiltInSpecialWeaponsPane();
            }
            else
            {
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
                        ? "当前白名单组暂无物品。可点击上方「+ 搜索添加物品到本组」，或在「装备与爆发药预设」中按预设导入。"
                        : "白名单为空。选择「装备与爆发药预设」可以按预设新建独立白名单组批量导入，也可以在「搜索全部物品」中按名称或 ID 添加物品。");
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
                        ? "尚未勾选物品。取消「仅看已勾选」即可查看当前分组物品。"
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

        // 紧凑主筛选行：搜索 + 排序 + [高级筛选 ▼] + 按需 [重置]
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
            ImGui.SetTooltip(this.sortDescending ? "当前降序，点击切换为升序" : "当前升序，点击切换为降序");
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
        // 高级筛选第 1 行：标记 / 自动建议 / 来源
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

        // 高级筛选第 2 行：版本 / 等级 / 配方类型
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
        ImGui.TextUnformatted("等级：");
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
        // 合并为清爽单行：勾选 + 常用操作 + [更多 ▼]
        if (ImGui.SmallButton("全选##wlSelAll"u8))
        {
            var changed = false;
            foreach (var row in visibleRows)
            {
                changed |= this.selectedItemIds.Add(row.Entry.ItemId);
            }

            if (changed) this.selectionRevision++;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        if (ImGui.SmallButton("取消##wlSelClr"u8))
        {
            if (this.selectedItemIds.Count > 0)
            {
                this.selectedItemIds.Clear();
                this.selectionRevision++;
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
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
            if (ImGui.SmallButton("从本组移出##wlRmFromGrp"u8))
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
                ImGui.SetTooltip("仅从当前白名单组移出；若同时属于其他分组将继续保留保护。");
            }

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
        }

        if (ImGui.SmallButton("加入其他组…##wlCopyToGrp"u8))
        {
            ImGui.OpenPopup("##wlBatchAssignGrpPop"u8);
        }

        if (ImGui.BeginPopup("##wlBatchAssignGrpPop"u8))
        {
            foreach (var grp in store.Groups)
            {
                if (ImGui.Selectable($"{grp.Name} ({store.GetGroupItemCount(grp.GroupId)})##bGrp_{grp.GroupId}"))
                {
                    var (added, already, _) = store.AddRangeToGroup(this.selectedItemIds.ToList(), grp.GroupId);
                    if (added > 0) this.plugin.SaveConfiguration();
                    this.ShowToast(added > 0
                        ? $"已将 {added} 种物品加入「{grp.Name}」{(already > 0 ? $"（另有 {already} 种已在该组）" : string.Empty)}。"
                        : $"所选 {already} 种物品均已在「{grp.Name}」中。");
                }
            }

            ImGui.EndPopup();
        }

        if (!this.IsViewingCustomGroup)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.PushAmberButtonStyle();
            if (ImGui.SmallButton("移出白名单##wlClearAllSel"u8))
            {
                var removed = store.ClearRange(this.selectedItemIds.ToList());
                if (removed > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast($"已将 {removed} 种物品移出全部白名单。");
            }

            UiFormat.PopButtonStyle();
        }

        ImGui.EndDisabled();

        // 低频与高危操作收纳至 [更多 ▼]
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("更多 ▼##wlMoreOps"u8))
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

            if (this.IsViewingCustomGroup && ImGui.MenuItem("将所选彻底移出全部白名单##moClearAll", string.Empty, false, hasSelection))
            {
                var removed = store.ClearRange(this.selectedItemIds.ToList());
                if (removed > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast($"已将 {removed} 种物品移出全部白名单。");
            }

            if (ImGui.MenuItem("取消所选永久保护（保留备注）##moUnlock", string.Empty, false, hasSelection))
            {
                var unlocked = store.RemoveProtectionRange(this.selectedItemIds.ToList());
                if (unlocked > 0) this.plugin.SaveConfiguration();
                this.selectedItemIds.Clear();
                this.selectionRevision++;
                this.ShowToast(unlocked > 0 ? $"已取消 {unlocked} 种物品的永久保护。" : "所选物品均未开启永久保护。");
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

        UiFormat.DrawColoredText(UiFormat.ColorDanger, "请选择清空范围");
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextWrapped(
            $"白名单共 {store.Count} 种物品，其中 {store.ProtectedCount} 种已开启永久保护，{store.VerdictOverrideCount} 种有手动标记。");
        ImGui.TextWrapped("取消永久保护会保留手动标记和备注。清空白名单会删除全部记录，操作无法撤销。");
        ImGui.Spacing();

        ImGui.BeginDisabled(store.ProtectedCount == 0);
        UiFormat.PushAmberButtonStyle();
        if (UiControls.HoldButton(
                $"长按取消全部永久保护 ({store.ProtectedCount})##clrProtOnly",
                new Vector2(UiTheme.Scaled(210f), 0f),
                duration: 0.9f,
                holdTooltip: "按住鼠标左键约 0.9 秒即可取消全部永久保护。提前松开可取消操作。"))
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
                $"长按清空白名单 ({store.Count})##clrAllMarks",
                new Vector2(UiTheme.Scaled(198f), 0f),
                duration: 1.0f,
                holdTooltip: "按住鼠标左键约 1 秒即可清空白名单、手动标记和备注。提前松开可取消操作。"))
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
