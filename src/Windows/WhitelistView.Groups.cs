using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Rules;
using StockMate.SpecialWeapons;

namespace StockMate.Windows;

internal sealed partial class WhitelistView
{
    private const string CreateGroupPopupId = "新建白名单组###StockMateWlCreateGroupModal";
    private const string RenameGroupPopupId = "重命名白名单组###StockMateWlRenameGroupModal";
    private const string DeleteGroupPopupId = "确认删除白名单组？###StockMateWlDeleteGroupModal";

    private string activeGroupFilterId = string.Empty;
    private bool requestCreateGroupPopup;
    private bool createGroupPopupOpen;
    private string createGroupNameInput = string.Empty;

    private bool requestRenameGroupPopup;
    private bool renameGroupPopupOpen;
    private string renameTargetGroupId = string.Empty;
    private string renameGroupNameInput = string.Empty;

    private bool requestDeleteGroupPopup;
    private bool deleteGroupPopupOpen;
    private string deleteTargetGroupId = string.Empty;

    private string specialWeaponSearchText = string.Empty;
    private int specialWeaponGroupFilter = -1;

    private bool IsViewingSpecialWeaponsGroup =>
        string.Equals(this.activeGroupFilterId, BuiltInWhitelistGroups.SpecialWeaponsGroupId, StringComparison.Ordinal);

    private bool IsViewingCustomGroup =>
        !string.IsNullOrEmpty(this.activeGroupFilterId) && !this.IsViewingSpecialWeaponsGroup;

    private void DrawWhitelistGroupsSidebar(ManualOverrideStore store)
    {
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("+ 新建白名单组##wlNewGroupBtn", new Vector2(-1f, 0f)))
        {
            this.createGroupNameInput = string.Empty;
            this.requestCreateGroupPopup = true;
            this.createGroupPopupOpen = true;
        }

        UiFormat.PopButtonStyle();
        ImGui.Spacing();

        // 全部白名单总览
        var isAllSelected = string.IsNullOrEmpty(this.activeGroupFilterId);
        if (DrawSidebarGroupRow("wlGrpAll", "全部白名单", store.Count, isAllSelected))
        {
            this.SelectActiveGroup(string.Empty);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 内置保护组：特殊武器
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "内置保护组");
        var ownedSwCount = this.CountOwnedSpecialWeapons();
        var swProtOn = this.plugin.Configuration.AutoProtectSpecialWeapons;
        var swSelected = this.IsViewingSpecialWeaponsGroup;
        Vector4? swColor = swProtOn ? (swSelected ? UiFormat.ColorGold : UiFormat.ColorAccent) : null;
        if (DrawSidebarGroupRow("wlGrpSw", "特殊武器", ownedSwCount, swSelected, swColor))
        {
            this.SelectActiveGroup(BuiltInWhitelistGroups.SpecialWeaponsGroupId);
        }

        if (ImGui.IsItemHovered())
        {
            var totalSw = this.plugin.SpecialWeapons.Catalog.TotalKnownItemCount;
            ImGui.SetTooltip(
                $"内置特殊武器保护组（共收录 {totalSw} 项，当前库存持有 {ownedSwCount} 项）\n"
                + $"自动防卖保护：{(swProtOn ? "已开启" : "已关闭")}\n"
                + "可在分仓规则「1. 物品类型 → 白名单与保护组 → 特殊武器」直接按组归仓。");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 自定义白名单组
        var groups = store.Groups;
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"自定义白名单组 ({groups.Count})");
        int? pendingMoveFrom = null;
        int? pendingMoveTo = null;

