using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;

namespace StockMate.Windows;

/// <summary>
/// 【白名单 → 版本装备 / 爆发药预设】全屏嵌入式面板。
/// 左侧按分类选择目标版本装备、爆发药或历代新手最高绿装，右侧实时递归展开全部子配方材料并一键加入白名单。
/// </summary>
internal sealed class WhitelistPresetModal
{
    private static float LeftPaneWidth => UiTheme.Scaled(304f);

    private readonly Plugin plugin;
    private readonly Action<string>? onAppliedToast;

    private string presetSearchText = string.Empty;
    private string materialSearchText = string.Empty;
    private string? selectedPresetId;
    private bool includeSubRecipes = true;
    private bool leafMaterialsOnly;
    private bool alsoProtectTargetItems;
    private bool appendPresetNote;
    private bool createGroupByPresetName = true;
    private string targetExistingGroupId = Rules.BuiltInWhitelistGroups.DefaultGroupId;

    private string? cachedPresetId;
    private bool cachedIncludeSubRecipes = true;
    private bool cachedLeafOnly;
    private List<ExpandedRecipeMaterial> cachedMaterials = [];
    private readonly HashSet<uint> checkedMaterialIds = [];
    private string? inlineToast;
    private long inlineToastTick;

    public WhitelistPresetModal(Plugin plugin, Action<string>? onAppliedToast = null)
    {
        this.plugin = plugin;
        this.onAppliedToast = onAppliedToast;
    }

    public void DrawEmbedded()
    {
        var presets = this.plugin.Knowledge.GetWhitelistPresets();
        if (presets.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "暂无可用的装备或爆发药预设。");
            return;
        }

