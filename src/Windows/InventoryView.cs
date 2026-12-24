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

/// <summary>
/// 通用库存视图页，分别实例化给【雇员库存】【背包】【陆行鸟包】【高级陆行鸟包】。
/// 行粒度固定为“雇员/容器 + 物品 + NQ/HQ”（同种物品 NQ 与 HQ 拆为两行）。
/// </summary>
internal sealed class InventoryView
{
    private const string RowContextPopupId = "StockMateInvRowCtx";

    private readonly Plugin plugin;
    private readonly InventoryScope scope;
    private readonly DisposalConfirmModal confirmModal;
    private readonly UsageDetailModal usageModal;
    private readonly ManualOverrideNoteModal manualNoteModal;
    private readonly HashSet<string> selectedKeys = new(StringComparer.Ordinal);

    private string searchText = string.Empty;
    private string selectedRetainerKey = string.Empty;
    private QualityFilter qualityFilter = QualityFilter.All;
    private VerdictFilter verdictFilter = VerdictFilter.All;
    private int sourceFilterCode = -1; // -1=全部, 0..9=对应 AcquisitionSourceType, 100=绝版物品, 101=未命中已接入来源
    private readonly HashSet<UsageExpansionBand> selectedExpansions = [];
    private string usageLevelMinText = string.Empty;
    private string usageLevelMaxText = string.Empty;
    private RecipeFeatureFilter recipeFeatureFilter = RecipeFeatureFilter.All;
    private ManualMarkFilter manualMarkFilter = ManualMarkFilter.All;
    private StackStatusFilter stackStatusFilter = StackStatusFilter.All;
    private bool onlyCraftingMaterials = true;
    private bool onlySelected;
    private InventorySortField sortField = InventorySortField.RetainerOrPageOrder;
    private bool sortDescending;
    private string? actionToastMessage;
    private long actionToastTick;

    // 1 级缓存：随快照/规则/白名单/知识索引版本变更才重建全量行与统计
    private string? cachedCharKey;
    private long cachedSnapshotRev = -1;
    private int cachedPolicyRev = -1;
    private long cachedOverrideRev = -1;
    private long cachedKnowledgeRev = -1;
    private long cachedAllRowsVersion;
    private List<ContainerSnapshot> cachedScopeContainers = [];
    private List<InventoryRowViewModel> cachedAllRows = [];
    private List<(string Key, string Name, int Order)> cachedRetainerOptions = [];
    private int cachedTotalStacks;
    private int cachedTotalQuantity;
    private int cachedFreshContainers;
    private int cachedStaleContainers;
    private int cachedMaterialCount;
    private int cachedNonMaterialCount;
    private int cachedMatLowCount;
    private int cachedMatHighCount;
    private int cachedMatPendingCount;
    private int cachedAllLowCount;
    private int cachedAllHighCount;
    private int cachedAllPendingCount;

    // 2 级缓存：随筛选条件/排序签名变更才重算可见行
    private long selectionRevision;
    private bool hasVisibleCache;
    private InventoryFilterSignature cachedFilterSig;
    private List<InventoryRowViewModel> cachedVisibleRows = [];

    // 选中摘要缓存：随全量行或勾选变化才重算
    private long cachedSelectionSummaryRowsVersion = -1;
    private long cachedSelectionSummaryRev = -1;
    private List<InventoryRowViewModel> cachedSelectedRows = [];
    private int cachedSelectedQty;
    private long cachedEstimatedGil;
    private int cachedSelectedRetainers;

    // 右键菜单提升到 Clipper 循环外，避免滚动裁切关闭弹窗
    private InventoryRowViewModel? contextMenuRow;
    private bool openContextMenuPopup;

    private readonly record struct InventoryFilterSignature(
        long AllRowsVersion,
        string SearchText,
        string SelectedRetainerKey,
        QualityFilter QualityFilter,
        VerdictFilter VerdictFilter,
        int SourceFilterCode,
        int ExpansionsMask,
        string UsageLevelMinText,
        string UsageLevelMaxText,
        RecipeFeatureFilter RecipeFeatureFilter,
        ManualMarkFilter ManualMarkFilter,
        StackStatusFilter StackStatusFilter,
        bool OnlyCraftingMaterials,
        bool OnlySelected,
        long SelectionRevision,
        InventorySortField SortField,
        bool SortDescending);

    public InventoryView(
        Plugin plugin,
        InventoryScope scope,
        DisposalConfirmModal confirmModal,
        UsageDetailModal usageModal,
        ManualOverrideNoteModal manualNoteModal)
    {
        this.plugin = plugin;
        this.scope = scope;
        this.confirmModal = confirmModal;
        this.usageModal = usageModal;
        this.manualNoteModal = manualNoteModal;
    }

    public int SelectedCount => this.selectedKeys.Count;

    public void Draw()
    {
        var inventory = this.plugin.Inventory;
        var snapshot = inventory.CurrentSnapshot;
        var title = UiFormat.GetScopeTitle(this.scope);

        ImGui.PushID((int)this.scope);

        UiFormat.DrawColoredText(UiFormat.ColorAccent, title);
        if (snapshot is null)
        {
            ImGui.Separator();
            ImGui.TextWrapped("等待角色登录与库存数据加载。登录后会自动读取背包和陆行鸟包；打开雇员或在【功能】页扫描后会更新雇员仓库缓存。");
            if (inventory.IsLoggedIn && ImGui.Button("重新扫描当前角色"u8))
            {
                inventory.RequestImmediateRefresh();
            }

            ImGui.PopID();
            return;
        }

        this.EnsureRowsCache(snapshot, inventory);

        this.DrawHeaderSummary(snapshot);
        this.DrawCoverageHeader(this.cachedScopeContainers, inventory);
        ImGui.Separator();

        this.DrawFilterAndSortBar();
        var visibleRows = this.GetVisibleRows();

        this.DrawSelectionAndActionBar(visibleRows);
        ImGui.Separator();

        if (this.cachedAllRows.Count == 0)
        {
            ImGui.TextWrapped(this.scope == InventoryScope.Retainer
                ? "当前尚无已缓存的雇员仓库物品。请手动打开雇员，或前往【功能】页扫描全部雇员。"
                : $"当前【{title}】缓存中没有物品，或对应容器尚未在游戏内打开加载。");
            ImGui.PopID();
            return;
        }

        if (visibleRows.Count == 0)
        {
            if (this.onlySelected && this.selectedKeys.Count == 0)
            {
                ImGui.TextWrapped("当前没有已勾选的物品。取消勾选“仅看已勾选”即可返回浏览全部条目。");
            }
            else if (this.onlyCraftingMaterials && this.cachedMaterialCount == 0)
            {
                ImGui.TextWrapped("当前容器中没有识别为制作配方材料的物品。如需查看非材料杂项，可取消勾选“仅显示制作材料”。");
            }
            else
            {
                ImGui.TextWrapped("没有符合当前筛选条件的物品。");
            }

            ImGui.PopID();
            return;
        }

        this.DrawInventoryTable(visibleRows);
        ImGui.PopID();
    }

