using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;

namespace StockMate.Windows;

internal sealed partial class FeaturesView
{
    private void DrawStackAuditTable(List<StackMergeGroup> visible)
    {
        var stackMerge = this.plugin.StackMerge;
        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), avail.Y);
        var checkColWidth = MathF.Max(ImGui.CalcTextSize("勾选").X, ImGui.GetFrameHeight()) + UiTheme.Scaled(4f);
        var minInnerWidth = checkColWidth + UiTheme.Scaled(184f + 58f + 148f + 86f + 68f + 136f + 220f);
        var innerWidth = avail.X < minInnerWidth ? minInnerWidth : 0f;
        if (!ImGui.BeginTable(
                "StockMateStackAuditTableV4"u8,
                8,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight),
                innerWidth))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, checkColWidth);
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(184f));
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(58f));
        ImGui.TableSetupColumn("合并类型"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(148f));
        ImGui.TableSetupColumn("当前 → 最少"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(86f));
        ImGui.TableSetupColumn("可省格数"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(68f));
        ImGui.TableSetupColumn("存入位置"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(136f));
        ImGui.TableSetupColumn("存放位置"u8, ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableHeadersRow();

        foreach (var group in UiFormat.VisibleRows(visible))
        {
            ImGui.TableNextRow();
            ImGui.PushID($"{group.ItemId}_{(int)group.IssueKind}_{(group.IsHq.HasValue ? (group.IsHq.Value ? 1 : 0) : 2)}");

            ImGui.TableNextColumn();
            var mixedEligible = false;
            var mixedBlockedReason = string.Empty;
            var isItemProtected = this.plugin.IsItemProtected(group.ItemId);
            if (group.IsAutoMergeSupported && group.IsHq.HasValue)
            {
                CenterCheckboxCursor();
                var key = (group.ItemId, (bool?)group.IsHq.Value);
                var isChecked = this.selectedMergeKeys.Contains(key);
                ImGui.BeginDisabled(stackMerge.IsRunning);
                if (ImGui.Checkbox("##mergeSel"u8, ref isChecked))
                {
                    this.auditSelection = null;
                    if (isChecked)
                    {
                        this.selectedMergeKeys.Add(key);
                    }
                    else
                    {
                        this.selectedMergeKeys.Remove(key);
                    }
                }

                ImGui.EndDisabled();
            }
            else if (group.IssueKind == StackAuditIssueKind.MixedQualitySplit && this.allowLowerQualityMerge)
            {
                mixedEligible = this.IsMixedGroupEligibleForLowerQuality(group, out mixedBlockedReason);
                if (mixedEligible)
                {
                    CenterCheckboxCursor();
                    var key = (group.ItemId, (bool?)null);
                    var isChecked = this.selectedMergeKeys.Contains(key);
                    ImGui.BeginDisabled(stackMerge.IsRunning);
                    if (ImGui.Checkbox("##mergeSel"u8, ref isChecked))
                    {
                        this.auditSelection = null;
                        if (isChecked)
                        {
                            this.selectedMergeKeys.Add(key);
                        }
                        else
                        {
                            this.selectedMergeKeys.Remove(key);
                        }
                    }

                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("确认后，清单中列出的 HQ 材料会降为 NQ 并合并，无法恢复。");
                    }
                }
                else if (isItemProtected)
                {
                    DrawCenteredCellLabel("保护", UiFormat.ColorGold);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(mixedBlockedReason);
                    }
                }
                else
                {
                    DrawCenteredCellLabel("保留", UiFormat.ColorMuted);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(mixedBlockedReason);
                    }
                }
            }
            else
            {
                DrawCenteredCellLabel("手动", UiFormat.ColorMuted);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("要合并同种材料的 NQ 和 HQ，请勾选“允许将 HQ 降为 NQ 后合并”。");
                }
            }

            ImGui.TableNextColumn();
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, group.IconId, group.IsHq == true, 18f);
            UiFormat.TryCopyItemNameOnClick(group.DisplayName);
            var iconHovered = ImGui.IsItemHovered();
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(group.DisplayName);
            UiFormat.TryCopyItemNameOnClick(group.DisplayName);
            if (iconHovered || ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"{group.DisplayName}（ID：{group.ItemId}，堆叠上限 {group.StackSize}）\n\n{group.FormatTooltip()}\n点击鼠标左键复制物品名称");
            }

            ImGui.TableNextColumn();
            var qColor = group.IsHq switch
            {
                true => UiFormat.ColorHq,
                null => UiFormat.ColorGold,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredText(qColor, group.QualityLabel);

            ImGui.TableNextColumn();
            var kColor = group.IssueKind switch
            {
                StackAuditIssueKind.CrossLocationFragmented => UiFormat.ColorAccent,
                StackAuditIssueKind.SameLocationFragmented => UiFormat.ColorWarning,
                _ => UiFormat.ColorGold,
            };
            UiFormat.DrawColoredText(kColor, group.FormatIssueKindLabel());

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{group.CurrentSlotCount} 格 → {group.MinSlotsNeeded} 格");

            ImGui.TableNextColumn();
            var saveText = group.IssueKind == StackAuditIssueKind.MixedQualitySplit
                ? $"{group.SaveableSlots} 格"
                : $"{group.SaveableSlots} 格";
            UiFormat.DrawColoredText(UiFormat.ColorGold, saveText);

            ImGui.TableNextColumn();
            if (group.IssueKind == StackAuditIssueKind.MixedQualitySplit)
            {
                if (this.allowLowerQualityMerge && mixedEligible)
                {
                    var key = (group.ItemId, (bool?)null);
                    var currentTarget = this.ResolveTargetForGroup(group);
                    ImGui.BeginDisabled(stackMerge.IsRunning);
                    ImGui.SetNextItemWidth(-1f);
                    if (ImGui.BeginCombo("##mergeTarget"u8, currentTarget.DisplayName))
                    {
                        var distinctLocations = group.Locations.DistinctBy(static l => l.BaseLocationKey, StringComparer.Ordinal).ToList();
                        foreach (var loc in distinctLocations)
                        {
                            var isSelected = string.Equals(currentTarget.LocationKey, loc.BaseLocationKey, StringComparison.Ordinal);
                            var suffix = string.Equals(loc.BaseLocationKey, group.RecommendedTargetKey, StringComparison.Ordinal)
                                ? "（推荐）"
                                : string.Empty;
                            if (ImGui.Selectable($"{loc.BaseLocationName}{suffix}##opt_{loc.BaseLocationKey}", isSelected))
                            {
                                this.auditSelection = null;
                                this.targetLocationOverrides[key] = loc.BaseLocationKey;
                            }
                        }

                        if (!distinctLocations.Any(static l => l.Scope == InventoryScope.PlayerBag))
                        {
                            var isBagSelected = string.Equals(currentTarget.LocationKey, "bag", StringComparison.Ordinal);
                            if (ImGui.Selectable("取回背包##opt_bag", isBagSelected))
                            {
                                this.auditSelection = null;
                                this.targetLocationOverrides[key] = "bag";
                            }
                        }

                        ImGui.EndCombo();
                    }

                    ImGui.EndDisabled();
                }
                else
                {
                    UiFormat.DrawColoredText(
                        UiFormat.ColorMuted,
                        this.allowLowerQualityMerge ? (isItemProtected ? "受保护" : "保留 HQ") : "手动降低品质");
                }
            }
            else if (group.IssueKind == StackAuditIssueKind.SameLocationFragmented)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"原处合并（{group.RecommendedTargetName}）");
            }
            else if (group.IsHq.HasValue)
            {
                var key = (group.ItemId, (bool?)group.IsHq.Value);
                var currentTarget = this.ResolveTargetForGroup(group);
                ImGui.BeginDisabled(stackMerge.IsRunning);
                ImGui.SetNextItemWidth(-1f);
                if (ImGui.BeginCombo("##mergeTarget"u8, currentTarget.DisplayName))
                {
                    foreach (var loc in group.Locations)
                    {
                        var isSelected = string.Equals(currentTarget.LocationKey, loc.LocationKey, StringComparison.Ordinal);
                        var suffix = string.Equals(loc.LocationKey, group.RecommendedTargetKey, StringComparison.Ordinal)
                            ? "（推荐）"
                            : string.Empty;
                        if (ImGui.Selectable($"{loc.LocationName}{suffix}##opt_{loc.LocationKey}", isSelected))
                        {
                            this.auditSelection = null;
                            this.targetLocationOverrides[key] = loc.LocationKey;
                        }
                    }

                    if (!group.Locations.Any(static l => l.Scope == InventoryScope.PlayerBag))
                    {
                        var isBagSelected = string.Equals(currentTarget.LocationKey, "bag", StringComparison.Ordinal);
                        if (ImGui.Selectable("取回背包##opt_bag", isBagSelected))
                        {
                            this.auditSelection = null;
                            this.targetLocationOverrides[key] = "bag";
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.EndDisabled();
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(group.FormatDistributionSummary());
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(group.FormatTooltip());
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private readonly record struct MergeOptions(long Overrides, long Knowledge, bool ProtectWeapons,
        bool IncludeBag, bool OpenAfterRetrieve, bool AutoSwitchSaddleBag);

    private sealed record LowerQualityDialog(StackMergeConfirmation Confirmation, AuditSelection Selection,
        MergeOptions Options, int OpenedFrame);

    private LowerQualityDialog? pendingLowerQuality;
    private bool lowerQualityConfirmAcknowledged;
    private int lastLowerQualityFrame;

    private MergeOptions GetMergeOptions()
    {
        var config = this.plugin.Configuration;
        return new(this.plugin.ManualOverrides.Revision, this.plugin.Knowledge.IndexRevision,
            config.AutoProtectSpecialWeapons, config.MergeIncludePlayerBagPartials,
            config.MergeOpenTargetAfterRetrieve, config.AutoSwitchSaddleBagWindow);
    }

    private void LaunchOrConfirmMerge(StackMergeMode mode, AuditSelection selection)
    {
        this.CancelLowerQualityConfirmation();
        var options = this.GetMergeOptions();
        var service = this.plugin.StackMerge;
        if (selection.LowerQualityCount == 0)
        {
            var openTarget = mode == StackMergeMode.RetrieveToBagOnly && options.OpenAfterRetrieve;
            this.lastMergeError = service.TryStart(mode, selection.Requests, openTarget, out var error) ? null : error;
            return;
        }

        if (!service.TryPreviewLowerQuality(mode, selection.Requests, this.lowerQualityScope, out var confirmation, out var reason)
            || confirmation is null)
        {
            this.lastMergeError = reason;
            return;
        }

        this.lastMergeError = null;
        this.pendingLowerQuality = new(confirmation, selection, options, ImGui.GetFrameCount());
    }

    private void CancelLowerQualityConfirmation()
    {
        this.pendingLowerQuality?.Confirmation.Cancel();
        this.pendingLowerQuality = null;
        this.lowerQualityConfirmAcknowledged = false;
    }

    private bool IsLowerQualityCurrent(LowerQualityDialog dialog, out string reason)
    {
        var plan = dialog.Confirmation.Plan;
        var inventory = this.plugin.Inventory;
        if (!inventory.IsCurrentCharacterReady || inventory.SnapshotRevision != plan.Revision
            || !plan.Session.Matches(new(inventory.ActiveCharacterKey, inventory.SessionStartedAtUtc))
            || inventory.CurrentSnapshot?.CharacterKey != plan.Session.CharacterKey)
        {
            reason = "角色或库存已变化，请重新核对合并清单。";
            return false;
        }

        if (!this.allowLowerQualityMerge || this.lowerQualityScope != plan.Scope
            || !ReferenceEquals(dialog.Selection, this.auditSelection) || dialog.Options != this.GetMergeOptions())
        {
            reason = "所选物品、合并设置或材料信息已变化，请重新核对合并清单。";
            return false;
        }

        return this.plugin.StackMerge.IsPreviewCurrent(dialog.Confirmation, out reason);
    }

    private void DrawLowerQualityConfirmModal(bool auditVisible)
    {
        if (this.pendingLowerQuality is not { } dialog)
        {
            return;
        }

        var frame = ImGui.GetFrameCount();
        var opening = frame == dialog.OpenedFrame;
        if (opening)
        {
            ImGui.OpenPopup(LowerQualityConfirmPopupId);
        }

        var open = true;
        var size = Vector2.Min(new(UiTheme.Scaled(860f), UiTheme.Scaled(510f)), ImGui.GetIO().DisplaySize * 0.94f);
        ImGui.SetNextWindowSize(size, ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(Vector2.Min(size, new(UiTheme.Scaled(540f), UiTheme.Scaled(360f))),
            new Vector2(float.MaxValue, float.MaxValue));
        if (!ImGui.BeginPopupModal(LowerQualityConfirmPopupId, ref open, ImGuiWindowFlags.NoCollapse))
        {
            this.CancelLowerQualityConfirmation();
            return;
        }

        // 离开页面或关闭主窗口后，即使库存未变化也需要再次确认。
        var reason = string.Empty;
        if (!open || !auditVisible || (!opening && frame != this.lastLowerQualityFrame + 1)
            || !this.IsLowerQualityCurrent(dialog, out reason))
        {
            this.lastMergeError = reason;
            this.CancelLowerQualityConfirmation();
            ImGui.CloseCurrentPopup();
        }
        else
        {
            this.lastLowerQualityFrame = frame;
            this.DrawLowerQualityPlan(dialog.Confirmation.Plan);
            this.DrawLowerQualityActions(dialog);
            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
            UiFormat.DrawCopyToastOverlay();
        }

        ImGui.EndPopup();
    }

    private void DrawLowerQualityPlan(StackMergePlan plan)
    {
        var lines = plan.Lines.Values;
        var planned = lines.Sum(static line => (long)line.PlannedQuantity);
        var total = lines.Sum(static line => (long)line.TotalHq);
        var count = plan.Requests.Count - plan.Lines.Count;
        var mode = plan.Mode == StackMergeMode.RetrieveToBagOnly ? "仅取回背包" : "自动合并所选物品";
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, "以下 HQ 将降为 NQ，降低品质后无法恢复。请逐项核对来源和数量。");
        ImGui.TextWrapped($"合并方式：{mode}　配方版本范围：{StackMergePlanner.GetLowerQualityScopeLabel(plan.Scope)}");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold,
            $"{plan.Lines.Count} 种材料共持有 HQ {total} 件，计划降低品质 {planned} 件（{lines.Sum(static l => l.PlannedStacks)} 组），保留 HQ {total - planned} 件。"
            + $"这些材料预计节省 {lines.Sum(static l => l.SavedSlots)} 格。"
            + (count > 0 ? $"另有 {count} 项同品质合并。" : string.Empty));
        ImGui.Spacing();

        var height = MathF.Max(UiTheme.Scaled(130f), ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2.5f);
        var flags = ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg
            | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable | ImGuiTableFlags.NoSavedSettings;
        var width = MathF.Max(UiTheme.Scaled(710f), ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ScrollbarSize);
        if (!ImGui.BeginTable("StockMateLowerQualityConfirmTable"u8, 3, flags, new Vector2(0f, height), width))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("物品与最终去向"u8, ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("持有数量与处理方式"u8, ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("计划降低品质的 HQ 来源"u8, ImGuiTableColumnFlags.WidthStretch, 1.35f);
        ImGui.TableHeadersRow();
        foreach (var request in plan.Requests)
        {
            if (request.LowerQualityToNq)
            {
                this.DrawLowerQualityRow(plan.Lines[request.ItemId]);
            }
        }

        ImGui.EndTable();
    }

    private void DrawLowerQualityRow(StackMergeLine line)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        UiFormat.DrawGameIcon(this.plugin.TextureProvider, line.IconId, true, 16f);
        UiFormat.TryCopyItemNameOnClick(line.Request.ItemName);
        ImGui.SameLine(0f, UiTheme.Scaled(5f));
        ImGui.TextWrapped(line.Request.ItemName);
        UiFormat.TryCopyItemNameOnClick(line.Request.ItemName);
        var version = line.Band == UsageExpansionBand.None ? "未知" : MaterialUsageSummary.GetExpansionShortLabel(line.Band);
        UiFormat.DrawColoredTextWrapped(UiFormat.GetExpansionColor(line.Band), $"配方版本：{version}");
        ImGui.TextWrapped($"最终去向：{line.Destination}");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, $"预计节省 {line.SavedSlots} 格");

        ImGui.TableNextColumn();
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorHq, $"持有 HQ {line.TotalHq} 件，NQ {line.NqQuantity} 件");
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"降为 NQ：{line.PlannedQuantity} 件（{line.PlannedStacks} 组）");
        ImGui.TextWrapped($"保留 HQ：{line.TotalHq - line.PlannedQuantity} 件");
        ImGui.TextWrapped($"已满一组：{line.FullHq} 件；背包中未参与合并：{line.ExcludedBagHq} 件；收藏品：{line.CollectableHq} 件。");

        ImGui.TableNextColumn();
        foreach (var source in line.Sources)
        {
            ImGui.TextWrapped(source);
        }
    }

    private void DrawLowerQualityActions(LowerQualityDialog dialog)
    {
        var service = this.plugin.StackMerge;
        var plan = dialog.Confirmation.Plan;
        var canStart = service.CanStart(plan.Requests, out var reason);
        if (!canStart)
        {
            this.lowerQualityConfirmAcknowledged = false;
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, reason);
        }

        ImGui.PushID(dialog.OpenedFrame);
        ImGui.BeginDisabled(!canStart);
        ImGui.Checkbox("我已核对清单，了解降低品质后无法恢复##confirmLowerAck"u8, ref this.lowerQualityConfirmAcknowledged);
        ImGui.BeginDisabled(!this.lowerQualityConfirmAcknowledged);
        UiFormat.PushAmberButtonStyle();
        var confirmed = UiControls.HoldButton(
            "长按确认降低品质并合并##confirmLowerHold",
            new Vector2(UiTheme.Scaled(214f), 0f), duration: 0.9f,
            holdTooltip: "按住鼠标左键约 0.9 秒开始合并，提前松开可取消。");
        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        ImGui.PopID();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        var cancel = ImGui.Button("取消"u8, new Vector2(UiTheme.Scaled(120f), 0f));
        if (!cancel && confirmed && canStart && this.lowerQualityConfirmAcknowledged)
        {
            var openTarget = plan.Mode == StackMergeMode.RetrieveToBagOnly && dialog.Options.OpenAfterRetrieve;
            this.lastMergeError = this.IsLowerQualityCurrent(dialog, out reason)
                && service.TryStartConfirmed(dialog.Confirmation, openTarget, out reason) ? null : reason;
        }

        if (cancel || confirmed)
        {
            this.CancelLowerQualityConfirmation();
            ImGui.CloseCurrentPopup();
        }
    }

    private static void CenterCheckboxCursor()
    {
        var offset = MathF.Max(0f, (ImGui.GetColumnWidth() - ImGui.GetFrameHeight()) * 0.5f);
        if (offset > 0f)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
        }
    }

    private static void DrawCenteredCellLabel(string text, Vector4 color)
    {
        ImGui.AlignTextToFramePadding();
        var offset = MathF.Max(0f, (ImGui.GetColumnWidth() - ImGui.CalcTextSize(text).X) * 0.5f);
        if (offset > 0f)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
        }

        UiFormat.DrawColoredText(color, text);
    }
}
