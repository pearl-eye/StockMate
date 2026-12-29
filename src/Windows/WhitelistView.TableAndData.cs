using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class WhitelistView
{
    private void DrawWhitelistTable(ManualOverrideStore store, IReadOnlyList<WhitelistRow> rows)
    {
        var showGroupCol = !this.IsViewingCustomGroup;
        var colCount = showGroupCol ? 6 : 5;
        var tableId = showGroupCol ? "StockMateWhitelistTableAllV7"u8 : "StockMateWhitelistTableGrpV7"u8;
        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), avail.Y);
        var minInnerWidth = UiTheme.Scaled(showGroupCol ? 740f : 580f);
        var innerWidth = MathF.Max(avail.X, minInnerWidth);
        if (!ImGui.BeginTable(
                tableId,
                colCount,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight),
                innerWidth))
        {
            return;
        }

        var checkColWidth = MathF.Max(ImGui.CalcTextSize("勾选").X, ImGui.GetFrameHeight()) + UiTheme.Scaled(2f);
        var btnPadX = ImGui.GetStyle().FramePadding.X * 2f;
        var actionColWidth = ImGui.CalcTextSize("分组").X + ImGui.CalcTextSize("编辑").X + ImGui.CalcTextSize("删除记录").X
            + (btnPadX * 3f) + UiTheme.Scaled(12f);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, checkColWidth);
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthStretch, showGroupCol ? 1.20f : 1.30f);
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, actionColWidth);
        ImGui.TableSetupColumn("用途 / 版本"u8, ImGuiTableColumnFlags.WidthStretch, showGroupCol ? 1.00f : 1.05f);
        ImGui.TableSetupColumn("自动建议"u8, ImGuiTableColumnFlags.WidthStretch, showGroupCol ? 1.20f : 1.30f);
        if (showGroupCol)
        {
            ImGui.TableSetupColumn("所属分组"u8, ImGuiTableColumnFlags.WidthStretch, 1.15f);
        }

        ImGui.TableHeadersRow();

        var configChanged = false;
        var ownedMap = this.GetOwnedMapCached();
        var rowHeight = ImGui.GetFrameHeight();
        var iconOffsetY = MathF.Max(0f, (rowHeight - UiTheme.Scaled(18f)) * 0.5f);
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(rows.Count);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var row = rows[i];
                    var entry = row.Entry;
                    var groupNames = entry.IsProtected && entry.GroupIds.Count > 0
                        ? string.Join("、", entry.GroupIds.Select(store.GetGroupName))
                        : string.Empty;
                    ImGui.TableNextRow();
                    ImGui.PushID((int)entry.ItemId);

                    // 1. 复选框
                    ImGui.TableNextColumn();
                    var isSelected = this.selectedItemIds.Contains(entry.ItemId);
                    if (ImGui.Checkbox("##wlChk"u8, ref isSelected))
                    {
                        if (isSelected) this.selectedItemIds.Add(entry.ItemId);
                        else this.selectedItemIds.Remove(entry.ItemId);
                        this.selectionRevision++;
                    }

                    // 2. 物品图标 + 名称（多组归属时末尾轻标 +N组）
                    ImGui.TableNextColumn();
                    var cellTopY = ImGui.GetCursorPosY();
                    if (iconOffsetY > 0f)
                    {
                        ImGui.SetCursorPosY(cellTopY + iconOffsetY);
                    }

                    UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.Meta.IconId, false, 18f);
                    UiFormat.TryCopyItemNameOnClick(row.DisplayName);
                    var iconHovered = ImGui.IsItemHovered();
                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
                    ImGui.SetCursorPosY(cellTopY);
                    ImGui.AlignTextToFramePadding();
                    if (entry.IsProtected)
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorGold, row.DisplayName);
                    }
                    else
                    {
                        ImGui.TextUnformatted(row.DisplayName);
                    }

                    UiFormat.TryCopyItemNameOnClick(row.DisplayName);
                    var nameHovered = ImGui.IsItemHovered();

                    if (!showGroupCol && entry.IsProtected && entry.GroupIds.Count > 1)
                    {
                        ImGui.SameLine(0f, UiTheme.Scaled(6f));
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"+{entry.GroupIds.Count - 1}组");
                        nameHovered |= ImGui.IsItemHovered();
                    }

                    if (iconHovered || nameHovered)
                    {
                        var ownedText = ownedMap.TryGetValue(entry.ItemId, out var ownedQty) && ownedQty > 0
                            ? $"持有 ×{ownedQty}"
                            : "尚未持有";
                        var groupLine = string.IsNullOrEmpty(groupNames) ? "未加入白名单" : groupNames;
                        var overrideLine = entry.VerdictOverride != ManualVerdictOverride.None
                            ? $"\n手动标记：{ManualOverrideEvaluator.GetOverrideDisplayName(entry.VerdictOverride)}"
                            : string.Empty;
                        var noteLine = !string.IsNullOrWhiteSpace(entry.Note) ? $"\n个人备注：{entry.Note}" : string.Empty;
                        ImGui.SetTooltip(
                            $"{row.DisplayName}（ID：{entry.ItemId}）\n"
                            + $"所属分组：{groupLine}{overrideLine}{noteLine}\n"
                            + $"{ownedText} · 记录更新于 {UiFormat.FormatLocalTime(entry.UpdatedAtUtc)}\n"
                            + "点击复制物品名称");
                    }

                    // 3. 操作（分组 / 编辑 / 移出）
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("分组##wlBtnGrp"u8))
                    {
                        ImGui.OpenPopup("##rowGrpPop"u8);
                    }

                    ImGui.SameLine(0f, UiTheme.Scaled(4f));
                    if (ImGui.SmallButton("编辑##wlBtnEdit"u8))
                    {
                        this.manualNoteModal.Open(entry.ItemId, row.Meta.IconId, row.DisplayName);
                    }

                    ImGui.SameLine(0f, UiTheme.Scaled(4f));
                    if (this.IsViewingCustomGroup)
                    {
                        if (ImGui.SmallButton("移出本组##wlBtnRm"u8))
                        {
                            if (store.RemoveRangeFromGroup([entry.ItemId], this.activeGroupFilterId) > 0)
                            {
                                if (this.selectedItemIds.Remove(entry.ItemId))
                                {
                                    this.selectionRevision++;
                                }

                                configChanged = true;
                            }
                        }
                    }
                    else if (ImGui.SmallButton("删除记录##wlBtnRm"u8))
                    {
                        if (store.Clear(entry.ItemId))
                        {
                            if (this.selectedItemIds.Remove(entry.ItemId))
                            {
                                this.selectionRevision++;
                            }

                            configChanged = true;
                        }
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(this.IsViewingCustomGroup
                            ? "仅移出本组。仍在其他分组的物品继续受保护。"
                            : "删除这条记录，将物品移出所有分组并清除手动标记和备注。");
                    }

                    // 4. 用途 / 版本（点击打开反查弹窗）
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    var usage = row.Profile.Usage;
                    var usageLabel = usage.FormatCompactLabel();
                    if (usage.HasUsage)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, UiFormat.GetExpansionColor(usage.MaxExpansionBand));
                        if (ImGui.Selectable($"{usageLabel}##wlUsage", false, ImGuiSelectableFlags.None))
                        {
                            this.usageModal.Open(entry.ItemId, row.Meta.IconId, false, row.DisplayName, usage);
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

                    // 5. 自动建议（含非默认手动标记轻提示）
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    var verdictDisplay = entry.VerdictOverride switch
                    {
                        ManualVerdictOverride.ForceHighDifficulty => $"[手动保留] {row.AutoCompactLabel}",
                        ManualVerdictOverride.ForceLowDifficulty => $"[手动精简] {row.AutoCompactLabel}",
                        _ => row.AutoCompactLabel,
                    };
                    UiFormat.DrawColoredText(
                        UiFormat.GetVerdictColor(row.AutoEvaluation.Verdict.Verdict),
                        verdictDisplay);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(row.AutoTooltip);
                    }

                    // 6. 所属分组（仅在「全部记录」总览显示）
                    if (showGroupCol)
                    {
                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        var groupLabel = string.IsNullOrEmpty(groupNames) ? "-" : groupNames;
                        if (ImGui.Selectable($"{groupLabel}##wlGrpSel", false, ImGuiSelectableFlags.None))
                        {
                            ImGui.OpenPopup("##rowGrpPop"u8);
                        }

                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip($"{(groupLabel == "-" ? "未加入白名单" : groupLabel)}\n点击修改分组");
                        }
                    }

                    if (ImGui.BeginPopup("##rowGrpPop"u8))
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorGold, "可多选，全部取消将解除白名单保护");
                        ImGui.Separator();
                        var currentGroups = entry.GroupIds.ToHashSet(StringComparer.Ordinal);
                        var groupsChanged = false;
                        foreach (var grp in store.Groups)
                        {
                            var inGrp = entry.IsProtected && currentGroups.Contains(grp.GroupId);
                            if (ImGui.Checkbox($"{grp.Name}##rg_{grp.GroupId}", ref inGrp))
                            {
                                if (inGrp) currentGroups.Add(grp.GroupId);
                                else currentGroups.Remove(grp.GroupId);
                                groupsChanged = true;
                            }
                        }

                        if (groupsChanged && store.SetItemGroups(entry.ItemId, currentGroups))
                        {
                            configChanged = true;
                        }

                        ImGui.EndPopup();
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

        if (configChanged)
        {
            this.plugin.SaveConfiguration();
        }
    }

    private void EnsureRowsCache(ManualOverrideStore store)
    {
        var overrideRev = store.Revision;
        var policyRev = this.plugin.Policy.Revision;
        var knowledgeRev = this.plugin.Knowledge.IndexRevision;

        if (this.cachedOverrideRev == overrideRev
            && this.cachedPolicyRev == policyRev
            && this.cachedKnowledgeRev == knowledgeRev)
        {
            return;
        }

        this.cachedAllRows = this.BuildRows(store);
        this.cachedOverrideRev = overrideRev;
        this.cachedPolicyRev = policyRev;
        this.cachedKnowledgeRev = knowledgeRev;
        this.cachedAllRowsVersion++;
        this.hasVisibleCache = false;
        this.PruneSelection(this.cachedAllRows);
    }

    private List<WhitelistRow> GetVisibleRows()
    {
        var signature = new WhitelistFilterSignature(
            this.cachedAllRowsVersion,
            this.activeGroupFilterId,
            this.searchText,
            this.markFilter,
            this.autoVerdictFilter,
            this.sourceFilterCode,
            ComputeExpansionsMask(this.selectedExpansions),
            this.usageLevelMinText,
            this.usageLevelMaxText,
            this.recipeFeatureFilter,
            this.sortField,
            this.sortDescending,
            this.onlySelected,
            this.onlySelected ? this.selectionRevision : 0L);

        if (this.hasVisibleCache && this.cachedFilterSig.Equals(signature))
        {
            return this.cachedVisibleRows;
        }

        this.cachedVisibleRows = this.ApplyFilterAndSort(this.cachedAllRows);
        this.cachedFilterSig = signature;
        this.hasVisibleCache = true;
        return this.cachedVisibleRows;
    }

    private IReadOnlyDictionary<uint, int> GetOwnedMapCached()
    {
        var inventory = this.plugin.Inventory;
        var charKey = inventory.CurrentSnapshot?.CharacterKey;
        var snapRev = inventory.SnapshotRevision;
        if (string.Equals(this.cachedOwnedCharKey, charKey, StringComparison.Ordinal)
            && this.cachedOwnedSnapshotRev == snapRev)
        {
            return this.cachedOwnedMap;
        }

        this.cachedOwnedMap = inventory.GetOwnedQuantityByItem();
        this.cachedOwnedCharKey = charKey;
        this.cachedOwnedSnapshotRev = snapRev;
        return this.cachedOwnedMap;
    }

    private static int ComputeExpansionsMask(HashSet<UsageExpansionBand> bands)
    {
        var mask = 0;
        foreach (var band in bands)
        {
            mask |= 1 << (int)band;
        }

        return mask;
    }

    private List<WhitelistRow> BuildRows(ManualOverrideStore store)
    {
        var entries = store.GetAllEntries();
        var list = new List<WhitelistRow>(entries.Count);
        foreach (var entry in entries)
        {
            var meta = this.plugin.Inventory.GetItemMetadata(entry.ItemId);
            var displayName = UiFormat.ResolveItemDisplayName(entry.ItemId, meta.Name);
            var profile = this.plugin.Knowledge.GetProfile(entry.ItemId);
            var autoEval = this.plugin.Knowledge.EvaluateItem(entry.ItemId, this.plugin.Policy);
            list.Add(new WhitelistRow(
                entry,
                meta,
                displayName,
                profile,
                autoEval,
                autoEval.FormatCompactVerdictLabel(profile),
                autoEval.FormatDetailedTooltip(profile, displayName),
                profile.Usage.FormatUsageTooltip()));
        }

        return list;
    }

    private List<WhitelistRow> ApplyFilterAndSort(IReadOnlyList<WhitelistRow> rows)
    {
        IEnumerable<WhitelistRow> query = rows;

        if (this.IsViewingCustomGroup)
        {
            var gid = this.activeGroupFilterId;
            query = query.Where(r => r.Entry.IsProtected && r.Entry.GroupIds.Contains(gid, StringComparer.Ordinal));
        }

        if (this.onlySelected)
        {
            query = query.Where(r => this.selectedItemIds.Contains(r.Entry.ItemId));
        }

        var term = this.searchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(r =>
                r.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Entry.Note.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Entry.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal));
        }

        if (this.markFilter != ManualMarkFilter.All)
        {
            query = query.Where(r => InventoryRowViewModel.MatchesManualMarkFilter(
                r.Entry.IsProtected,
                r.Entry.VerdictOverride,
                r.Entry.Note,
                this.markFilter));
        }

        query = this.autoVerdictFilter switch
        {
            VerdictFilter.LowDifficulty => query.Where(static r => r.AutoEvaluation.Verdict.Verdict == RuleVerdict.LowDifficulty),
            VerdictFilter.HighDifficulty => query.Where(static r => r.AutoEvaluation.Verdict.Verdict == RuleVerdict.HighDifficulty),
            VerdictFilter.PriorityKeep => query.Where(static r => r.AutoEvaluation.Verdict.Verdict == RuleVerdict.PriorityKeep),
            VerdictFilter.PendingReview => query.Where(static r => r.AutoEvaluation.Verdict.Verdict == RuleVerdict.PendingReview),
            _ => query,
        };

        if (this.sourceFilterCode == 100)
        {
            query = query.Where(static r => r.Profile.IsUnobtainable);
        }
        else if (this.sourceFilterCode == 101)
        {
            query = query.Where(static r =>
                r.Profile.Evidences.Count == 0
                && !r.AutoEvaluation.ResolvedViaSubRecipe
                && !r.Profile.IsUnobtainable);
        }
        else if (this.sourceFilterCode >= 0 && Enum.IsDefined((AcquisitionSourceType)this.sourceFilterCode))
        {
            var targetType = (AcquisitionSourceType)this.sourceFilterCode;
            query = query.Where(r =>
                r.Profile.Evidences.Any(e => e.SourceType == targetType)
                || r.AutoEvaluation.Verdict.LowShortcutHits.Contains(targetType)
                || r.AutoEvaluation.Verdict.HighWeightedHits.Contains(targetType));
        }

        if (this.selectedExpansions.Count > 0 && this.selectedExpansions.Count < InventoryRowViewModel.AllExpansionBands.Length)
        {
            query = query.Where(r => InventoryRowViewModel.MatchesExpansionFilter(r.Profile.Usage, this.selectedExpansions));
        }

        var minLevel = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMinText);
        var maxLevel = InventoryRowViewModel.ParseOptionalLevel(this.usageLevelMaxText);
        if (minLevel.HasValue || maxLevel.HasValue)
        {
            query = query.Where(r => InventoryRowViewModel.MatchesUsageLevelRange(r.Profile.Usage, minLevel, maxLevel));
        }

        if (this.recipeFeatureFilter != RecipeFeatureFilter.All)
        {
            query = query.Where(r => InventoryRowViewModel.MatchesRecipeFeatureFilter(r.Profile.Usage, this.recipeFeatureFilter));
        }

        var list = query.ToList();
        list.Sort(this.CompareRows);
        return list;
    }

    private int CompareRows(WhitelistRow left, WhitelistRow right)
    {
        var cmp = this.sortField switch
        {
            WhitelistSortField.UpdatedAt => left.Entry.UpdatedAtUtc.CompareTo(right.Entry.UpdatedAtUtc),
            WhitelistSortField.ItemName => StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName),
            WhitelistSortField.MaxUsageLevel => CompareUsageLevel(left.Profile.Usage, right.Profile.Usage),
            WhitelistSortField.UsageRecipeCount => CompareUsageCount(left.Profile.Usage, right.Profile.Usage),
            WhitelistSortField.AutoImportance => CompareAutoImportance(left.AutoEvaluation.Verdict, right.AutoEvaluation.Verdict),
            _ => 0,
        };

        if (cmp != 0)
        {
            return this.sortDescending ? -cmp : cmp;
        }

        cmp = StringComparer.CurrentCulture.Compare(left.DisplayName, right.DisplayName);
        return cmp != 0 ? cmp : left.Entry.ItemId.CompareTo(right.Entry.ItemId);
    }

    private static int CompareUsageLevel(MaterialUsageSummary left, MaterialUsageSummary right)
    {
        var cmp = left.DirectMaxLevel.CompareTo(right.DirectMaxLevel);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.DirectMaxStars.CompareTo(right.DirectMaxStars);
        return cmp != 0 ? cmp : left.DirectRecipeCount.CompareTo(right.DirectRecipeCount);
    }

    private static int CompareUsageCount(MaterialUsageSummary left, MaterialUsageSummary right)
    {
        var cmp = left.DirectRecipeCount.CompareTo(right.DirectRecipeCount);
        return cmp != 0 ? cmp : left.DirectMaxLevel.CompareTo(right.DirectMaxLevel);
    }

    private static int CompareAutoImportance(VerdictResult left, VerdictResult right)
    {
        static (int Rank, double Score) Key(VerdictResult result) => result.Verdict switch
        {
            RuleVerdict.PriorityKeep => (3, result.DifficultyScore ?? 0d),
            RuleVerdict.HighDifficulty => (2, result.DifficultyScore ?? 0d),
            RuleVerdict.LowDifficulty => (0, result.DifficultyScore ?? 0d),
            _ => (1, 0d),
        };

        return Key(left).CompareTo(Key(right));
    }

    private void DrawMarkFilterOption(ManualMarkFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###wlMf_{(int)filter}", this.markFilter == filter))
        {
            this.markFilter = filter;
        }
    }

    private void DrawExpansionCheckbox(UsageExpansionBand band, string label)
    {
        var isChecked = this.selectedExpansions.Contains(band);
        if (ImGui.Checkbox($"{label}###wlExp_{(int)band}", ref isChecked))
        {
            if (isChecked)
            {
                this.selectedExpansions.Add(band);
            }
            else
            {
                this.selectedExpansions.Remove(band);
            }
        }
    }

    private void DrawRecipeFeatureOption(RecipeFeatureFilter filter, string label)
    {
        if (ImGui.Selectable($"{label}###wlRf_{(int)filter}", this.recipeFeatureFilter == filter))
        {
            this.recipeFeatureFilter = filter;
        }
    }

    private void DrawSortOption(WhitelistSortField field)
    {
        if (ImGui.Selectable(GetSortFieldLabel(field), this.sortField == field))
        {
            this.sortField = field;
            this.sortDescending = field is not WhitelistSortField.ItemName;
        }
    }

    private static string GetSortFieldLabel(WhitelistSortField field) => field switch
    {
        WhitelistSortField.UpdatedAt => "按更新时间",
        WhitelistSortField.ItemName => "按物品名称",
        WhitelistSortField.MaxUsageLevel => "按最高配方等级",
        WhitelistSortField.UsageRecipeCount => "按相关配方数量",
        WhitelistSortField.AutoImportance => "按重要程度",
        _ => "按更新时间",
    };

    private static string GetSourceFilterLabel(int code) => code switch
    {
        -1 => "全部来源",
        100 => "绝版物品",
        101 => "来源未知",
        _ when Enum.IsDefined((AcquisitionSourceType)code) => RulePolicy.GetShortName((AcquisitionSourceType)code),
        _ => "全部来源",
    };

    private void PruneSelection(IReadOnlyList<WhitelistRow> allRows)
    {
        if (this.selectedItemIds.Count == 0)
        {
            return;
        }

        var before = this.selectedItemIds.Count;
        var validIds = allRows.Select(static r => r.Entry.ItemId).ToHashSet();
        this.selectedItemIds.IntersectWith(validIds);
        if (this.selectedItemIds.Count != before)
        {
            this.selectionRevision++;
        }
    }
}
