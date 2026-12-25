using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Achievements;

namespace StockMate.Windows;

internal sealed partial class AchievementArmoireView
{
    private void DrawTable(
        List<AchievementRewardStatus> visible,
        AchievementArmoireReport report,
        AchievementArmoireService service)
    {
        if (visible.Count == 0)
        {
            var emptyText = report.CompletedCount == 0
                ? "达成带有道具奖励的成就后，可在这里查看奖励。"
                : report.ActionableCount == 0
                    && this.statusFilter == StatusFilterAllActionable
                    && this.scopeFilter == ScopeFilterAll
                    && this.kindFilter == 0
                    && string.IsNullOrEmpty(this.repurchaseShopFilter)
                    && this.searchText.Trim().Length == 0
                    ? "所有已达成的成就奖励均已处理完毕。"
                    : "请调整筛选条件，查看更多成就。";
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, emptyText);
            return;
        }

        var tableHeight = MathF.Max(UiTheme.Scaled(200f), ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateAchievementArmoireTable"u8,
                7,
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
        ImGui.TableSetupColumn("状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(96f));
        ImGui.TableSetupColumn("奖励道具"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(196f));
        ImGui.TableSetupColumn("成就"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(162f));
        ImGui.TableSetupColumn("分类"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(112f));
        ImGui.TableSetupColumn("当前持有"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(132f));
        ImGui.TableSetupColumn("处理建议 / 回购信息"u8, ImGuiTableColumnFlags.WidthStretch, 240f);
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(56f));
        ImGui.TableHeadersRow();

        if (this.groupRepurchaseByShop)
        {
            var grouped = visible
                .Where(static s => s.Entry.CanRepurchase)
                .GroupBy(static s => s.Entry.RepurchaseShopName!, StringComparer.Ordinal)
                .OrderBy(static g => g.Key, StringComparer.CurrentCulture)
                .ToList();
            var nonRepurchasable = visible.Where(static s => !s.Entry.CanRepurchase).ToList();

            foreach (var shopGroup in grouped)
            {
                var groupItems = shopGroup.ToList();
                var missingItems = groupItems.Where(static s => s.State == AchievementRewardState.ClaimedMissing).ToList();
                var missingGil = missingItems.Sum(static s => (long)s.Entry.RepurchasePrice);
                var totalGil = groupItems.Sum(static s => (long)s.Entry.RepurchasePrice);
                var summaryText = missingItems.Count > 0
                    ? $"待回购 {missingItems.Count} 项（小计 {UiFormat.FormatGil(missingGil)}） / 共 {groupItems.Count} 项"
                    : $"共 {groupItems.Count} 项（回购参考总价 {UiFormat.FormatGil(totalGil)}）";

                DrawShopGroupHeaderRow($"失物管理人 · {shopGroup.Key}", summaryText);
                foreach (var status in groupItems)
                {
                    this.DrawStatusRow(status, service);
                }
            }

            if (nonRepurchasable.Count > 0)
            {
                DrawShopGroupHeaderRow("其他奖励", $"共 {nonRepurchasable.Count} 项");
                foreach (var status in nonRepurchasable)
                {
                    this.DrawStatusRow(status, service);
                }
            }
        }
        else
        {
            foreach (var status in visible)
            {
                this.DrawStatusRow(status, service);
            }
        }

        ImGui.EndTable();
    }

    private static void DrawShopGroupHeaderRow(string title, string summary)
    {
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(
            ImGuiTableBgTarget.RowBg0,
            UiTheme.RgbU32(UiTheme.Current.Active, UiTheme.Current.IsLight ? 0.25f : 0.30f));
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(UiFormat.ColorGold, "商店分组");
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(UiFormat.ColorGold, title);
        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(UiFormat.ColorGoldMuted, summary);
        ImGui.TableNextColumn();
    }

    private void DrawStatusRow(AchievementRewardStatus status, AchievementArmoireService service)
    {
        var entry = status.Entry;
        ImGui.TableNextRow();
        ImGui.PushID((int)entry.AchievementId);

        // 1. 状态
        ImGui.TableNextColumn();
        UiFormat.DrawColoredText(GetStateColor(status.State), GetStateLabel(status));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(GetStateTooltip(status));
        }

