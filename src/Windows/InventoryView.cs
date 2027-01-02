using StockMate.Rules;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Ui;

namespace StockMate.Windows;

/// <summary>
/// 通用库存视图页（ImGui 渲染层），复用纯 C# <see cref="InventoryPageModel"/> 的状态、筛选排序与缓存。
/// </summary>
internal sealed partial class InventoryView
{
    private const string RowContextPopupId = "StockMateInvRowCtx";

    private readonly Plugin plugin;
    private readonly InventoryScope scope;
    private readonly InventoryPageModel model;
    private readonly MarketWorldPricesModal marketModal;
    private readonly DisposalConfirmModal confirmModal;
    private readonly UsageDetailModal usageModal;
    private readonly ManualOverrideNoteModal manualNoteModal;
    private readonly InventoryTableSortSync tableSortSync = new();

    private string? actionToastMessage;
    private long actionToastTick;

    // 右键菜单提升到 Clipper 循环外，避免滚动裁切关闭弹窗
    private InventoryRowViewModel? contextMenuRow;
    private bool openContextMenuPopup;

    public InventoryView(
        Plugin plugin,
        InventoryPageModel model,
        DisposalConfirmModal confirmModal,
        UsageDetailModal usageModal,
        ManualOverrideNoteModal manualNoteModal,
        MarketWorldPricesModal marketModal)
    {
        this.marketModal = marketModal;
        this.plugin = plugin;
        this.model = model;
        this.scope = model.Scope;
        this.confirmModal = confirmModal;
        this.usageModal = usageModal;
        this.manualNoteModal = manualNoteModal;
    }

    public int SelectedCount => this.model.SelectedCount;

    private bool HasSuggestions => this.plugin.Knowledge.IsReady
        && (this.model.AllRows.Count == 0 || this.model.AllRows[0].IsKnowledgeReady);

    public void FocusItem(uint itemId)
        => this.model.FocusItem(itemId, this.plugin.Knowledge.GetProfile(itemId).IsMaterialInScope);

    public void Draw()
    {
        var inventory = this.plugin.Inventory;
        var title = UiFormat.GetScopeTitle(this.scope);

        ImGui.PushID((int)this.scope);

        UiFormat.DrawColoredText(UiFormat.ColorAccent, title);
        if (!InventoryPageModelBinder.EnsureSynced(this.model, this.plugin))
        {
            this.transferDialog = null;
            ImGui.Separator();
            ImGui.TextWrapped("登录后自动读取背包和陆行鸟鞍囊。使用传唤铃后，在“功能”页点击“一键扫描全部雇员”更新雇员库存。");
            if (inventory.IsLoggedIn && ImGui.Button("重新扫描库存"u8))
            {
                inventory.RequestImmediateRefresh();
            }

            ImGui.PopID();
            return;
        }

        this.DrawHeaderSummary();
        this.DrawCoverageHeader(this.model.ScopeContainers, inventory);
        this.DrawTransferStatus();
        ImGui.Separator();

        this.DrawFilterAndSortBar();
        var visibleRows = this.model.GetVisibleRows();

        this.DrawSelectionAndActionBar(visibleRows);
        this.DrawTransferDialog();
        visibleRows = this.model.GetVisibleRows();
        ImGui.Separator();

        if (this.model.AllRows.Count == 0)
        {
            ImGui.TextWrapped(this.scope == InventoryScope.Retainer
                ? "暂无雇员库存记录。使用传唤铃后，打开雇员仓库或在“功能”页点击“一键扫描全部雇员”。"
                : $"暂无物品记录。请在游戏中打开{title}查看库存。");
            ImGui.PopID();
            return;
        }

        if (visibleRows.Count == 0)
        {
            if (this.model.OnlySelected && this.model.SelectedCount == 0)
            {
                ImGui.TextWrapped("尚未选择物品。请关闭“仅看已勾选”。");
            }
            else if (this.model.OnlyCraftingMaterials && this.model.Stats.MaterialCount == 0)
            {
                ImGui.TextWrapped(this.HasSuggestions
                    ? "这里没有制作材料。取消勾选“仅显示制作材料”可查看其他物品。"
                    : "取消勾选“仅显示制作材料”可浏览库存。");
            }
            else
            {
                ImGui.TextWrapped("没有符合筛选条件的物品。");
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
        var stats = this.model.Stats;
        var lowCount = this.model.OnlyCraftingMaterials ? stats.MaterialLowCount : stats.AllLowCount;
        var highCount = this.model.OnlyCraftingMaterials ? stats.MaterialHighCount : stats.AllHighCount;
        var pendingCount = this.model.OnlyCraftingMaterials ? stats.MaterialPendingCount : stats.AllPendingCount;

        var coverage = $"本次登录已读取 {InventoryUiHelpers.FormatCount(stats.FreshContainers)} / {InventoryUiHelpers.FormatCount(stats.ContainerCount)} 页，{InventoryUiHelpers.FormatCount(stats.StaleContainers)} 页沿用上次记录  |  共 {InventoryUiHelpers.FormatCount(stats.TotalQuantity)} 件，占用 {InventoryUiHelpers.FormatCount(stats.TotalStacks)} 格";
        ContinueActionRow(coverage, 14f);
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, coverage);
        ContinueActionRow("重新扫描");
        if (ImGui.SmallButton("重新扫描"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        if (!this.HasSuggestions)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorWarning,
                this.plugin.Knowledge.HasFailed
                    ? "配方和整理建议加载失败，无法售卖或丢弃。请重新加载插件。"
                    : "正在加载配方和整理建议，暂时无法售卖或丢弃。");
        }

        if (this.scope == InventoryScope.PremiumSaddleBag
            && inventory.GetLiveContext().PremiumSaddleBagAvailable is false)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "高级陆行鸟鞍囊当前未开通，仅展示历史记录，不参与备料、分仓整理和自动提取。");
        }

