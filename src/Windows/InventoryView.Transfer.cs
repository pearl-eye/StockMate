using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Ui;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private const string TransferPopup = "转存选中物品###InventoryTransfer";
    private TransferDialog? transferDialog;

    private sealed class TransferDialog(string character, DateTime session)
    {
        internal string Character { get; } = character;
        internal DateTime Session { get; } = session;
        internal long Revision { get; set; }
        internal IReadOnlyList<OrganizationStorageTarget> Targets { get; set; } = [];
        internal IReadOnlyList<InventoryTransferSelection> Rows { get; set; } = [];
        internal string? OnlySource { get; set; }
        internal InventoryTransferConfirmation? Confirmation { get; set; }
        internal string Notice { get; set; } = string.Empty;
        internal string StartBlock { get; set; } = string.Empty;
        internal long NextStartCheckTick { get; set; }
    }

    private static void ContinueActionRow(string label, float gap = 8f, float extraWidth = 0f)
    {
        var width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 + extraWidth;
        var edge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var first = false;
        BeginFlowGroup(ref first, width, edge, UiTheme.Scaled(gap));
    }

    private void DrawTransferButton(bool hasSelection, bool busy)
    {
        var inventory = this.plugin.Inventory;
        ContinueActionRow("转存选中物品");
        var enabled = hasSelection && !busy && inventory.IsCurrentCharacterReady;
        ImGui.BeginDisabled(!enabled);
        if (enabled)
        {
            UiFormat.PushGoldButtonStyle();
        }
        else
        {
            UiFormat.PushMutedButtonStyle();
        }

        if (ImGui.Button("转存选中物品"u8) && inventory.CurrentSnapshot is { } snapshot)
        {
            this.transferDialog = new(snapshot.CharacterKey, inventory.SessionStartedAtUtc);
            this.ReadTransferSources(this.transferDialog);
            ImGui.OpenPopup(TransferPopup);
        }

        UiFormat.PopButtonStyle();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(busy ? "请等待当前自动任务结束。"
                : "选定一个仓库，核对物品和数量后转存。受保护物品可开启“仅转存”后勾选。");
        }

        ImGui.EndDisabled();
    }

    private void ReadTransferSources(TransferDialog dialog)
    {
        var inventory = this.plugin.Inventory;
        dialog.Revision = this.model.TransferRevision;
        dialog.Targets = inventory.GetOrganizationStorageTargets().OrderByDescending(t => t.IsSaddleBag)
            .ThenBy(t => t.SortOrder).ToArray();
        var rows = this.model.GetSelectionSummary().Rows;
        var selected = new List<InventoryTransferSelection>(rows.Count);
        foreach (var row in rows)
        {
            var meta = inventory.GetItemMetadata(row.ItemId);
            var fact = new OrganizationItemFact(row.ItemId, row.DisplayName, row.IconId, meta.StackSize,
                row.UiCategoryId, row.IsMaterialInScope, row.Usage, [], row.Verdict.Verdict,
                row.IsProtected, string.Empty, IsAlwaysCollectable: meta.IsAlwaysCollectable,
                IsUnique: meta.IsUnique, IsQuestOrUnmovable: string.IsNullOrWhiteSpace(meta.Name),
                CanBeCollectable: meta.CanBeCollectable);
            selected.Add(new(row.Scope, row.RetainerKey,
                row.Scope == InventoryScope.Retainer ? row.RetainerName : UiFormat.GetScopeTitle(row.Scope),
                fact, row.IsHq, row.IsProtected, row.TotalQuantity, row.GetTransferSlots()));
        }

        dialog.Rows = selected;
        dialog.OnlySource = selected.Count > 0 && selected.TrueForAll(r => r.SourceKey == selected[0].SourceKey)
            ? selected[0].SourceKey : null;
    }

    private InventoryTransferPlan BuildTransferPlan(TransferDialog dialog, OrganizationStorageTarget target)
    {
        var inventory = this.plugin.Inventory;
        return InventoryTransferPlanner.Build(inventory.CurrentSnapshot!, inventory.SessionStartedAtUtc,
            inventory.GetOrganizationPlanningContext(), dialog.Targets, target, dialog.Rows);
    }

    private void PreparePreview(TransferDialog dialog, InventoryTransferPlan plan)
    {
        dialog.Confirmation = new(plan);
        dialog.Notice = string.Empty;
        dialog.StartBlock = plan.Moves.Count == 0 ? "没有可以转存的物品。"
            : this.plugin.RetainerOrganization.CanStart(plan.Moves, out var reason) ? string.Empty : reason;
        dialog.NextStartCheckTick = Environment.TickCount64 + 250;
    }

    private void RefreshTransfer(TransferDialog dialog, bool confirm)
    {
        var previous = dialog.Confirmation;
        if (!InventoryPageModelBinder.EnsureSynced(this.model, this.plugin)
            || this.plugin.Inventory.CurrentSnapshot?.CharacterKey != dialog.Character
            || this.plugin.Inventory.SessionStartedAtUtc != dialog.Session)
        {
            this.transferDialog = null;
            ImGui.CloseCurrentPopup();
            return;
        }
        this.ReadTransferSources(dialog);
        dialog.Notice = string.Empty;
        if (previous == null)
        {
            return;
        }

        var target = dialog.Targets.FirstOrDefault(t => t.StorageKey == previous.Preview.Target.StorageKey);
        if (target?.CanExecute != true || dialog.OnlySource == target.StorageKey || dialog.Rows.Count == 0)
        {
            dialog.Confirmation = null;
            dialog.Notice = "库存或仓库状态已变化，请重新选择。";
            return;
        }

        var current = this.BuildTransferPlan(dialog, target);
        if (!previous.Preview.Matches(current))
        {
            dialog.Confirmation = null;
            dialog.Notice = "库存或勾选已变化，请重新选择目标并核对预览。";
            return;
        }

        if (!confirm)
        {
            this.PreparePreview(dialog, current);
            return;
        }

        if (!previous.TryConfirm(current, this.plugin.IsAnyAutomationRunning, out var message)
            || !this.plugin.RetainerOrganization.TryStart(current, out message))
        {
            this.PreparePreview(dialog, current);
            dialog.Notice = message;
            return;
        }

        this.transferDialog = null;
        ImGui.CloseCurrentPopup();
    }

    private void DrawTransferDialog()
    {
        if (this.transferDialog is not { } dialog)
        {
            return;
        }

        var open = true;
        var size = Vector2.Min(new(UiTheme.Scaled(740f), UiTheme.Scaled(500f)), ImGui.GetIO().DisplaySize * 0.94f);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        if (!ImGui.BeginPopupModal(TransferPopup, ref open, ImGuiWindowFlags.NoResize))
        {
            this.transferDialog = null;
            return;
        }

        var inventory = this.plugin.Inventory;
        if (!open || !inventory.IsCurrentCharacterReady || inventory.CurrentSnapshot?.CharacterKey != dialog.Character
            || inventory.SessionStartedAtUtc != dialog.Session)
        {
            this.transferDialog = null;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        if (dialog.Revision != this.model.TransferRevision)
        {
            this.RefreshTransfer(dialog, false);
        }

        var summary = this.model.GetSelectionSummary();
        var hidden = this.model.GetHiddenSelectionCount();
        UiFormat.DrawColoredTextWrapped(hidden > 0 ? UiFormat.ColorWarning : UiFormat.ColorAccent,
            $"已勾选 {summary.Rows.Count} 项，共 {summary.TotalQuantity} 件"
            + (hidden > 0 ? $"，包含当前隐藏的 {hidden} 项。" : string.Empty));
        if (dialog.Notice.Length > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, dialog.Notice);
        }

        ImGui.Separator();
        if (dialog.Confirmation is { } confirmation)
        {
            this.DrawTransferPreview(dialog, confirmation.Preview);
        }
        else
        {
            this.DrawTransferTargets(dialog);
        }

        if (this.transferDialog != null)
        {
            ContinueActionRow("取消");
            if (ImGui.Button("取消##transfer"u8))
            {
                this.transferDialog = null;
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.EndPopup();
    }

    private void DrawTransferTargets(TransferDialog dialog)
    {
        ImGui.TextUnformatted("选择目标仓库");
        if (ImGui.BeginChild("TransferTargets"u8, new(0f, -ImGui.GetFrameHeightWithSpacing()), true, ImGuiWindowFlags.None))
        {
            if (dialog.Rows.Count == 0)
            {
                ImGui.TextWrapped("勾选的物品已变化。请关闭窗口，重新勾选物品。");
            }
            else
            {
                foreach (var target in dialog.Targets)
                {
                    var reason = target.StorageKey == dialog.OnlySource ? "物品已在此仓库" : target.UnavailableReason;
                    var available = reason.Length == 0;
                    ImGui.PushID(target.StorageKey);
                    ImGui.BeginDisabled(!available);
                    var clicked = ImGui.RadioButton("##target"u8, false);
                    ImGui.SameLine();
                    ImGui.BeginGroup();
                    ImGui.AlignTextToFramePadding();
                    DrawWrappedName(TargetTitle(target));
                    var capacity = target.LastScannedAtUtc == null ? $"尚未扫描，共 {target.MaxSlots} 格"
                        : $"{(target.CanExecute ? "已用" : "上次记录")} {target.CachedItemCount} / {target.MaxSlots} 格"
                            + (target.CanExecute ? $"，剩余 {target.MaxSlots - target.CachedItemCount} 格" : string.Empty);
                    UiFormat.DrawColoredTextWrapped(available ? UiFormat.ColorMuted : UiFormat.ColorWarning,
                        available ? capacity : $"{capacity}　{reason}");
                    ImGui.EndGroup();
                    clicked |= ImGui.IsItemClicked(ImGuiMouseButton.Left);
                    ImGui.EndDisabled();
                    ImGui.PopID();
                    if (available && clicked)
                    {
                        this.PreparePreview(dialog, this.BuildTransferPlan(dialog, target));
                    }

                    ImGui.Separator();
                }
            }
        }

        ImGui.EndChild();
        if (ImGui.Button("刷新仓库列表"u8))
        {
            this.RefreshTransfer(dialog, false);
        }
    }

    private static string TargetTitle(OrganizationStorageTarget target) =>
        string.IsNullOrWhiteSpace(target.Comment) ? target.Name : $"{target.Name}（{target.Comment}）";

    private static void DrawWrappedName(string text)
    {
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }
}
