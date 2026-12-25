using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Rules;

namespace StockMate.Windows;

/// <summary>
/// 卖店换金币与丢弃操作的四重防误操作二次确认弹窗。
/// 确认后直接交由 BatchDisposalService 按方案 B / 容器队列安全执行。
/// </summary>
internal sealed class DisposalConfirmModal
{
    private const string PopupId = "确认批量处置清单###StockMateDisposalConfirm";

    private static Vector2 ModalButtonSize => new(UiTheme.Scaled(168f), 0f);
    private static Vector2 TableSize => new(UiTheme.Scaled(820f), UiTheme.Scaled(260f));

    private readonly Plugin plugin;
    private bool requestOpen;
    private bool isOpen;
    private InventoryScope scope;
    private DisposalActionKind action;
    private IReadOnlyList<InventoryRowViewModel> rows = [];
    private Action? onStartedCallback;
    private string? startError;

    public DisposalConfirmModal(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Open(
        InventoryScope targetScope,
        DisposalActionKind actionKind,
        IReadOnlyList<InventoryRowViewModel> selectedRows,
        Action? onStarted = null)
    {
        if (selectedRows.Count == 0)
        {
            return;
        }

        this.scope = targetScope;
        this.action = actionKind;
        this.rows = selectedRows.ToArray();
        this.onStartedCallback = onStarted;
        this.startError = null;
        this.requestOpen = true;
        this.isOpen = true;
    }

    public void Draw()
    {
        if (this.requestOpen)
        {
            ImGui.OpenPopup(PopupId);
            this.requestOpen = false;
        }

        if (!ImGui.BeginPopupModal(PopupId, ref this.isOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        var isSell = this.action == DisposalActionKind.SellToNpcForGil;
        var batchAction = isSell ? BatchDisposalAction.SellToNpcForGil : BatchDisposalAction.Discard;
        var title = isSell
            ? "确认操作：委托雇员卖店换金币（NPC 回收价）"
            : $"确认操作：永久丢弃【{UiFormat.GetScopeTitle(this.scope)}】选中材料";

        UiFormat.DrawColoredText(isSell ? UiFormat.ColorWarning : UiFormat.ColorDanger, title);
        ImGui.Separator();

        var actionableRows = isSell
            ? this.rows.Where(static row => !row.IsProtected && row.CanSellToNpc).ToList()
            : this.rows.Where(static row => !row.IsProtected && !row.IsIndisposable).ToList();
        var protectedSkippedCount = this.rows.Count(static row => row.IsProtected);
        var skippedCount = this.rows.Count - actionableRows.Count;
        var totalActionableQuantity = actionableRows.Sum(static row => row.TotalQuantity);
        var totalActionableSlots = actionableRows.Sum(static row => row.Slots.Count);
        var estimatedGil = actionableRows.Sum(static row => row.EstimatedNpcGil);
        var retainerCount = this.scope == InventoryScope.Retainer
            ? actionableRows
                .Select(static row => row.RetainerKey)
                .Where(static key => !string.IsNullOrEmpty(key))
                .Distinct(StringComparer.Ordinal)
                .Count()
            : 0;

        if (isSell)
        {
            ImGui.TextWrapped(
                "重要说明：此功能会委托雇员把以下材料【直接卖给商店换取金币（NPC 回收价）】，不是上架市场板。");
            ImGui.TextWrapped(
                $"预计卖店：{actionableRows.Count} 项（{totalActionableSlots} 格，共 {totalActionableQuantity} 件，涉及 {retainerCount} 个雇员），按基础回收价预计获得约 {UiFormat.FormatGil(estimatedGil)}。");
            if (retainerCount > 1)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorAccent,
                    "跨雇员模式（方案 B）：将在传唤铃界面按雇员顺序自动依次打开对应雇员并完成卖店，全程可随时点击“停止”。");
            }

            if (skippedCount > 0)
            {
                var protectedNote = protectedSkippedCount > 0 ? $"（其中 {protectedSkippedCount} 项在个人永久保护名单中）" : string.Empty;
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"自动跳过提示：清单中有 {skippedCount} 项不可卖店或已受永久保护{protectedNote}，执行时会自动跳过并在完成后汇总。");
            }
        }
        else
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorDanger,
                "重要说明：丢弃操作不可逆，物品将永久消失且无法找回，请仔细核对下方清单。");
            var scopeDetail = this.scope == InventoryScope.Retainer
                ? $"涉及 {retainerCount} 个雇员（跨雇员时自动按顺序切换）"
                : $"位于 {UiFormat.GetScopeTitle(this.scope)}";
            ImGui.TextWrapped(
                $"预计丢弃：{actionableRows.Count} 项（{totalActionableSlots} 格，共 {totalActionableQuantity} 件，{scopeDetail}）。");
            if (this.scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorMuted,
                    "提示：对陆行鸟包/高级陆行鸟包执行丢弃时，请先在游戏内打开陆行鸟鞍囊窗口。");
            }

            if (skippedCount > 0)
            {
                var protectedNote = protectedSkippedCount > 0 ? $"（其中 {protectedSkippedCount} 项在个人永久保护名单中）" : string.Empty;
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"自动跳过提示：清单中有 {skippedCount} 项不可丢弃或已受永久保护{protectedNote}，执行时会自动跳过。");
            }
        }

        // 防误操作保护 #2：对“建议保留（高难度）”与“待人工确认”条目标红警告。
        var highCount = actionableRows.Count(static row => row.Verdict.Verdict == RuleVerdict.HighDifficulty);
        var pendingCount = actionableRows.Count(static row => row.Verdict.Verdict == RuleVerdict.PendingReview);
        if (highCount > 0 || pendingCount > 0)
        {
            ImGui.Spacing();
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorDanger,
                $"高危提醒：待处理项中包含 {highCount} 项【建议保留】与 {pendingCount} 项【待人工确认】材料，请确认这些材料确实要{(isSell ? "卖店换金币" : "永久丢弃")}！");
        }

        ImGui.Spacing();
        this.DrawPreviewTable(isSell);
        ImGui.Spacing();
        ImGui.Separator();

        string blockedReason;
        bool canStart;
        if (actionableRows.Count == 0)
        {
            canStart = false;
            blockedReason = isSell
                ? "当前清单中没有可卖给商店的物品（NPC 回收价均为 0）。"
                : "当前清单中没有可丢弃的物品。";
        }
        else
        {
            canStart = this.plugin.BatchDisposal.CanStart(batchAction, this.scope, out blockedReason);
        }

        if (!string.IsNullOrEmpty(blockedReason))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"前置条件未满足：{blockedReason}");
        }

        if (!string.IsNullOrEmpty(this.startError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.startError);
        }

        ImGui.BeginDisabled(!canStart);
        if (isSell)
        {
            UiFormat.PushAmberButtonStyle();
        }
        else
        {
            UiFormat.PushDangerButtonStyle();
        }

        var confirmLabel = isSell
            ? "长按确认npc商店售卖（开始执行）##confirmDisposal"
            : "长按确认永久丢弃（开始执行）##confirmDisposal";
        var holdDuration = isSell ? 0.85f : 1.0f;
        var holdHint = isSell
            ? "按住鼠标左键约 0.85 秒蓄力确认（雇员返回后无法回购），松手即取消。"
            : "按住鼠标左键约 1 秒蓄力确认（永久丢弃不可恢复），松手即取消。";
        if (UiControls.HoldButton(confirmLabel, new Vector2(UiTheme.Scaled(256f), 0f), holdDuration, holdTooltip: holdHint))
        {
            var slotRequests = BuildSlotRequests(this.rows);
            if (this.plugin.BatchDisposal.TryStart(batchAction, this.scope, slotRequests, out var message))
            {
                this.onStartedCallback?.Invoke();
                this.isOpen = false;
                ImGui.CloseCurrentPopup();
            }
            else
            {
                this.startError = message;
            }
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("取消 / 返回"u8, ModalButtonSize))
        {
            this.isOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        UiFormat.DrawCopyToastOverlay();
        ImGui.EndPopup();
    }

    private static List<BatchDisposalSlotRequest> BuildSlotRequests(IReadOnlyList<InventoryRowViewModel> rows)
    {
        var requests = new List<BatchDisposalSlotRequest>();
        foreach (var row in rows)
        {
            foreach (var slot in row.Slots)
            {
                requests.Add(new BatchDisposalSlotRequest(
                    slot.Scope,
                    slot.RetainerKey,
                    slot.RetainerName ?? row.RetainerName,
                    slot.Page,
                    slot.Slot,
                    slot.ItemId,
                    row.DisplayName,
                    slot.IsHq,
                    slot.Quantity,
                    row.NpcSellPrice,
                    row.IsIndisposable));
            }
        }

        return requests;
    }

    private void DrawPreviewTable(bool isSell)
    {
        if (!ImGui.BeginTable(
                "StockMateDisposalPreviewTableV2"u8,
                6,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                TableSize))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(200f));
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54f));
        ImGui.TableSetupColumn("数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(62f));
        ImGui.TableSetupColumn("所在位置"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(180f));
        ImGui.TableSetupColumn("判定结论"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(148f));
        ImGui.TableSetupColumn("处理状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(152f));
        ImGui.TableHeadersRow();

        foreach (var row in this.rows)
        {
            var willSkip = row.IsProtected || (isSell ? !row.CanSellToNpc : row.IsIndisposable);
            var isRisky = !willSkip && row.Verdict.Verdict != RuleVerdict.LowDifficulty;

            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, row.IsHq, 18f);
            UiFormat.TryCopyItemNameOnClick(row.DisplayName);
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            if (isRisky)
            {
                UiFormat.DrawColoredText(UiFormat.ColorDanger, row.DisplayName);
            }
            else if (willSkip)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, row.DisplayName);
            }
            else
            {
                ImGui.TextUnformatted(row.DisplayName);
            }
            UiFormat.TryCopyItemNameOnClick(row.DisplayName);

            ImGui.TableNextColumn();
            UiFormat.DrawColoredText(row.IsHq ? UiFormat.ColorHq : UiFormat.ColorMuted, row.QualityLabel);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.TotalQuantity.ToString(CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.FormatLocation());

            ImGui.TableNextColumn();
            UiFormat.DrawColoredText(UiFormat.GetVerdictColor(row.Verdict.Verdict), UiFormat.GetVerdictDisplayText(row.Verdict));

            ImGui.TableNextColumn();
            if (row.IsProtected)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, "永久保护（跳过）");
            }
            else if (willSkip)
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, isSell ? "不可卖店（跳过）" : "不可丢弃（跳过）");
            }
            else if (isSell)
            {
                ImGui.TextUnformatted($"卖店约 {UiFormat.FormatGil(row.EstimatedNpcGil)}");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorDanger, "将永久丢弃");
            }
        }

        ImGui.EndTable();
    }
}
