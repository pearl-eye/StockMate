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
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateWhitelistTableV1"u8,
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
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(200f));
        ImGui.TableSetupColumn("永久保护"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(76f));
        ImGui.TableSetupColumn("人工结论"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(128f));
        ImGui.TableSetupColumn("用途 / 版本"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(134f));
        ImGui.TableSetupColumn("自动规则对照"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(184f));
        ImGui.TableSetupColumn("个人备注"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(154f));
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(104f));
        ImGui.TableHeadersRow();

        var configChanged = false;
        var ownedMap = this.GetOwnedMapCached();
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
                    ImGui.TableNextRow();
                    ImGui.PushID((int)entry.ItemId);

                    // 1. 复选框
                    ImGui.TableNextColumn();
                    var isSelected = this.selectedItemIds.Contains(entry.ItemId);
                    if (ImGui.Checkbox("##wlChk"u8, ref isSelected))
                    {
                        if (isSelected)
                        {
                            this.selectedItemIds.Add(entry.ItemId);
                        }
                        else
                        {
                            this.selectedItemIds.Remove(entry.ItemId);
                        }

                        this.selectionRevision++;
                    }

                    // 2. 物品图标 + 名称
                    ImGui.TableNextColumn();
                    UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.Meta.IconId, false, 18f);
                    UiFormat.TryCopyItemNameOnClick(row.DisplayName);
                    var iconHovered = ImGui.IsItemHovered();
                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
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

                    if (iconHovered || ImGui.IsItemHovered())
                    {
                        var ownedText = ownedMap.TryGetValue(entry.ItemId, out var ownedQty) && ownedQty > 0
                            ? $"持有 ×{ownedQty}"
                            : "当前未持有（已提前锁定保护）";
                        ImGui.SetTooltip($"{row.DisplayName}\n物品 ID：{entry.ItemId}\n当前库存：{ownedText}\n更新时间：{UiFormat.FormatLocalTime(entry.UpdatedAtUtc)}\n左键点击复制全称");
                    }

                    // 3. 永久保护开关
                    ImGui.TableNextColumn();
                    var isProt = entry.IsProtected;
                    if (ImGui.Checkbox("##wlProt"u8, ref isProt))
                    {
                        if (store.SetProtected(entry.ItemId, isProt))
                        {
                            configChanged = true;
                        }
                    }

                    // 4. 人工结论覆盖
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(-1f);
                    if (ImGui.BeginCombo("##wlOv"u8, ManualOverrideEvaluator.GetOverrideDisplayName(entry.VerdictOverride)))
                    {
                        if (ImGui.Selectable("沿用自动规则"u8, entry.VerdictOverride == ManualVerdictOverride.None))
                        {
                            configChanged |= store.SetVerdictOverride(entry.ItemId, ManualVerdictOverride.None);
                        }

                        ImGui.BeginDisabled(entry.IsProtected);
                        if (ImGui.Selectable("强制可精简"u8, entry.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty))
                        {
                            configChanged |= store.SetVerdictOverride(entry.ItemId, ManualVerdictOverride.ForceLowDifficulty);
                        }

                        if (entry.IsProtected && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            ImGui.SetTooltip("永久保护状态下不可设为“强制可精简”，请先取消保护。");
                        }

                        ImGui.EndDisabled();

                        if (ImGui.Selectable("强制建议保留"u8, entry.VerdictOverride == ManualVerdictOverride.ForceHighDifficulty))
                        {
                            configChanged |= store.SetVerdictOverride(entry.ItemId, ManualVerdictOverride.ForceHighDifficulty);
                        }

                        ImGui.EndCombo();
                    }

                    // 5. 用途 / 版本（点击打开反查弹窗）
                    ImGui.TableNextColumn();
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

                    // 6. 自动规则对照
                    ImGui.TableNextColumn();
                    UiFormat.DrawColoredText(
                        UiFormat.GetVerdictColor(row.AutoEvaluation.Verdict.Verdict),
                        row.AutoCompactLabel);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(row.AutoTooltip);
                    }

                    // 7. 个人备注
                    ImGui.TableNextColumn();
                    if (string.IsNullOrWhiteSpace(entry.Note))
                    {
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, "-");
                    }
                    else
                    {
                        ImGui.TextUnformatted(entry.Note);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip(entry.Note);
                        }
                    }

                    // 8. 操作
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("编辑"u8))
                    {
                        this.manualNoteModal.Open(entry.ItemId, row.Meta.IconId, row.DisplayName);
                    }

                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
                    if (ImGui.SmallButton("移除"u8))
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
        var leftKey = left.Verdict switch
        {
            RuleVerdict.LowDifficulty => (0, 0d),
            RuleVerdict.PendingReview => (1, 0d),
            RuleVerdict.HighDifficulty => (2, left.DifficultyScore ?? 0d),
            _ => (1, 0d),
        };
        var rightKey = right.Verdict switch
        {
            RuleVerdict.LowDifficulty => (0, 0d),
            RuleVerdict.PendingReview => (1, 0d),
            RuleVerdict.HighDifficulty => (2, right.DifficultyScore ?? 0d),
            _ => (1, 0d),
        };
        var cmp = leftKey.Item1.CompareTo(rightKey.Item1);
        return cmp != 0 ? cmp : leftKey.Item2.CompareTo(rightKey.Item2);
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
        WhitelistSortField.ItemName => "按名称顺序",
        WhitelistSortField.MaxUsageLevel => "按最高用途等级",
        WhitelistSortField.UsageRecipeCount => "按用途配方数",
        WhitelistSortField.AutoImportance => "按自动重要度",
        _ => "按更新时间",
    };

    private static string GetSourceFilterLabel(int code) => code switch
    {
        -1 => "全部来源",
        100 => "绝版物品",
        101 => "未识别来源",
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
