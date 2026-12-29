using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class OrganizationView
{
    private void DrawRetainerSwapTab(string charKey, IReadOnlyList<RetainerScanInfo> retainers)
    {
        var swapService = this.plugin.RetainerSwap;
        var sessionStartedAt = this.plugin.Inventory.SessionStartedAtUtc;
        if (!swapService.IsRunning && (this.swapCharKey != charKey || this.swapSessionStartedAt != sessionStartedAt))
        {
            this.swapCharKey = charKey;
            this.swapSessionStartedAt = sessionStartedAt;
            this.selectedSwapKeyA = string.Empty;
            this.selectedSwapKeyB = string.Empty;
            this.cachedSwapPreview = null;
            this.lastSwapError = null;
        }

        if (!swapService.IsRunning)
        {
            if (this.selectedSwapKeyA.Length > 0 && !retainers.Any(r => r.RetainerKey == this.selectedSwapKeyA))
            {
                this.selectedSwapKeyA = string.Empty;
                this.cachedSwapPreview = null;
            }

            if (this.selectedSwapKeyB.Length > 0 && !retainers.Any(r => r.RetainerKey == this.selectedSwapKeyB))
            {
                this.selectedSwapKeyB = string.Empty;
                this.cachedSwapPreview = null;
            }
        }

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted,
            "选择两名雇员后可预览整仓对换。物品通过背包中转，发生冲突的珍稀物品留在原仓库。");
        this.autoBell.Draw(this.plugin, sameLine: true);
        ImGui.Spacing();

        ImGui.BeginDisabled(swapService.IsRunning);
        DrawSwapRetainerCombo("雇员 A：", "##swapRetainerA", "请选择雇员 A", retainers, ref this.selectedSwapKeyA);
        ImGui.SameLine();
        if (ImGui.Button("互换选择##swapFlip"u8))
        {
            (this.selectedSwapKeyA, this.selectedSwapKeyB) = (this.selectedSwapKeyB, this.selectedSwapKeyA);
        }

        DrawSwapRetainerCombo("雇员 B：", "##swapRetainerB", "请选择雇员 B", retainers, ref this.selectedSwapKeyB);
        ImGui.SameLine();
        var refresh = ImGui.Button("刷新预览##swapRefreshPreview"u8);

        ImGui.Spacing();
        ImGui.Checkbox("同时对换雇员备注##swapCommentsOpt"u8, ref this.swapCommentsOption);
        if (ImGui.GetContentRegionAvail().X >= UiTheme.Scaled(320f))
        {
            ImGui.SameLine(0f, UiTheme.Scaled(16f));
        }

        ImGui.Checkbox("同时对换分仓规则##swapRulesOpt"u8, ref this.swapRulesOption);
        if (ImGui.GetContentRegionAvail().X >= UiTheme.Scaled(160f))
        {
            ImGui.SameLine(0f, UiTheme.Scaled(16f));
        }

        ImGui.Checkbox("对换后自动排序##swapAutoSortOpt"u8, ref this.swapAutoSortOption);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("按游戏默认顺序整理两名雇员的仓库。");
        }

        ImGui.EndDisabled();
        ImGui.Spacing();

        var inputs = (KeyA: this.selectedSwapKeyA, KeyB: this.selectedSwapKeyB,
            SwapComments: this.swapCommentsOption, SnapshotRevision: this.plugin.Inventory.SnapshotRevision);
        var hasPair = inputs.KeyA.Length > 0 && inputs.KeyB.Length > 0 && inputs.KeyA != inputs.KeyB;
        var now = Environment.TickCount64;
        if (!swapService.IsRunning)
        {
            if (!hasPair)
            {
                this.cachedSwapPreview = null;
            }
            else if (refresh || this.cachedSwapPreview is null || inputs != this.cachedSwapInputs || now - this.lastSwapPreviewAt >= 1000)
            {
                this.cachedSwapPreview = swapService.BuildPreview(inputs.KeyA, inputs.KeyB, inputs.SwapComments);
                this.cachedSwapInputs = inputs;
                this.lastSwapPreviewAt = now;
            }
        }

        var preview = hasPair ? this.cachedSwapPreview : null;
        if (preview is not null)
        {
            this.DrawSwapPreview(preview);
        }

        var blockedReason = "请选择两名不同的雇员。";
        var canStart = preview is not null && swapService.CanStartFromPreview(preview, out blockedReason);
        ImGui.BeginDisabled(!canStart);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("开始整仓对换###swapStartBtn"u8))
        {
            this.swapConfirmPopupOpen = true;
            ImGui.OpenPopup(SwapConfirmPopupId);
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (!canStart && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(blockedReason);
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.BeginDisabled(!swapService.IsRunning);
        if (ImGui.Button("停止对换###swapStopBtn"u8))
        {
            swapService.Stop();
        }

        ImGui.EndDisabled();
        if (this.swapConfirmPopupOpen)
        {
            this.DrawSwapConfirmation(swapService, preview, canStart, blockedReason);
        }

        if (!string.IsNullOrEmpty(this.lastSwapError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastSwapError);
        }

        if (swapService.IsRunning)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, swapService.CurrentStepDescription);
            ImGui.ProgressBar(swapService.Progress, new Vector2(-1f, UiTheme.Scaled(18f)),
                $"已完成 {swapService.CompletedMoves} / {swapService.TotalPlannedMoves} 次移动，已打开雇员仓库 {swapService.CompletedVisits} 次");
        }
        else
        {
            var color = UiFormat.GetTaskStatusColor(swapService.Status);
            UiFormat.DrawColoredTextWrapped(color, swapService.LastSummaryMessage);
        }

        UiFormat.DrawSkippedDetailsPanel("跳过明细", swapService.SkippedDetails, "StockMateSwapSkipped", UiFormat.ColorWarning);

        if (swapService.RecentLogs.Count > 0 && ImGui.CollapsingHeader("最近对换记录###OrgSwapLogs"u8))
        {
            var height = MathF.Min(UiTheme.Scaled(140f), (swapService.RecentLogs.Count * UiTheme.Scaled(20f)) + UiTheme.Scaled(14f));
            if (ImGui.BeginChild("StockMateSwapLogs"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                for (var i = swapService.RecentLogs.Count - 1; i >= 0; i--)
                {
                    ImGui.TextWrapped(swapService.RecentLogs[i]);
                }
            }

            ImGui.EndChild();
        }
    }

    private static void DrawSwapRetainerCombo(
        string label, string id, string placeholder, IReadOnlyList<RetainerScanInfo> retainers, ref string selectedKey)
    {
        var key = selectedKey;
        var selected = retainers.FirstOrDefault(retainer => retainer.RetainerKey == key);
        ImGui.TextUnformatted(label);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Max(UiTheme.Scaled(120f), MathF.Min(UiTheme.Scaled(400f), ImGui.GetContentRegionAvail().X - UiTheme.Scaled(110f))));
        if (ImGui.BeginCombo(id, selected is null ? placeholder : FormatSwapRetainer(selected)))
        {
            foreach (var retainer in retainers)
            {
                ImGui.PushID(retainer.RetainerKey);
                var isSelected = selectedKey == retainer.RetainerKey;
                if (ImGui.Selectable(FormatSwapRetainer(retainer), isSelected))
                {
                    selectedKey = retainer.RetainerKey;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }

                ImGui.PopID();
            }

            ImGui.EndCombo();
        }
    }

    private static string FormatSwapRetainer(RetainerScanInfo retainer)
        => $"{retainer.Name} ({retainer.CachedItemCount}/{RetainerSwapPlanner.RetainerTotalSlots} 格)"
            + (string.IsNullOrWhiteSpace(retainer.Comment) ? string.Empty : $" · {retainer.Comment}");

    private static string FormatSwapComment(string comment) => string.IsNullOrWhiteSpace(comment) ? "（暂无备注）" : comment;

    private void DrawSwapPreview(RetainerSwapPlanPreview preview)
    {
        ImGui.Spacing();
        if (ImGui.BeginTable("StockMateSwapPreview"u8, 2, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn();
            DrawSwapPreviewColumn($"雇员 A：{preview.RetainerNameA}", preview.TotalSlotsA, preview.MovableSlotsA,
                preview.SkippedSlotsA, preview.FinalSlotsA, preview.CommentA, this.swapCommentsOption ? preview.CommentB : preview.CommentA);
            ImGui.TableNextColumn();
            DrawSwapPreviewColumn($"雇员 B：{preview.RetainerNameB}", preview.TotalSlotsB, preview.MovableSlotsB,
                preview.SkippedSlotsB, preview.FinalSlotsB, preview.CommentB, this.swapCommentsOption ? preview.CommentA : preview.CommentB);
            ImGui.EndTable();
        }

        ImGui.TextWrapped($"背包空位 {preview.PlayerBagEmptySlots} 格，可用于中转 {preview.UsableBagTransitSlots} 格"
            + $" | 预计移动 {preview.TotalPlannedMoves} 次，约需往返 {preview.EstimatedRoundTrips} 轮");

        if (preview.Conflicts.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning,
                $"有 {preview.Conflicts.Count} 处珍稀物品冲突，以下物品将留在原仓库：");
            var height = MathF.Min(UiTheme.Scaled(120f), (preview.Conflicts.Count * UiTheme.Scaled(20f)) + UiTheme.Scaled(14f));
            if (ImGui.BeginChild("StockMateSwapConflicts"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                foreach (var conflict in preview.Conflicts)
                {
                    ImGui.TextWrapped($"• {conflict.RetainerName} 第{conflict.Page}页第{conflict.Slot + 1}格「{conflict.ItemName}」：{conflict.Reason}");
                    UiFormat.TryCopyItemNameOnClick(conflict.ItemName);
                }
            }

            ImGui.EndChild();
        }

        if (!preview.CanExecute && !string.IsNullOrEmpty(preview.BlockedReason))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, preview.BlockedReason);
        }
    }

    private static void DrawSwapPreviewColumn(string title, int total, int movable, int skipped, int final, string comment, string after)
    {
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, title);
        ImGui.TextWrapped($"当前已用 {total} / {RetainerSwapPlanner.RetainerTotalSlots} 格，可移动 {movable} 格，跳过 {skipped} 格");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, $"对换后预计：{final} / {RetainerSwapPlanner.RetainerTotalSlots} 格");
        ImGui.TextWrapped($"当前备注：{FormatSwapComment(comment)}");
        ImGui.TextWrapped($"对换后备注：{FormatSwapComment(after)}");
    }

    private void DrawSwapConfirmation(RetainerSwapService service, RetainerSwapPlanPreview? preview, bool canStart, string blockedReason)
    {
        if (!ImGui.BeginPopupModal(SwapConfirmPopupId, ref this.swapConfirmPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        if (preview is null)
        {
            this.swapConfirmPopupOpen = false;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + UiTheme.Scaled(450f));
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, $"{preview.RetainerNameA} ↔ {preview.RetainerNameB}（预计移动 {preview.TotalPlannedMoves} 次）");
        ImGui.TextWrapped($"{preview.RetainerNameA} 备注：{FormatSwapComment(preview.CommentA)} → {FormatSwapComment(this.swapCommentsOption ? preview.CommentB : preview.CommentA)}");
        ImGui.TextWrapped($"{preview.RetainerNameB} 备注：{FormatSwapComment(preview.CommentB)} → {FormatSwapComment(this.swapCommentsOption ? preview.CommentA : preview.CommentB)}");
        ImGui.TextWrapped($"分仓规则：{(this.swapRulesOption ? "同步对换" : "保持原样")}");
        ImGui.TextWrapped($"自动排序：{(this.swapAutoSortOption ? "整理双方仓库" : "关闭")}");
        if (preview.SkippedSlotsA + preview.SkippedSlotsB > 0)
        {
            ImGui.TextWrapped($"将跳过 {preview.SkippedSlotsA + preview.SkippedSlotsB} 格珍稀物品，共 {preview.Conflicts.Count} 处冲突。");
        }

        if (!canStart)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, blockedReason);
        }

        ImGui.PopTextWrapPos();
        ImGui.Separator();
        ImGui.BeginDisabled(!canStart);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("确认开始对换"u8))
        {
            this.lastSwapError = service.TryStart(this.selectedSwapKeyA, this.selectedSwapKeyB,
                this.swapCommentsOption, this.swapRulesOption, out var message, this.swapAutoSortOption) ? null : message;
            this.swapConfirmPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("取消"u8))
        {
            this.swapConfirmPopupOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        ImGui.EndPopup();
    }
}
