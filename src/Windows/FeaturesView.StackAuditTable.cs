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
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateStackAuditTableV2"u8,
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
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54f));
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(188f));
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(54f));
        ImGui.TableSetupColumn("体检类型"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(108f));
        ImGui.TableSetupColumn("占格 → 最少"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
        ImGui.TableSetupColumn("可省格数"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(76f));
        ImGui.TableSetupColumn("汇入目标"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(152f));
        ImGui.TableSetupColumn("全部分布位置"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(300f));
        ImGui.TableHeadersRow();

        foreach (var group in visible)
        {
            ImGui.TableNextRow();
            ImGui.PushID($"{group.ItemId}_{(int)group.IssueKind}_{(group.IsHq.HasValue ? (group.IsHq.Value ? 1 : 0) : 2)}");

            // 1. 勾选
            ImGui.TableNextColumn();
            var mixedEligible = false;
            var mixedBlockedReason = string.Empty;
            var isItemProtected = this.plugin.ManualOverrides.IsProtected(group.ItemId);
            if (group.IsAutoMergeSupported && group.IsHq.HasValue)
            {
                var key = (group.ItemId, (bool?)group.IsHq.Value);
                var isChecked = this.selectedMergeKeys.Contains(key);
                ImGui.BeginDisabled(stackMerge.IsRunning);
                if (ImGui.Checkbox("##mergeSel"u8, ref isChecked))
                {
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
                    var key = (group.ItemId, (bool?)null);
                    var isChecked = this.selectedMergeKeys.Contains(key);
                    ImGui.BeginDisabled(stackMerge.IsRunning);
                    if (ImGui.Checkbox("##mergeSel"u8, ref isChecked))
                    {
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
                        ImGui.SetTooltip("勾选后将把该材料的未满 HQ 堆叠降低品质为 NQ 并合并（执行前需经二次确认弹窗）。");
                    }
                }
                else if (isItemProtected)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, "保护");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(mixedBlockedReason);
                    }
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "留HQ");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(mixedBlockedReason);
                    }
                }
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "手动");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("NQ+HQ 双占格默认不自动降质；如需对老版本材料降质合并，可开启上方“允许老版本材料降低品质后合并”开关。");
                }
            }

            // 2. 物品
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
                ImGui.SetTooltip($"{group.DisplayName}（ID：{group.ItemId}，堆叠上限 {group.StackSize}）\n\n{group.FormatTooltip()}\n左键点击复制全称");
            }

            // 3. 品质
            ImGui.TableNextColumn();
            var qColor = group.IsHq switch
            {
                true => UiFormat.ColorHq,
                null => UiFormat.ColorGold,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredText(qColor, group.QualityLabel);

            // 4. 体检类型
            ImGui.TableNextColumn();
            var kColor = group.IssueKind switch
            {
                StackAuditIssueKind.CrossLocationFragmented => UiFormat.ColorAccent,
                StackAuditIssueKind.SameLocationFragmented => UiFormat.ColorWarning,
                _ => UiFormat.ColorGold,
            };
            UiFormat.DrawColoredText(kColor, group.FormatIssueKindLabel());

            // 5. 当前占格 -> 最少
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{group.CurrentSlotCount} 格 → {group.MinSlotsNeeded} 格");

            // 6. 可省格数
            ImGui.TableNextColumn();
            var saveText = group.IssueKind == StackAuditIssueKind.MixedQualitySplit
                ? $"降质省 {group.SaveableSlots}"
                : $"省 {group.SaveableSlots} 格";
            UiFormat.DrawColoredText(UiFormat.ColorGold, saveText);

            // 7. 汇入目标（支持跨处分散与已启用降质的 NQ+HQ 双占格自选目标位置）
            ImGui.TableNextColumn();
            if (group.IssueKind == StackAuditIssueKind.MixedQualitySplit)
            {
                if (this.allowLowerQualityMerge && mixedEligible)
                {
                    var key = (group.ItemId, (bool?)null);
                    var currentTarget = this.ResolveTargetForGroup(group);
                    var distinctLocations = group.Locations
                        .GroupBy(static l => l.BaseLocationKey, StringComparer.Ordinal)
                        .Select(static g => g.First())
                        .ToList();
                    ImGui.BeginDisabled(stackMerge.IsRunning);
                    ImGui.SetNextItemWidth(-1f);
                    if (ImGui.BeginCombo("##mergeTarget"u8, currentTarget.DisplayName))
                    {
                        foreach (var loc in distinctLocations)
                        {
                            var isSelected = string.Equals(currentTarget.LocationKey, loc.BaseLocationKey, StringComparison.Ordinal);
                            var suffix = string.Equals(loc.BaseLocationKey, group.RecommendedTargetKey, StringComparison.Ordinal)
                                ? "（推荐）"
                                : string.Empty;
                            if (ImGui.Selectable($"{loc.BaseLocationName}{suffix}##opt_{loc.BaseLocationKey}", isSelected))
                            {
                                this.targetLocationOverrides[key] = loc.BaseLocationKey;
                            }
                        }

                        if (!distinctLocations.Any(static l => l.Scope == InventoryScope.PlayerBag))
                        {
                            var isBagSelected = string.Equals(currentTarget.LocationKey, "bag", StringComparison.Ordinal);
                            if (ImGui.Selectable("背包（集中取回）##opt_bag", isBagSelected))
                            {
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
                        this.allowLowerQualityMerge ? (isItemProtected ? "白名单保护" : "保留 HQ") : "按需手动降质");
                }
            }
            else if (group.IssueKind == StackAuditIssueKind.SameLocationFragmented)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"原地（{group.RecommendedTargetName}）");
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
                            this.targetLocationOverrides[key] = loc.LocationKey;
                        }
                    }

                    if (!group.Locations.Any(static l => l.Scope == InventoryScope.PlayerBag))
                    {
                        var isBagSelected = string.Equals(currentTarget.LocationKey, "bag", StringComparison.Ordinal);
                        if (ImGui.Selectable("背包（集中取回）##opt_bag", isBagSelected))
                        {
                            this.targetLocationOverrides[key] = "bag";
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.EndDisabled();
            }

            // 8. 全部分布位置
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(group.FormatDistributionSummary());
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(group.FormatTooltip());
            }

            ImGui.PopID();
        }

        ImGui.EndTable();

        this.DrawLowerQualityConfirmModal();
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

        var lowerCount = this.pendingLowerPreviewRows.Count;
        var normalCount = this.pendingMergeRequests.Count - lowerCount;
        var totalHqQty = this.pendingLowerPreviewRows.Sum(static r => r.HqQuantity);
        var totalSaveSlots = this.pendingLowerPreviewRows.Sum(static r => r.TotalSaveableSlots);

        UiFormat.DrawColoredText(UiFormat.ColorDanger, "二次确认：即将对以下老版本材料的未满 HQ 堆叠执行「降低品质（HQ → NQ）」并合并");
        ImGui.Separator();
        ImGui.TextWrapped("• 降低品质为不可逆操作，HQ 降为 NQ 后无法恢复；请务必核对清单。");
        ImGui.TextWrapped("• 已加入【白名单永久保护】的物品会被硬拦截跳过；单格已满 999 的 HQ 满组绝不降质。");
        ImGui.TextWrapped("• 雇员/陆行鸟包中的未满 HQ 会先安全取出至玩家背包，在背包内调用游戏原生「降低品质」后再合并汇入目标。");
        ImGui.Spacing();
        UiFormat.DrawColoredText(
            UiFormat.ColorGold,
            $"本次降质合并 {lowerCount} 种材料（当前共 {totalHqQty} 件 HQ，降质合并预计省 {totalSaveSlots} 格）"
            + (normalCount > 0 ? $"  |  同批另含普通无损合并 {normalCount} 项" : string.Empty));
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
            ImGui.TableSetupColumn("用途版本"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(76f));
            ImGui.TableSetupColumn("HQ 存量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
            ImGui.TableSetupColumn("NQ 存量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
            ImGui.TableSetupColumn("预计省格"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(72f));
            ImGui.TableSetupColumn("汇入目标"u8, ImGuiTableColumnFlags.WidthStretch, UiTheme.Scaled(110f));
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
                UiFormat.DrawColoredText(UiFormat.ColorGold, $"省 {row.TotalSaveableSlots} 格");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.TargetDisplayName);
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.Checkbox("我已知晓降低品质为不可逆操作，且已核对上方清单，确认执行##confirmLowerAck"u8, ref this.lowerQualityConfirmAcknowledged);
        ImGui.Spacing();

        ImGui.BeginDisabled(!this.lowerQualityConfirmAcknowledged);
        UiFormat.PushAmberButtonStyle();
        if (UiControls.HoldButton(
                "长按确认降质并开始合并##confirmLowerHold",
                new Vector2(UiTheme.Scaled(214f), 0f),
                duration: 0.9f,
                holdTooltip: "按住鼠标左键约 0.9 秒蓄力确认（降低品质不可逆），松手即取消。"))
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
}
