using StockMate.Presentation;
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
        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), avail.Y);
        var checkColWidth = MathF.Max(ImGui.CalcTextSize("勾选").X, ImGui.GetFrameHeight()) + UiTheme.Scaled(4f);
        var locColWidth = this.scope == InventoryScope.Retainer ? 234f : 148f;
        var fixedColumnsWidth = checkColWidth
            + UiTheme.Scaled(198f + 44f + 62f + locColWidth + 102f + (showPrice ? 114f : 0f) + 164f);
        var minInnerWidth = fixedColumnsWidth + UiTheme.Scaled(config.Enabled ? 220f : 196f);
        var columnCount = showPrice ? 9 : 8;
        var innerWidth = avail.X < minInnerWidth ? minInnerWidth : 0f;
        if (!ImGui.BeginTable(
                showPrice ? "StockMateScopeTableV8_P"u8 : "StockMateScopeTableV8"u8,
                columnCount,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.Sortable
                    | ImGuiTableFlags.SortTristate
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight),
                innerWidth))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort | ImGuiTableColumnFlags.NoResize, checkColWidth);
        ImGui.TableSetupColumn(
            "物品"u8,
            ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortAscending,
            UiTheme.Scaled(198f),
            InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.ItemName));
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort, UiTheme.Scaled(44f));
        ImGui.TableSetupColumn(
            "数量"u8,
            ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending,
            UiTheme.Scaled(62f),
            InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.Quantity));
        ImGui.TableSetupColumn(
            this.scope == InventoryScope.Retainer ? "雇员 / 页码"u8 : "所在页码"u8,
            ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortAscending,
            UiTheme.Scaled(locColWidth),
            InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.RetainerOrPageOrder));
        ImGui.TableSetupColumn(
            "回收单价 (Gil)"u8,
            ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending,
            UiTheme.Scaled(102f),
            InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.NpcSellPrice));
        if (showPrice)
        {
            ImGui.TableSetupColumn(
                "市场最低价 (Gil)"u8,
                ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending,
                UiTheme.Scaled(114f),
                InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.MarketUnitPrice));
        }

        ImGui.TableSetupColumn(
            "用途 / 版本"u8,
            ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending,
            UiTheme.Scaled(164f),
            InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.MaxUsageLevel));
        ImGui.TableSetupColumn(
            "重要程度 / 整理建议"u8,
            ImGuiTableColumnFlags.WidthStretch | ImGuiTableColumnFlags.PreferSortDescending,
            1f,
            InventoryUiHelpers.EncodeSortColumnUserId((int)InventorySortField.Importance));

        if (this.tableSortSync.TryConsumeModelChange(
                (int)this.model.SortField,
                this.model.SortDescending,
                showPrice,
                out var sortCol,
                out var clearSort))
        {
            if ((uint)sortCol < (uint)columnCount)
            {
                ImGuiP.TableSetColumnSortDirection(
                    sortCol,
                    this.model.SortDescending ? ImGuiSortDirection.Descending : ImGuiSortDirection.Ascending,
                    false);
            }
            else if (clearSort)
            {
                var currentSpecs = ImGui.TableGetSortSpecs();
                if (!currentSpecs.IsNull && currentSpecs.SpecsCount > 0 && !currentSpecs.Specs.IsNull
                    && (uint)currentSpecs.Specs.ColumnIndex < (uint)columnCount)
                {
                    ImGuiP.TableSetColumnSortDirection(currentSpecs.Specs.ColumnIndex, ImGuiSortDirection.None, false);
                }
            }
        }

        ImGui.TableHeadersRow();

        var sortSpecs = ImGui.TableGetSortSpecs();
        if (!sortSpecs.IsNull)
        {
            var dirty = sortSpecs.SpecsDirty;
            var hasSpec = dirty && sortSpecs.SpecsCount > 0 && !sortSpecs.Specs.IsNull;
            var count = hasSpec ? sortSpecs.SpecsCount : 0;
            var userId = hasSpec ? sortSpecs.Specs.ColumnUserID : 0u;
            var isDesc = hasSpec && sortSpecs.Specs.SortDirection == ImGuiSortDirection.Descending;
            if (this.tableSortSync.TryConsumeTableDirty(dirty, count, userId, isDesc, out var nextFieldCode, out var nextDesc))
            {
                this.model.SortField = (InventorySortField)nextFieldCode;
                this.model.SortDescending = nextDesc;
                rows = this.model.GetVisibleRows();
            }

            if (dirty)
            {
                sortSpecs.SpecsDirty = false;
            }
        }

        var rowHeight = ImGui.GetFrameHeight();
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

                    ImGui.TableNextColumn();
                    if (row.IsProtected && !this.model.TransferOnly)
                    {
                        DrawCenteredCellText("保护", UiFormat.ColorGold);
                        if (ImGui.IsItemHovered())
                        {
                            var protection = row.IsAutoProtectedBySpecialWeapon
                                ? $"特殊武器（{row.SpecialWeaponClassificationText}）已自动保护"
                                : "物品已加入白名单";
                            ImGui.SetTooltip($"{protection}，无法售卖或丢弃。\n开启“仅转存”可勾选此物品。");
                        }

                        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                        {
                            this.contextMenuRow = row;
                            this.openContextMenuPopup = true;
                        }
                    }
                    else if (row.IsUnavailableHistorical)
                    {
                        DrawCenteredCellText("停用", UiFormat.ColorMuted);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip("该容器当前已停用，仅展示历史记录，无法勾选处置。");
                        }
                    }
                    else
                    {
                        var chkOffset = MathF.Max(0f, (ImGui.GetColumnWidth() - rowHeight) * 0.5f);
                        if (chkOffset > 0f)
                        {
                            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + chkOffset);
                        }

                        var isSelected = this.model.IsSelected(row.SelectionKey);
                        if (ImGui.Checkbox("##chk"u8, ref isSelected))
                        {
                            this.model.SetSelected(row.SelectionKey, isSelected);
                            if (isSelected)
                            {
                                this.RequestSelected();
                            }
                        }

                        if (row.IsProtected && ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip("转存后仍受保护。");
                        }
                    }

                    ImGui.TableNextColumn();
                    var cellTopY = ImGui.GetCursorPosY();
                    var iconOffsetY = MathF.Max(0f, (rowHeight - UiTheme.Scaled(20f)) * 0.5f);
                    if (iconOffsetY > 0f)
                    {
                        ImGui.SetCursorPosY(cellTopY + iconOffsetY);
                    }

                    UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, row.IsHq, 20f);
                    UiFormat.TryCopyItemNameOnClick(row.DisplayName);
                    var iconHovered = ImGui.IsItemHovered();
                    var iconRightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
                    ImGui.SetCursorPosY(cellTopY);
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
                        var usageBrief = !row.IsKnowledgeReady ? "\n材料用途暂不可用。" : row.Usage.HasUsage
                            ? $"\n制作用途：{row.Usage.FormatCompactLabel()}（点击“用途 / 版本”查看全部配方）"
                            : "\n暂无制作用途";
                        ImGui.SetTooltip(
                            $"{row.DisplayName} {UiFormat.FormatQualityTag(row.IsHq)}\n物品 ID：{row.ItemId}{specialNote}\n{priceNote}{indisposableNote}{usageBrief}\n左键复制名称，右键设置保护、修改建议或添加备注。\n\n{InventoryPageModelBinder.GetSourceSummary(row, this.plugin)}");
                    }

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    UiFormat.DrawColoredText(row.IsHq ? UiFormat.ColorHq : UiFormat.ColorMuted, row.QualityLabel);

                    ImGui.TableNextColumn();
                    DrawRightAlignedText(InventoryUiHelpers.FormatCount(row.TotalQuantity));
                    if (row.Slots.Count > 1 && ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"分布在 {row.Slots.Count} 个格子：{row.FormatPageSummary()}");
                    }

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    var locationText = row.FormatLocation();
                    ImGui.TextUnformatted(locationText);
                    var locationHovered = ImGui.IsItemHovered();
                    if (row.MergeGroup is { SaveableSlots: > 0 } mg)
                    {
                        ImGui.SameLine(0f, UiTheme.Scaled(6f));
                        ImGui.AlignTextToFramePadding();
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
                        ImGui.AlignTextToFramePadding();
                        UiFormat.DrawColoredText(UiFormat.ColorGoldMuted, "[NQ 和 HQ]");
                        locationHovered |= ImGui.IsItemHovered();
                    }

                    if (locationHovered)
                    {
                        var freshness = InventoryValidityEvaluator.FormatFreshnessLabel(row.Freshness, row.Availability);
                        var tip = $"{locationText}\n上次读取：{UiFormat.FormatLocalTime(row.LastScannedAtUtc)}（{freshness}）";
                        if (row.HasUnconfirmedCollectable)
                        {
                            tip += "\n提示：该页来自旧版缓存且缺少收藏品标记，重新打开容器后会自动确认。";
                        }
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

                    ImGui.TableNextColumn();
                    DrawRightAlignedText(
                        InventoryUiHelpers.FormatNpcUnitPrice(row.NpcSellPrice),
                        row.CanSellToNpc ? null : UiFormat.ColorMuted);

                    if (showPrice)
                    {
                        ImGui.TableNextColumn();
                        var priceColor = row.Market?.IsPriceStale == true || row.MarketUnitPrice == null
                            ? UiFormat.ColorMuted
                            : UiFormat.ColorGold;
                        if (row.IsMarketable)
                        {
                            ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(1f, 0.5f));
                            ImGui.PushStyleColor(ImGuiCol.Text, priceColor);
                            var mktClicked = ImGui.Selectable($"{row.MarketPriceText}##mktBtn", false, ImGuiSelectableFlags.None, new Vector2(0f, rowHeight));
                            ImGui.PopStyleColor();
                            ImGui.PopStyleVar();
                            if (mktClicked)
                            {
                                this.marketModal.Open(row);
                            }
                            if (ImGui.IsItemHovered())
                            {
                                ImGui.SetTooltip(InventoryPageModelBinder.PriceTooltip(row, this.plugin) + "\n点击查看各服务器市场板价格。");
                            }
                        }
                        else
                        {
                            DrawRightAlignedText(row.MarketPriceText, UiFormat.ColorMuted);
                            if (ImGui.IsItemHovered())
                            {
                                ImGui.SetTooltip(InventoryPageModelBinder.PriceTooltip(row, this.plugin));
                            }
                        }
                    }

                    ImGui.TableNextColumn();
                    var usageLabel = row.IsKnowledgeReady ? row.Usage.FormatCompactLabel() : "待确认";
                    if (row.IsKnowledgeReady && row.Usage.HasUsage)
                    {
                        ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0f, 0.5f));
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.GetExpansionColor(row.Usage.MaxExpansionBand));
                        var usageClicked = ImGui.Selectable($"{usageLabel}##usageBtn", false, ImGuiSelectableFlags.None, new Vector2(0f, rowHeight));
                        ImGui.PopStyleColor();
                        ImGui.PopStyleVar();
                        if (usageClicked)
                        {
                            this.usageModal.Open(row.ItemId, row.IconId, row.IsHq, row.DisplayName, row.Usage);
                        }
                    }
                    else
                    {
                        ImGui.AlignTextToFramePadding();
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, usageLabel);
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(row.UsageTooltip);
                    }

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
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
                        ImGui.SetTooltip(InventoryPageModelBinder.PriceTooltip(row, this.plugin) + "\n" + InventoryPageModelBinder.GetSourceSummary(row, this.plugin));
                    }

                    if (row.IsCheapMarketAlternative)
                    {
                        ImGui.SameLine(0f, UiTheme.Scaled(4f));
                        ImGui.AlignTextToFramePadding();
                        UiFormat.DrawColoredText(UiFormat.ColorSuccess, "· 市场低价");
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

    private static void DrawCenteredCellText(string text, Vector4 color)
    {
        ImGui.AlignTextToFramePadding();
        var offset = MathF.Max(0f, (ImGui.GetColumnWidth() - ImGui.CalcTextSize(text).X) * 0.5f);
        if (offset > 0f)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
        }

        UiFormat.DrawColoredText(color, text);
    }

    private static void DrawRightAlignedText(string text, Vector4? color = null)
    {
        ImGui.AlignTextToFramePadding();
        var offset = MathF.Max(0f, ImGui.GetColumnWidth() - ImGui.CalcTextSize(text).X);
        if (offset > 0f)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
        }

        if (color.HasValue)
        {
            UiFormat.DrawColoredText(color.Value, text);
        }
        else
        {
            ImGui.TextUnformatted(text);
        }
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

        var protLabel = isProtected ? "移出所有白名单分组" : $"加入白名单「{store.DefaultGroup.Name}」";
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
