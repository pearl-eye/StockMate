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
/// 核对 npc商店售卖和丢弃清单。
/// </summary>
internal sealed partial class DisposalConfirmModal
{
    private static Vector2 ModalButtonSize => new(UiTheme.Scaled(168f), 0f);
    private static Vector2 TableSize => new(UiTheme.Scaled(820f), UiTheme.Scaled(260f));

    private readonly record struct ConfirmationRiskItem(
        string SelectionKey,
        int TotalQuantity,
        bool IsProtected,
        bool IsIndisposable,
        RuleVerdict Verdict,
        bool IsDisposalHighValueWarning,
        long? MarketTotalValue,
        long? MarketOverNpcDiff,
        InventorySlotRef[] Slots);

    private readonly Plugin plugin;
    private InventoryScope scope;
    private DisposalActionKind action;
    private IReadOnlyList<InventoryRowViewModel> rows = [];
    private ConfirmationRiskItem[] lastRiskSnapshot = [];
    private Action? onStartedCallback;
    private Func<IReadOnlyList<InventoryRowViewModel>>? getRows;
    private Func<int>? unselectHighValue;
    private Func<bool>? isStillValid;
    private string openedCharKey = string.Empty;
    private DateTime openedSessionStartedAt;
    private int riskRevision;
    private string? startError;

    public DisposalConfirmModal(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private BatchDisposalService Disposal => this.plugin.BatchDisposal;

    private void ClearRows()
    {
        this.rows = [];
        this.lastRiskSnapshot = [];
        this.onStartedCallback = null;
        this.getRows = null;
        this.unselectHighValue = null;
        this.isStillValid = null;
        this.openedCharKey = string.Empty;
        this.openedSessionStartedAt = default;
        this.startError = null;
    }

    public void Open(
        InventoryScope targetScope,
        DisposalActionKind actionKind,
        IReadOnlyList<InventoryRowViewModel> selectedRows,
        Action? onStarted = null,
        Func<IReadOnlyList<InventoryRowViewModel>>? getRows = null,
        Func<int>? unselectHighValue = null,
        Func<bool>? isStillValid = null)
    {
        if (!this.plugin.Knowledge.IsReady
            || !this.plugin.Inventory.IsCurrentCharacterReady
            || selectedRows.Count == 0
            || selectedRows.Any(static row => !row.IsKnowledgeReady))
        {
            return;
        }

        this.Close();
        this.getRows = getRows;
        this.unselectHighValue = unselectHighValue;
        this.isStillValid = isStillValid;
        this.openedCharKey = this.plugin.Inventory.ActiveCharacterKey ?? string.Empty;
        this.openedSessionStartedAt = this.plugin.Inventory.SessionStartedAtUtc;
        this.riskRevision++;
        this.scope = targetScope;
        this.action = actionKind;
        this.rows = selectedRows.ToArray();
        this.lastRiskSnapshot = BuildRiskSnapshot(this.rows);
        this.onStartedCallback = onStarted;
        this.startError = null;
        this.requestOpen = true;
        this.isOpen = true;
    }

    public void Draw()
    {
        if (!this.BeginPopup()) return;

        var inventory = this.plugin.Inventory;
        if (!this.isOpen
            || !inventory.IsCurrentCharacterReady
            || !string.Equals(inventory.ActiveCharacterKey, this.openedCharKey, StringComparison.Ordinal)
            || inventory.SessionStartedAtUtc != this.openedSessionStartedAt
            || (this.isStillValid is not null && !this.isStillValid()))
        {
            this.Close();
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        if (this.getRows != null)
        {
            var current = this.getRows();
            if (!MatchesRiskSnapshot(this.lastRiskSnapshot, current))
            {
                this.riskRevision++;
                this.approval?.Cancel();
                this.lastRiskSnapshot = BuildRiskSnapshot(current);
            }

            this.rows = current;
        }

        var isSell = this.action == DisposalActionKind.SellToNpcForGil;
        var batchAction = isSell ? BatchDisposalAction.SellToNpcForGil : BatchDisposalAction.Discard;
        var title = isSell
            ? "确认 npc商店售卖"
            : $"确认永久丢弃{UiFormat.GetScopeTitle(this.scope)}中的所选物品";

        UiFormat.DrawColoredText(isSell ? UiFormat.ColorWarning : UiFormat.ColorDanger, title);
        ImGui.Separator();

        var actionableRows = this.rows.Where(row => row.CanDispose(isSell)).ToList();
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
                "筛选不会取消勾选。请核对完整清单，雇员返回后无法回购。");
            ImGui.TextWrapped(
                $"将售卖 {retainerCount} 名雇员的 {actionableRows.Count} 项物品（{totalActionableQuantity} 件，{totalActionableSlots} 格），预计获得 {UiFormat.FormatGil(estimatedGil)}。");
            if (retainerCount > 1)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorAccent,
                    "售卖时自动切换雇员，可随时停止。");
            }