        for (var i = 0; i < groups.Count; i++)
        {
            var grp = groups[i];
            var count = store.GetGroupItemCount(grp.GroupId);
            var isSelected = string.Equals(this.activeGroupFilterId, grp.GroupId, StringComparison.Ordinal);
            ImGui.PushID(grp.GroupId);

            if (DrawSidebarGroupRow("wlGrpItem", grp.Name, count, isSelected))
            {
                this.SelectActiveGroup(grp.GroupId);
            }

            if (ImGui.BeginPopupContextItem("##wlGrpCtx"u8))
            {
                if (ImGui.MenuItem("重命名##ctxRen"u8))
                {
                    this.OpenRenameGroupModal(grp);
                }

                if (i > 0 && ImGui.MenuItem("上移##ctxUp"u8))
                {
                    pendingMoveFrom = i;
                    pendingMoveTo = i - 1;
                }

                if (i < groups.Count - 1 && ImGui.MenuItem("下移##ctxDn"u8))
                {
                    pendingMoveFrom = i;
                    pendingMoveTo = i + 1;
                }

                if (!grp.IsDefault)
                {
                    ImGui.Separator();
                    if (ImGui.MenuItem("删除分组##ctxDel"u8))
                    {
                        this.OpenDeleteGroupModal(grp.GroupId);
                    }
                }

                ImGui.EndPopup();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"{grp.Name}（{count} 种物品）\n右键可重命名、调整顺序{(grp.IsDefault ? string.Empty : "或删除分组")}。");
            }

