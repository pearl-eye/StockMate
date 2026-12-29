using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed record CatalogItemPickerMode(
    string IntroText,
    string StatusColumnHeader,
    string SelectedStatusLabel,
    string SingleAddLabel,
    string SingleRemoveLabel,
    string BatchAddVerb,
    Func<uint, bool> IsAlreadySelected,
    Func<IReadOnlyList<uint>, int> AddItems,
    Func<uint, bool>? RemoveItem = null,
    bool ExcludeNonMovable = true)
{
    public string AddButton { get; } = $"{SingleAddLabel}##catAdd";
    public string RemoveButton { get; } = $"{SingleRemoveLabel}##catRm";
    public string SelectedButton { get; } = $"{SelectedStatusLabel}##catAdd";
}

internal static class WhitelistCatalogUi
{
    public static bool DrawLoading(ItemKnowledgeService knowledge)
    {
        if (knowledge.EnsureCatalogReady())
        {
            return false;
        }

        var failed = knowledge.HasCatalogFailed;
        UiFormat.DrawColoredText(
            failed ? UiFormat.ColorWarning : UiFormat.ColorMuted,
            failed ? "物品目录加载失败，请重新加载插件。" : "正在加载物品目录…");
        return true;
    }
}

/// <summary>
/// 【白名单 → 搜索全部物品】嵌入式面板（亦复用于分仓规则指定物品选择）：
/// 支持检索游戏全量物品库并批量加入白名单或分仓规则；白名单模式下支持递归展开任意可制作物品的配方材料。
/// </summary>
internal sealed class WhitelistItemSearchModal
{
    private const int MaxSearchResults = 250;

    private readonly Plugin plugin;
    private readonly WhitelistQuantityCache quantities;
    private readonly Action<string>? onAppliedToast;
    private readonly CatalogItemPickerMode? pickerMode;

    private string searchQuery = string.Empty;
    private CatalogSearchCategory searchCategory = CatalogSearchCategory.All;
    private string customNoteText = string.Empty;
    private string targetGroupId = BuiltInWhitelistGroups.DefaultGroupId;
    private string lastExecutedQuery = "\0";
    private CatalogSearchCategory lastExecutedCategory = (CatalogSearchCategory)(-1);
    private List<CatalogItemEntry> searchResults = [];
    private readonly Dictionary<uint, string> categoryLabels = [];
    private string resultSummary = string.Empty;
    private readonly HashSet<uint> checkedItemIds = [];

    // 单个成品（如食物/装备/爆发药）的配方材料展开子视图状态
    private CatalogItemEntry? expandingTarget;
    private bool expandIncludeSubRecipes = true;
    private bool expandLeafOnly;
    private bool expandAlsoProtectSelf;
    private bool expandAppendNote = true;
    private List<ExpandedRecipeMaterial> expandedMaterials = [];
    private readonly HashSet<uint> checkedExpandedIds = [];

    private string? inlineToast;
    private long inlineToastTick;

    public WhitelistItemSearchModal(Plugin plugin, Action<string>? onAppliedToast = null, WhitelistQuantityCache? quantities = null)
        : this(plugin, pickerMode: null, onAppliedToast, quantities)
    {
    }

    public WhitelistItemSearchModal(
        Plugin plugin,
        CatalogItemPickerMode? pickerMode,
        Action<string>? onAppliedToast = null,
        WhitelistQuantityCache? quantities = null)
    {
        this.plugin = plugin;
        this.quantities = quantities ?? new WhitelistQuantityCache();
        this.pickerMode = pickerMode;
        this.onAppliedToast = onAppliedToast;
    }

    public void ResetSelection()
    {
        this.checkedItemIds.Clear();
        this.expandingTarget = null;
        this.inlineToast = null;
    }

    public void SelectCategory(CatalogSearchCategory category)
    {
        this.searchCategory = category;
        this.expandingTarget = null;
        this.lastExecutedQuery = "\0";
    }

    public void SetTargetGroup(string groupId)
    {
        if (!string.IsNullOrWhiteSpace(groupId))
        {
            this.targetGroupId = groupId;
        }
    }

    public void DrawEmbedded()
    {
        if (this.expandingTarget is not null)
        {
            this.DrawRecipeExpandView(this.expandingTarget);
        }
        else
        {
            this.DrawCatalogSearchView();
        }
    }