        // 2. 奖励道具（图标 + 道具名 + 收藏柜/类型标注）
        ImGui.TableNextColumn();
        UiFormat.DrawGameIcon(this.plugin.TextureProvider, entry.ItemIconId, false, 18f);
        UiFormat.TryCopyItemNameOnClick(entry.ItemName);
        var iconHovered = ImGui.IsItemHovered();
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        ImGui.AlignTextToFramePadding();
        var typeTag = entry.CanStoreInArmoire
            ? "[收藏柜]"
            : entry.ItemUiCategoryName.Length > 0 ? $"[{entry.ItemUiCategoryName}]" : "[其他]";
        ImGui.TextUnformatted($"{entry.ItemName} ");
        UiFormat.TryCopyItemNameOnClick(entry.ItemName);
        var nameHovered = ImGui.IsItemHovered();
        ImGui.SameLine(0f, 0f);
        UiFormat.DrawColoredText(
            entry.CanStoreInArmoire ? UiFormat.ColorGoldMuted : UiFormat.ColorMuted,
            typeTag);
        UiFormat.TryCopyItemNameOnClick(entry.ItemName);
        if (iconHovered || nameHovered || ImGui.IsItemHovered())
        {
            var storeInfo = entry.CanStoreInArmoire
                ? "\n可存入收藏柜" + (entry.CabinetSubCategoryName.Length > 0 ? $" · {entry.CabinetSubCategoryName}" : string.Empty)
                : string.Empty;
            var uiCat = entry.ItemUiCategoryName.Length > 0 ? $"\n物品类别：{entry.ItemUiCategoryName}" : string.Empty;
            ImGui.SetTooltip($"{entry.ItemName}（物品编号：{entry.ItemId}）{uiCat}{storeInfo}\n左键点击可复制道具名称");
        }

        // 3. 成就
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(entry.AchievementName);
        if (ImGui.IsItemHovered())
        {
            var description = entry.Description.Length > 0 ? $"\n{entry.Description}" : string.Empty;
            ImGui.SetTooltip(
                $"{entry.AchievementName}（成就编号 {entry.AchievementId}）\n{entry.CategoryPath} · {entry.Points} 点{description}\n奖励状态：{GetStateLabel(status)}");
        }