            if (skippedCount > 0)
            {
                var protectedNote = protectedSkippedCount > 0 ? $"（其中 {protectedSkippedCount} 项受保护）" : string.Empty;
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"将跳过 {skippedCount} 项无法售卖或受保护的物品{protectedNote}。");
            }
        }
        else
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorDanger,
                "丢弃后无法恢复。请核对清单，包括被筛选隐藏的已选物品。");
            var scopeDetail = this.scope == InventoryScope.Retainer
                ? $"涉及 {retainerCount} 名雇员，将自动切换雇员"
                : $"存放在{UiFormat.GetScopeTitle(this.scope)}";
            ImGui.TextWrapped(
                $"将丢弃 {actionableRows.Count} 项物品（{totalActionableQuantity} 件，{totalActionableSlots} 格，{scopeDetail}）。");
            if (this.scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorMuted,
                    "插件会自动打开陆行鸟鞍囊，窗口就绪后可长按确认。");
            }

            if (skippedCount > 0)
            {
                var protectedNote = protectedSkippedCount > 0 ? $"（其中 {protectedSkippedCount} 项受保护）" : string.Empty;
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"将跳过 {skippedCount} 项无法丢弃或受保护的物品{protectedNote}。");
            }
        }

        var priorityCount = actionableRows.Count(x => x.Verdict.Verdict == RuleVerdict.PriorityKeep);
        if (priorityCount > 0)
        {
            UiFormat.DrawStatusPill($"优先保留 {priorityCount} 项，请仔细核对", UiFormat.ColorDanger);
        }

        var highCount = actionableRows.Count(static row => row.Verdict.Verdict == RuleVerdict.HighDifficulty);
        var pendingCount = actionableRows.Count(static row => row.Verdict.Verdict == RuleVerdict.PendingReview);
        if (highCount > 0 || pendingCount > 0)
        {
            ImGui.Spacing();
            var riskSummary = highCount == 0
                ? $"「待确认」{pendingCount} 项"
                : pendingCount == 0
                    ? $"「建议保留」{highCount} 项"
                    : $"「建议保留」{highCount} 项、「待确认」{pendingCount} 项";
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, $"请核对即将{(isSell ? "售卖" : "永久丢弃")}的物品：{riskSummary}。");
        }

        ImGui.Spacing();
        if (this.plugin.Configuration.Market.Enabled && this.DrawMarketWarning(ref actionableRows, isSell))
        {
            ImGui.EndPopup();
            return;
        }

        ImGui.TextWrapped("当前版本尚不支持需要游戏确认的全自动处置。无法核实弹窗归属时将停止任务。");
        this.DrawPreviewTable(isSell);
        ImGui.Spacing();
        ImGui.Separator();

        string blockedReason;
        bool canStart;
        if (!this.plugin.Knowledge.IsReady)
        {
            canStart = false;
            blockedReason = "整理建议暂不可用。";
        }
        else if (actionableRows.Count == 0)
        {
            canStart = false;
            blockedReason = isSell
                ? "清单中没有可售卖的物品。"
                : "清单中没有可丢弃的物品。";
        }
        else
        {
            canStart = this.plugin.BatchDisposal.PrepareSource(batchAction, this.scope, this.plugin.BellInteract, out blockedReason);
        }

        if (!canStart)
        {
            if (!this.plugin.Knowledge.IsReady || actionableRows.Count == 0) this.plugin.BatchDisposal.EndPreparation();
            this.approval?.Cancel();
            this.approval = null;
        }
        else
        {
            var selected = BuildSlotRequests(actionableRows);
            if (this.approval is not { IsOpen: true } current || !current.Slots.SequenceEqual(selected))
            {
                this.riskRevision++;
                this.approval = this.plugin.BatchDisposal.Preview(batchAction, this.scope, selected);
            }
            if (!this.approval.IsOpen)
            {
                canStart = false;
                blockedReason = "保护条件或清单已变化，请重新核对。";
            }
        }
        if (!string.IsNullOrEmpty(blockedReason))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"暂时无法开始：{blockedReason}");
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
            ? "长按确认 npc商店售卖##confirmDisposal"
            : "长按确认永久丢弃##confirmDisposal";
        var holdDuration = isSell ? 0.85f : 1.0f;
        var holdHint = isSell
            ? "按住鼠标左键约 0.85 秒确认售卖，提前松开可取消。"
            : "按住鼠标左键约 1 秒确认永久丢弃，提前松开可取消。";
        ImGui.PushID(this.riskRevision);
        if (UiControls.HoldButton(confirmLabel, new Vector2(UiTheme.Scaled(256f), 0f), holdDuration, holdTooltip: holdHint) && canStart)
        {
            var latest = this.getRows?.Invoke() ?? this.rows;
            if (this.approval is not { IsOpen: true } ticket || !MatchesRiskSnapshot(this.lastRiskSnapshot, latest)
                || !ticket.Slots.SequenceEqual(BuildSlotRequests(latest.Where(row => row.CanDispose(isSell)).ToArray())))
            {
                this.approval?.Cancel();
                this.startError = "处置清单已变化，请重新核对并长按确认。";
            }
            else if (this.plugin.BatchDisposal.TryStartConfirmed(ticket, out var message))
            {
                var callback = this.onStartedCallback;
                this.Close();
                callback?.Invoke();
                ImGui.CloseCurrentPopup();
            }
            else
            {
                this.startError = message;
            }
        }

        ImGui.PopID();
        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("取消"u8, ModalButtonSize))
        {
            this.Close();
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        UiFormat.DrawCopyToastOverlay();
        ImGui.EndPopup();
    }

    // 仅在所选物品或处置风险改变时重新要求长按确认（按值快照比较，兼容市价就地增量刷新）。
    private static ConfirmationRiskItem[] BuildRiskSnapshot(IReadOnlyList<InventoryRowViewModel> items)
    {
        var snapshot = new ConfirmationRiskItem[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var row = items[i];
            snapshot[i] = new ConfirmationRiskItem(
                row.SelectionKey,
                row.TotalQuantity,
                row.IsProtected,
                row.IsIndisposable,
                row.Verdict.Verdict,
                row.IsDisposalHighValueWarning,
                row.MarketTotalValue,
                row.MarketOverNpcDiff,
                row.Slots.ToArray());
        }

        return snapshot;
    }

    private static bool MatchesRiskSnapshot(ConfirmationRiskItem[] previous, IReadOnlyList<InventoryRowViewModel> current)
    {
        if (previous.Length != current.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = previous[i];
            var b = current[i];
            if (a.SelectionKey != b.SelectionKey
                || a.TotalQuantity != b.TotalQuantity
                || a.IsProtected != b.IsProtected
                || a.IsIndisposable != b.IsIndisposable
                || a.Verdict != b.Verdict.Verdict
                || a.IsDisposalHighValueWarning != b.IsDisposalHighValueWarning
                || a.MarketTotalValue != b.MarketTotalValue
                || a.MarketOverNpcDiff != b.MarketOverNpcDiff
                || !a.Slots.SequenceEqual(b.Slots))
            {
                return false;
            }
        }

        return true;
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
                    row.IsIndisposable,
                    slot.IsCollectable));
            }
        }

        return requests;
    }

    private bool DrawMarketWarning(ref List<InventoryRowViewModel> items, bool isSell)
    {
        var warnings = items.Where(x => x.IsDisposalHighValueWarning).ToList();
        if (items.Any(x => x.IsMarketable && x.MarketUnitPrice == null))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "部分物品暂无市场报价，请自行核对价值。");
        }

        if (items.Any(x => x.Market?.IsPriceStale == true))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "部分物品的市价已过期，请核对最新报价。");
        }

        if (warnings.Count == 0)
        {
            return false;
        }

        UiFormat.DrawStatusPill($"高市价物品 {warnings.Count} 项", UiFormat.ColorDanger);
        ImGui.SameLine();
        if (this.unselectHighValue != null && ImGui.Button("一键取消勾选高市价物品"))
        {
            var count = this.unselectHighValue();
            this.rows = this.getRows?.Invoke() ?? [];
            this.lastRiskSnapshot = BuildRiskSnapshot(this.rows);
            this.riskRevision++;
            items = this.rows.Where(row => row.CanDispose(isSell)).ToList();
            if (items.Count == 0)
            {
                this.plugin.PrintNotice($"已取消勾选 {count} 项高市价物品，清单中已无可处理的物品。");
                this.Close();
                ImGui.CloseCurrentPopup();
                return true;
            }

            return false;
        }

        if (ImGui.BeginTable("##marketWarnings", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY,
            new Vector2(TableSize.X, UiTheme.Scaled(116f))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch, 1.7f);
            ImGui.TableSetupColumn("数量", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(60f));
            ImGui.TableSetupColumn("npc商店售卖收入");
            ImGui.TableSetupColumn("市场估算总值");
            ImGui.TableSetupColumn("预计差额");
            ImGui.TableHeadersRow();
            foreach (var row in warnings)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{row.DisplayName} {row.QualityLabel}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{row.TotalQuantity:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(UiFormat.FormatGil(row.EstimatedNpcGil));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Market?.SellReferenceTotal is long total ? UiFormat.FormatGil(total) : "—");
                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(UiFormat.ColorDanger, row.MarketOverNpcDiff is long diff ? UiFormat.FormatGil(diff) : "—");
            }

            ImGui.EndTable();
        }

        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "差额按本服最低价估算，本服暂无报价时采用国服最低价。");
        return false;
    }

    private void DrawPreviewTable(bool isSell)
    {
        if (!ImGui.BeginTable(
                "StockMateDisposalPreviewTableV2"u8,
                this.plugin.Configuration.Market.Enabled ? 7 : 6,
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
        ImGui.TableSetupColumn("整理建议"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(194f));
        if (this.plugin.Configuration.Market.Enabled)
        {
            ImGui.TableSetupColumn("市场估算总值", ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(128f));
        }

        ImGui.TableSetupColumn("处理状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(152f));
        ImGui.TableHeadersRow();

        foreach (var row in this.rows)
        {
            var willSkip = !row.CanDispose(isSell);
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
            UiFormat.DrawColoredText(UiFormat.GetVerdictColor(row.Verdict.Verdict), row.FormatCompactVerdictLabel());
            if (this.plugin.Configuration.Market.Enabled)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.MarketTotalValue is long value ? UiFormat.FormatGil(value) : "—");
            }

            ImGui.TableNextColumn();
            if (row.IsProtected)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, "已保护，跳过");
            }
            else if (row.HasUnconfirmedCollectable)
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, "收藏状态不明，请刷新");
            }
            else if (willSkip)
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, isSell ? "无法售卖，跳过" : "无法丢弃，跳过");
            }
            else if (isSell)
            {
                ImGui.TextUnformatted($"预计获得 {UiFormat.FormatGil(row.EstimatedNpcGil)}");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorDanger, "将永久丢弃");
            }
        }

        ImGui.EndTable();
    }
}