    private void DrawCatalogSearchView()
    {
        var picker = this.pickerMode;
        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorTextSoft,
            picker?.IntroText ?? "勾选物品后可批量加入白名单，包括尚未持有的物品。点击「查看材料」可单独选择配方材料。");
        ImGui.Spacing();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(260f));
        ImGui.InputTextWithHint("##catSearchInput"u8, "名称或 ID，关键词用空格分隔"u8, ref this.searchQuery, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("分类：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("全部", CatalogSearchCategory.All);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("制作材料", CatalogSearchCategory.CraftingMaterials);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("食品", CatalogSearchCategory.Meals);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("药品", CatalogSearchCategory.Medicines);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("可制作装备", CatalogSearchCategory.CraftableGear);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("可制作成品", CatalogSearchCategory.CraftableOutputs);

        var store = this.plugin.ManualOverrides;
        var activeTargetGroup = store.FindGroup(this.targetGroupId) ?? store.DefaultGroup;
        this.targetGroupId = activeTargetGroup.GroupId;
        if (picker is null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("目标分组：");
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(166f));
            if (ImGui.BeginCombo("##catTargetGrp"u8, activeTargetGroup.Name))
            {
                foreach (var grp in store.Groups)
                {
                    if (ImGui.Selectable($"{grp.Name} ({store.GetGroupItemCount(grp.GroupId)})##ctg_{grp.GroupId}", string.Equals(grp.GroupId, this.targetGroupId, StringComparison.Ordinal)))
                    {
                        this.targetGroupId = grp.GroupId;
                        activeTargetGroup = grp;
                    }
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("物品备注：");
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.SetNextItemWidth(UiTheme.Scaled(160f));
            ImGui.InputTextWithHint("##catCustomNote"u8, "例如：零式常用食物"u8, ref this.customNoteText, 64);
            ImGui.SameLine(0f, UiTheme.Scaled(12f));
        }

        if (WhitelistCatalogUi.DrawLoading(this.plugin.Knowledge))
        {
            return;
        }

        this.EnsureSearchResultsUpdated();

        if (ImGui.SmallButton("全选当前结果##catSelAll"u8))
        {
            foreach (var item in this.searchResults)
            {
                this.checkedItemIds.Add(item.ItemId);
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("取消全部勾选##catSelClr"u8))
        {
            this.checkedItemIds.Clear();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, this.resultSummary);

        ImGui.Separator();

        var ownedMap = this.quantities.Get(this.plugin.Inventory);
        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(200f), avail.Y - UiTheme.Scaled(38f));
        var innerWidth = MathF.Max(avail.X, UiTheme.Scaled(760f));

        if (ImGui.BeginTable(
                picker is null ? "StockMateCatalogSearchTableV4"u8 : "StockMateRuleItemPickerTableV3"u8,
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
            var checkColWidth = MathF.Max(ImGui.CalcTextSize("勾选").X, ImGui.GetFrameHeight()) + UiTheme.Scaled(2f);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, checkColWidth);
            ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthStretch, 1.45f);
            ImGui.TableSetupColumn("分类 / 物品等级"u8, ImGuiTableColumnFlags.WidthStretch, 0.95f);
            ImGui.TableSetupColumn("当前库存"u8, ImGuiTableColumnFlags.WidthStretch, 0.65f);
            ImGui.TableSetupColumn(picker?.StatusColumnHeader ?? "白名单", ImGuiTableColumnFlags.WidthStretch, 0.55f);
            ImGui.TableSetupColumn("快捷操作"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, UiTheme.Scaled(168f));
            ImGui.TableHeadersRow();

            foreach (var item in UiFormat.VisibleRows(this.searchResults))
            {
                ImGui.TableNextRow();
                ImGui.PushID((int)item.ItemId);

                ImGui.TableNextColumn();
                var isChecked = this.checkedItemIds.Contains(item.ItemId);
                if (ImGui.Checkbox("##catChk"u8, ref isChecked))
                {
                    if (isChecked)
                    {
                        this.checkedItemIds.Add(item.ItemId);
                    }
                    else
                    {
                        this.checkedItemIds.Remove(item.ItemId);
                    }
                }

                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, item.IconId, false, 18f);
                UiFormat.TryCopyItemNameOnClick(item.Name);
                var iconHovered = ImGui.IsItemHovered();
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                ImGui.AlignTextToFramePadding();
                var isSelectedTarget = picker is not null ? picker.IsAlreadySelected(item.ItemId) : store.IsProtected(item.ItemId);
                if (isSelectedTarget)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, item.Name);
                }
                else
                {
                    ImGui.TextUnformatted(item.Name);
                }

                UiFormat.TryCopyItemNameOnClick(item.Name);

                if (iconHovered || ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"{item.Name}（ID：{item.ItemId}）\n物品等级：{item.ItemLevel}{(item.EquipLevel > 0 ? $" · 装备等级：{item.EquipLevel}" : string.Empty)}\n点击复制物品名称");
                }

                ImGui.TableNextColumn();
                if (!this.categoryLabels.TryGetValue(item.ItemId, out var label))
                {
                    label = item.ItemLevel > 0 ? $"{item.UiCategoryName} · i{item.ItemLevel}" : item.UiCategoryName;
                    this.categoryLabels.Add(item.ItemId, label);
                }

                UiFormat.DrawColoredText(UiFormat.ColorMuted, label);

                ImGui.TableNextColumn();
                if (ownedMap.TryGetValue(item.ItemId, out var qty) && qty > 0)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"持有 ×{qty}");
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "未持有");
                }

                ImGui.TableNextColumn();
                if (isSelectedTarget)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, picker?.SelectedStatusLabel ?? "已保护");
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "-");
                }

                ImGui.TableNextColumn();
                if (picker is not null)
                {
                    if (isSelectedTarget && picker.RemoveItem is not null)
                    {
                        if (ImGui.SmallButton(picker.RemoveButton))
                        {
                            if (picker.RemoveItem(item.ItemId))
                            {
                                this.SetToast($"已从规则移出「{item.Name}」。");
                            }
                        }
                    }
                    else
                    {
                        ImGui.BeginDisabled(isSelectedTarget);
                        if (ImGui.SmallButton(isSelectedTarget ? picker.SelectedButton : picker.AddButton))
                        {
                            var added = picker.AddItems([item.ItemId]);
                            this.SetToast(added > 0 ? $"「{item.Name}」已加入规则。" : $"「{item.Name}」已在规则中。");
                        }

                        ImGui.EndDisabled();
                    }
                }
                else
                {
                    var inTargetGroup = store.IsInGroup(item.ItemId, activeTargetGroup.GroupId);
                    var appendNote = inTargetGroup && store.CanAppendNote(item.ItemId, this.customNoteText);
                    ImGui.BeginDisabled(inTargetGroup && !appendNote);
                    if (ImGui.SmallButton(appendNote ? "追加备注##catAdd"u8 : inTargetGroup ? "已在本组##catAdd"u8 : "加入本组##catAdd"u8))
                    {
                        this.plugin.AddToWhitelist([item.ItemId], activeTargetGroup.GroupId, this.customNoteText);
                        this.SetToast(appendNote
                            ? $"已为「{item.Name}」追加备注。"
                            : $"已将「{item.Name}」加入「{activeTargetGroup.Name}」。");
                    }

                    ImGui.EndDisabled();

                    if (item.IsCraftable)
                    {
                        ImGui.SameLine(0f, UiTheme.Scaled(6f));
                        UiFormat.PushGoldButtonStyle();
                        var expandClicked = ImGui.SmallButton("查看材料##catExp"u8);
                        UiFormat.PopButtonStyle();
                        if (expandClicked)
                        {
                            this.OpenRecipeExpandView(item);
                        }

                        if (ImGui.IsItemHovered())
                        {
                            ImGui.SetTooltip("还可查看制作半成品所需的原料。");
                        }
                    }
                }

                ImGui.PopID();
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();

        var selectedCount = this.checkedItemIds.Count;
        ImGui.BeginDisabled(selectedCount == 0);
        UiFormat.PushGoldButtonStyle();
        var batchLabel = picker is not null
            ? $"{picker.BatchAddVerb}（{selectedCount} 种）##catBatchAdd"
            : $"加入「{activeTargetGroup.Name}」（{selectedCount} 种）##catBatchAdd";
        var batchClicked = ImGui.Button(batchLabel);
        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        if (batchClicked)
        {
            if (picker is not null)
            {
                var ids = this.checkedItemIds.ToList();
                var added = picker.AddItems(ids);
                this.checkedItemIds.Clear();
                var already = ids.Count - added;
                this.SetToast(added > 0
                    ? $"已将 {added} 种物品加入规则{(already > 0 ? $"，另有 {already} 种已在规则中" : string.Empty)}。"
                    : "所选物品均已在规则中。");
            }
            else
            {
                var result = this.plugin.AddToWhitelist(this.checkedItemIds, activeTargetGroup.GroupId, this.customNoteText);
                this.checkedItemIds.Clear();
                this.SetToast(result.FormatSummary(activeTargetGroup.Name));
            }
        }

        this.DrawInlineToast();
    }

    private void DrawCategoryPill(string label, CatalogSearchCategory category)
    {
        var active = this.searchCategory == category;
        if (active)
        {
            UiFormat.PushGoldButtonStyle();
        }

        if (ImGui.SmallButton($"{label}##catPill_{(int)category}"))
        {
            this.searchCategory = category;
        }

        if (active)
        {
            UiFormat.PopButtonStyle();
        }
    }

    private void OpenRecipeExpandView(CatalogItemEntry item)
    {
        this.expandingTarget = item;
        this.expandIncludeSubRecipes = true;
        this.expandLeafOnly = false;
        this.expandAlsoProtectSelf = false;
        this.expandAppendNote = true;
        this.RebuildExpandedList(item);
    }

    private void RebuildExpandedList(CatalogItemEntry item)
    {
        this.expandedMaterials = this.plugin.Knowledge.ExpandSingleItemRecipeMaterials(
            item.ItemId,
            this.expandIncludeSubRecipes,
            this.expandLeafOnly);
        this.checkedExpandedIds.Clear();
        foreach (var mat in this.expandedMaterials)
        {
            this.checkedExpandedIds.Add(mat.ItemId);
        }
    }

    private void DrawRecipeExpandView(CatalogItemEntry target)
    {
        if (ImGui.Button("← 返回搜索结果"u8))
        {
            this.expandingTarget = null;
            return;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawGameIcon(this.plugin.TextureProvider, target.IconId, false, 20f);
        UiFormat.TryCopyItemNameOnClick(target.Name);
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"「{target.Name}」所需的材料");
        UiFormat.TryCopyItemNameOnClick(target.Name);
        ImGui.Separator();

        var optChanged = false;
        if (ImGui.Checkbox("显示制作半成品所需的材料##expSub"u8, ref this.expandIncludeSubRecipes))
        {
            if (!this.expandIncludeSubRecipes)
            {
                this.expandLeafOnly = false;
            }

            optChanged = true;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.BeginDisabled(!this.expandIncludeSubRecipes);
        if (ImGui.Checkbox("仅显示原料##expLeaf"u8, ref this.expandLeafOnly))
        {
            optChanged = true;
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox($"同时保护成品「{target.Name}」##expSelf", ref this.expandAlsoProtectSelf);
        UiFormat.TryCopyItemNameOnClick(target.Name);

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox("添加备注##expNote"u8, ref this.expandAppendNote);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(string.IsNullOrWhiteSpace(this.customNoteText)
                ? "将配方名称追加到所选物品的备注中。"
                : $"为所选物品追加备注「{this.customNoteText.Trim()}」。");
        }

        if (optChanged)
        {
            this.RebuildExpandedList(target);
        }

        var store = this.plugin.ManualOverrides;
        var ownedMap = this.quantities.Get(this.plugin.Inventory);

        if (ImGui.SmallButton("全选##expSelAll"u8))
        {
            foreach (var mat in this.expandedMaterials)
            {
                this.checkedExpandedIds.Add(mat.ItemId);
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅勾选未保护的材料##expSelUnprot"u8))
        {
            this.checkedExpandedIds.Clear();
            foreach (var mat in this.expandedMaterials)
            {
                if (!store.IsProtected(mat.ItemId))
                {
                    this.checkedExpandedIds.Add(mat.ItemId);
                }
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("取消全部勾选##expSelClr"u8))
        {
            this.checkedExpandedIds.Clear();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"共 {this.expandedMaterials.Count} 种材料，已选 {this.checkedExpandedIds.Count} 种");
        ImGui.Separator();

        var expAvail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(200f), expAvail.Y - UiTheme.Scaled(38f));
        var expInnerWidth = MathF.Max(expAvail.X, UiTheme.Scaled(620f));
        if (ImGui.BeginTable(
                "StockMateSingleRecipeExpandTableV4"u8,
                5,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight),
                expInnerWidth))
        {
            var checkColWidth = MathF.Max(ImGui.CalcTextSize("勾选").X, ImGui.GetFrameHeight()) + UiTheme.Scaled(2f);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, checkColWidth);
            ImGui.TableSetupColumn("材料"u8, ImGuiTableColumnFlags.WidthStretch, 1.55f);
            ImGui.TableSetupColumn("材料类型"u8, ImGuiTableColumnFlags.WidthStretch, 1.00f);
            ImGui.TableSetupColumn("当前库存"u8, ImGuiTableColumnFlags.WidthStretch, 0.75f);
            ImGui.TableSetupColumn("白名单"u8, ImGuiTableColumnFlags.WidthStretch, 0.65f);
            ImGui.TableHeadersRow();

            foreach (var mat in UiFormat.VisibleRows(this.expandedMaterials))
            {
                ImGui.TableNextRow();
                ImGui.PushID((int)mat.ItemId);

                ImGui.TableNextColumn();
                var isChecked = this.checkedExpandedIds.Contains(mat.ItemId);
                if (ImGui.Checkbox("##emChk"u8, ref isChecked))
                {
                    if (isChecked)
                    {
                        this.checkedExpandedIds.Add(mat.ItemId);
                    }
                    else
                    {
                        this.checkedExpandedIds.Remove(mat.ItemId);
                    }
                }

                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, mat.IconId, false, 18f);
                UiFormat.TryCopyItemNameOnClick(mat.DisplayName);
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

                ImGui.TableNextColumn();
                var roleColor = mat.IsDirectIngredient
                    ? (mat.IsIntermediateCraftable ? UiFormat.ColorAccent : UiFormat.ColorSuccess)
                    : UiFormat.ColorMuted;
                UiFormat.DrawColoredText(roleColor, mat.FormatRoleBadge());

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

        ImGui.Spacing();

        var addTarget = this.expandAlsoProtectSelf && !this.checkedExpandedIds.Contains(target.ItemId);
        var selectedCount = this.checkedExpandedIds.Count + (addTarget ? 1 : 0);
        var expandTargetGroup = store.FindGroup(this.targetGroupId) ?? store.DefaultGroup;
        this.targetGroupId = expandTargetGroup.GroupId;
        ImGui.BeginDisabled(selectedCount == 0);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button($"加入「{expandTargetGroup.Name}」（{selectedCount} 种）##expApplyBtn"))
        {
            var idsToApply = this.expandedMaterials
                .Where(m => this.checkedExpandedIds.Contains(m.ItemId))
                .Select(static m => m.ItemId)
                .ToList();
            if (addTarget)
            {
                idsToApply.Add(target.ItemId);
            }

            var noteTag = this.expandAppendNote
                ? (string.IsNullOrWhiteSpace(this.customNoteText) ? $"配方：{target.Name}" : this.customNoteText.Trim())
                : null;
            var result = this.plugin.AddToWhitelist(idsToApply, expandTargetGroup.GroupId, noteTag);
            this.SetToast(result.FormatSummary(expandTargetGroup.Name));
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        this.DrawInlineToast();
    }

    private void DrawInlineToast()
    {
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

    private void EnsureSearchResultsUpdated()
    {
        if (string.Equals(this.searchQuery, this.lastExecutedQuery, StringComparison.Ordinal)
            && this.searchCategory == this.lastExecutedCategory)
        {
            return;
        }

        this.searchResults = this.plugin.Knowledge.SearchCatalogItems(this.searchQuery, this.searchCategory, MaxSearchResults);
        if (this.pickerMode is { ExcludeNonMovable: true })
        {
            this.searchResults.RemoveAll(static item => item.IsCrystal || item.IsAlwaysCollectable
                || RetainerOrganizationRule.IsNonMovableUiCategory(item.ItemId, item.UiCategoryId));
        }

        this.categoryLabels.Clear();
        this.resultSummary = $"显示 {this.searchResults.Count} 条{(this.searchResults.Count >= MaxSearchResults ? "，已达上限，请增加关键词" : string.Empty)}";
        this.lastExecutedQuery = this.searchQuery;
        this.lastExecutedCategory = this.searchCategory;
    }

    private void SetToast(string message)
    {
        this.inlineToast = message;
        this.inlineToastTick = Environment.TickCount64;
        this.onAppliedToast?.Invoke(message);
    }
}