    private void EnsureRowsCache(CharacterInventorySnapshot snapshot, InventoryScanService inventory)
    {
        var charKey = snapshot.CharacterKey;
        var snapRev = inventory.SnapshotRevision;
        var policyRev = this.plugin.Policy.Revision;
        var overrideRev = this.plugin.ManualOverrides.Revision;
        var knowledgeRev = this.plugin.Knowledge.IndexRevision;

        if (string.Equals(this.cachedCharKey, charKey, StringComparison.Ordinal)
            && this.cachedSnapshotRev == snapRev
            && this.cachedPolicyRev == policyRev
            && this.cachedOverrideRev == overrideRev
            && this.cachedKnowledgeRev == knowledgeRev)
        {
            return;
        }

        var scopeContainers = snapshot.Containers
            .Where(container => container.Scope == this.scope)
            .OrderBy(static container => container.RetainerOrder ?? int.MaxValue)
            .ThenBy(static container => container.RetainerName ?? string.Empty, StringComparer.CurrentCulture)
            .ThenBy(static container => container.Page)
            .ToList();

        var allRows = this.BuildRows(scopeContainers, inventory, out var totalStacks, out var totalQuantity);

        var freshContainers = scopeContainers.Count(c => c.LastScannedAtUtc >= inventory.SessionStartedAtUtc);
        var staleContainers = scopeContainers.Count - freshContainers;

        var matCount = 0;
        var matLow = 0;
        var matHigh = 0;
        var matPending = 0;
        var allLow = 0;
        var allHigh = 0;
        var allPending = 0;
        foreach (var row in allRows)
        {
            var verdict = row.Verdict.Verdict;
            if (verdict == RuleVerdict.LowDifficulty)
            {
                allLow++;
            }
            else if (verdict == RuleVerdict.HighDifficulty)
            {
                allHigh++;
            }
            else
            {
                allPending++;
            }

            if (row.IsMaterialInScope)
            {
                matCount++;
                if (verdict == RuleVerdict.LowDifficulty)
                {
                    matLow++;
                }
                else if (verdict == RuleVerdict.HighDifficulty)
                {
                    matHigh++;
                }
                else
                {
                    matPending++;
                }
            }
        }

        this.cachedScopeContainers = scopeContainers;
        this.cachedAllRows = allRows;
        this.cachedTotalStacks = totalStacks;
        this.cachedTotalQuantity = totalQuantity;
        this.cachedFreshContainers = freshContainers;
        this.cachedStaleContainers = staleContainers;
        this.cachedMaterialCount = matCount;
        this.cachedNonMaterialCount = allRows.Count - matCount;
        this.cachedMatLowCount = matLow;
        this.cachedMatHighCount = matHigh;
        this.cachedMatPendingCount = matPending;
        this.cachedAllLowCount = allLow;
        this.cachedAllHighCount = allHigh;
        this.cachedAllPendingCount = allPending;

        this.cachedRetainerOptions = this.scope == InventoryScope.Retainer
            ? allRows
                .Where(static row => !string.IsNullOrEmpty(row.RetainerKey))
                .GroupBy(static row => row.RetainerKey!, StringComparer.Ordinal)
                .Select(static group => (
                    Key: group.Key,
                    Name: group.First().RetainerName,
                    Order: group.Min(static r => r.RetainerOrder)))
                .OrderBy(static item => item.Order)
                .ThenBy(static item => item.Name, StringComparer.CurrentCulture)
                .ToList()
            : [];

        this.cachedCharKey = charKey;
        this.cachedSnapshotRev = snapRev;
        this.cachedPolicyRev = policyRev;
        this.cachedOverrideRev = overrideRev;
        this.cachedKnowledgeRev = knowledgeRev;
        this.cachedAllRowsVersion++;
        this.hasVisibleCache = false;
        this.cachedSelectionSummaryRowsVersion = -1;

        this.PruneSelection(allRows);
    }

    private List<InventoryRowViewModel> GetVisibleRows()
    {
        var signature = new InventoryFilterSignature(
            this.cachedAllRowsVersion,
            this.searchText,
            this.selectedRetainerKey,
            this.qualityFilter,
            this.verdictFilter,
            this.sourceFilterCode,
            ComputeExpansionsMask(this.selectedExpansions),
            this.usageLevelMinText,
            this.usageLevelMaxText,
            this.recipeFeatureFilter,
            this.manualMarkFilter,
            this.stackStatusFilter,
            this.onlyCraftingMaterials,
            this.onlySelected,
            this.onlySelected ? this.selectionRevision : 0L,
            this.sortField,
            this.sortDescending);

        if (this.hasVisibleCache && this.cachedFilterSig.Equals(signature))
        {
            return this.cachedVisibleRows;
        }

        this.cachedVisibleRows = this.ApplyFilterAndSort(this.cachedAllRows);
        this.cachedFilterSig = signature;
        this.hasVisibleCache = true;
        return this.cachedVisibleRows;
    }