            ImGui.PopID();
        }

        if (pendingMoveFrom.HasValue && pendingMoveTo.HasValue
            && store.MoveGroup(pendingMoveFrom.Value, pendingMoveTo.Value))
        {
            this.plugin.SaveConfiguration();
        }
    }

    private static bool DrawSidebarGroupRow(string id, string name, int count, bool selected, Vector4? textColor = null)
    {
        var countText = $"({count})";
        var availX = ImGui.GetContentRegionAvail().X;
        var countWidth = ImGui.CalcTextSize(countText).X;
        var padLeft = UiTheme.Scaled(4f);
        var padRight = UiTheme.Scaled(8f);
        var maxNameWidth = MathF.Max(UiTheme.Scaled(40f), availX - countWidth - padLeft - padRight - UiTheme.Scaled(8f));
        var displayName = TruncateSidebarText(name, maxNameWidth);

        var clicked = ImGui.Selectable($"##{id}", selected, ImGuiSelectableFlags.None, new Vector2(0f, 0f));
        var itemMin = ImGui.GetItemRectMin();
        var itemMax = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        var textY = itemMin.Y + MathF.Max(0f, ((itemMax.Y - itemMin.Y) - ImGui.GetTextLineHeight()) * 0.5f);
        var nameCol = ImGui.ColorConvertFloat4ToU32(textColor ?? (selected ? UiFormat.ColorGold : UiFormat.ColorTextSoft));
        var countCol = ImGui.ColorConvertFloat4ToU32(UiFormat.ColorMuted);
        draw.AddText(new Vector2(itemMin.X + padLeft, textY), nameCol, displayName);
        draw.AddText(new Vector2(MathF.Max(itemMin.X + padLeft, itemMax.X - countWidth - padRight), textY), countCol, countText);
        return clicked;
    }

    private static string TruncateSidebarText(string text, float maxWidth)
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

    private void SelectActiveGroup(string groupId)
    {
        if (string.Equals(this.activeGroupFilterId, groupId, StringComparison.Ordinal))
        {
            return;
        }

        this.activeGroupFilterId = groupId;
        this.selectedItemIds.Clear();
        this.selectionRevision++;
        this.hasVisibleCache = false;
    }

    private void DrawActiveCustomGroupHeader(ManualOverrideStore store)
    {
        var grp = store.FindGroup(this.activeGroupFilterId);
        if (grp is null)
        {
            this.activeGroupFilterId = string.Empty;
            return;
        }

        var count = store.GetGroupItemCount(grp.GroupId);
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, grp.Name);
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"· {count} 项");

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.PushGoldButtonStyle();
        if (ImGui.SmallButton("+ 添加物品##grpAddItems"u8))
        {
            this.itemSearchModal.SetTargetGroup(grp.GroupId);
            this.requestedSubTab = 2;
        }

        UiFormat.PopButtonStyle();

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.SmallButton("重命名##grpRenameBtn"u8))
        {
            this.OpenRenameGroupModal(grp);
        }

        if (!grp.IsDefault)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.PushDangerButtonStyle();
            if (ImGui.SmallButton("删除##grpDeleteBtn"u8))
            {
                this.OpenDeleteGroupModal(grp.GroupId);
            }

            UiFormat.PopButtonStyle();
        }

        ImGui.Separator();
    }

    private void DrawBuiltInSpecialWeaponsPane()
    {
        var catalog = this.plugin.SpecialWeapons.Catalog;
        var ownedMap = this.GetOwnedMapCached();
        var autoProtect = this.plugin.Configuration.AutoProtectSpecialWeapons;

        UiFormat.DrawColoredText(UiFormat.ColorGold, "特殊武器（内置保护组）");
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"目录共 {catalog.Data.Series.Count} 个系列 · {catalog.TotalKnownItemCount} 项");

        if (ImGui.Checkbox("开启特殊武器默认保护（库存页自动禁止售卖与丢弃）##wlSwAutoProt"u8, ref autoProtect))
        {
            this.plugin.Configuration.AutoProtectSpecialWeapons = autoProtect;
            this.plugin.SaveConfiguration();
            this.ShowToast(autoProtect ? "已开启特殊武器默认保护。" : "已关闭特殊武器默认保护。");
        }

        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorMuted,
            "所有内置特殊武器（原版、骑士副盾、复刻品、绝本低保图腾）均由插件自动识别，无需手动逐把加入。前往「分仓整理 → 1. 物品类型 → 白名单与保护组 → 特殊武器」即可将其单独归仓。");
        ImGui.Spacing();

        // 筛选行：搜索 + 系列分组
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(190f));
        ImGui.InputTextWithHint("##wlSwSearch"u8, "武器名、系列名或 ID…"u8, ref this.specialWeaponSearchText, 64);

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("分组：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(160f));
        var grpLabel = this.specialWeaponGroupFilter < 0
            ? "全部系列分组"
            : SpecialWeaponClassification.GetGroupDisplayName((SpecialWeaponSeriesGroup)this.specialWeaponGroupFilter);
        if (ImGui.BeginCombo("##wlSwGrpFilter"u8, grpLabel))
        {
            if (ImGui.Selectable("全部系列分组##swAll", this.specialWeaponGroupFilter < 0))
            {
                this.specialWeaponGroupFilter = -1;
            }

            foreach (var grp in ItemCategoryTaxonomy.AllSpecialWeaponGroups)
            {
                if (ImGui.Selectable($"{SpecialWeaponClassification.GetGroupDisplayName(grp)}##swOpt_{(int)grp}", this.specialWeaponGroupFilter == (int)grp))
                {
                    this.specialWeaponGroupFilter = (int)grp;
                }
            }

            ImGui.EndCombo();
        }

        var term = this.specialWeaponSearchText.Trim();
        var ownedSpecials = new List<(uint ItemId, string Name, uint IconId, SpecialWeaponClassification Cls, int Qty)>();
        foreach (var (itemId, qty) in ownedMap)
        {
            if (qty <= 0 || !catalog.TryClassify(itemId, out var cls))
            {
                continue;
            }

            if (this.specialWeaponGroupFilter >= 0 && (int)cls.Group != this.specialWeaponGroupFilter)
            {
                continue;
            }

            var meta = this.plugin.Inventory.GetItemMetadata(itemId);
            var name = UiFormat.ResolveItemDisplayName(itemId, meta.Name);
            if (term.Length > 0
                && !name.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !cls.SeriesName.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !cls.StageName.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !itemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal))
            {
                continue;
            }

            ownedSpecials.Add((itemId, name, meta.IconId, cls, qty));
        }

        ownedSpecials.Sort(static (a, b) =>
        {
            var cmp = a.Cls.Group.CompareTo(b.Cls.Group);
            if (cmp != 0) return cmp;
            cmp = a.Cls.SeriesKind.CompareTo(b.Cls.SeriesKind);
            if (cmp != 0) return cmp;
            return StringComparer.CurrentCulture.Compare(a.Name, b.Name);
        });

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"当前库存持有 {ownedSpecials.Count} 种");
        ImGui.Separator();

        if (ownedSpecials.Count == 0)
        {
            ImGui.Spacing();
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "当前已扫描库存中没有符合条件的特殊武器或绝本低保图腾。");
            return;
        }

        var swAvail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(180f), swAvail.Y);
        var swInnerWidth = MathF.Max(swAvail.X, UiTheme.Scaled(680f));
        if (!ImGui.BeginTable(
                "StockMateWlSpecialWeaponsTableV2"u8,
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
                swInnerWidth))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("武器 / 图腾"u8, ImGuiTableColumnFlags.WidthStretch, 1.35f);
        ImGui.TableSetupColumn("系列分组"u8, ImGuiTableColumnFlags.WidthStretch, 0.90f);
        ImGui.TableSetupColumn("系列与阶段"u8, ImGuiTableColumnFlags.WidthStretch, 1.35f);
        ImGui.TableSetupColumn("形态"u8, ImGuiTableColumnFlags.WidthStretch, 0.75f);
        ImGui.TableSetupColumn("持有 / 状态"u8, ImGuiTableColumnFlags.WidthStretch, 0.85f);
        ImGui.TableHeadersRow();

        for (var i = 0; i < ownedSpecials.Count; i++)
        {
            var (itemId, name, iconId, cls, qty) = ownedSpecials[i];
            ImGui.TableNextRow();
            ImGui.PushID((int)itemId);

            ImGui.TableNextColumn();
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, iconId, false, 18f);
            UiFormat.TryCopyItemNameOnClick(name);
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(UiFormat.ColorGold, name);
            UiFormat.TryCopyItemNameOnClick(name);

            ImGui.TableNextColumn();
            UiFormat.DrawColoredText(UiFormat.ColorTextSoft, SpecialWeaponClassification.GetGroupDisplayName(cls.Group));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(cls.FormatFullClassification());

            ImGui.TableNextColumn();
            var roleLabel = ItemCategoryTaxonomy.GetSpecialWeaponRoleDisplayName(ItemCategoryTaxonomy.MapSpecialWeaponRole(cls.Role));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, roleLabel);

            ImGui.TableNextColumn();
            var prot = this.plugin.IsItemProtected(itemId);
            UiFormat.DrawColoredText(
                prot ? UiFormat.ColorSuccess : UiFormat.ColorMuted,
                $"×{qty} · {(prot ? "受保护" : "未保护")}");

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private int CountOwnedSpecialWeapons()
    {
        var catalog = this.plugin.SpecialWeapons.Catalog;
        var ownedMap = this.GetOwnedMapCached();
        var count = 0;
        foreach (var (itemId, qty) in ownedMap)
        {
            if (qty > 0 && catalog.IsSpecialWeapon(itemId))
            {
                count++;
            }
        }

        return count;
    }

    private void OpenRenameGroupModal(WhitelistGroupDefinition grp)
    {
        this.renameTargetGroupId = grp.GroupId;
        this.renameGroupNameInput = grp.Name;
        this.requestRenameGroupPopup = true;
        this.renameGroupPopupOpen = true;
    }

    private void OpenDeleteGroupModal(string groupId)
    {
        this.deleteTargetGroupId = groupId;
        this.requestDeleteGroupPopup = true;
        this.deleteGroupPopupOpen = true;
    }

    private void DrawGroupCrudModals(ManualOverrideStore store)
    {
        // 新建分组
        if (this.requestCreateGroupPopup)
        {
            ImGui.OpenPopup(CreateGroupPopupId);
            this.requestCreateGroupPopup = false;
        }

        if (ImGui.BeginPopupModal(CreateGroupPopupId, ref this.createGroupPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("请输入新白名单组名称（最多 36 字）：");
            ImGui.SetNextItemWidth(UiTheme.Scaled(280f));
            var submitted = ImGui.InputTextWithHint("##wlNewGrpName"u8, "例如：零式爆发药、潜水艇修船…"u8, ref this.createGroupNameInput, 36, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.Spacing();

            var valid = !string.IsNullOrWhiteSpace(this.createGroupNameInput);
            ImGui.BeginDisabled(!valid);
            UiFormat.PushGoldButtonStyle();
            if (ImGui.Button("创建##wlNewGrpOk"u8, new Vector2(UiTheme.Scaled(120f), 0f)) || (submitted && valid))
            {
                var created = store.CreateGroup(this.createGroupNameInput);
                this.plugin.SaveConfiguration();
                this.SelectActiveGroup(created.GroupId);
                this.ShowToast($"已创建白名单组「{created.Name}」。");
                this.createGroupPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();

            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            if (ImGui.Button("取消##wlNewGrpCancel"u8, new Vector2(UiTheme.Scaled(100f), 0f)))
            {
                this.createGroupPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
            ImGui.EndPopup();
        }

        // 重命名分组
        if (this.requestRenameGroupPopup)
        {
            ImGui.OpenPopup(RenameGroupPopupId);
            this.requestRenameGroupPopup = false;
        }

        if (ImGui.BeginPopupModal(RenameGroupPopupId, ref this.renameGroupPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("修改白名单组名称（最多 36 字）：");
            ImGui.SetNextItemWidth(UiTheme.Scaled(280f));
            var submitted = ImGui.InputText("##wlRenGrpName"u8, ref this.renameGroupNameInput, 36, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.Spacing();

            var valid = !string.IsNullOrWhiteSpace(this.renameGroupNameInput);
            ImGui.BeginDisabled(!valid);
            UiFormat.PushGoldButtonStyle();
            if (ImGui.Button("保存##wlRenGrpOk"u8, new Vector2(UiTheme.Scaled(120f), 0f)) || (submitted && valid))
            {
                if (store.RenameGroup(this.renameTargetGroupId, this.renameGroupNameInput))
                {
                    this.plugin.SaveConfiguration();
                    this.ShowToast($"已重命名为「{this.renameGroupNameInput.Trim()}」。");
                }

                this.renameGroupPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();

            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            if (ImGui.Button("取消##wlRenGrpCancel"u8, new Vector2(UiTheme.Scaled(100f), 0f)))
            {
                this.renameGroupPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
            ImGui.EndPopup();
        }

        // 删除分组
        if (this.requestDeleteGroupPopup)
        {
            ImGui.OpenPopup(DeleteGroupPopupId);
            this.requestDeleteGroupPopup = false;
        }

        if (ImGui.BeginPopupModal(DeleteGroupPopupId, ref this.deleteGroupPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            var target = store.FindGroup(this.deleteTargetGroupId);
            if (target is null || target.IsDefault)
            {
                this.deleteGroupPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }
            else
            {
                var count = store.GetGroupItemCount(target.GroupId);
                UiFormat.DrawColoredText(UiFormat.ColorDanger, $"确认删除白名单组「{target.Name}」？");
                ImGui.Spacing();
                ImGui.TextWrapped($"该分组当前包含 {count} 种物品。删除后，仅属于此分组的物品将解除永久保护；同时属于其他分组的物品会继续保留保护。");
                ImGui.Spacing();

                UiFormat.PushDangerButtonStyle();
                if (ImGui.Button("确认删除##wlDelGrpOk"u8, new Vector2(UiTheme.Scaled(120f), 0f)))
                {
                    if (store.DeleteGroup(target.GroupId))
                    {
                        this.plugin.SaveConfiguration();
                        if (string.Equals(this.activeGroupFilterId, target.GroupId, StringComparison.Ordinal))
                        {
                            this.SelectActiveGroup(string.Empty);
                        }

                        this.ShowToast($"已删除白名单组「{target.Name}」。");
                    }

                    this.deleteGroupPopupOpen = false;
                    ImGui.CloseCurrentPopup();
                }

                UiFormat.PopButtonStyle();

                ImGui.SameLine(0f, UiTheme.Scaled(8f));
                if (ImGui.Button("取消##wlDelGrpCancel"u8, new Vector2(UiTheme.Scaled(100f), 0f)))
                {
                    this.deleteGroupPopupOpen = false;
                    ImGui.CloseCurrentPopup();
                }
            }

            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
            ImGui.EndPopup();
        }
    }
}
