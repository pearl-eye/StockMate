using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.SpecialWeapons;

namespace StockMate.Windows;

internal sealed partial class OrganizationView
{
    private IReadOnlyDictionary<uint, int>? cachedOwnedQtyForSpecialWeapons;
    private readonly List<SpecialWeaponClassification> cachedOwnedSpecialWeapons = [];

    private IReadOnlyList<SpecialWeaponClassification> GetOwnedSpecialWeapons()
    {
        var map = this.plugin.Inventory.GetOwnedQuantityByItem();
        if (!ReferenceEquals(map, this.cachedOwnedQtyForSpecialWeapons))
        {
            this.cachedOwnedQtyForSpecialWeapons = map;
            this.cachedOwnedSpecialWeapons.Clear();
            var catalog = this.plugin.SpecialWeapons.Catalog;
            foreach (var (itemId, qty) in map)
            {
                if (qty > 0 && catalog.TryClassify(itemId, out var cls))
                {
                    this.cachedOwnedSpecialWeapons.Add(cls);
                }
            }
        }

        return this.cachedOwnedSpecialWeapons;
    }

    private (bool Changed, bool ShouldSave) DrawWhitelistBundleBody(RetainerOrganizationRule rule, float innerWidth)
    {
        var changed = false;
        var shouldSave = false;
        var wlStore = this.plugin.ManualOverrides;
        var chipGap = UiTheme.Scaled(4f);
        var chipPadX = ImGui.GetStyle().FramePadding.X * 2f;
        var ownedSw = this.GetOwnedSpecialWeapons();
        var hasSwSubFilter = rule.IncludeSpecialWeapons
            && (rule.SpecialWeaponGroups.Count > 0 || rule.SpecialWeaponRoles.Count > 0);
        var swSubtitle = hasSwSubFilter
            ? $"已筛选 · 持有 {ownedSw.Count(cls => rule.MatchesSpecialWeapon(cls.Group, cls.Role))} 种"
            : null;

        var (swChg, swSave) = this.DrawSubGroupBox(
            "wl_builtin",
            "内置保护组",
            subtitle: swSubtitle,
            innerWidth,
            canClear: rule.IncludeSpecialWeapons || rule.SpecialWeaponGroups.Count > 0 || rule.SpecialWeaponRoles.Count > 0,
            onSelectAll: null,
            onClear: () =>
            {
                rule.SetSpecialWeaponSelection(false);
                rule.SpecialWeaponGroups.Clear();
                rule.SpecialWeaponRoles.Clear();
            },
            rightEdge =>
            {
                var c = false;
                if (DrawToggleChip($"特殊武器（已持有 {ownedSw.Count} 种）##wlSwToggle", rule.IncludeSpecialWeapons))
                {
                    rule.SetSpecialWeaponSelection(!rule.IncludeSpecialWeapons);
                    c = true;
                }

                if (ImGui.IsItemHovered())
                {
                    var catalogCount = this.plugin.SpecialWeapons.Catalog.TotalKnownItemCount;
                    var catalogNote = catalogCount > 0 ? $"；目录共收录 {catalogCount} 种" : string.Empty;
                    ImGui.SetTooltip($"当前可用库存中已持有 {ownedSw.Count} 种特殊武器或绝境战图腾（含背包、陆行鸟鞍囊与雇员仓库{catalogNote}）。\n选中后可按系列和形态筛选。分仓不会改变特殊武器的保护设置。");
                }

                if (rule.IncludeSpecialWeapons)
                {
                    ImGui.AlignTextToFramePadding();
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "武器系列：");
                    for (var i = 0; i < ItemCategoryTaxonomy.AllSpecialWeaponGroups.Length; i++)
                    {
                        var grp = ItemCategoryTaxonomy.AllSpecialWeaponGroups[i];
                        var label = SpecialWeaponClassification.GetGroupDisplayName(grp);
                        var w = ImGui.CalcTextSize(label).X + chipPadX;
                        if (i == 0 || !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, w, rightEdge, isFirstInRow: false, chipGap))
                        {
                            ImGui.SameLine(0f, chipGap);
                        }

                        var active = rule.SpecialWeaponGroups.Contains(grp);
                        if (DrawToggleChip($"{label}##swGrp_{(int)grp}", active))
                        {
                            if (active) rule.SpecialWeaponGroups.Remove(grp);
                            else { rule.SpecialWeaponGroups.Add(grp); rule.SpecialWeaponGroups.Sort(); }
                            c = true;
                        }
                    }

                    ImGui.AlignTextToFramePadding();
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "物品形态：");
                    for (var i = 0; i < ItemCategoryTaxonomy.AllSpecialWeaponRoles.Length; i++)
                    {
                        var role = ItemCategoryTaxonomy.AllSpecialWeaponRoles[i];
                        var label = ItemCategoryTaxonomy.GetSpecialWeaponRoleDisplayName(role);
                        var w = ImGui.CalcTextSize(label).X + chipPadX;
                        if (i == 0 || !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, w, rightEdge, isFirstInRow: false, chipGap))
                        {
                            ImGui.SameLine(0f, chipGap);
                        }

                        var active = rule.SpecialWeaponRoles.Contains(role);
                        if (DrawToggleChip($"{label}##swRole_{(int)role}", active))
                        {
                            if (active) rule.SpecialWeaponRoles.Remove(role);
                            else { rule.SpecialWeaponRoles.Add(role); rule.SpecialWeaponRoles.Sort(); }
                            c = true;
                        }
                    }
                }

                return (c, c);
            });
        changed |= swChg;
        shouldSave |= swSave;
        ImGui.Spacing();

        var allGroups = wlStore.Groups;
        var selectedCount = allGroups.Count(g => rule.WhitelistGroupIds.Contains(g.GroupId, StringComparer.Ordinal));
        var (grpChg, grpSave) = this.DrawSubGroupBox(
            "wl_custom",
            "白名单分组",
            FormatSubCount(selectedCount, allGroups.Count),
            innerWidth,
            canClear: rule.WhitelistGroupIds.Count > 0,
            onSelectAll: () =>
            {
                foreach (var g in allGroups)
                {
                    if (!rule.WhitelistGroupIds.Contains(g.GroupId, StringComparer.Ordinal))
                    {
                        rule.WhitelistGroupIds.Add(g.GroupId);
                    }
                }
            },
            onClear: () => rule.RemoveWhitelistGroups(),
            rightEdge =>
            {
                var c = false;
                for (var i = 0; i < allGroups.Count; i++)
                {
                    var grp = allGroups[i];
                    var itemCount = wlStore.GetGroupItemCount(grp.GroupId);
                    var label = $"{grp.Name} ({itemCount})";
                    var w = ImGui.CalcTextSize(label).X + chipPadX;
                    if (i > 0 && !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, w, rightEdge, isFirstInRow: false, chipGap))
                    {
                        ImGui.SameLine(0f, chipGap);
                    }

                    var active = rule.WhitelistGroupIds.Contains(grp.GroupId, StringComparer.Ordinal);
                    if (DrawToggleChip($"{label}##wlGrp_{grp.GroupId}", active))
                    {
                        if (active)
                        {
                            rule.RemoveWhitelistGroups(grp.GroupId);
                        }
                        else
                        {
                            rule.WhitelistGroupIds.Add(grp.GroupId);
                        }

                        c = true;
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"可在「白名单」页面调整「{grp.Name}」中的物品。");
                    }
                }

                return (c, c);
            });
        changed |= grpChg;
        shouldSave |= grpSave;

        if (rule.WhitelistMode == WhitelistMatchMode.None)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "请选择分组或特殊武器。其他物品类型仍按原条件匹配。");
            if (ImGui.SmallButton("包含全部白名单与特殊武器##wlMatchAll"u8))
            {
                rule.RequireWhitelistSelection = false;
                changed = true;
                shouldSave = true;
            }
        }

        return (changed, shouldSave);
    }
}
