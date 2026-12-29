using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;

namespace StockMate.Windows;

/// <summary>
/// 【白名单 → 装备与爆发药预设】嵌入式面板：
/// 左侧按分类选择当前版本装备、战斗药水与生产采集药茶或历代满级制作装备预设，右侧递归展开配方材料并批量加入白名单。
/// </summary>
internal sealed class WhitelistPresetModal
{
    private static float LeftPaneWidth => UiTheme.Scaled(304f);

    private readonly Plugin plugin;
    private readonly WhitelistQuantityCache quantities;
    private readonly Action<string>? onAppliedToast;

    private string presetSearchText = string.Empty;
    private string materialSearchText = string.Empty;
    private IReadOnlyList<WhitelistPresetDefinition>? allPresets;
    private WhitelistPresetDefinition? selectedPreset;
    private string? cachedPresetFilter;
    private readonly List<(string Header, (WhitelistPresetDefinition Preset, string Title, string IdSuffix)[] Entries)> visibleGroups = [];
    private bool includeSubRecipes = true;
    private bool leafMaterialsOnly;
    private bool alsoProtectTargetItems;
    private bool appendPresetNote;
    private bool createGroupByPresetName = true;
    private string targetExistingGroupId = Rules.BuiltInWhitelistGroups.DefaultGroupId;

    private WhitelistPresetDefinition? expandedPreset;
    private string defaultGroupName = string.Empty;
    private string targetHeader = string.Empty;
    private string? cachedMaterialFilter;
    private IReadOnlyList<ExpandedRecipeMaterial> visibleMaterials = [];
    private IReadOnlyDictionary<uint, int>? cachedOwnedMap;
    private long cachedManualRevision;
    private string materialSummary = string.Empty;
    private List<uint>? selectedIds;
    private bool cachedIncludeSubRecipes = true;
    private bool cachedLeafOnly;
    private List<ExpandedRecipeMaterial> cachedMaterials = [];
    private readonly HashSet<uint> checkedMaterialIds = [];
    private string? inlineToast;
    private long inlineToastTick;

    public WhitelistPresetModal(Plugin plugin, Action<string>? onAppliedToast = null, WhitelistQuantityCache? quantities = null)
    {
        this.plugin = plugin;
        this.quantities = quantities ?? new WhitelistQuantityCache();
        this.onAppliedToast = onAppliedToast;
    }

    public void DrawEmbedded()
    {
        if (WhitelistCatalogUi.DrawLoading(this.plugin.Knowledge))
        {
            return;
        }

        var presets = this.plugin.Knowledge.GetWhitelistPresets();
        if (presets.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "暂无可用的装备或爆发药预设。");
            return;
        }

