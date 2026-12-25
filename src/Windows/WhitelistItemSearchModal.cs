using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;

namespace StockMate.Windows;

/// <summary>
/// 【白名单 → 全物品搜索添加】全屏嵌入式面板：
/// 支持检索游戏全量物品库（无论当前库存是否持有），可直接按名称/ID 批量加白，
/// 或针对任意食物、爆发药、装备一键递归展开其全部制作材料加入白名单。
/// </summary>
internal sealed class WhitelistItemSearchModal
{
    private const int MaxSearchResults = 250;

    private readonly Plugin plugin;
    private readonly Action<string>? onAppliedToast;

    private string searchQuery = string.Empty;
    private CatalogSearchCategory searchCategory = CatalogSearchCategory.All;
    private string customNoteText = string.Empty;
    private string lastExecutedQuery = "\0";
    private CatalogSearchCategory lastExecutedCategory = (CatalogSearchCategory)(-1);
    private List<CatalogItemEntry> searchResults = [];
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

    public WhitelistItemSearchModal(Plugin plugin, Action<string>? onAppliedToast = null)
    {
        this.plugin = plugin;
        this.onAppliedToast = onAppliedToast;
    }

    public void SelectCategory(CatalogSearchCategory category)
    {
        this.searchCategory = category;
        this.expandingTarget = null;
        this.lastExecutedQuery = "\0";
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
        var totalCatalogCount = this.plugin.Knowledge.GetCatalogItemCount();
        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorTextSoft,
            $"检索游戏全量物品库（共 {totalCatalogCount} 种，含当前库存未持有物品）。可直接批量加白，或对任意食物、爆发药、装备点击“加配方材料”一键锁定全部递归原料。");
        ImGui.Spacing();

        // 第 1 行：唯一搜索框 + 分类快捷切换 + 可选统一备注
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("全库搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(260f));
        ImGui.InputTextWithHint("##catSearchInput"u8, "名称、空格分词或物品 ID（如 玉米片 / 5395）"u8, ref this.searchQuery, 128);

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
        this.DrawCategoryPill("装备", CatalogSearchCategory.CraftableGear);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        this.DrawCategoryPill("可制作成品", CatalogSearchCategory.CraftableOutputs);

        // 第 2 行：可选备注 + 快捷勾选与命中统计
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("附带备注：");
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(190f));
        ImGui.InputTextWithHint("##catCustomNote"u8, "可选，如：零式常用食物"u8, ref this.customNoteText, 64);

