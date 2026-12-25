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
internal sealed partial class InventoryView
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

    public void FocusItem(uint itemId)
    {
        this.ResetRowFilters();
        this.searchText = itemId.ToString(CultureInfo.InvariantCulture);
        if (!this.plugin.Knowledge.GetProfile(itemId).IsMaterialInScope)
        {
            this.onlyCraftingMaterials = false;
        }

        this.hasVisibleCache = false;
    }

    private void ResetRowFilters()
    {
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
        this.onlySelected = false;
    }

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
            ImGui.TextWrapped("等待角色登录与库存数据加载。登录后会自动读取背包和陆行鸟包。打开雇员或在【功能】页使用“一键扫描全部雇员”即可更新雇员仓库缓存。");
            if (inventory.IsLoggedIn && ImGui.Button("重新扫描当前角色"u8))
            {
                inventory.RequestImmediateRefresh();
            }

            ImGui.PopID();
            return;
        }

        this.EnsureRowsCache(snapshot, inventory);

        this.DrawHeaderSummary();
        this.DrawCoverageHeader(this.cachedScopeContainers, inventory);
        ImGui.Separator();

        this.DrawFilterAndSortBar();
        var visibleRows = this.GetVisibleRows();

        this.DrawSelectionAndActionBar(visibleRows);
        ImGui.Separator();

        if (this.cachedAllRows.Count == 0)
        {
            ImGui.TextWrapped(this.scope == InventoryScope.Retainer
                ? "当前尚无已缓存的雇员仓库物品。请手动打开雇员，或前往【功能】页使用“一键扫描全部雇员”。"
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

    private void DrawHeaderSummary()
    {
        var inventory = this.plugin.Inventory;
        var lowCount = this.onlyCraftingMaterials ? this.cachedMatLowCount : this.cachedAllLowCount;
        var highCount = this.onlyCraftingMaterials ? this.cachedMatHighCount : this.cachedAllHighCount;
        var pendingCount = this.onlyCraftingMaterials ? this.cachedMatPendingCount : this.cachedAllPendingCount;

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"已缓存 {this.cachedScopeContainers.Count} 页（本次已读 {this.cachedFreshContainers} / 旧快照 {this.cachedStaleContainers}）  |  {this.cachedTotalStacks} 格 / {this.cachedTotalQuantity} 件");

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
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, scopeLabel);
        ImGui.SameLine();
        UiFormat.DrawStatusPill($"可精简 {lowCount}", UiFormat.ColorSuccess);
        ImGui.SameLine();
        UiFormat.DrawStatusPill($"建议保留 {highCount}", UiFormat.ColorAccent);
        ImGui.SameLine();
        UiFormat.DrawStatusPill($"待人工确认 {pendingCount}", UiFormat.ColorWarning);
        ImGui.SameLine();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "右键物品或结论可设永久保护 / 人工覆盖");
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

        var height = MathF.Min(UiTheme.Scaled(150f), (containers.Count * UiTheme.Scaled(20f)) + UiTheme.Scaled(12f));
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

        ImGui.SameLine(0f, UiTheme.Scaled(16f));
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
        var anyAutomationRunning = this.plugin.IsAnyAutomationRunning;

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

        UiFormat.DrawInlineVerticalDivider(UiTheme.Scaled(12f));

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

            ImGui.SameLine(0f, UiTheme.Scaled(8f));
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
            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            if (ImGui.Button("立即停止当前任务"u8))
            {
                disposal.Stop();
            }

            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, disposal.CurrentStepDescription);
            ImGui.ProgressBar(
                disposal.Progress,
                new Vector2(-1f, UiTheme.Scaled(18f)),
                $"{disposal.ProcessedSlots} / {disposal.TotalPlannedSlots}（成功 {disposal.CompletedSlots}，跳过 {disposal.SkippedSlots}）");
        }
        else if (!string.IsNullOrEmpty(this.actionToastMessage))
        {
            if (Environment.TickCount64 - this.actionToastTick < 4000)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(12f));
                UiFormat.DrawColoredText(UiFormat.ColorGold, this.actionToastMessage);
            }
            else
            {
                this.actionToastMessage = null;
            }
        }
    }
}