        if (!ReferenceEquals(this.allPresets, presets))
        {
            this.allPresets = presets;
            this.selectedPreset = presets[0];
            this.cachedPresetFilter = null;
        }

        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorTextSoft,
            "在左侧选择预设，勾选要加入白名单的材料。尚未持有的材料也可添加。");
        ImGui.Spacing();

        var footerHeight = ImGui.GetFrameHeightWithSpacing() + UiTheme.Scaled(8f);
        var bodyHeight = MathF.Max(UiTheme.Scaled(220f), ImGui.GetContentRegionAvail().Y - footerHeight);

        if (ImGui.BeginChild("StockMatePresetLeftPane"u8, new Vector2(LeftPaneWidth, bodyHeight), true, ImGuiWindowFlags.None))
        {
            this.DrawPresetListPane(presets);
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        var selected = this.selectedPreset ?? presets[0];
        this.EnsureExpandedMaterials(selected);

        if (ImGui.BeginChild("StockMatePresetRightPane"u8, new Vector2(0f, bodyHeight), true, ImGuiWindowFlags.None))
        {
            this.DrawPresetDetailPane(selected);
        }

        ImGui.EndChild();

        ImGui.Spacing();
        this.DrawFooterBar(selected);
    }

    private void DrawPresetListPane(IReadOnlyList<WhitelistPresetDefinition> presets)
    {
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##presetSearch"u8, "搜索预设，例如 770、宫廷、宝药"u8, ref this.presetSearchText, 64);
        ImGui.Spacing();

        if (this.cachedPresetFilter != this.presetSearchText)
        {
            this.visibleGroups.Clear();
            var term = this.presetSearchText.Trim();
            foreach (var category in Enum.GetValues<WhitelistPresetCategory>())
            {
                var entries = presets
                    .Where(p => p.Category == category
                        && (term.Length == 0
                            || p.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                            || p.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .Select(static p => (p, FormatCompactPresetTitle(p.Title), $"###p_{p.PresetId}"))
                    .ToArray();
                if (entries.Length > 0)
                {
                    var header = $"{WhitelistPresetCatalogBuilder.GetCategoryDisplayName(category)} ({entries.Length})###cat_{(int)category}";
                    this.visibleGroups.Add((header, entries));
                }
            }

            this.cachedPresetFilter = this.presetSearchText;
        }

        var maxLabelWidth = MathF.Max(UiTheme.Scaled(80f), ImGui.GetContentRegionAvail().X - UiTheme.Scaled(6f));
        foreach (var (header, entries) in this.visibleGroups)
        {
            if (ImGui.CollapsingHeader(header, ImGuiTreeNodeFlags.DefaultOpen))
            {
                foreach (var (preset, title, idSuffix) in entries)
                {
                    var isSelected = ReferenceEquals(preset, this.selectedPreset);
                    if (preset.IsLatestHighlight)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, isSelected ? UiFormat.ColorGold : UiFormat.ColorGoldMuted);
                    }

                    var visibleTitle = TruncatePresetLabel(title, maxLabelWidth);
                    if (ImGui.Selectable($"{visibleTitle}{idSuffix}", isSelected))
                    {
                        this.selectedPreset = preset;
                    }

                    if (preset.IsLatestHighlight)
                    {
                        ImGui.PopStyleColor();
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"{preset.Title}\n{preset.Subtitle}");
                    }
                }

                ImGui.Spacing();
            }
        }

        if (this.visibleGroups.Count == 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "没有符合筛选条件的预设。");
        }
    }

    private static string TruncatePresetLabel(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || ImGui.CalcTextSize(text).X <= maxWidth)
        {
            return text;
        }

        var len = text.Length;
        while (len > 1 && ImGui.CalcTextSize($"{text[..len]}…").X > maxWidth)
        {
            len--;
        }

        return $"{text[..len]}…";
    }

    private void DrawPresetDetailPane(WhitelistPresetDefinition preset)
    {
        UiFormat.DrawColoredText(UiFormat.ColorGold, preset.Title);
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, preset.Subtitle);

        if (ImGui.TreeNode(this.targetHeader))
        {
            var previewLimit = Math.Min(preset.TargetItems.Count, 40);
            for (var i = 0; i < previewLimit; i++)
            {
                var item = preset.TargetItems[i];
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, item.IconId, false, 16f);
                UiFormat.TryCopyItemNameOnClick(item.Name);
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                ImGui.TextUnformatted($"{item.Name}（i{item.ItemLevel}）");
                UiFormat.TryCopyItemNameOnClick(item.Name);
            }

            if (preset.TargetItems.Count > previewLimit)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, $"……另有 {preset.TargetItems.Count - previewLimit} 件成品");
            }

            ImGui.TreePop();
        }

        ImGui.Separator();

        var optionsChanged = false;
        if (ImGui.Checkbox("显示制作半成品所需的材料##prSub"u8, ref this.includeSubRecipes))
        {
            if (!this.includeSubRecipes)
            {
                this.leafMaterialsOnly = false;
            }

            optionsChanged = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("例如，配方需要金属锭时，也列出冶炼所需的矿石。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.BeginDisabled(!this.includeSubRecipes);
        if (ImGui.Checkbox("仅显示原料##prLeaf"u8, ref this.leafMaterialsOnly))
        {
            optionsChanged = true;
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("隐藏灵水、金属锭等半成品。");
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox("添加预设备注##prNote"u8, ref this.appendPresetNote);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"为所选物品追加备注「{preset.ShortTag}」。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        if (ImGui.Checkbox("同时保护成品##prSelf"u8, ref this.alsoProtectTargetItems))
        {
            this.selectedIds = null;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"将预设中的全部 {preset.TargetItems.Count} 件成品加入白名单。");
        }

        if (optionsChanged)
        {
            this.EnsureExpandedMaterials(preset);
        }

        var store = this.plugin.ManualOverrides;
        var ownedMap = this.quantities.Get(this.plugin.Inventory);

        ImGui.SetNextItemWidth(UiTheme.Scaled(176f));
        ImGui.InputTextWithHint("##prMatSearch"u8, "材料名称或 ID"u8, ref this.materialSearchText, 64);
        if (this.cachedMaterialFilter != this.materialSearchText)
        {
            var term = this.materialSearchText.Trim();
            this.visibleMaterials = term.Length == 0
                ? this.cachedMaterials
                : this.cachedMaterials.Where(m =>
                    m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || m.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal)).ToList();
            this.cachedMaterialFilter = this.materialSearchText;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.Button("全选当前列表##prSelAll"u8))
        {
            this.selectedIds = null;
            foreach (var m in this.visibleMaterials)
            {
                this.checkedMaterialIds.Add(m.ItemId);
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button("仅勾选未保护##prSelUnprot"u8))
        {
            this.selectedIds = null;
            this.checkedMaterialIds.Clear();
            foreach (var m in this.visibleMaterials)
            {
                if (!store.IsProtected(m.ItemId))
                {
                    this.checkedMaterialIds.Add(m.ItemId);
                }
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button("取消勾选##prSelClr"u8))
        {
            this.selectedIds = null;
            this.checkedMaterialIds.Clear();
        }

        if (!ReferenceEquals(this.cachedOwnedMap, ownedMap) || this.cachedManualRevision != store.Revision)
        {
            var ownedCount = 0;
            var alreadyProtCount = 0;
            foreach (var material in this.cachedMaterials)
            {
                if (ownedMap.TryGetValue(material.ItemId, out var quantity) && quantity > 0)
                {
                    ownedCount++;
                }

                if (store.IsProtected(material.ItemId))
                {
                    alreadyProtCount++;
                }
            }

            this.materialSummary = $"共 {this.cachedMaterials.Count} 种材料，已持有 {ownedCount} 种，已保护 {alreadyProtCount} 种";
            this.cachedOwnedMap = ownedMap;
            this.cachedManualRevision = store.Revision;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, this.materialSummary);

        ImGui.Spacing();

        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(140f), avail.Y);
        var minInner = UiTheme.Scaled(600f);
        var innerWidth = avail.X < minInner ? minInner : 0f;
        if (!ImGui.BeginTable(
                "StockMatePresetMaterialsTableV4"u8,
                6,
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
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, checkColWidth);
        ImGui.TableSetupColumn("材料"u8, ImGuiTableColumnFlags.WidthStretch, 1.40f);
        ImGui.TableSetupColumn("材料类型"u8, ImGuiTableColumnFlags.WidthStretch, 1.05f);
        ImGui.TableSetupColumn("相关成品"u8, ImGuiTableColumnFlags.WidthStretch, 0.65f);
        ImGui.TableSetupColumn("当前库存"u8, ImGuiTableColumnFlags.WidthStretch, 0.75f);
        ImGui.TableSetupColumn("白名单"u8, ImGuiTableColumnFlags.WidthStretch, 0.65f);
        ImGui.TableHeadersRow();

        foreach (var mat in UiFormat.VisibleRows(this.visibleMaterials))
        {
            ImGui.TableNextRow();
            ImGui.PushID((int)mat.ItemId);

            ImGui.TableNextColumn();
            var chkOffset = MathF.Max(0f, (ImGui.GetColumnWidth() - ImGui.GetFrameHeight()) * 0.5f);
            if (chkOffset > 0f)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + chkOffset);
            }

            var isChecked = this.checkedMaterialIds.Contains(mat.ItemId);
            if (ImGui.Checkbox("##pmChk"u8, ref isChecked))
            {
                this.selectedIds = null;
                if (isChecked)
                {
                    this.checkedMaterialIds.Add(mat.ItemId);
                }
                else
                {
                    this.checkedMaterialIds.Remove(mat.ItemId);
                }
            }

            ImGui.TableNextColumn();
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, mat.IconId, false, 18f);
            UiFormat.TryCopyItemNameOnClick(mat.DisplayName);
            var iconHovered = ImGui.IsItemHovered();
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.AlignTextToFramePadding();
            var isProtected = store.IsProtected(mat.ItemId);
            if (isProtected)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, mat.DisplayName);
            }
            else
            {
                ImGui.TextUnformatted(mat.DisplayName);
            }
            UiFormat.TryCopyItemNameOnClick(mat.DisplayName);

            if (iconHovered || ImGui.IsItemHovered())
            {
                var sampleText = mat.SampleTargetNames.Count > 0
                    ? $"\n可制作：{string.Join("、", mat.SampleTargetNames)}{(mat.UsedByTargetCount > mat.SampleTargetNames.Count ? $" 等 {mat.UsedByTargetCount} 件" : string.Empty)}"
                    : string.Empty;
                ImGui.SetTooltip($"{mat.DisplayName}（ID：{mat.ItemId}）{sampleText}\n点击复制物品名称");
            }

            ImGui.TableNextColumn();
            var roleColor = mat.IsDirectIngredient
                ? (mat.IsIntermediateCraftable ? UiFormat.ColorAccent : UiFormat.ColorSuccess)
                : UiFormat.ColorMuted;
            UiFormat.DrawColoredText(roleColor, mat.FormatRoleBadge());

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(mat.FormatTargetCount());
            if (ImGui.IsItemHovered() && mat.SampleTargetNames.Count > 0)
            {
                ImGui.SetTooltip($"可制作：{string.Join("、", mat.SampleTargetNames)}{(mat.UsedByTargetCount > mat.SampleTargetNames.Count ? $" 等 {mat.UsedByTargetCount} 件" : string.Empty)}");
            }

            ImGui.TableNextColumn();
            if (ownedMap.TryGetValue(mat.ItemId, out var qty) && qty > 0)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"持有 ×{qty}");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "未持有");
            }

            ImGui.TableNextColumn();
            if (isProtected)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, "已保护");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "未加入");
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private static string FormatCompactPresetTitle(string title) => title
        .Replace("生产与采集职业", "生产采集", StringComparison.Ordinal)
        .Replace("生产与采集药茶", "生产采集药茶", StringComparison.Ordinal)
        .Replace("战斗职业", "战斗", StringComparison.Ordinal)
        .Replace(" · 物品等级 ", " · i", StringComparison.Ordinal)
        .Replace(" (", "（", StringComparison.Ordinal)
        .Replace(")", "）", StringComparison.Ordinal);

    private static string BuildDefaultPresetGroupName(WhitelistPresetDefinition preset)
    {
        var raw = string.IsNullOrWhiteSpace(preset.ShortTag) ? preset.Title : preset.ShortTag;
        if (raw.StartsWith("预设：", StringComparison.Ordinal))
        {
            raw = raw["预设：".Length..];
        }

        return raw.Replace("物品等级 ", "i", StringComparison.Ordinal).Trim();
    }

    private void DrawFooterBar(WhitelistPresetDefinition preset)
    {
        var store = this.plugin.ManualOverrides;
        var defaultGroupName = this.defaultGroupName;
        var addIds = this.selectedIds ??= this.CollectSelectedIdsToApply(preset);

        ImGui.BeginDisabled(addIds.Count == 0);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button($"加入白名单（{addIds.Count} 种）##applyPresetBtn"))
        {
            var targetGroup = this.createGroupByPresetName
                ? store.GetOrCreateGroupByName(defaultGroupName)
                : store.FindGroup(this.targetExistingGroupId) ?? store.DefaultGroup;
            var noteTag = this.appendPresetNote ? preset.ShortTag : null;
            var result = this.plugin.AddToWhitelist(addIds, targetGroup.GroupId, noteTag);
            var msg = result.FormatSummary(targetGroup.Name);
            this.inlineToast = msg;
            this.inlineToastTick = Environment.TickCount64;
            this.onAppliedToast?.Invoke(msg);
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        ImGui.Checkbox("按预设名称分组##prAutoGroup"u8, ref this.createGroupByPresetName);
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (this.createGroupByPresetName)
        {
            var existing = store.FindGroupByName(defaultGroupName);
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                existing is not null
                    ? $"加入已有分组「{existing.Name}」"
                    : $"新建分组「{defaultGroupName}」");
        }
        else
        {
            var targetGrp = store.FindGroup(this.targetExistingGroupId) ?? store.DefaultGroup;
            this.targetExistingGroupId = targetGrp.GroupId;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("目标分组：");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(190f));
            if (ImGui.BeginCombo("##prTargetGrp"u8, targetGrp.Name))
            {
                foreach (var grp in store.Groups)
                {
                    if (ImGui.Selectable($"{grp.Name} ({store.GetGroupItemCount(grp.GroupId)})##prGrp_{grp.GroupId}", string.Equals(grp.GroupId, this.targetExistingGroupId, StringComparison.Ordinal)))
                    {
                        this.targetExistingGroupId = grp.GroupId;
                    }
                }

                ImGui.EndCombo();
            }
        }

        if (!string.IsNullOrEmpty(this.inlineToast))
        {
            if (Environment.TickCount64 - this.inlineToastTick < 5000)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(12f));
                ImGui.AlignTextToFramePadding();
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, this.inlineToast);
            }
            else
            {
                this.inlineToast = null;
            }
        }
    }

    private List<uint> CollectSelectedIdsToApply(WhitelistPresetDefinition preset)
    {
        var ids = new List<uint>(this.checkedMaterialIds.Count + (this.alsoProtectTargetItems ? preset.TargetItems.Count : 0));
        var seen = new HashSet<uint>();
        foreach (var mat in this.cachedMaterials)
        {
            if (this.checkedMaterialIds.Contains(mat.ItemId) && seen.Add(mat.ItemId))
            {
                ids.Add(mat.ItemId);
            }
        }

        if (this.alsoProtectTargetItems)
        {
            foreach (var target in preset.TargetItems)
            {
                if (seen.Add(target.ItemId))
                {
                    ids.Add(target.ItemId);
                }
            }
        }

        return ids;
    }

    private void EnsureExpandedMaterials(WhitelistPresetDefinition preset)
    {
        if (ReferenceEquals(this.expandedPreset, preset)
            && this.cachedIncludeSubRecipes == this.includeSubRecipes
            && this.cachedLeafOnly == this.leafMaterialsOnly)
        {
            return;
        }

        this.cachedMaterials = this.plugin.Knowledge.ExpandRecipeMaterials(
            preset.TargetItems,
            this.includeSubRecipes,
            this.leafMaterialsOnly);
        this.expandedPreset = preset;
        this.defaultGroupName = BuildDefaultPresetGroupName(preset);
        this.targetHeader = $"查看成品（共 {preset.TargetItems.Count} 件）###presetTargets_{preset.PresetId}";
        this.cachedMaterialFilter = null;
        this.cachedOwnedMap = null;
        this.selectedIds = null;
        this.cachedIncludeSubRecipes = this.includeSubRecipes;
        this.cachedLeafOnly = this.leafMaterialsOnly;

        this.checkedMaterialIds.Clear();
        foreach (var mat in this.cachedMaterials)
        {
            this.checkedMaterialIds.Add(mat.ItemId);
        }
    }
}
