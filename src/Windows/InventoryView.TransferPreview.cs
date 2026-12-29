using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private WeakReference<OrganizationRun>? collapsedTransfer;
    private bool followingTransfer;

    private void DrawTransferPreview(TransferDialog dialog, InventoryTransferPlan plan)
    {
        var nowTick = Environment.TickCount64;
        if (nowTick >= dialog.NextStartCheckTick)
        {
            dialog.NextStartCheckTick = nowTick + 250;
            dialog.StartBlock = plan.Moves.Count == 0
                ? "没有可以转存的物品。"
                : this.plugin.RetainerOrganization.CanStart(plan.Moves, out var startReason) ? string.Empty : startReason;
        }

        var target = plan.Target;
        var capacity = plan.Contents.Count + plan.AddedSlots;
        DrawWrappedName($"转存到 {TargetTitle(target)}");
        ImGui.TextWrapped($"可转存 {plan.Moves.Count} 项，共 {plan.Quantity} 件，合入已有堆叠 {plan.MergedQuantity} 件，新增 {plan.AddedSlots} 格。");
        ImGui.TextWrapped($"当前占用 {plan.Contents.Count} 格，预计占用 {capacity} / {target.MaxSlots} 格，剩余 {target.MaxSlots - capacity} 格。");
        if (plan.SkippedQuantity > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"跳过 {plan.SkippedQuantity} 件。只转存能整组放下的物品。");
        }

        if (dialog.StartBlock.Length > 0 && dialog.StartBlock != dialog.Notice)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, dialog.StartBlock);
        }

        var height = MathF.Max(ImGui.GetFrameHeightWithSpacing() * 3, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing());
        DrawTransferTable(plan, height);

        var busy = this.plugin.IsAnyAutomationRunning;
        ImGui.BeginDisabled(busy || dialog.StartBlock.Length != 0 || plan.Moves.Count == 0);
        UiFormat.PushGoldButtonStyle();
        var confirm = ImGui.Button($"确认转存 {plan.Moves.Count} 项###confirmTransfer");
        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        if (confirm)
        {
            this.RefreshTransfer(dialog, true);
            return;
        }

        ContinueActionRow("刷新预览");
        if (ImGui.Button("刷新预览"u8))
        {
            this.RefreshTransfer(dialog, false);
        }

        ContinueActionRow("更换仓库");
        if (ImGui.Button("更换仓库"u8))
        {
            dialog.Confirmation = null;
            this.RefreshTransfer(dialog, false);
        }
    }

    private static void DrawTransferTable(InventoryTransferPlan plan, float height)
    {
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter
            | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.ScrollX | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable;
        var innerWidth = MathF.Max(UiTheme.Scaled(650f), ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ScrollbarSize);
        if (!ImGui.BeginTable("InventoryTransferPreview"u8, 6, flags, new(0f, height), innerWidth))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("来源"u8, ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn("物品与品质"u8, ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("转存 / 已选"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(108f));
        ImGui.TableSetupColumn("合入已有"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(74f));
        ImGui.TableSetupColumn("新增格数"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(74f));
        ImGui.TableSetupColumn("跳过原因"u8, ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableHeadersRow();
        foreach (var line in UiFormat.VisibleRows(plan.Lines))
        {
            var row = line.Source;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawTransferCell(row.SourceName);
            ImGui.TableNextColumn();
            DrawTransferCell($"{UiFormat.FormatQualityTag(row.IsHq)} {row.Item.DisplayName}" + (row.IsProtected ? "（受保护）" : string.Empty),
                row.IsProtected ? UiFormat.ColorGold : UiFormat.ColorTextSoft);
            ImGui.TableNextColumn();
            DrawTransferCell($"{line.Move?.TotalQuantity ?? 0} / {row.Quantity}",
                line.SkippedQuantity > 0 ? UiFormat.ColorWarning : UiFormat.ColorSuccess);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{line.MergedQuantity}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{line.Move?.EstimatedNewTargetSlots ?? 0}");
            ImGui.TableNextColumn();
            if (line.SkippedQuantity > 0)
            {
                DrawTransferCell($"{line.SkippedQuantity} 件，{line.Reason}", UiFormat.ColorWarning);
            }
        }

        ImGui.EndTable();
    }

    private static void DrawTransferCell(string text, Vector4? color = null)
    {
        UiFormat.DrawColoredText(color ?? UiFormat.ColorTextSoft, text);
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(UiTheme.Scaled(380f));
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }

    private void DrawTransferStatus()
    {
        var service = this.plugin.RetainerOrganization;
        var run = service.CurrentRun;
        if (run?.Transfer is not { } transfer)
        {
            this.followingTransfer = false;
            return;
        }

        var progress = run.Progress;
        if (run.IsRunning)
        {
            ImGui.Separator();
            if (ImGui.Button("停止转存##stopTransfer"u8))
            {
                service.Stop();
            }

            if (!this.followingTransfer)
            {
                this.followingTransfer = true;
                ImGui.SetScrollHereY(0f);
            }

            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, $"正在转存到 {transfer.TargetName}　{progress.Step}");
            ImGui.ProgressBar(service.Progress, new Vector2(-1f, ImGui.GetFrameHeight()),
                $"已转存 {progress.Completed} / {run.Total} 件，执行时跳过 {progress.Skipped} 项");
            return;
        }

        this.followingTransfer = false;
        if (transfer.SourceScope != this.scope
            || (this.collapsedTransfer?.TryGetTarget(out var hidden) == true && hidden == run))
        {
            return;
        }

        ImGui.Separator();
        var unfinished = run.Total - progress.Completed;
        UiFormat.DrawColoredTextWrapped(UiFormat.GetTaskStatusColor(progress.Status),
            $"转存到 {transfer.TargetName}　{progress.Step}");
        if (transfer.SkippedQuantity != 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning,
                $"预览时跳过 {transfer.SkippedQuantity} 件。");
        }

        if (unfinished != 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"计划转存 {transfer.Quantity} 件，仍有 {unfinished} 件未确认入仓。");
        }

        UiFormat.DrawSkippedDetailsPanel("请检查背包中的中转物品", run.Remaining, "TransferRemaining", UiFormat.ColorDanger);
        UiFormat.DrawSkippedDetailsPanel("预览时跳过", transfer.PreviewSkips, "TransferSkippedPreview", UiFormat.ColorWarning);
        UiFormat.DrawSkippedDetailsPanel("执行时跳过", run.Log.SkippedDetails, "TransferSkipped", UiFormat.ColorWarning);
        if (ImGui.SmallButton("收起转存结果"u8))
        {
            this.collapsedTransfer = new(run);
        }
    }
}
