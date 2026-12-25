using StockMate.Ui;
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

internal sealed partial class InventoryView
{
    private void DrawInventoryTable(IReadOnlyList<InventoryRowViewModel> rows)
    {
        var config = this.plugin.Configuration.Market;
        var showPrice = config.Enabled && config.ShowMarketPriceColumn;
        var fetchVisible = config.Enabled && config.AutoFetchVisibleItems;
        this.visibleIds.Clear();
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateScopeTableV3"u8,
                showPrice ? 9 : 8,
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
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(56f));
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(206f));
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(52f));
        ImGui.TableSetupColumn("数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(62f));
        ImGui.TableSetupColumn(
            this.scope == InventoryScope.Retainer ? "雇员 / 页码"u8 : "所在页码"u8,
            ImGuiTableColumnFlags.WidthFixed,
            UiTheme.Scaled(196f));
        ImGui.TableSetupColumn("回收单价"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(82f));
        if (showPrice)
        {
            ImGui.TableSetupColumn("市场最低价"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(112f));
        }

        ImGui.TableSetupColumn("用途 / 版本"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(136f));
        ImGui.TableSetupColumn("重要程度 / 整理建议"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(config.Enabled ? 310f : 244f));
        ImGui.TableHeadersRow();

        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(rows.Count);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var row = rows[i];
                    if (fetchVisible && row.IsMarketable)
                    {
                        this.visibleIds.Add(row.ItemId);
                    }

                    ImGui.TableNextRow();
                    ImGui.PushID(row.SelectionKey);

                    // 1. 复选框（已加入永久保护名单的物品锁定不可勾选）
                    ImGui.TableNextColumn();
                    if (row.IsProtected)
                    {
                        ImGui.AlignTextToFramePadding();
                        UiFormat.DrawColoredText(UiFormat.ColorGold, "保护");
                        if (ImGui.IsItemHovered())
                        {
                            var protTip = row.IsAutoProtectedBySpecialWeapon
                                ? $"特殊武器（{row.SpecialWeaponClassificationText}）已自动保护，无法勾选、售卖或丢弃。\n右键选择“强制可精简”可单独解除保护。也可在“设置”中关闭特殊武器自动保护。"
                                : "已加入白名单，无法勾选、售卖或丢弃。\n右键点击物品或整理建议，可解除保护或编辑备注。";
                            ImGui.SetTooltip(protTip);
                        }

                        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                        {
                            this.contextMenuRow = row;
                            this.openContextMenuPopup = true;
                        }
                    }
                    else
                    {
                        var isSelected = this.model.IsSelected(row.SelectionKey);
                        if (ImGui.Checkbox("##chk"u8, ref isSelected))
                        {
                            this.model.SetSelected(row.SelectionKey, isSelected);
                            if (isSelected)
                            {
                                this.RequestSelected();
                            }
                        }
                    }

                    // 2. 物品图标 + 名称（支持右键快捷设置白名单/覆盖）
                    ImGui.TableNextColumn();
                    UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, row.IsHq, 20f);
                    UiFormat.TryCopyItemNameOnClick(row.DisplayName);
                    var iconHovered = ImGui.IsItemHovered();
                    var iconRightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
                    ImGui.AlignTextToFramePadding();
                    if (row.IsProtected)
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorGold, row.DisplayName);
                    }
                    else
                    {
                        ImGui.TextUnformatted(row.DisplayName);
                    }
                    UiFormat.TryCopyItemNameOnClick(row.DisplayName);

                    if (iconRightClicked || ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    {
                        this.contextMenuRow = row;
                        this.openContextMenuPopup = true;
                    }

                    if (iconHovered || ImGui.IsItemHovered())
                    {
                        var indisposableNote = row.IsIndisposable ? "\n物品限制：无法丢弃" : string.Empty;
                        var specialNote = !string.IsNullOrEmpty(row.SpecialWeaponClassificationText)
                            ? $"\n特殊武器分类：{row.SpecialWeaponClassificationText}"
                            : string.Empty;
                        var priceNote = InventoryPageModelBinder.PriceTooltip(row, this.plugin);
                        var usageBrief = row.Usage.HasUsage
                            ? $"\n制作用途：{row.Usage.FormatCompactLabel()}（点击“用途 / 版本”查看全部配方）"
                            : "\n暂无制作用途";
                        ImGui.SetTooltip(
                            $"{row.DisplayName} {UiFormat.FormatQualityTag(row.IsHq)}\n物品 ID：{row.ItemId}{specialNote}\n{priceNote}{indisposableNote}{usageBrief}\n左键点击复制物品名称，右键点击可设置保护、修改建议或添加备注。\n\n{row.SourceSummary}");
                    }

                    // 3. 品质 NQ / HQ
                    ImGui.TableNextColumn();
                    UiFormat.DrawColoredText(row.IsHq ? UiFormat.ColorHq : UiFormat.ColorMuted, row.QualityLabel);

                    // 4. 数量
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.TotalQuantity.ToString(CultureInfo.InvariantCulture));
                    if (row.Slots.Count > 1 && ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"分布在 {row.Slots.Count} 个格子：{row.FormatPageSummary()}");
                    }

                    // 5. 来源（雇员 / 页）+ 分散堆叠省格角标
                    ImGui.TableNextColumn();
                    var locationText = row.FormatLocation();
                    ImGui.TextUnformatted(locationText);
                    var locationHovered = ImGui.IsItemHovered();
                    if (row.MergeGroup is { SaveableSlots: > 0 } mg)
                    {
                        ImGui.SameLine(0f, UiTheme.Scaled(6f));
                        var badgeText = mg.IssueKind == StackAuditIssueKind.CrossLocationFragmented
                            ? $"[{mg.DistinctLocationCount} 处存放，可节省 {mg.SaveableSlots} 格]"
                            : $"[合并可节省 {mg.SaveableSlots} 格]";
                        var badgeColor = mg.IssueKind == StackAuditIssueKind.CrossLocationFragmented
                            ? UiFormat.ColorAccent
                            : UiFormat.ColorWarning;
                        UiFormat.DrawColoredText(badgeColor, badgeText);
                        locationHovered |= ImGui.IsItemHovered();
                    }
                    else if (row.MixedQualityGroup is not null)
                    {
                        ImGui.SameLine(0f, UiTheme.Scaled(6f));
                        UiFormat.DrawColoredText(UiFormat.ColorGoldMuted, "[NQ 和 HQ]");
                        locationHovered |= ImGui.IsItemHovered();
                    }

                    if (locationHovered)
                    {
                        var freshness = row.IsFreshThisSession ? "本次登录已读取" : "上次记录";
                        var tip = $"{locationText}\n上次读取：{UiFormat.FormatLocalTime(row.LastScannedAtUtc)}（{freshness}）";
                        if (row.MergeGroup is not null)
                        {
                            tip += $"\n\n{row.MergeGroup.FormatTooltip()}";
                        }

                        if (row.MixedQualityGroup is not null)
                        {
                            tip += $"\n\n{row.MixedQualityGroup.FormatTooltip()}";
                        }

                        ImGui.SetTooltip(tip);
                    }

                    // npc商店售卖单价
                    ImGui.TableNextColumn();
                    if (row.CanSellToNpc)
                    {
                        ImGui.TextUnformatted(row.FormatNpcPriceLabel());
                    }
                    else
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, "无法售卖");
                    }

                    if (showPrice)
                    {
                        ImGui.TableNextColumn();
                        UiFormat.DrawColoredText(row.Market?.IsPriceStale == true || row.MarketUnitPrice == null
                            ? UiFormat.ColorMuted : UiFormat.ColorGold, row.MarketPriceText);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip(InventoryPageModelBinder.PriceTooltip(row, this.plugin));
                        }
                    }

                    ImGui.TableNextColumn();
                    var usageLabel = row.Usage.FormatCompactLabel();
                    if (row.Usage.HasUsage)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.GetExpansionColor(row.Usage.MaxExpansionBand));
                        if (ImGui.Selectable($"{usageLabel}##usageBtn", false, ImGuiSelectableFlags.None))
                        {
                            this.usageModal.Open(row.ItemId, row.IconId, row.IsHq, row.DisplayName, row.Usage);
                        }

                        ImGui.PopStyleColor();
                    }
                    else
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, usageLabel);
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(row.UsageTooltip);
                    }

                    // 8. 重要度 / 结论（支持右键快捷设置白名单/覆盖）
                    ImGui.TableNextColumn();
                    var verdictColor = row.IsProtected
                        ? UiFormat.ColorGold
                        : UiFormat.GetVerdictColor(row.Verdict.Verdict);
                    UiFormat.DrawColoredText(verdictColor, row.FormatCompactVerdictLabel());
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    {
                        this.contextMenuRow = row;
                        this.openContextMenuPopup = true;
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(InventoryPageModelBinder.PriceTooltip(row, this.plugin) + "\n" + row.SourceSummary);
                    }

                    if (row.IsCheapMarketAlternative)
                    {
                        ImGui.SameLine();
                        UiFormat.DrawColoredText(UiFormat.ColorSuccess, "· 市场廉价");
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip(InventoryPageModelBinder.PriceTooltip(row, this.plugin));
                        }
                    }

                    ImGui.PopID();
                }
            }
        }
        finally
        {
            clipper.Destroy();
        }

        ImGui.EndTable();
        if (fetchVisible)
        {
            this.RequestVisible();
        }

        if (this.openContextMenuPopup && this.contextMenuRow is not null)
        {
            ImGui.OpenPopup(RowContextPopupId);
            this.openContextMenuPopup = false;
        }

        this.DrawRowContextMenu();
    }

    private void DrawRowContextMenu()
    {
        var row = this.contextMenuRow;
        if (row is null || !ImGui.BeginPopup(RowContextPopupId))
        {
            return;
        }

        var store = this.plugin.ManualOverrides;
        var currentEntry = store.Get(row.ItemId);
        var isProtected = currentEntry?.IsProtected == true;
        var manualVerdict = currentEntry?.VerdictOverride ?? ManualVerdictOverride.None;
        var hasAnyManualMark = currentEntry is not null && !currentEntry.IsEmpty;

        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{row.DisplayName}（ID：{row.ItemId}）");
        UiFormat.TryCopyItemNameOnClick(row.DisplayName);
        ImGui.Separator();

        if (this.plugin.Configuration.Market.Enabled)
        {
            ImGui.BeginDisabled(!row.IsMarketable);
            if (ImGui.MenuItem("查看各服务器市价…"))
            {
                this.marketModal.Open(row);
            }

            if (ImGui.MenuItem("刷新此物品市价"))
            {
                var world = this.plugin.Inventory.CurrentHomeWorldId;
                this.plugin.Market.RequestImmediatePrices([row.ItemId], world, forceRefresh: true);
            }

            ImGui.EndDisabled();
            ImGui.Separator();
        }

        var protLabel = isProtected ? "移出白名单" : "加入白名单（永久保护）";
        if (ImGui.MenuItem(protLabel))
        {
            if (store.SetProtected(row.ItemId, !isProtected))
            {
                if (!isProtected)
                {
                    this.model.SetSelected(row.SelectionKey, false);
                }

                this.plugin.SaveConfiguration();
            }
        }

        ImGui.Separator();

        ImGui.BeginDisabled(isProtected);
        if (ImGui.MenuItem("强制可精简"u8, string.Empty, manualVerdict == ManualVerdictOverride.ForceLowDifficulty))
        {
            if (store.SetVerdictOverride(row.ItemId, ManualVerdictOverride.ForceLowDifficulty))
            {
                this.plugin.SaveConfiguration();
            }
        }

        if (isProtected && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("请先将物品移出白名单，再选择“强制可精简”。");
        }

        ImGui.EndDisabled();

        if (ImGui.MenuItem("强制建议保留"u8, string.Empty, manualVerdict == ManualVerdictOverride.ForceHighDifficulty))
        {
            if (store.SetVerdictOverride(row.ItemId, ManualVerdictOverride.ForceHighDifficulty))
            {
                this.plugin.SaveConfiguration();
            }
        }

        ImGui.BeginDisabled(manualVerdict == ManualVerdictOverride.None);
        if (ImGui.MenuItem("恢复自动判断"u8))
        {
            if (store.SetVerdictOverride(row.ItemId, ManualVerdictOverride.None))
            {
                this.plugin.SaveConfiguration();
            }
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        if (ImGui.MenuItem("编辑备注和保护设置…"u8))
        {
            this.manualNoteModal.Open(row.ItemId, row.IconId, row.DisplayName);
        }

        ImGui.BeginDisabled(!hasAnyManualMark);
        if (ImGui.MenuItem("清除该物品的所有个人标记"u8))
        {
            if (store.Clear(row.ItemId))
            {
                this.plugin.SaveConfiguration();
            }
        }

        ImGui.EndDisabled();

        ImGui.EndPopup();
    }
}