        // 4. 分类
        ImGui.TableNextColumn();
        if (entry.CategoryPath.Length > 0)
        {
            ImGui.TextUnformatted(entry.CategoryPath);
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "-");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"{entry.KindName}\n{entry.CategoryName}\n成就点：{entry.Points}");
        }

        // 5. 当前持有
        ImGui.TableNextColumn();
        if (status.HeldLocations.Count > 0)
        {
            var locationText = string.Join("、", status.HeldLocations);
            if (status.HeldInGlamourDresser && entry.CanStoreInArmoire)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, locationText);
            }
            else
            {
                ImGui.TextUnformatted(locationText);
            }

            if (ImGui.IsItemHovered())
            {
                var extraHint = status.HeldInGlamourDresser && entry.CanStoreInArmoire
                    ? "\n\n将装备从投影台转存到收藏柜，可腾出 1 格空间。"
                    : string.Empty;
                ImGui.SetTooltip($"{string.Join("\n", status.HeldLocations)}{extraHint}");
            }
        }
        else if (status.State == AchievementRewardState.InArmoire)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "收藏柜");
        }
        else if (status.UnlockStatus == ItemUnlockStatus.Unlocked)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "已解锁登记");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "-");
        }

        // 6. 处理建议 / 回购信息
        ImGui.TableNextColumn();
        this.DrawAdviceCell(status);

        // 7. 一键定位游戏内对应成就
        ImGui.TableNextColumn();
        if (status.State == AchievementRewardState.Unclaimed)
        {
            UiFormat.PushGoldButtonStyle();
            if (ImGui.SmallButton("定位##locateAch"u8))
            {
                this.LocateAchievement(service, entry);
            }

            UiFormat.PopButtonStyle();
        }
        else if (ImGui.SmallButton("定位##locateAch"u8))
        {
            this.LocateAchievement(service, entry);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"打开成就页面，查看「{entry.AchievementName}」");
        }

        ImGui.PopID();
    }

    private void LocateAchievement(AchievementArmoireService service, AchievementRewardEntry entry)
    {
        if (!service.OpenAchievementById(entry.AchievementId))
        {
            this.ShowToast($"请打开「角色 → 成就」，查找「{entry.AchievementName}」。");
        }
    }

    private void DrawAdviceCell(AchievementRewardStatus status)
    {
        var entry = status.Entry;
        switch (status.State)
        {
            case AchievementRewardState.Unclaimed:
                var unclaimedText = entry.CanStoreInArmoire
                    ? "领取奖励后存入收藏柜"
                    : "在成就页面领取奖励";
                UiFormat.DrawColoredText(UiFormat.ColorGold, unclaimedText);
                if (ImGui.IsItemHovered())
                {
                    var followUp = entry.CanStoreInArmoire
                        ? "领取后可将道具存入旅馆房间的收藏柜。"
                        : "领取后可右键点击道具，选择「使用」。";
                    ImGui.SetTooltip($"点击右侧「定位」，在成就页面领取奖励。\n{followUp}");
                }

                break;

            case AchievementRewardState.ClaimedPendingStore:
                if (status.HeldInGlamourDresser)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, "从投影台转存到收藏柜");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(
                            $"存放位置：{string.Join("、", status.HeldLocations)}。\n将装备转存到收藏柜，可腾出 1 格投影台空间。");
                    }
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorAccent, "在旅馆房间将道具存入收藏柜");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(
                            $"存放位置：{string.Join("、", status.HeldLocations)}。\n请在旅馆房间将道具存入收藏柜。每种道具可存入 1 件。");
                    }
                }

                break;

            case AchievementRewardState.ClaimedUnused:
                UiFormat.DrawColoredText(UiFormat.ColorAccent, "右键点击道具，选择「使用」");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(
                        $"{entry.ItemUiCategoryName} · 存放位置：{string.Join("、", status.HeldLocations)}。\n取出道具后右键点击，选择「使用」即可解锁。");
                }

                break;

            case AchievementRewardState.ClaimedMissing:
                if (entry.CanRepurchase)
                {
                    var suffix = entry.CanStoreInArmoire ? "，然后存入收藏柜" : string.Empty;
                    UiFormat.DrawColoredText(
                        UiFormat.ColorWarning,
                        $"失物管理人「{entry.RepurchaseShopName}」回购（{UiFormat.FormatGil(entry.RepurchasePrice)}）{suffix}");
                    if (ImGui.IsItemHovered())
                    {
                        var extraHint = entry.CanStoreInArmoire
                            ? "回购后可将道具存入旅馆房间的收藏柜。"
                            : "回购家具或庭具前，请确认是否已摆放在房屋或个人房间内。";
                        ImGui.SetTooltip(
                            $"奖励已领取，存放位置待确认。\n可前往任一主城「失物管理人」（格里达尼亚旧街 / 利姆萨·罗敏萨上层甲板 / 乌尔达哈来生回廊）的「{entry.RepurchaseShopName}」处花 {UiFormat.FormatGil(entry.RepurchasePrice)} 回购。\n{extraHint}");
                    }
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorWarning, "请检查雇员库存和邮箱");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("奖励已领取，存放位置待确认。请扫描全部雇员并检查邮箱。");
                    }
                }

                break;

            case AchievementRewardState.ClaimedCabinetUnknown:
                var unknownText = status.HeldLocations.Count > 0
                    ? $"存放位置：{string.Join("、", status.HeldLocations)}，请打开收藏柜核对"
                    : "请在旅馆房间打开收藏柜";
                UiFormat.DrawColoredText(UiFormat.ColorWarning, unknownText);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(
                        "前往旅馆房间打开收藏柜，即可更新道具的存放记录。");
                }

                break;

            case AchievementRewardState.InArmoire:
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, "已存入收藏柜");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("可在旅馆房间的收藏柜中取出该道具。");
                }

                break;

            case AchievementRewardState.CompletedResolved:
                var resolvedText = status.UnlockStatus == ItemUnlockStatus.Unlocked
                    ? "已解锁"
                    : "已领取";
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, resolvedText);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(
                        status.UnlockStatus == ItemUnlockStatus.Unlocked
                            ? "已领取并解锁该奖励。"
                            : "已领取该成就奖励。");
                }

                break;
        }
    }

    private void CopyActionableList(AchievementArmoireReport report)
    {
        var actionable = report.Entries
            .Where(static s => s.Completed && s.State is AchievementRewardState.Unclaimed
                or AchievementRewardState.ClaimedPendingStore
                or AchievementRewardState.ClaimedUnused
                or AchievementRewardState.ClaimedMissing
                or AchievementRewardState.ClaimedCabinetUnknown)
            .OrderBy(static s => GetStatePriority(s.State))
            .ThenByDescending(static s => s.Entry.CanStoreInArmoire)
            .ToList();
        if (actionable.Count == 0)
        {
            this.ShowToast("待处理清单为空。");
            return;
        }

        var lines = new List<string>
        {
            $"StockMate 成就奖励待处理清单（待领取 {report.UnclaimedCount} / 待存入收藏柜 {report.ClaimedPendingStoreCount} / 已领取待使用 {report.ClaimedUnusedCount} / 下落待查 {report.ClaimedMissingCount} / 待核对收藏柜 {report.ClaimedCabinetUnknownCount}）",
        };

        var nonMissing = actionable.Where(static s => s.State != AchievementRewardState.ClaimedMissing).ToList();
        var missingRepurchasable = actionable
            .Where(static s => s.State == AchievementRewardState.ClaimedMissing && s.Entry.CanRepurchase)
            .GroupBy(static s => s.Entry.RepurchaseShopName!, StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.CurrentCulture)
            .ToList();
        var missingOther = actionable
            .Where(static s => s.State == AchievementRewardState.ClaimedMissing && !s.Entry.CanRepurchase)
            .ToList();

        foreach (var status in nonMissing)
        {
            var entry = status.Entry;
            var action = status.State switch
            {
                AchievementRewardState.Unclaimed => entry.CanStoreInArmoire
                    ? "待领取：在成就界面领取后存入收藏柜"
                    : "待领取：在成就界面领取",
                AchievementRewardState.ClaimedPendingStore => status.HeldInGlamourDresser
                    ? $"待存入收藏柜：当前在 {string.Join("、", status.HeldLocations)}，建议从投影台取出转存收藏柜"
                    : $"待存入收藏柜：当前在 {string.Join("、", status.HeldLocations)}，回旅馆存入收藏柜",
                AchievementRewardState.ClaimedUnused =>
                    $"已领取待使用：当前在 {string.Join("、", status.HeldLocations)}，右键点击道具，选择「使用」即可解锁",
                AchievementRewardState.ClaimedCabinetUnknown => status.HeldLocations.Count > 0
                    ? $"待核对收藏柜：当前在 {string.Join("、", status.HeldLocations)}，请打开一次收藏柜确认"
                    : "待核对收藏柜：请打开一次收藏柜后刷新",
                _ => string.Empty,
            };
            lines.Add($"- [{GetStateLabel(status)}] {entry.AchievementName} → {entry.ItemName}（{action}）");
        }

        if (missingRepurchasable.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add($"== 失物管理人回购清单（共 {report.RepurchasableMissingCount} 项，合计 {UiFormat.FormatGil(report.MissingRepurchaseGil)}）==");
            foreach (var shopGroup in missingRepurchasable)
            {
                var items = shopGroup.OrderBy(static s => s.Entry.ItemName, StringComparer.CurrentCultureIgnoreCase).ToList();
                var shopGil = items.Sum(static s => (long)s.Entry.RepurchasePrice);
                lines.Add($"【{shopGroup.Key}】（{items.Count} 项，小计 {UiFormat.FormatGil(shopGil)}）");
                foreach (var status in items)
                {
                    var entry = status.Entry;
                    var suffix = entry.CanStoreInArmoire ? " → 存入收藏柜" : string.Empty;
                    lines.Add($"  - {entry.ItemName}（{UiFormat.FormatGil(entry.RepurchasePrice)}，成就：{entry.AchievementName}）{suffix}");
                }
            }
        }

        if (missingOther.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("== 其他待查道具 ==");
            foreach (var status in missingOther)
            {
                lines.Add($"- [下落待查] {status.Entry.AchievementName} → {status.Entry.ItemName}（请检查雇员库存和邮箱）");
            }
        }

        ImGui.SetClipboardText(string.Join(Environment.NewLine, lines));
        this.ShowToast($"已复制 {actionable.Count} 项待处理奖励，回购清单已按商店分组。");
    }

    private static int GetStatePriority(AchievementRewardState state) => state switch
    {
        AchievementRewardState.Unclaimed => 0,
        AchievementRewardState.ClaimedPendingStore => 1,
        AchievementRewardState.ClaimedUnused => 2,
        AchievementRewardState.ClaimedMissing => 3,
        AchievementRewardState.ClaimedCabinetUnknown => 4,
        AchievementRewardState.InArmoire => 5,
        AchievementRewardState.CompletedResolved => 6,
        _ => 7,
    };

    private static string GetStateLabel(AchievementRewardStatus status) => status.State switch
    {
        AchievementRewardState.Unclaimed => "待领取",
        AchievementRewardState.ClaimedPendingStore => "待存入收藏柜",
        AchievementRewardState.ClaimedUnused => "已领取待使用",
        AchievementRewardState.ClaimedMissing => status.Entry.CanRepurchase ? "可回购" : "下落待查",
        AchievementRewardState.ClaimedCabinetUnknown => "待核对收藏柜",
        AchievementRewardState.InArmoire => "已存入收藏柜",
        AchievementRewardState.CompletedResolved => status.UnlockStatus == ItemUnlockStatus.Unlocked ? "已解锁" : "已领取",
        _ => "未达成",
    };

    private static Vector4 GetStateColor(AchievementRewardState state) => state switch
    {
        AchievementRewardState.Unclaimed => UiFormat.ColorGold,
        AchievementRewardState.ClaimedPendingStore => UiFormat.ColorAccent,
        AchievementRewardState.ClaimedUnused => UiFormat.ColorAccent,
        AchievementRewardState.ClaimedMissing => UiFormat.ColorWarning,
        AchievementRewardState.ClaimedCabinetUnknown => UiFormat.ColorWarning,
        AchievementRewardState.InArmoire => UiFormat.ColorSuccess,
        AchievementRewardState.CompletedResolved => UiFormat.ColorSuccess,
        _ => UiFormat.ColorMuted,
    };

    private static string GetStateTooltip(AchievementRewardStatus status) => status.State switch
    {
        AchievementRewardState.Unclaimed => "请在成就页面领取奖励。",
        AchievementRewardState.ClaimedPendingStore => "奖励已领取，可存入收藏柜。",
        AchievementRewardState.ClaimedUnused => "奖励已领取。右键点击道具，选择「使用」即可解锁。",
        AchievementRewardState.ClaimedMissing => status.Entry.CanRepurchase
            ? "奖励已领取，存放位置待确认。可向失物管理人回购。"
            : "奖励已领取，请检查雇员库存和邮箱。",
        AchievementRewardState.ClaimedCabinetUnknown => "打开旅馆房间的收藏柜，查看存放记录。",
        AchievementRewardState.InArmoire => "该道具已放入收藏柜。",
        AchievementRewardState.CompletedResolved => status.UnlockStatus == ItemUnlockStatus.Unlocked
            ? "已领取并解锁该奖励。"
            : "已领取该成就奖励。",
        _ => "尚未达成该成就。",
    };
}
