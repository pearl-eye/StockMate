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
                mixedEligible = this.IsMixedGroupEligibleForLowerQuality(group, out _, out mixedBlockedReason);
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
                        ImGui.SetTooltip("确认后，未满一组的 HQ 材料会降为 NQ 并合并。");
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

    private void DrawLowerQualityConfirmModal()
    {
        if (this.requestLowerQualityConfirmPopup)
        {
            ImGui.OpenPopup(LowerQualityConfirmPopupId);
            this.requestLowerQualityConfirmPopup = false;
        }

        ImGui.SetNextWindowSize(new Vector2(UiTheme.Scaled(680f), UiTheme.Scaled(430f)), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal(LowerQualityConfirmPopupId, ref this.lowerQualityConfirmPopupOpen, ImGuiWindowFlags.None))
        {
            return;
        }

        var inventory = this.plugin.Inventory;
        if (!inventory.IsCurrentCharacterReady
            || !string.Equals(inventory.ActiveCharacterKey, this.pendingConfirmCharKey, StringComparison.Ordinal)
            || inventory.SessionStartedAtUtc != this.pendingConfirmSessionStartedAt
            || this.pendingMergeRequests.Count == 0)
        {
            this.lowerQualityConfirmPopupOpen = false;
            this.pendingMergeRequests = [];
            this.pendingLowerPreviewRows = [];
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var isStale = inventory.SnapshotRevision != this.pendingConfirmSnapshotRev
            || this.plugin.ManualOverrides.Revision != this.pendingConfirmOverrideRev;
        var blockedReason = string.Empty;
        var canStart = !isStale && this.plugin.StackMerge.CanStart(this.pendingMergeRequests, out blockedReason);
        if (isStale)
        {
            blockedReason = "库存或白名单已发生变化，请关闭窗口后重新核对合并清单。";
        }

        var lowerCount = this.pendingLowerPreviewRows.Count;
        var normalCount = this.pendingMergeRequests.Count - lowerCount;
        var totalHqQty = this.pendingLowerPreviewRows.Sum(static r => r.HqQuantity);
        var totalSaveSlots = this.pendingLowerPreviewRows.Sum(static r => r.TotalSaveableSlots);

        UiFormat.DrawColoredText(UiFormat.ColorDanger, "确认将以下材料从 HQ 降为 NQ 并合并？");
        ImGui.Separator();
        ImGui.TextWrapped("• 降低品质后无法恢复，请核对清单。");
        ImGui.TextWrapped("• 白名单中的材料和已满一组的 HQ 材料保留原品质。");
        ImGui.TextWrapped("• 雇员仓库和陆行鸟鞍囊中未满一组的 HQ 材料会取回背包，降为 NQ 后合并。");
        ImGui.Spacing();
        UiFormat.DrawColoredText(
            UiFormat.ColorGold,
            $"涉及 {lowerCount} 种材料（共持有 {totalHqQty} 件 HQ），合并后预计节省 {totalSaveSlots} 格。"
            + (normalCount > 0 ? $"  |  另有 {normalCount} 项直接合并" : string.Empty));
        ImGui.Spacing();

        var tableHeight = MathF.Max(UiTheme.Scaled(140f), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(76f));
        if (ImGui.BeginTable(
                "StockMateLowerQualityConfirmTable"u8,
                6,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(190f));
            ImGui.TableSetupColumn("配方版本"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(76f));
            ImGui.TableSetupColumn("HQ 数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
            ImGui.TableSetupColumn("NQ 数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
            ImGui.TableSetupColumn("可省格数"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(72f));
            ImGui.TableSetupColumn("存入位置"u8, ImGuiTableColumnFlags.WidthStretch, UiTheme.Scaled(110f));
            ImGui.TableHeadersRow();

            foreach (var row in this.pendingLowerPreviewRows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, true, 16f);
                UiFormat.TryCopyItemNameOnClick(row.DisplayName);
                ImGui.SameLine(0f, UiTheme.Scaled(5f));
                ImGui.TextUnformatted(row.DisplayName);
                UiFormat.TryCopyItemNameOnClick(row.DisplayName);

                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(
                    UiFormat.GetExpansionColor(row.MaxExpansionBand),
                    MaterialUsageSummary.GetExpansionShortLabel(row.MaxExpansionBand));

                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(UiFormat.ColorHq, $"{row.HqQuantity}（{row.HqSlotCount}格）");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{row.NqQuantity}（{row.NqSlotCount}格）");

                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(UiFormat.ColorGold, $"{row.TotalSaveableSlots} 格");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.TargetDisplayName);
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        if (!canStart && !string.IsNullOrEmpty(blockedReason))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"暂时无法开始：{blockedReason}");
            ImGui.Spacing();
        }

        ImGui.Checkbox("我已核对清单，了解降低品质后无法恢复##confirmLowerAck"u8, ref this.lowerQualityConfirmAcknowledged);
        ImGui.Spacing();

        ImGui.BeginDisabled(!this.lowerQualityConfirmAcknowledged || !canStart);
        UiFormat.PushAmberButtonStyle();
        if (UiControls.HoldButton(
                "长按确认降低品质并合并##confirmLowerHold",
                new Vector2(UiTheme.Scaled(214f), 0f),
                duration: 0.9f,
                holdTooltip: "按住鼠标左键约 0.9 秒开始合并，提前松开可取消。") && canStart)
        {
            this.lastMergeError = this.plugin.StackMerge.TryStart(
                this.pendingMergeMode,
                this.pendingMergeRequests,
                this.pendingOpenTargetAfterRetrieve,
                out var err)
                ? null
                : err;
            this.lowerQualityConfirmPopupOpen = false;
            this.pendingMergeRequests = [];
            this.pendingLowerPreviewRows = [];
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        if (ImGui.Button("取消"u8, new Vector2(UiTheme.Scaled(120f), 0f)))
        {
            this.lowerQualityConfirmPopupOpen = false;
            this.pendingMergeRequests = [];
            this.pendingLowerPreviewRows = [];
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        UiFormat.DrawCopyToastOverlay();
        ImGui.EndPopup();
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
