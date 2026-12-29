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
    private (bool Changed, bool ShouldSave) DrawWhitelistBundleBody(RetainerOrganizationRule rule, float innerWidth)
    {
        var changed = false;
        var shouldSave = false;
        var wlStore = this.plugin.ManualOverrides;
        var chipGap = UiTheme.Scaled(4f);
        var chipPadX = ImGui.GetStyle().FramePadding.X * 2f;

        // 1. 内置保护组（特殊武器）
        var swState = this.plugin.Configuration.AutoProtectSpecialWeapons ? "自动防卖保护已开" : "自动防卖保护已关";
        var (swChg, swSave) = this.DrawSubGroupBox(
            "wl_builtin",
            "内置保护组",
            swState,
            innerWidth,
            canClear: rule.IncludeSpecialWeapons || rule.SpecialWeaponGroups.Count > 0 || rule.SpecialWeaponRoles.Count > 0,
            onSelectAll: null,
            onClear: () =>
            {
                rule.IncludeSpecialWeapons = false;
                rule.SpecialWeaponGroups.Clear();
                rule.SpecialWeaponRoles.Clear();
            },
            rightEdge =>
            {
                var c = false;
                var totalSw = this.plugin.SpecialWeapons.Catalog.TotalKnownItemCount;
                if (DrawToggleChip($"特殊武器（{totalSw} 项）##wlSwToggle", rule.IncludeSpecialWeapons))
                {
                    rule.IncludeSpecialWeapons = !rule.IncludeSpecialWeapons;
                    c = true;
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("涵盖插件内置全部 25 个特殊武器系列（绝境战、战斗成长武器、生产采集工具、深层迷宫与蛮神武器、其他稀有武器）。启用后可在下方进一步按系列分组与形态筛选。");
                }

                if (rule.IncludeSpecialWeapons)
                {
                    ImGui.AlignTextToFramePadding();
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "系列分组：");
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

        // 2. 自定义白名单组
        var allGroups = wlStore.Groups;
        var selectedCount = allGroups.Count(g => rule.WhitelistGroupIds.Contains(g.GroupId, StringComparer.Ordinal));
        var (grpChg, grpSave) = this.DrawSubGroupBox(
            "wl_custom",
            "自定义白名单组",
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
            onClear: () => rule.WhitelistGroupIds.Clear(),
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
                            rule.WhitelistGroupIds.RemoveAll(id => string.Equals(id, grp.GroupId, StringComparison.Ordinal));
                        }
                        else
                        {
                            rule.WhitelistGroupIds.Add(grp.GroupId);
                        }

                        c = true;
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"白名单组「{grp.Name}」，当前包含 {itemCount} 种物品。\n若不同规则选中了含相同物品的白名单组，排在前面的规则优先命中并会显示冲突提醒。");
                    }
                }

                return (c, c);
            });
        changed |= grpChg;
        shouldSave |= grpSave;

        return (changed, shouldSave);
    }

    private string BuildWhitelistBundleStatusText(RetainerOrganizationRule rule)
    {
        if (!rule.IncludeSpecialWeapons && rule.WhitelistGroupIds.Count == 0)
        {
            return "未细选分组，匹配全部白名单与特殊武器";
        }

        var parts = new List<string>();
        if (rule.IncludeSpecialWeapons)
        {
            parts.Add(rule.SpecialWeaponGroups.Count > 0 ? $"特殊武器（{rule.SpecialWeaponGroups.Count} 个系列组）" : "特殊武器");
        }

        if (rule.WhitelistGroupIds.Count > 0)
        {
            var names = rule.WhitelistGroupIds.Select(this.plugin.ManualOverrides.GetGroupName).Take(3).ToList();
            parts.Add(rule.WhitelistGroupIds.Count > 3
                ? $"{string.Join("、", names)} 等 {rule.WhitelistGroupIds.Count} 组"
                : string.Join("、", names));
        }

        return string.Join(" · ", parts);
    }
}