        if (this.scope == InventoryScope.Retainer && !string.IsNullOrEmpty(inventory.ActiveRetainerName))
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorSuccess,
                $"当前雇员：{inventory.ActiveRetainerName}（仓库变动时自动更新库存）");
        }

        var rowTopY = ImGui.GetCursorPosY();
        this.DrawVerdictFilterPill("##verdictLow", $"可精简 {InventoryUiHelpers.FormatCount(lowCount)}", "可精简", VerdictFilter.LowDifficulty, UiFormat.ColorSuccess);
        ImGui.SameLine();
        this.DrawVerdictFilterPill("##verdictHigh", $"建议保留 {InventoryUiHelpers.FormatCount(highCount)}", "建议保留", VerdictFilter.HighDifficulty, UiFormat.GetVerdictColor(RuleVerdict.HighDifficulty));
        ImGui.SameLine();
        var priority = this.model.OnlyCraftingMaterials ? this.model.MaterialPriorityKeepCount : this.model.PriorityKeepCount;
        this.DrawVerdictFilterPill("##verdictPriority", $"优先保留 {InventoryUiHelpers.FormatCount(priority)}", "优先保留", VerdictFilter.PriorityKeep, UiFormat.GetVerdictColor(RuleVerdict.PriorityKeep));
        ImGui.SameLine();
        this.DrawVerdictFilterPill("##verdictPending", $"待确认 {InventoryUiHelpers.FormatCount(pendingCount)}", "待确认", VerdictFilter.PendingReview, UiFormat.GetVerdictColor(RuleVerdict.PendingReview));

        var (visibleCount, hiddenCount) = InventoryUiHelpers.ComputeVisibilityCounts(stats.TotalRows, this.model.GetVisibleRows().Count);
        var visibleText = InventoryUiHelpers.FormatCount(visibleCount);
        var hiddenText = InventoryUiHelpers.FormatCount(hiddenCount);
        var summaryWidth = ImGui.CalcTextSize($"当前显示 {visibleText} 项，已隐藏 {hiddenText} 项").X;
        var summaryGap = UiTheme.Scaled(14f);
        var rowRightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var wrapSummary = InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, summaryWidth, rowRightEdge, isFirstInRow: false, summaryGap);
        float textY;
        if (wrapSummary)
        {
            textY = ImGui.GetCursorPosY();
        }
        else
        {
            ImGui.SameLine(0f, summaryGap);
            textY = rowTopY + UiTheme.Scaled(3f);
            ImGui.SetCursorPosY(textY);
        }

        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, "当前显示 ");
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(UiFormat.ColorAccent, visibleText);
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, " 项，已隐藏 ");
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(UiFormat.ColorAccent, hiddenText);
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, " 项");
    }

    private void DrawVerdictFilterPill(string id, string label, string shortName, VerdictFilter filter, Vector4 color)
    {
        var active = this.model.VerdictFilter == filter;
        if (UiFormat.DrawFilterPill(id, label, color, active))
        {
            this.model.VerdictFilter = InventoryUiHelpers.ToggleFilter(this.model.VerdictFilter, filter, VerdictFilter.All);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(active
                ? $"点击取消“{shortName}”筛选。"
                : $"点击筛选“{shortName}”物品，再次点击取消筛选。");
        }
    }

    private void DrawCoverageHeader(IReadOnlyList<ContainerSnapshot> containers, InventoryScanService inventory)
    {
        if (!ImGui.TreeNode("各页库存与上次读取时间###Coverage"u8))
        {
            return;
        }

        if (containers.Count == 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "暂无库存记录。");
            ImGui.TreePop();
            return;
        }

        var liveContext = inventory.GetLiveContext();
        var height = MathF.Min(UiTheme.Scaled(150f), (containers.Count * UiTheme.Scaled(20f)) + UiTheme.Scaled(12f));
        if (ImGui.BeginChild("CoverageScroll"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
        {
            foreach (var container in containers)
            {
                var availability = InventoryValidityEvaluator.EvaluateAvailability(
                    container.Scope,
                    container.RetainerKey,
                    liveContext);
                var fresh = availability == InventoryContainerAvailability.Available
                    && InventoryValidityEvaluator.IsPageFresh(container, inventory.SessionStartedAtUtc);
                var status = availability == InventoryContainerAvailability.Unavailable
                    ? "已停用历史记录"
                    : fresh
                        ? "本次登录已读取"
                        : availability == InventoryContainerAvailability.Unconfirmed
                            ? "未确认历史记录"
                            : "上次记录";
                if (!container.HasCollectableMetadata && container.Items.Count > 0)
                {
                    status += " · 缺少收藏品标记";
                }

                var summary = container.Items.Count == 0 ? "暂无物品" : $"占用 {container.Items.Count} 格";
                ImGui.Bullet();
                ImGui.SameLine();
                ImGui.TextUnformatted(
                    $"{InventoryKeys.GetDisplayName(container)}：{summary}，上次读取 {UiFormat.FormatLocalTime(container.LastScannedAtUtc)}（{status}）");
            }
        }

        ImGui.EndChild();
        ImGui.TreePop();
    }

    private void DrawSelectionAndActionBar(IReadOnlyList<InventoryRowViewModel> visibleRows)
    {
        this.DrawMarketActions();

        // 第 2 行：物品处置（与市价刷新分开，未勾选物品时减弱按钮视觉存在感）
        var selection = this.model.GetSelectionSummary();
        var selectedRows = selection.Rows;
        var hasSelection = selectedRows.Count > 0;
        var anyAutomationRunning = this.plugin.IsAnyAutomationRunning;

        ImGui.BeginDisabled(!hasSelection || this.model.TransferOnly);
        if (hasSelection)
        {
            UiFormat.PushGoldButtonStyle();
        }
        else
        {
            UiFormat.PushMutedButtonStyle();
        }

        if (ImGui.Button("加入白名单"u8))
        {
            var result = this.plugin.AddToWhitelist(selectedRows.Select(static r => r.ItemId));
            var groupName = this.plugin.ManualOverrides.DefaultGroup.Name;
            this.model.RemoveSelectionKeys(selectedRows.Select(static r => r.SelectionKey));

            this.actionToastMessage = result.FormatSummary(groupName);
            this.actionToastTick = Environment.TickCount64;
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(
                $"将所选物品加入「{this.plugin.ManualOverrides.DefaultGroup.Name}」，保护所有位置的同种物品。\n"
                + "受保护的物品可转存，无法售卖或丢弃。");
        }

        ImGui.EndDisabled();

        this.DrawTransferButton(hasSelection, anyAutomationRunning);
        ContinueActionRow("仅转存（可选受保护物品）", gap: 10f, extraWidth: ImGui.GetFrameHeight());
        var transferOnly = this.model.TransferOnly;
        if (ImGui.Checkbox("仅转存（可选受保护物品）##transferOnly"u8, ref transferOnly))
        {
            this.model.SetTransferOnly(transferOnly);
        }

        var disposalWidth = ImGui.CalcTextSize("丢弃所选物品").X + 2 * ImGui.GetStyle().FramePadding.X;
        if (this.scope == InventoryScope.Retainer)
        {
            disposalWidth += ImGui.CalcTextSize("npc商店售卖").X + 2 * ImGui.GetStyle().FramePadding.X + UiTheme.Scaled(8f);
        }

        var edge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        if (!InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, disposalWidth, edge, false, UiTheme.Scaled(26f)))
        {
            UiFormat.DrawInlineVerticalDivider(UiTheme.Scaled(12f));
        }

        var disableDisposalButtons = !hasSelection || anyAutomationRunning || !this.HasSuggestions || this.model.TransferOnly;
        ImGui.BeginDisabled(disableDisposalButtons);

        if (this.scope == InventoryScope.Retainer)
        {
            if (hasSelection)
            {
                UiFormat.PushAmberButtonStyle();
            }
            else
            {
                UiFormat.PushMutedButtonStyle();
            }

            if (ImGui.Button("npc商店售卖"u8))
            {
                this.OpenConfirmation(DisposalActionKind.SellToNpcForGil);
            }

            UiFormat.PopButtonStyle();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(
                    "核对清单后委托雇员执行 npc商店售卖。\n"
                    + "自动切换雇员，跳过受保护或无法售卖的物品。");
            }

            ContinueActionRow("丢弃所选物品");
        }

        if (hasSelection)
        {
            UiFormat.PushDangerButtonStyle();
        }
        else
        {
            UiFormat.PushMutedButtonStyle();
        }

        if (ImGui.Button("丢弃所选物品"u8))
        {
            this.OpenConfirmation(DisposalActionKind.Discard);
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var tooltip = this.scope == InventoryScope.Retainer
                ? "确认后将依次切换雇员，永久丢弃所选物品。"
                : this.scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag
                    ? $"自动打开陆行鸟鞍囊。确认后将永久丢弃{UiFormat.GetScopeTitle(this.scope)}中的所选物品。"
                    : "自动打开背包。确认后将永久丢弃背包中的所选物品。";
            ImGui.SetTooltip(tooltip);
        }

        ImGui.EndDisabled();

        var disposal = this.plugin.BatchDisposal;
        if (disposal.IsRunning && disposal.ActiveScope == this.scope)
        {
            ContinueActionRow("停止当前任务");
            if (ImGui.Button("停止当前任务"u8))
            {
                disposal.Stop();
            }

            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, disposal.CurrentStepDescription);
            ImGui.ProgressBar(
                disposal.Progress,
                new Vector2(-1f, UiTheme.Scaled(18f)),
                $"已处理 {disposal.ProcessedSlots}/{disposal.TotalPlannedSlots} 格（成功 {disposal.CompletedSlots} 格，跳过 {disposal.SkippedSlots} 格）");
        }
        else if (!string.IsNullOrEmpty(this.actionToastMessage))
        {
            if (Environment.TickCount64 - this.actionToastTick < 4000)
            {
                UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, this.actionToastMessage);
            }
            else
            {
                this.actionToastMessage = null;
            }
        }

        // 第 3 行：批量勾选（紧贴表头“勾选”列）
        if (ImGui.SmallButton("全选当前列表"u8))
        {
            this.model.SelectAllVisible(visibleRows);
            this.RequestSelected();
        }

        ContinueActionRow("勾选可精简物品");
        ImGui.BeginDisabled(!this.HasSuggestions);
        if (ImGui.SmallButton("勾选可精简物品"u8))
        {
            this.model.SelectLowDifficultyVisible(visibleRows);
            this.RequestSelected();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("勾选当前列表中所有可精简的物品，自动跳过受保护的物品。");
        }
        ImGui.EndDisabled();

        ContinueActionRow("反向选择");
        if (ImGui.SmallButton("反向选择"u8))
        {
            this.model.InvertVisibleSelection(visibleRows);
            this.RequestSelected();
        }

        ContinueActionRow("取消全部勾选");
        if (ImGui.SmallButton("取消全部勾选"u8))
        {
            this.model.ClearSelection();
        }

        var latestSelection = this.model.GetSelectionSummary();
        var summary = $"已勾选 {InventoryUiHelpers.FormatCount(latestSelection.Rows.Count)} 项，共 {InventoryUiHelpers.FormatCount(latestSelection.TotalQuantity)} 件";
        if (this.scope == InventoryScope.Retainer && latestSelection.Rows.Count > 0)
        {
            summary += $"，涉及 {latestSelection.RetainerCount} 名雇员";
            if (!this.model.TransferOnly)
            {
                summary += $"，npc商店售卖预计获得 {UiFormat.FormatGil(latestSelection.EstimatedNpcGil)}";
            }
        }

        var hidden = this.model.GetHiddenSelectionCount();
        if (hidden > 0)
        {
            ContinueActionRow("取消隐藏项勾选");
            if (ImGui.SmallButton("取消隐藏项勾选"u8))
            {
                this.model.UnselectHidden();
                return;
            }

            summary += $"。其中 {hidden} 项已隐藏，仍会参与批量操作。";
        }

        ContinueActionRow(summary, gap: 12f);
        UiFormat.DrawColoredTextWrapped(hidden > 0 ? UiFormat.ColorWarning : UiFormat.ColorAccent, summary);
    }
}