    private void EnsureSelectionSummaryCache()
    {
        if (this.cachedSelectionSummaryRowsVersion == this.cachedAllRowsVersion
            && this.cachedSelectionSummaryRev == this.selectionRevision)
        {
            return;
        }

        if (this.selectedKeys.Count == 0)
        {
            this.cachedSelectedRows = [];
            this.cachedSelectedQty = 0;
            this.cachedEstimatedGil = 0;
            this.cachedSelectedRetainers = 0;
        }
        else
        {
            var selectedRows = new List<InventoryRowViewModel>(this.selectedKeys.Count);
            var selectedQty = 0;
            long estimatedGil = 0;
            HashSet<string>? retainerKeys = this.scope == InventoryScope.Retainer
                ? new HashSet<string>(StringComparer.Ordinal)
                : null;

            foreach (var row in this.cachedAllRows)
            {
                if (!this.selectedKeys.Contains(row.SelectionKey))
                {
                    continue;
                }

                selectedRows.Add(row);
                selectedQty += row.TotalQuantity;
                if (row.CanSellToNpc)
                {
                    estimatedGil += row.EstimatedNpcGil;
                }

                if (retainerKeys is not null && !string.IsNullOrEmpty(row.RetainerKey))
                {
                    retainerKeys.Add(row.RetainerKey);
                }
            }

            this.cachedSelectedRows = selectedRows;
            this.cachedSelectedQty = selectedQty;
            this.cachedEstimatedGil = estimatedGil;
            this.cachedSelectedRetainers = retainerKeys?.Count ?? 0;
        }

        this.cachedSelectionSummaryRowsVersion = this.cachedAllRowsVersion;
        this.cachedSelectionSummaryRev = this.selectionRevision;
    }

    private static int ComputeExpansionsMask(HashSet<UsageExpansionBand> bands)
    {
        var mask = 0;
        foreach (var band in bands)
        {
            mask |= 1 << (int)band;
        }

        return mask;
    }

    private void DrawHeaderSummary(CharacterInventorySnapshot snapshot)
    {
        var inventory = this.plugin.Inventory;
        var lowCount = this.onlyCraftingMaterials ? this.cachedMatLowCount : this.cachedAllLowCount;
        var highCount = this.onlyCraftingMaterials ? this.cachedMatHighCount : this.cachedAllHighCount;
        var pendingCount = this.onlyCraftingMaterials ? this.cachedMatPendingCount : this.cachedAllPendingCount;

        ImGui.SameLine(0f, 14f);
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"角色：{snapshot.CharacterName}  |  已缓存 {this.cachedScopeContainers.Count} 页（本次已读 {this.cachedFreshContainers} / 旧快照 {this.cachedStaleContainers}）  |  {this.cachedTotalStacks} 格 / {this.cachedTotalQuantity} 件");

        ImGui.SameLine();
        if (ImGui.SmallButton("重新扫描"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorWarning,
                "材料知识索引正在后台加载，完成后将自动刷新材料归类、结论与用途…");
        }