        if (string.IsNullOrEmpty(this.selectedPresetId) || presets.All(p => p.PresetId != this.selectedPresetId))
        {
            this.selectedPresetId = presets[0].PresetId;
            this.cachedPresetId = null;
        }

        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorTextSoft,
            "选择装备或爆发药预设，查看制作材料并批量加入白名单。尚未持有的材料也可以提前保护。");
        ImGui.Spacing();

        var footerHeight = UiTheme.Scaled(64f);
        var bodyHeight = MathF.Max(UiTheme.Scaled(220f), ImGui.GetContentRegionAvail().Y - footerHeight);

        // 左侧预设分类列表
        if (ImGui.BeginChild("StockMatePresetLeftPane"u8, new Vector2(LeftPaneWidth, bodyHeight), true, ImGuiWindowFlags.None))
        {
            this.DrawPresetListPane(presets);
        }

        ImGui.EndChild();

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        // 右侧材料预览与选项区
        var selected = presets.FirstOrDefault(p => string.Equals(p.PresetId, this.selectedPresetId, StringComparison.Ordinal))
            ?? presets[0];
        this.selectedPresetId = selected.PresetId;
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

        var term = this.presetSearchText.Trim();
        var categories = new[]
        {
            WhitelistPresetCategory.CurrentExpansionGear,
            WhitelistPresetCategory.BurstTinctures,
            WhitelistPresetCategory.LegacyCapGear,
        };

        var anyShown = false;
        foreach (var category in categories)
        {
            var group = presets
                .Where(p => p.Category == category
                    && (term.Length == 0
                        || p.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || p.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (group.Count == 0)
            {
                continue;
            }

            anyShown = true;
            var headerLabel = $"{WhitelistPresetCatalogBuilder.GetCategoryDisplayName(category)} ({group.Count})###cat_{(int)category}";
            if (ImGui.CollapsingHeader(headerLabel, ImGuiTreeNodeFlags.DefaultOpen))
            {
                foreach (var preset in group)
                {
                    var isSelected = string.Equals(preset.PresetId, this.selectedPresetId, StringComparison.Ordinal);
                    if (preset.IsLatestHighlight)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, isSelected ? UiFormat.ColorGold : UiFormat.ColorGoldMuted);
                    }

                    if (ImGui.Selectable($"{preset.Title}###p_{preset.PresetId}", isSelected))
                    {
                        this.selectedPresetId = preset.PresetId;
                        this.cachedPresetId = null;
                    }

                    if (preset.IsLatestHighlight)
                    {
                        ImGui.PopStyleColor();
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(preset.Subtitle);
                    }
                }

                ImGui.Spacing();
            }
        }

        if (!anyShown)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "没有符合筛选条件的预设。");
        }
    }

    private void DrawPresetDetailPane(WhitelistPresetDefinition preset)
    {
        UiFormat.DrawColoredText(UiFormat.ColorGold, preset.Title);
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, preset.Subtitle);

        if (ImGui.TreeNode($"查看成品（共 {preset.TargetItems.Count} 件）###presetTargets_{preset.PresetId}"))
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

        // 递归展开选项行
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
            ImGui.SetTooltip("同时列出制作半成品所需的材料，例如冶炼金属锭所需的矿石。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.BeginDisabled(!this.includeSubRecipes);
        if (ImGui.Checkbox("仅显示原料##prLeaf"u8, ref this.leafMaterialsOnly))
        {
            optionsChanged = true;
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("只列出原料，跳过灵水、金属锭等半成品。");
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox("添加预设备注##prNote"u8, ref this.appendPresetNote);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"为加入白名单的材料添加备注「{preset.ShortTag}」。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox("同时保护成品##prSelf"u8, ref this.alsoProtectTargetItems);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("勾选后，预设中的成品也会加入白名单。");
        }

        if (optionsChanged)
        {
            this.cachedPresetId = null;
            this.EnsureExpandedMaterials(preset);
        }

        // 材料筛选与快捷勾选行
        var store = this.plugin.ManualOverrides;
        var ownedMap = this.plugin.Inventory.GetOwnedQuantityByItem();
        var term = this.materialSearchText.Trim();
        var visibleMaterials = term.Length == 0
            ? this.cachedMaterials
            : this.cachedMaterials.Where(m =>
                m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || m.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal)).ToList();

        ImGui.SetNextItemWidth(UiTheme.Scaled(176f));
        ImGui.InputTextWithHint("##prMatSearch"u8, "搜索材料"u8, ref this.materialSearchText, 64);

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.SmallButton("全选##prSelAll"u8))
        {
            foreach (var m in visibleMaterials)
            {
                this.checkedMaterialIds.Add(m.ItemId);
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅勾选未保护的材料##prSelUnprot"u8))
        {
            this.checkedMaterialIds.Clear();
            foreach (var m in visibleMaterials)
            {
                if (!store.IsProtected(m.ItemId))
                {
                    this.checkedMaterialIds.Add(m.ItemId);
                }
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("取消全部勾选##prSelClr"u8))
        {
            this.checkedMaterialIds.Clear();
        }

        var ownedCount = this.cachedMaterials.Count(m => ownedMap.TryGetValue(m.ItemId, out var q) && q > 0);
        var alreadyProtCount = this.cachedMaterials.Count(m => store.IsProtected(m.ItemId));
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"共 {this.cachedMaterials.Count} 种材料，已持有 {ownedCount} 种，已保护 {alreadyProtCount} 种");

        ImGui.Spacing();

        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(140f), avail.Y);
        var innerWidth = MathF.Max(avail.X, UiTheme.Scaled(640f));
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

        foreach (var mat in visibleMaterials)
        {
            ImGui.TableNextRow();
            ImGui.PushID((int)mat.ItemId);

            // 1. 勾选
            ImGui.TableNextColumn();
            var isChecked = this.checkedMaterialIds.Contains(mat.ItemId);
            if (ImGui.Checkbox("##pmChk"u8, ref isChecked))
            {
                if (isChecked)
                {
                    this.checkedMaterialIds.Add(mat.ItemId);
                }
                else
                {
                    this.checkedMaterialIds.Remove(mat.ItemId);
                }
            }

            // 2. 材料图标与名称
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
                ImGui.SetTooltip($"{mat.DisplayName}（ID：{mat.ItemId}）{sampleText}\n点击鼠标左键复制物品名称");
            }

            // 3. 层级角色
            ImGui.TableNextColumn();
            var roleColor = mat.IsDirectIngredient
                ? (mat.IsIntermediateCraftable ? UiFormat.ColorAccent : UiFormat.ColorSuccess)
                : UiFormat.ColorMuted;
            UiFormat.DrawColoredText(roleColor, mat.FormatRoleBadge());

            // 4. 覆盖成品数
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{mat.UsedByTargetCount} 件");
            if (ImGui.IsItemHovered() && mat.SampleTargetNames.Count > 0)
            {
                ImGui.SetTooltip($"可制作：{string.Join("、", mat.SampleTargetNames)}{(mat.UsedByTargetCount > mat.SampleTargetNames.Count ? $" 等 {mat.UsedByTargetCount} 件" : string.Empty)}");
            }

            // 5. 当前库存
            ImGui.TableNextColumn();
            if (ownedMap.TryGetValue(mat.ItemId, out var qty) && qty > 0)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"持有 ×{qty}");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "未持有");
            }

            // 6. 白名单状态
            ImGui.TableNextColumn();
            if (isProtected)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, "已保护");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "待添加");
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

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
        var defaultGroupName = BuildDefaultPresetGroupName(preset);
        ImGui.Checkbox("按预设名称新建独立白名单组##prAutoGroup"u8, ref this.createGroupByPresetName);
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        if (this.createGroupByPresetName)
        {
            var existing = store.Groups.FirstOrDefault(g => string.Equals(g.Name, defaultGroupName, StringComparison.OrdinalIgnoreCase));
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                existing is not null
                    ? $"目标分组：「{existing.Name}」（已存在，将合并加入）"
                    : $"目标分组：「{defaultGroupName}」（将新建独立白名单组）");
        }
        else
        {
            var targetGrp = store.FindGroup(this.targetExistingGroupId) ?? store.Groups[0];
            this.targetExistingGroupId = targetGrp.GroupId;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("目标分组：");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(210f));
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

        var addIds = this.CollectSelectedIdsToApply(preset);
        ImGui.BeginDisabled(addIds.Count == 0);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button($"加入白名单（{addIds.Count} 种）##applyPresetBtn"))
        {
            var targetGroup = this.createGroupByPresetName
                ? store.GetOrCreateGroupByName(defaultGroupName)
                : store.FindGroup(this.targetExistingGroupId) ?? store.Groups[0];
            var noteTag = this.appendPresetNote ? preset.ShortTag : null;
            var (addedToGroup, alreadyInGroup, notesUpdated) = store.AddRangeToGroup(addIds, targetGroup.GroupId, noteTag);
            if (addedToGroup > 0 || notesUpdated > 0 || this.createGroupByPresetName)
            {
                this.plugin.SaveConfiguration();
            }

            var msg = addedToGroup > 0
                ? $"已将「{defaultGroupName}」中的 {addedToGroup} 种物品加入白名单组「{targetGroup.Name}」{(alreadyInGroup > 0 ? $"，另有 {alreadyInGroup} 种已在该组" : string.Empty)}。"
                : $"「{defaultGroupName}」所选的 {alreadyInGroup} 种物品均已在「{targetGroup.Name}」中{(notesUpdated > 0 ? $"（已补充备注 {notesUpdated} 条）" : string.Empty)}。";
            this.inlineToast = msg;
            this.inlineToastTick = Environment.TickCount64;
            this.onAppliedToast?.Invoke(msg);
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(this.inlineToast))
        {
            if (Environment.TickCount64 - this.inlineToastTick < 5000)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(12f));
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
        if (string.Equals(this.cachedPresetId, preset.PresetId, StringComparison.Ordinal)
            && this.cachedIncludeSubRecipes == this.includeSubRecipes
            && this.cachedLeafOnly == this.leafMaterialsOnly)
        {
            return;
        }

        this.cachedMaterials = this.plugin.Knowledge.ExpandRecipeMaterials(
            preset.TargetItems,
            this.includeSubRecipes,
            this.leafMaterialsOnly);
        this.cachedPresetId = preset.PresetId;
        this.cachedIncludeSubRecipes = this.includeSubRecipes;
        this.cachedLeafOnly = this.leafMaterialsOnly;

        this.checkedMaterialIds.Clear();
        foreach (var mat in this.cachedMaterials)
        {
            this.checkedMaterialIds.Add(mat.ItemId);
        }
    }
}