        this.EnsureSearchResultsUpdated();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        if (ImGui.SmallButton("全选当前结果##catSelAll"u8))
        {
            foreach (var item in this.searchResults)
            {
                this.checkedItemIds.Add(item.ItemId);
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("清空勾选##catSelClr"u8))
        {
            this.checkedItemIds.Clear();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"显示 {this.searchResults.Count} 条{(this.searchResults.Count >= MaxSearchResults ? "（已达单次展示上限，可输入关键词缩小范围）" : string.Empty)}");

        ImGui.Separator();

        var store = this.plugin.ManualOverrides;
        var ownedMap = this.plugin.Inventory.GetOwnedQuantityByItem();
        var tableHeight = MathF.Max(UiTheme.Scaled(200f), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(38f));

        if (ImGui.BeginTable(
                "StockMateCatalogSearchTableV2"u8,
                6,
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
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(46f));
            ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(232f));
            ImGui.TableSetupColumn("分类 / 装等"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(134f));
            ImGui.TableSetupColumn("当前库存"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(86f));
            ImGui.TableSetupColumn("白名单"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(66f));
            ImGui.TableSetupColumn("快捷操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(180f));
            ImGui.TableHeadersRow();

            foreach (var item in this.searchResults)
            {
                ImGui.TableNextRow();
                ImGui.PushID((int)item.ItemId);

                // 1. 勾选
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

                // 2. 物品图标与名称
                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, item.IconId, false, 18f);
                UiFormat.TryCopyItemNameOnClick(item.Name);
                var iconHovered = ImGui.IsItemHovered();
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                ImGui.AlignTextToFramePadding();
                var isProtected = store.IsProtected(item.ItemId);
                if (isProtected)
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
                    var craftHint = item.IsCraftable ? "\n可制作成品（可点击右侧“加配方材料”一键锁定全部原料）" : string.Empty;
                    ImGui.SetTooltip($"{item.Name}\n物品 ID：{item.ItemId} | 品级：i{item.ItemLevel}{(item.EquipLevel > 0 ? $" | 装备等级：Lv.{item.EquipLevel}" : string.Empty)}{craftHint}\n左键点击复制全称");
                }

                // 3. 分类 / 装等
                ImGui.TableNextColumn();
                var catText = item.ItemLevel > 0
                    ? $"{item.UiCategoryName} · i{item.ItemLevel}"
                    : item.UiCategoryName;
                UiFormat.DrawColoredText(UiFormat.ColorMuted, catText);

                // 4. 当前库存
                ImGui.TableNextColumn();
                if (ownedMap.TryGetValue(item.ItemId, out var qty) && qty > 0)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"持有 ×{qty}");
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "未持有");
                }

                // 5. 白名单状态
                ImGui.TableNextColumn();
                if (isProtected)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, "已保护");
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "-");
                }

                // 6. 快捷操作
                ImGui.TableNextColumn();
                ImGui.BeginDisabled(isProtected);
                if (ImGui.SmallButton(isProtected ? "已保护##catAdd"u8 : "加白##catAdd"u8))
                {
                    var (newly, _, notesUpd) = store.AddProtectedRangeWithNote([item.ItemId], this.customNoteText);
                    if (newly > 0 || notesUpd > 0)
                    {
                        this.plugin.SaveConfiguration();
                    }

                    this.SetToast($"已将【{item.Name}】加入永久保护白名单。");
                }

                ImGui.EndDisabled();

                if (item.IsCraftable)
                {
                    ImGui.SameLine(0f, UiTheme.Scaled(6f));
                    UiFormat.PushGoldButtonStyle();
                    if (ImGui.SmallButton("加配方材料…##catExp"u8))
                    {
                        this.OpenRecipeExpandView(item);
                    }

                    UiFormat.PopButtonStyle();
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"展开【{item.Name}】所需的全部直接原料与子配方递归材料，预览后一键加入白名单。");
                    }
                }

                ImGui.PopID();
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();

        // 底部操作栏
        var selectedCount = this.checkedItemIds.Count;
        ImGui.BeginDisabled(selectedCount == 0);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button($"将已勾选物品加入白名单（{selectedCount} 种）##catBatchAdd"))
        {
            var (newly, already, notesUpd) = store.AddProtectedRangeWithNote(this.checkedItemIds.ToList(), this.customNoteText);
            if (newly > 0 || notesUpd > 0)
            {
                this.plugin.SaveConfiguration();
            }

            this.checkedItemIds.Clear();
            this.SetToast(newly > 0
                ? $"已批量加入永久保护白名单：{newly} 种{(already > 0 ? $"（另有 {already} 种已在白名单中）" : string.Empty)}。"
                : $"所选 {already} 种物品均已在永久保护白名单中。");
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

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
        if (ImGui.Button("← 返回全物品搜索"u8))
        {
            this.expandingTarget = null;
            return;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawGameIcon(this.plugin.TextureProvider, target.IconId, false, 20f);
        UiFormat.TryCopyItemNameOnClick(target.Name);
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"配方材料递归展开：{target.Name}（{target.UiCategoryName} · i{target.ItemLevel}）");
        UiFormat.TryCopyItemNameOnClick(target.Name);
        ImGui.Separator();

        var optChanged = false;
        if (ImGui.Checkbox("递归展开子配方原料##expSub"u8, ref this.expandIncludeSubRecipes))
        {
            if (!this.expandIncludeSubRecipes)
            {
                this.expandLeafOnly = false;
            }

            optChanged = true;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.BeginDisabled(!this.expandIncludeSubRecipes);
        if (ImGui.Checkbox("仅底层原料（跳过半成品）##expLeaf"u8, ref this.expandLeafOnly))
        {
            optChanged = true;
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox($"同时保护【{target.Name}】本身##expSelf", ref this.expandAlsoProtectSelf);
        UiFormat.TryCopyItemNameOnClick(target.Name);

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox("附加配方备注##expNote"u8, ref this.expandAppendNote);

        if (optChanged)
        {
            this.RebuildExpandedList(target);
        }

        var store = this.plugin.ManualOverrides;
        var ownedMap = this.plugin.Inventory.GetOwnedQuantityByItem();

        if (ImGui.SmallButton("全选##expSelAll"u8))
        {
            foreach (var mat in this.expandedMaterials)
            {
                this.checkedExpandedIds.Add(mat.ItemId);
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("仅选未保护##expSelUnprot"u8))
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
        if (ImGui.SmallButton("清空##expSelClr"u8))
        {
            this.checkedExpandedIds.Clear();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"共展开 {this.expandedMaterials.Count} 种制作材料（已选 {this.checkedExpandedIds.Count} 种）");
        ImGui.Separator();

        var tableHeight = MathF.Max(UiTheme.Scaled(200f), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(38f));
        if (ImGui.BeginTable(
                "StockMateSingleRecipeExpandTableV2"u8,
                5,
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
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(48f));
            ImGui.TableSetupColumn("材料"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(250f));
            ImGui.TableSetupColumn("层级角色"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(120f));
            ImGui.TableSetupColumn("当前库存"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(100f));
            ImGui.TableSetupColumn("白名单"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(86f));
            ImGui.TableHeadersRow();

            foreach (var mat in this.expandedMaterials)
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
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "待添加");
                }

                ImGui.PopID();
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();

        var idsToApply = this.expandedMaterials
            .Where(m => this.checkedExpandedIds.Contains(m.ItemId))
            .Select(static m => m.ItemId)
            .ToList();
        if (this.expandAlsoProtectSelf && !idsToApply.Contains(target.ItemId))
        {
            idsToApply.Add(target.ItemId);
        }

        ImGui.BeginDisabled(idsToApply.Count == 0);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button($"一键将所需材料加入白名单（{idsToApply.Count} 种）##expApplyBtn"))
        {
            var noteTag = this.expandAppendNote
                ? (string.IsNullOrWhiteSpace(this.customNoteText) ? $"配方：{target.Name}" : this.customNoteText.Trim())
                : null;
            var (newly, already, notesUpd) = store.AddProtectedRangeWithNote(idsToApply, noteTag);
            if (newly > 0 || notesUpd > 0)
            {
                this.plugin.SaveConfiguration();
            }

            this.SetToast(newly > 0
                ? $"已将【{target.Name}】的 {newly} 种所需材料加入永久保护白名单{(already > 0 ? $"（另有 {already} 种已在白名单）" : string.Empty)}。"
                : $"【{target.Name}】所选 {already} 种材料均已在永久保护白名单中。");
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