        if (this.scope == InventoryScope.Retainer && !string.IsNullOrEmpty(inventory.ActiveRetainerName))
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorSuccess,
                $"当前打开的雇员：{inventory.ActiveRetainerName}（仓库变动后会自动刷新缓存）");
        }

        var scopeLabel = this.onlyCraftingMaterials
            ? $"制作材料 {this.cachedMaterialCount} 条（已隐藏 {this.cachedNonMaterialCount} 条非材料）"
            : $"全部物品 {this.cachedAllRows.Count} 条（含 {this.cachedMaterialCount} 条制作材料、{this.cachedNonMaterialCount} 条非材料）";
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"{scopeLabel}  |  可精简 {lowCount}  /  建议保留 {highCount}  /  待人工确认 {pendingCount}（右键物品或结论可设永久保护 / 人工覆盖）");
    }

    private void DrawCoverageHeader(IReadOnlyList<ContainerSnapshot> containers, InventoryScanService inventory)
    {
        if (!ImGui.CollapsingHeader("容器覆盖与上次读取时间###Coverage"u8))
        {
            return;
        }

        if (containers.Count == 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "暂无该范围的已缓存容器。");
            return;
        }

        var height = MathF.Min(150f, (containers.Count * 20f) + 12f);
        if (ImGui.BeginChild("CoverageScroll"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
        {
            foreach (var container in containers)
            {
                var fresh = container.LastScannedAtUtc >= inventory.SessionStartedAtUtc;
                var status = fresh ? "本次会话已读取" : "旧快照";
                var summary = container.Items.Count == 0 ? "空" : $"{container.Items.Count} 格物品";
                ImGui.Bullet();
                ImGui.SameLine();
                ImGui.TextUnformatted(
                    $"{InventoryKeys.GetDisplayName(container)}：{summary}，上次读取 {UiFormat.FormatLocalTime(container.LastScannedAtUtc)}（{status}）");
            }
        }

        ImGui.EndChild();
    }

    private void DrawFilterAndSortBar()
    {
        // 第 1 行：基础筛选（统一带中文标签）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(164f);
        ImGui.InputTextWithHint("##search"u8, "名称或 ID..."u8, ref this.searchText, 128);

        if (this.scope == InventoryScope.Retainer)
        {
            var retainers = this.cachedRetainerOptions;

            var currentRetainerLabel = string.IsNullOrEmpty(this.selectedRetainerKey)
                ? "全部雇员"
                : retainers.FirstOrDefault(r => string.Equals(r.Key, this.selectedRetainerKey, StringComparison.Ordinal)).Name
                    ?? "全部雇员";

            ImGui.SameLine(0f, 10f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("雇员：");
            ImGui.SameLine(0f, 4f);
            ImGui.SetNextItemWidth(120f);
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

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("品质：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(80f);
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

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("结论：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(104f);
        var verdictLabel = this.verdictFilter switch
        {
            VerdictFilter.LowDifficulty => "可精简",
            VerdictFilter.HighDifficulty => "建议保留",
            VerdictFilter.PendingReview => "待人工确认",
            _ => "全部",
        };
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

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("来源：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(132f);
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
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("版本：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(122f);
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

        ImGui.SameLine(0f, 12f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("等级：");
        ImGui.SameLine(0f, 4f);

        var parsedMin = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMinText);
        var parsedMax = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMaxText);
        var invalidLevelRange = parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value;
        if (invalidLevelRange)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.ColorDanger);
        }

        ImGui.SetNextItemWidth(48f);
        ImGui.InputTextWithHint("##usageLvMin"u8, "下限"u8, ref this.usageLevelMinText, 4, ImGuiInputTextFlags.CharsDecimal);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("用途最高配方等级下限（留空不限，例如填 10 表示 ≥ 10 级）。");
        }

        ImGui.SameLine(0f, 4f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("~");
        ImGui.SameLine(0f, 4f);

        ImGui.SetNextItemWidth(48f);
        ImGui.InputTextWithHint("##usageLvMax"u8, "上限"u8, ref this.usageLevelMaxText, 4, ImGuiInputTextFlags.CharsDecimal);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("用途最高配方等级上限（留空不限，例如填 80 表示 ≤ 80 级）。");
        }

        if (invalidLevelRange)
        {
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, 4f);
            UiFormat.DrawColoredText(UiFormat.ColorDanger, "!");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"等级下限（{parsedMin}）大于上限（{parsedMax}），当前无匹配项。");
            }
        }

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("配方特征：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(122f);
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

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("人工标记：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(116f);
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
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("堆叠：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(134f);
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

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(140f);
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

        ImGui.SameLine(0f, 16f);
        ImGui.Checkbox("仅显示制作材料##onlyMaterials"u8, ref this.onlyCraftingMaterials);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("默认仅显示制作配方原料（含捕鱼产物），排除水晶、装备与消耗品；取消勾选可查看全部物品。");
        }

        ImGui.SameLine(0f, 12f);
        ImGui.Checkbox($"仅看已勾选 ({this.selectedKeys.Count})##onlySelected", ref this.onlySelected);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("开启后只显示当前页面已勾选的条目，方便核对准备加白名单、卖店或丢弃的清单。");
        }

        ImGui.SameLine(0f, 16f);
        if (ImGui.Button("重置筛选"u8))
        {
            this.searchText = string.Empty;
            this.selectedRetainerKey = string.Empty;
            this.qualityFilter = QualityFilter.All;
            this.verdictFilter = VerdictFilter.All;
            this.sourceFilterCode = -1;
            this.selectedExpansions.Clear();
            this.usageLevelMinText = string.Empty;
            this.usageLevelMaxText = string.Empty;
            this.recipeFeatureFilter = RecipeFeatureFilter.All;
            this.manualMarkFilter = ManualMarkFilter.All;
            this.stackStatusFilter = StackStatusFilter.All;
            this.onlyCraftingMaterials = true;
            this.onlySelected = false;
        }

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

    private void DrawSelectionAndActionBar(IReadOnlyList<InventoryRowViewModel> visibleRows)
    {
        if (ImGui.SmallButton("全选当前"u8))
        {
            var changed = false;
            foreach (var row in visibleRows)
            {
                if (!row.IsProtected)
                {
                    changed |= this.selectedKeys.Add(row.SelectionKey);
                }
            }

            if (changed)
            {
                this.selectionRevision++;
            }
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("一键勾选【可精简】"u8))
        {
            var changed = false;
            foreach (var row in visibleRows)
            {
                if (!row.IsProtected && row.Verdict.Verdict == RuleVerdict.LowDifficulty)
                {
                    changed |= this.selectedKeys.Add(row.SelectionKey);
                }
            }

            if (changed)
            {
                this.selectionRevision++;
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("将当前列表中判定为“可精简（低难度）”的条目全部勾选（自动跳过已永久保护的物品）。");
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("反选"u8))
        {
            var changed = false;
            foreach (var row in visibleRows)
            {
                if (row.IsProtected)
                {
                    changed |= this.selectedKeys.Remove(row.SelectionKey);
                    continue;
                }

                if (!this.selectedKeys.Add(row.SelectionKey))
                {
                    this.selectedKeys.Remove(row.SelectionKey);
                }

                changed = true;
            }

            if (changed)
            {
                this.selectionRevision++;
            }
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("清空勾选"u8))
        {
            if (this.selectedKeys.Count > 0)
            {
                this.selectedKeys.Clear();
                this.selectionRevision++;
            }
        }

        this.EnsureSelectionSummaryCache();
        var selectedRows = this.cachedSelectedRows;
        var selectedQty = this.cachedSelectedQty;
        var estimatedGil = this.cachedEstimatedGil;

        ImGui.SameLine(0f, 16f);
        if (this.scope == InventoryScope.Retainer)
        {
            UiFormat.DrawColoredText(
                selectedRows.Count > 0 ? UiFormat.ColorAccent : UiFormat.ColorMuted,
                $"已选 {selectedRows.Count} 项（{selectedQty} 件，跨 {this.cachedSelectedRetainers} 名雇员，卖店预计 {UiFormat.FormatGil(estimatedGil)}）");
        }
        else
        {
            UiFormat.DrawColoredText(
                selectedRows.Count > 0 ? UiFormat.ColorAccent : UiFormat.ColorMuted,
                $"已选 {selectedRows.Count} 项（共 {selectedQty} 件）");
        }

        // 操作按钮行：左侧暖金安全区（一键加白名单） | 右侧不可逆处置区（售卖NPC / 丢弃选中项）
        var anyAutomationRunning = this.plugin.RetainerAutoScan.IsRunning || this.plugin.BatchDisposal.IsRunning;

        ImGui.BeginDisabled(selectedRows.Count == 0);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("加入白名单（永久保护）"u8))
        {
            var uniqueItemIds = selectedRows.Select(static r => r.ItemId).Distinct().ToList();
            var added = this.plugin.ManualOverrides.AddProtectedRange(uniqueItemIds);
            if (added > 0)
            {
                this.plugin.SaveConfiguration();
            }

            var removedSelection = false;
            foreach (var row in selectedRows)
            {
                removedSelection |= this.selectedKeys.Remove(row.SelectionKey);
            }

            if (removedSelection)
            {
                this.selectionRevision++;
            }

            this.actionToastMessage = added > 0
                ? $"已将 {added} 种材料加入永久保护白名单（跨容器全局锁定）。"
                : "所选材料均已在永久保护白名单中。";
            this.actionToastTick = Environment.TickCount64;
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(
                "将当前勾选的所有材料一键加入【个人永久保护白名单】（按物品跨雇员/背包全局生效）。\n"
                + "加入后将锁定不可勾选、禁止卖店与丢弃，且可随时在左侧【白名单】页批量移出。");
        }

        ImGui.EndDisabled();

        UiFormat.DrawInlineVerticalDivider(12f);

        var disableDisposalButtons = selectedRows.Count == 0 || anyAutomationRunning;
        ImGui.BeginDisabled(disableDisposalButtons);

        if (this.scope == InventoryScope.Retainer)
        {
            UiFormat.PushAmberButtonStyle();
            if (ImGui.Button("售卖NPC"u8))
            {
                this.confirmModal.Open(
                    this.scope,
                    DisposalActionKind.SellToNpcForGil,
                    selectedRows.ToList(),
                    () =>
                    {
                        this.selectedKeys.Clear();
                        this.selectionRevision++;
                    });
            }

            UiFormat.PopButtonStyle();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(
                    "注：“售卖”为委托雇员【直接卖给商店换取金币（NPC 回收价）】，不是上架市场板。\n"
                    + "支持跨雇员全自动批量执行（方案 B），点击后先弹出二次确认清单，不可卖店与永久保护物品会自动跳过。");
            }

            ImGui.SameLine(0f, 8f);
        }

        UiFormat.PushDangerButtonStyle();
        if (ImGui.Button("丢弃选中项"u8))
        {
            this.confirmModal.Open(
                this.scope,
                DisposalActionKind.Discard,
                selectedRows.ToList(),
                () =>
                {
                    this.selectedKeys.Clear();
                    this.selectionRevision++;
                });
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var tooltip = this.scope == InventoryScope.Retainer
                ? "永久丢弃选中的雇员仓库材料（无法找回）。\n支持跨雇员全自动批量执行（方案 B），点击后先弹出二次确认清单。"
                : this.scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag
                    ? $"永久丢弃选中的【{UiFormat.GetScopeTitle(this.scope)}】材料（无法找回），点击后先弹出二次确认清单。\n执行时需先在游戏内打开陆行鸟鞍囊窗口。"
                    : "永久丢弃选中的背包材料（无法找回），点击后先弹出二次确认清单。";
            ImGui.SetTooltip(tooltip);
        }

        ImGui.EndDisabled();

        var disposal = this.plugin.BatchDisposal;
        if (disposal.IsRunning && disposal.ActiveScope == this.scope)
        {
            ImGui.SameLine(0f, 10f);
            if (ImGui.Button("立即停止当前任务"u8))
            {
                disposal.Stop();
            }

            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, disposal.CurrentStepDescription);
            ImGui.ProgressBar(
                disposal.Progress,
                new Vector2(-1f, 18f),
                $"{disposal.ProcessedSlots} / {disposal.TotalPlannedSlots}（成功 {disposal.CompletedSlots}，跳过 {disposal.SkippedSlots}）");
        }
        else if (!string.IsNullOrEmpty(this.actionToastMessage))
        {
            if (Environment.TickCount64 - this.actionToastTick < 4000)
            {
                ImGui.SameLine(0f, 12f);
                UiFormat.DrawColoredText(UiFormat.ColorGold, this.actionToastMessage);
            }
            else
            {
                this.actionToastMessage = null;
            }
        }
    }

    private void DrawInventoryTable(IReadOnlyList<InventoryRowViewModel> rows)
    {
        var tableHeight = MathF.Max(180f, ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateScopeTableV3"u8,
                8,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight)))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, 56f);
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, 206f);
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, 52f);
        ImGui.TableSetupColumn("数量"u8, ImGuiTableColumnFlags.WidthFixed, 62f);
        ImGui.TableSetupColumn(
            this.scope == InventoryScope.Retainer ? "来源（所属雇员 / 页）"u8 : "所在页码"u8,
            ImGuiTableColumnFlags.WidthFixed,
            196f);
        ImGui.TableSetupColumn("卖店单价"u8, ImGuiTableColumnFlags.WidthFixed, 82f);
        ImGui.TableSetupColumn("用途 / 版本"u8, ImGuiTableColumnFlags.WidthFixed, 136f);
        ImGui.TableSetupColumn("重要度 / 结论"u8, ImGuiTableColumnFlags.WidthFixed, 244f);
        ImGui.TableHeadersRow();

        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(rows.Count);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var row = rows[i];
                    ImGui.TableNextRow();
                    ImGui.PushID(row.SelectionKey);

                    // 1. 复选框（已加入永久保护名单的物品锁定不可勾选）
                    ImGui.TableNextColumn();
                    if (row.IsProtected)
                    {
                        ImGui.AlignTextToFramePadding();
                        UiFormat.DrawColoredText(UiFormat.ColorGold, "保护");
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip("已加入个人永久保护名单，禁止勾选、卖店与丢弃。\n右键此行的物品或结论列可取消保护或编辑备注。");
                        }

                        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                        {
                            this.contextMenuRow = row;
                            this.openContextMenuPopup = true;
                        }
                    }
                    else
                    {
                        var isSelected = this.selectedKeys.Contains(row.SelectionKey);
                        if (ImGui.Checkbox("##chk"u8, ref isSelected))
                        {
                            if (isSelected)
                            {
                                this.selectedKeys.Add(row.SelectionKey);
                            }
                            else
                            {
                                this.selectedKeys.Remove(row.SelectionKey);
                            }

                            this.selectionRevision++;
                        }
                    }

                    // 2. 物品图标 + 名称（支持右键快捷设置白名单/覆盖）
                    ImGui.TableNextColumn();
                    UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, row.IsHq, 20f);
                    ImGui.SameLine(0f, 6f);
                    ImGui.AlignTextToFramePadding();
                    if (row.IsProtected)
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorGold, row.DisplayName);
                    }
                    else
                    {
                        ImGui.TextUnformatted(row.DisplayName);
                    }

                    if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    {
                        this.contextMenuRow = row;
                        this.openContextMenuPopup = true;
                    }

                    if (ImGui.IsItemHovered())
                    {
                        var indisposableNote = row.IsIndisposable ? "\n状态：不可丢弃物品" : string.Empty;
                        var priceNote = row.CanSellToNpc
                            ? $"NPC 回收单价：{UiFormat.FormatGil(row.NpcSellPrice)}（整行约 {UiFormat.FormatGil(row.EstimatedNpcGil)}）"
                            : "NPC 回收：不可卖店";
                        var usageBrief = row.Usage.HasUsage
                            ? $"\n制作用途：{row.Usage.FormatCompactLabel()}（点击“用途 / 版本”列查看全部配方）"
                            : "\n制作用途：无制作配方用途";
                        ImGui.SetTooltip(
                            $"{row.DisplayName} [{row.QualityLabel}]\n物品 ID：{row.ItemId}\n{priceNote}{indisposableNote}{usageBrief}\n提示：右键可设永久保护 / 人工覆盖 / 个人备注\n\n{row.SourceSummary}");
                    }

                    // 3. 品质 NQ / HQ
                    ImGui.TableNextColumn();
                    UiFormat.DrawColoredText(row.IsHq ? UiFormat.ColorHq : UiFormat.ColorMuted, row.QualityLabel);

                    // 4. 数量
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.TotalQuantity.ToString(CultureInfo.InvariantCulture));
                    if (row.Slots.Count > 1 && ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"分布在 {row.Slots.Count} 个格子：{row.FormatPageSummary()}");
                    }

                    // 5. 来源（雇员 / 页）+ 分散堆叠省格角标
                    ImGui.TableNextColumn();
                    var locationText = row.FormatLocation();
                    ImGui.TextUnformatted(locationText);
                    var locationHovered = ImGui.IsItemHovered();
                    if (row.MergeGroup is { SaveableSlots: > 0 } mg)
                    {
                        ImGui.SameLine(0f, 6f);
                        var badgeText = mg.IssueKind == StackAuditIssueKind.CrossLocationFragmented
                            ? $"[跨{mg.DistinctLocationCount}处·省{mg.SaveableSlots}格]"
                            : $"[碎格·省{mg.SaveableSlots}格]";
                        var badgeColor = mg.IssueKind == StackAuditIssueKind.CrossLocationFragmented
                            ? UiFormat.ColorAccent
                            : UiFormat.ColorWarning;
                        UiFormat.DrawColoredText(badgeColor, badgeText);
                        locationHovered |= ImGui.IsItemHovered();
                    }
                    else if (row.MixedQualityGroup is not null)
                    {
                        ImGui.SameLine(0f, 6f);
                        UiFormat.DrawColoredText(UiFormat.ColorGoldMuted, "[NQ+HQ]");
                        locationHovered |= ImGui.IsItemHovered();
                    }

                    if (locationHovered)
                    {
                        var freshness = row.IsFreshThisSession ? "本次会话已读取" : "旧快照";
                        var tip = $"{locationText}\n上次读取：{UiFormat.FormatLocalTime(row.LastScannedAtUtc)}（{freshness}）";
                        if (row.MergeGroup is not null)
                        {
                            tip += $"\n\n{row.MergeGroup.FormatTooltip()}";
                        }

                        if (row.MixedQualityGroup is not null)
                        {
                            tip += $"\n\n{row.MixedQualityGroup.FormatTooltip()}";
                        }

                        ImGui.SetTooltip(tip);
                    }

                    // 6. 卖店单价
                    ImGui.TableNextColumn();
                    if (row.CanSellToNpc)
                    {
                        ImGui.TextUnformatted(row.FormatNpcPriceLabel());
                    }
                    else
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, "不可卖店");
                    }

                    // 7. 用途 / 版本（悬停看前 10 种代表成品，点击打开完整反查弹窗）
                    ImGui.TableNextColumn();
                    var usageLabel = row.Usage.FormatCompactLabel();
                    if (row.Usage.HasUsage)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.GetExpansionColor(row.Usage.MaxExpansionBand));
                        if (ImGui.Selectable($"{usageLabel}##usageBtn", false, ImGuiSelectableFlags.None))
                        {
                            this.usageModal.Open(row.ItemId, row.IconId, row.IsHq, row.DisplayName, row.Usage);
                        }

                        ImGui.PopStyleColor();
                    }
                    else
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, usageLabel);
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(row.UsageTooltip);
                    }

                    // 8. 重要度 / 结论（支持右键快捷设置白名单/覆盖）
                    ImGui.TableNextColumn();
                    var verdictColor = row.IsProtected
                        ? UiFormat.ColorGold
                        : UiFormat.GetVerdictColor(row.Verdict.Verdict);
                    UiFormat.DrawColoredText(verdictColor, row.FormatCompactVerdictLabel());
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    {
                        this.contextMenuRow = row;
                        this.openContextMenuPopup = true;
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(row.SourceSummary);
                    }

                    ImGui.PopID();
                }
            }
        }
        finally
        {
            clipper.Destroy();
        }

        ImGui.EndTable();

        if (this.openContextMenuPopup && this.contextMenuRow is not null)
        {
            ImGui.OpenPopup(RowContextPopupId);
            this.openContextMenuPopup = false;
        }

        this.DrawRowContextMenu();
    }

    private void DrawRowContextMenu()
    {
        var row = this.contextMenuRow;
        if (row is null || !ImGui.BeginPopup(RowContextPopupId))
        {
            return;
        }

        var store = this.plugin.ManualOverrides;
        var currentEntry = store.Get(row.ItemId);
        var isProtected = currentEntry?.IsProtected == true;
        var manualVerdict = currentEntry?.VerdictOverride ?? ManualVerdictOverride.None;
        var hasAnyManualMark = currentEntry is not null && !currentEntry.IsEmpty;

        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{row.DisplayName}（ID：{row.ItemId}）");
        ImGui.Separator();

        var protLabel = isProtected ? "取消永久保护白名单" : "加入永久保护白名单（禁卖禁丢）";
        if (ImGui.MenuItem(protLabel))
        {
            if (store.SetProtected(row.ItemId, !isProtected))
            {
                if (!isProtected && this.selectedKeys.Remove(row.SelectionKey))
                {
                    this.selectionRevision++;
                }

                this.plugin.SaveConfiguration();
            }
        }

        ImGui.Separator();

        ImGui.BeginDisabled(isProtected);
        if (ImGui.MenuItem("人工覆盖：强制设为【可精简】"u8, string.Empty, manualVerdict == ManualVerdictOverride.ForceLowDifficulty))
        {
            if (store.SetVerdictOverride(row.ItemId, ManualVerdictOverride.ForceLowDifficulty))
            {
                this.plugin.SaveConfiguration();
            }
        }

        if (isProtected && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("该物品已加入永久保护名单，请先取消保护再设为“可精简”。");
        }

        ImGui.EndDisabled();

        if (ImGui.MenuItem("人工覆盖：强制设为【建议保留】"u8, string.Empty, manualVerdict == ManualVerdictOverride.ForceHighDifficulty))
        {
            if (store.SetVerdictOverride(row.ItemId, ManualVerdictOverride.ForceHighDifficulty))
            {
                this.plugin.SaveConfiguration();
            }
        }

        ImGui.BeginDisabled(manualVerdict == ManualVerdictOverride.None);
        if (ImGui.MenuItem("恢复自动规则判定"u8))
        {
            if (store.SetVerdictOverride(row.ItemId, ManualVerdictOverride.None))
            {
                this.plugin.SaveConfiguration();
            }
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        if (ImGui.MenuItem("编辑个人备注与保护设置…"u8))
        {
            this.manualNoteModal.Open(row.ItemId, row.IconId, row.DisplayName);
        }

        ImGui.BeginDisabled(!hasAnyManualMark);
        if (ImGui.MenuItem("清除该物品全部人工标记"u8))
        {
            if (store.Clear(row.ItemId))
            {
                this.plugin.SaveConfiguration();
            }
        }

        ImGui.EndDisabled();

        ImGui.EndPopup();
    }

    private List<InventoryRowViewModel> BuildRows(
        IReadOnlyList<ContainerSnapshot> containers,
        InventoryScanService inventory,
        out int totalStacks,
        out int totalQuantity)
    {
        totalStacks = 0;
        totalQuantity = 0;

        Dictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null;
        if (this.scope == InventoryScope.Retainer)
        {
            liveRetainerMap = inventory.GetRetainers()
                .ToDictionary(
                    static r => r.RetainerKey,
                    static r => (r.SortOrder, r.Name),
                    StringComparer.Ordinal);
        }

        var auditReport = inventory.GetStackFragmentationReport();
        var map = new Dictionary<string, InventoryRowViewModel>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            var containerFresh = container.LastScannedAtUtc >= inventory.SessionStartedAtUtc;
            var retainerKey = container.RetainerKey;
            var retainerName = container.RetainerName ?? retainerKey ?? "未知雇员";
            var retainerOrder = container.RetainerOrder ?? int.MaxValue;

            if (liveRetainerMap is not null
                && !string.IsNullOrEmpty(retainerKey)
                && liveRetainerMap.TryGetValue(retainerKey, out var liveInfo))
            {
                retainerOrder = liveInfo.SortOrder;
                if (!string.IsNullOrWhiteSpace(liveInfo.Name))
                {
                    retainerName = liveInfo.Name;
                }
            }

            foreach (var stack in container.Items)
            {
                if (stack.Quantity <= 0)
                {
                    continue;
                }

                totalStacks++;
                totalQuantity += stack.Quantity;

                var key = InventoryRowViewModel.BuildSelectionKey(this.scope, retainerKey, stack.ItemId, stack.IsHq);
                if (!map.TryGetValue(key, out var row))
                {
                    var meta = inventory.GetItemMetadata(stack.ItemId);
                    var resolvedName = !string.IsNullOrEmpty(meta.Name) ? meta.Name : stack.ItemName;
                    var displayName = resolvedName.Length > 0 ? resolvedName : $"物品 #{stack.ItemId}";
                    var profile = this.plugin.Knowledge.GetProfile(stack.ItemId);
                    var evaluation = this.plugin.Knowledge.EvaluateItem(stack.ItemId, this.plugin.Policy);
                    var manualEntry = this.plugin.ManualOverrides.Get(stack.ItemId);
                    var applied = ManualOverrideEvaluator.Apply(evaluation, profile, manualEntry, displayName);

                    row = new InventoryRowViewModel
                    {
                        SelectionKey = key,
                        Scope = this.scope,
                        RetainerKey = retainerKey,
                        RetainerName = retainerName,
                        RetainerOrder = retainerOrder,
                        ItemId = stack.ItemId,
                        ItemName = resolvedName,
                        IconId = meta.IconId,
                        IsHq = stack.IsHq,
                        NpcSellPrice = meta.NpcSellPrice,
                        IsIndisposable = meta.IsIndisposable,
                        LastScannedAtUtc = container.LastScannedAtUtc,
                        IsFreshThisSession = containerFresh,
                        IsMaterialInScope = profile.IsMaterialInScope,
                        IsCraftable = profile.IsCraftable,
                        IsUnobtainable = profile.IsUnobtainable,
                        IsProtected = applied.IsProtected,
                        ManualVerdict = applied.ManualVerdict,
                        ManualNote = applied.ManualNote,
                        ResolvedViaSubRecipe = evaluation.ResolvedViaSubRecipe,
                        ExclusionReason = profile.ExclusionReason,
                        Evidences = profile.Evidences,
                        Verdict = applied.EffectiveVerdict,
                        CompactVerdictLabel = applied.CompactVerdictLabel,
                        SourceSummary = applied.DetailedTooltip,
                        Usage = profile.Usage,
                        UsageTooltip = profile.Usage.FormatUsageTooltip(),
                        MergeGroup = auditReport.FindMergeGroup(stack.ItemId, stack.IsHq),
                        MixedQualityGroup = auditReport.FindMixedQualityGroup(stack.ItemId),
                    };
                    map.Add(key, row);
                }

                row.TotalQuantity += stack.Quantity;
                row.FirstPage = Math.Min(row.FirstPage, container.Page);
                if (container.LastScannedAtUtc > row.LastScannedAtUtc)
                {
                    row.LastScannedAtUtc = container.LastScannedAtUtc;
                }

                row.IsFreshThisSession |= containerFresh;
                row.QuantityByPage.TryGetValue(container.Page, out var existingPageQty);
                row.QuantityByPage[container.Page] = existingPageQty + stack.Quantity;
                row.Slots.Add(new InventorySlotRef(
                    this.scope,
                    retainerKey,
                    retainerName,
                    container.Page,
                    stack.Slot,
                    stack.ItemId,
                    stack.IsHq,
                    stack.Quantity));
            }
        }

        return map.Values.ToList();
    }

    private List<InventoryRowViewModel> ApplyFilterAndSort(IReadOnlyList<InventoryRowViewModel> rows)
    {
        IEnumerable<InventoryRowViewModel> query = rows;

        if (this.onlyCraftingMaterials)
        {
            query = query.Where(static row => row.IsMaterialInScope);
        }

        if (this.onlySelected)
        {
            query = query.Where(row => this.selectedKeys.Contains(row.SelectionKey));
        }

        var term = this.searchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(row =>
                row.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || row.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal));
        }

        query = this.qualityFilter switch
        {
            QualityFilter.NormalOnly => query.Where(static row => !row.IsHq),
            QualityFilter.HqOnly => query.Where(static row => row.IsHq),
            _ => query,
        };

        query = this.verdictFilter switch
        {
            VerdictFilter.LowDifficulty => query.Where(static row => row.Verdict.Verdict == RuleVerdict.LowDifficulty),
            VerdictFilter.HighDifficulty => query.Where(static row => row.Verdict.Verdict == RuleVerdict.HighDifficulty),
            VerdictFilter.PendingReview => query.Where(static row => row.Verdict.Verdict == RuleVerdict.PendingReview),
            _ => query,
        };

        if (this.sourceFilterCode == 100)
        {
            query = query.Where(static row => row.IsUnobtainable);
        }
        else if (this.sourceFilterCode == 101)
        {
            query = query.Where(static row => row.Evidences.Count == 0 && !row.ResolvedViaSubRecipe && !row.IsUnobtainable);
        }
        else if (this.sourceFilterCode >= 0 && Enum.IsDefined((AcquisitionSourceType)this.sourceFilterCode))
        {
            var targetType = (AcquisitionSourceType)this.sourceFilterCode;
            query = query.Where(row =>
                row.Evidences.Any(e => e.SourceType == targetType)
                || row.Verdict.LowShortcutHits.Contains(targetType)
                || row.Verdict.HighWeightedHits.Contains(targetType));
        }

        if (this.selectedExpansions.Count > 0 && this.selectedExpansions.Count < InventoryRowViewModel.AllExpansionBands.Length)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesExpansionFilter(row.Usage, this.selectedExpansions));
        }

        var minLevel = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMinText);
        var maxLevel = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMaxText);
        if (minLevel.HasValue || maxLevel.HasValue)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesUsageLevelRange(row.Usage, minLevel, maxLevel));
        }

        if (this.recipeFeatureFilter != RecipeFeatureFilter.All)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesRecipeFeatureFilter(row.Usage, this.recipeFeatureFilter));
        }

        if (this.manualMarkFilter != ManualMarkFilter.All)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesManualMarkFilter(
                row.IsProtected,
                row.ManualVerdict,
                row.ManualNote,
                this.manualMarkFilter));
        }

        if (this.stackStatusFilter != StackStatusFilter.All)
        {
            query = query.Where(row => InventoryRowViewModel.MatchesStackStatusFilter(
                row.MergeGroup,
                row.MixedQualityGroup,
                this.stackStatusFilter));
        }

        if (this.scope == InventoryScope.Retainer && !string.IsNullOrEmpty(this.selectedRetainerKey))
        {
            query = query.Where(row => string.Equals(row.RetainerKey, this.selectedRetainerKey, StringComparison.Ordinal));
        }

        var list = query.ToList();
        list.Sort(this.CompareRows);
        return list;
    }

    private int CompareRows(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = this.sortField switch
        {
            InventorySortField.RetainerOrPageOrder => this.scope == InventoryScope.Retainer
                ? CompareRetainerOrder(left, right)
                : left.FirstPage.CompareTo(right.FirstPage),
            InventorySortField.ItemName => StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName),
            InventorySortField.Importance => CompareImportance(left, right),
            InventorySortField.SaveableSlots => CompareSaveableSlots(left, right),
            InventorySortField.MaxUsageLevel => CompareUsageLevel(left, right),
            InventorySortField.UsageRecipeCount => CompareUsageCount(left, right),
            InventorySortField.Quantity => left.TotalQuantity.CompareTo(right.TotalQuantity),
            InventorySortField.NpcSellPrice => left.NpcSellPrice.CompareTo(right.NpcSellPrice),
            _ => 0,
        };

        if (cmp != 0)
        {
            return this.sortDescending ? -cmp : cmp;
        }

        // 次级稳定排序：名称 -> 物品 ID -> NQ 在前 HQ 在后 -> 雇员顺序
        cmp = StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.ItemId.CompareTo(right.ItemId);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.IsHq.CompareTo(right.IsHq);
        if (cmp != 0)
        {
            return cmp;
        }

        return CompareRetainerOrder(left, right);
    }

    private static int CompareRetainerOrder(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.RetainerOrder.CompareTo(right.RetainerOrder);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = StringComparer.CurrentCulture.Compare(left.RetainerName, right.RetainerName);
        if (cmp != 0)
        {
            return cmp;
        }

        return left.FirstPage.CompareTo(right.FirstPage);
    }

    private static string GetSourceFilterLabel(int code) => code switch
    {
        -1 => "全部来源",
        100 => "绝版物品",
        101 => "未识别来源",
        _ when Enum.IsDefined((AcquisitionSourceType)code) => RulePolicy.GetShortName((AcquisitionSourceType)code),
        _ => "全部来源",
    };

    private static int CompareImportance(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var (leftTier, leftScore) = left.ImportanceSortKey;
        var (rightTier, rightScore) = right.ImportanceSortKey;
        var cmp = leftTier.CompareTo(rightTier);
        return cmp != 0 ? cmp : leftScore.CompareTo(rightScore);
    }

    private static int CompareUsageLevel(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.Usage.DirectMaxLevel.CompareTo(right.Usage.DirectMaxLevel);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Usage.DirectMaxStars.CompareTo(right.Usage.DirectMaxStars);
        return cmp != 0 ? cmp : left.Usage.DirectRecipeCount.CompareTo(right.Usage.DirectRecipeCount);
    }

    private static int CompareUsageCount(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.Usage.DirectRecipeCount.CompareTo(right.Usage.DirectRecipeCount);
        return cmp != 0 ? cmp : left.Usage.DirectMaxLevel.CompareTo(right.Usage.DirectMaxLevel);
    }

    private static int CompareSaveableSlots(InventoryRowViewModel left, InventoryRowViewModel right)
    {
        var cmp = left.SaveableSlots.CompareTo(right.SaveableSlots);
        if (cmp != 0)
        {
            return cmp;
        }

        var leftMixed = left.MixedQualityGroup?.SaveableSlots ?? 0;
        var rightMixed = right.MixedQualityGroup?.SaveableSlots ?? 0;
        if (leftMixed != rightMixed)
        {
            return leftMixed.CompareTo(rightMixed);
        }

        return (left.MergeGroup?.DistinctLocationCount ?? 0).CompareTo(right.MergeGroup?.DistinctLocationCount ?? 0);
    }

    private void PruneSelection(IReadOnlyList<InventoryRowViewModel> allRows)
    {
        if (this.selectedKeys.Count == 0)
        {
            return;
        }

        var before = this.selectedKeys.Count;
        var validKeys = allRows
            .Where(static row => !row.IsProtected)
            .Select(static row => row.SelectionKey)
            .ToHashSet(StringComparer.Ordinal);
        this.selectedKeys.IntersectWith(validKeys);
        if (this.selectedKeys.Count != before)
        {
            this.selectionRevision++;
        }
    }
}
