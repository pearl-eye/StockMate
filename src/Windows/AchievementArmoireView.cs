using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Achievements;

namespace StockMate.Windows;

/// <summary>
/// 一级页面【成就收藏柜】：
/// 仅展示当前角色已达成的道具奖励成就（覆盖全部 192 个成就界面道具奖励：94 个可入收藏柜 + 98 个坐骑/宠物/鸟甲/幻卡等），
/// 区分待领取、待存入收藏柜、已领取未使用、疑似丢弃（附失物管理人回购指引）、待确认收藏柜与已入柜/已解锁，
/// 并支持每行一键定位游戏内对应成就。
/// </summary>
internal sealed partial class AchievementArmoireView
{
    private const int ScopeFilterAll = 0;
    private const int ScopeFilterArmoireOnly = 1;
    private const int ScopeFilterNonArmoireOnly = 2;

    private const int StatusFilterAllActionable = 0;
    private const int StatusFilterUnclaimed = 1;
    private const int StatusFilterPendingStore = 2;
    private const int StatusFilterUnused = 3;
    private const int StatusFilterMissing = 4;
    private const int StatusFilterCabinetUnknown = 5;
    private const int StatusFilterInArmoire = 6;
    private const int StatusFilterCompletedResolved = 7;
    private const int StatusFilterAllCompleted = 8;

    private const int SortByPriority = 0;
    private const int SortByCatalogOrder = 1;
    private const int SortByItemName = 2;
    private const int SortByRepurchasePrice = 3;
    private const int SortByRepurchaseShop = 4;

    private const string ShopFilterAll = "";
    private const string ShopFilterRepurchasableOnly = "__REPURCHASABLE__";

    private const double ToastSeconds = 3.5d;

    private readonly Plugin plugin;
    private string searchText = string.Empty;
    private int scopeFilter = ScopeFilterAll;
    private int statusFilter = StatusFilterAllActionable;
    private uint kindFilter;
    private string repurchaseShopFilter = ShopFilterAll;
    private int sortMode = SortByPriority;
    private bool groupRepurchaseByShop;
    private string? toastMessage;
    private DateTime toastUntilUtc = DateTime.MinValue;

    public AchievementArmoireView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var service = this.plugin.AchievementArmoire;
        service.EnsureAchievementDataRequested();
        var report = service.GetReport();

        UiFormat.DrawColoredText(UiFormat.ColorGold, "成就收藏柜");
        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        if (!report.AchievementDataLoaded)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                $"成就奖励共 {report.TotalCount} 件（可存入收藏柜 {report.ArmoireCatalogCount} / 其他 {report.NonArmoireCatalogCount}）  |  等待读取成就");
        }
        else
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                $"已达成 {report.CompletedCount} 个（收藏柜 {report.CompletedArmoireCount} / 其他 {report.CompletedNonArmoireCount}）  |  已存入收藏柜 {report.InArmoireCount}  |  待处理 {report.ActionableCount}");
        }

        ImGui.Spacing();
        ImGui.TextWrapped(
            "查看已达成的成就奖励、道具位置和回购价格。点击「定位」可打开对应的成就页面。");
        ImGui.Spacing();

        if (!report.CatalogReady)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, "暂时无法显示成就奖励，请稍后刷新。");
            return;
        }

        if (!report.AchievementDataLoaded)
        {
            this.DrawAchievementDataPrompt(service, report);
            this.DrawToast();
            return;
        }

        this.DrawSyncStatusBar(report);
        this.DrawSummaryLines(report);
        ImGui.Separator();

        this.DrawFilterBar(report, out var visible);
        this.DrawToast();
        ImGui.Separator();

        this.DrawTable(visible, report, service);
    }

    private void DrawAchievementDataPrompt(AchievementArmoireService service, AchievementArmoireReport report)
    {
        var loggedIn = this.plugin.Inventory.IsLoggedIn;
        if (!loggedIn)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "登录角色后即可读取成就。");
        }
        else if (service.IsAchievementRequestPending)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, "正在读取角色成就……");
        }
        else
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "点击「读取成就数据」查看奖励。等待时间较长时，请打开游戏内的「角色 → 成就」，然后返回这里查看。");
        }

        ImGui.Spacing();
        ImGui.BeginDisabled(!loggedIn);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("读取成就数据###armoireRequestData"u8))
        {
            if (!service.RequestAchievementData())
            {
                this.ShowToast("请稍后重试，或打开游戏内的「角色 → 成就」。");
            }
        }

        UiFormat.PopButtonStyle();

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.Button("打开游戏成就界面###armoireOpenAchievementUi"u8))
        {
            if (!service.OpenAchievementUi())
            {
                this.ShowToast("请在游戏内打开「角色 → 成就」。");
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        if (ImGui.Button("刷新###armoireRefreshPrompt"u8))
        {
            this.plugin.Inventory.RequestImmediateRefresh();
            service.Invalidate();
        }

        ImGui.EndDisabled();
        ImGui.Spacing();
        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorMuted,
            $"共有 {report.TotalCount} 件成就奖励，其中 {report.ArmoireCatalogCount} 件可存入收藏柜，另有 {report.NonArmoireCatalogCount} 件坐骑、宠物、鸟甲、幻卡等奖励。");
    }

    private void DrawSyncStatusBar(AchievementArmoireReport report)
    {
        // 成就与收藏柜同步状态
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "数据来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (report.AchievementDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "成就（实时）");
        }
        else if (report.AchievementCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorTextSoft,
                $"成就（上次记录 {FormatShortLocalTime(report.AchievementCachedAtUtc)}）");
        }

        DrawSeparator();

        if (report.CabinetDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "收藏柜（实时）");
        }
        else if (report.CabinetCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorTextSoft,
                $"收藏柜（上次记录 {FormatShortLocalTime(report.CabinetCachedAtUtc)}）");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "收藏柜（未同步）");
        }

        DrawSeparator();

        // 投影台同步状态
        if (report.GlamourDresserDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "投影台（实时）");
        }
        else if (report.GlamourDresserCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorTextSoft,
                $"投影台（上次记录 {FormatShortLocalTime(report.GlamourDresserCachedAtUtc)}）");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "投影台（未同步）");
        }

        DrawSeparator();

        var cachedRetainers = this.plugin.Inventory.GetRetainers().Count(static r => r.LastScannedAtUtc.HasValue);
        var totalRetainers = this.plugin.Inventory.GetRetainers().Count;
        var retainerText = totalRetainers > 0
            ? $"已扫描雇员 {cachedRetainers}/{totalRetainers}"
            : "打开传唤铃查看雇员数量";
        UiFormat.DrawColoredText(UiFormat.ColorMuted, retainerText);

        if (!report.HasCabinetData)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "请在旅馆房间打开收藏柜和投影台，记录其中的装备。");
        }
        else if (!report.HasGlamourDresserData)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "查询范围包括背包、陆行鸟包、高级陆行鸟包、兵装库、已装备的物品，以及已扫描的雇员库存和装备。打开投影台后即可查询其中的装备。");
        }
        else
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "查询范围包括背包、陆行鸟包、高级陆行鸟包、兵装库、已装备的物品、已扫描的雇员库存和装备，以及投影台。");
        }

        ImGui.Spacing();
    }

    private void DrawSummaryLines(AchievementArmoireReport report)
    {
        // 第一行：待处理重点
        var unclaimedDetail = report.UnclaimedCount > 0
            ? $"待领取 {report.UnclaimedCount}（收藏柜 {report.UnclaimedArmoireCount} / 其他 {report.UnclaimedNonArmoireCount}）"
            : "待领取 0";
        UiFormat.DrawColoredText(UiFormat.ColorGold, unclaimedDetail);
        DrawSeparator();
        UiFormat.DrawColoredText(UiFormat.ColorAccent, $"待存入收藏柜 {report.ClaimedPendingStoreCount}");
        DrawSeparator();
        UiFormat.DrawColoredText(UiFormat.ColorAccent, $"已领取待使用 {report.ClaimedUnusedCount}");
        DrawSeparator();
        UiFormat.DrawColoredText(UiFormat.ColorWarning, $"下落待查 {report.ClaimedMissingCount}");
        if (report.RepurchasableMissingCount > 0)
        {
            DrawSeparator();
            UiFormat.DrawColoredText(
                UiFormat.ColorGoldMuted,
                $"可回购 {report.RepurchasableMissingCount} 项，合计约 {UiFormat.FormatGil(report.MissingRepurchaseGil)}");
        }

        ImGui.Spacing();

        // 第二行：已归档 / 待确认
        if (report.ClaimedCabinetUnknownCount > 0 || !report.HasCabinetData)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"待核对收藏柜 {report.ClaimedCabinetUnknownCount}");
            DrawSeparator();
        }

        UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"已存入收藏柜 {report.InArmoireCount}");
        DrawSeparator();
        UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"其他已领取或已解锁奖励 {report.CompletedResolvedCount}");
        ImGui.Spacing();
    }

    private static void DrawSeparator()
    {
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "|");
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
    }

    private void DrawFilterBar(AchievementArmoireReport report, out List<AchievementRewardStatus> visible)
    {
        var service = this.plugin.AchievementArmoire;

        // 第 1 行：独立筛选条件（搜索 / 范围 / 状态）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(175f));
        ImGui.InputTextWithHint("##armoireSearch"u8, "成就、道具、位置或编号"u8, ref this.searchText, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("范围："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(134f));
        if (ImGui.BeginCombo("##armoireScopeFilter"u8, GetScopeFilterLabel(this.scopeFilter)))
        {
            DrawIntOption(ScopeFilterAll, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            DrawIntOption(ScopeFilterArmoireOnly, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            DrawIntOption(ScopeFilterNonArmoireOnly, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("状态："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(164f));
        if (ImGui.BeginCombo("##armoireStatusFilter"u8, GetStatusFilterLabel(this.statusFilter)))
        {
            DrawIntOption(StatusFilterAllActionable, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterUnclaimed, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterPendingStore, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterUnused, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterMissing, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterCabinetUnknown, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterInArmoire, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterCompletedResolved, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            DrawIntOption(StatusFilterAllCompleted, this.statusFilter, GetStatusFilterLabel, v => this.statusFilter = v, "status");
            ImGui.EndCombo();
        }

        // 第 2 行：独立筛选条件（分类 / 回购商店 / 排序 / 商店分组 / 重置）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("分类："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(120f));
        var kindLabel = this.ResolveKindLabel(report);
        if (ImGui.BeginCombo("##armoireKindFilter"u8, kindLabel))
        {
            if (ImGui.Selectable("全部分类##armoireKindAll"u8, this.kindFilter == 0))
            {
                this.kindFilter = 0;
            }

            foreach (var kind in report.KindOptions)
            {
                if (ImGui.Selectable($"{kind.Name}##armoireKind_{kind.KindId}", this.kindFilter == kind.KindId))
                {
                    this.kindFilter = kind.KindId;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("回购商店："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(164f));
        var shopLabel = this.ResolveRepurchaseShopLabel();
        if (ImGui.BeginCombo("##armoireShopFilter"u8, shopLabel))
        {
            if (ImGui.Selectable("全部商店##armoireShopAll"u8, this.repurchaseShopFilter == ShopFilterAll))
            {
                this.repurchaseShopFilter = ShopFilterAll;
            }

            if (ImGui.Selectable("可向失物管理人回购##armoireShopOnlyRep"u8, this.repurchaseShopFilter == ShopFilterRepurchasableOnly))
            {
                this.repurchaseShopFilter = ShopFilterRepurchasableOnly;
            }

            if (report.RepurchaseShopOptions.Count > 0)
            {
                ImGui.Separator();
                foreach (var shop in report.RepurchaseShopOptions)
                {
                    if (ImGui.Selectable($"{shop}##armoireShop_{shop}", string.Equals(this.repurchaseShopFilter, shop, StringComparison.Ordinal)))
                    {
                        this.repurchaseShopFilter = shop;
                    }
                }
            }

            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("选择失物管理人的商店分页，查看该页可回购的奖励。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(138f));
        if (ImGui.BeginCombo("##armoireSortMode"u8, GetSortModeLabel(this.sortMode)))
        {
            DrawIntOption(SortByPriority, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByRepurchaseShop, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByCatalogOrder, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByItemName, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByRepurchasePrice, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.Checkbox("按商店分组##armoireGroupByShop"u8, ref this.groupRepurchaseByShop);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按失物管理人的商店分页列出奖励，并分别计算回购总价。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        if (ImGui.Button("重置筛选##armoireReset"u8))
        {
            this.searchText = string.Empty;
            this.scopeFilter = ScopeFilterAll;
            this.statusFilter = StatusFilterAllActionable;
            this.kindFilter = 0;
            this.repurchaseShopFilter = ShopFilterAll;
            this.sortMode = SortByPriority;
            this.groupRepurchaseByShop = false;
        }

        // 仅纳入当前角色已达成的成就（未达成成就不展示）
        IEnumerable<AchievementRewardStatus> query = report.Entries.Where(static s => s.Completed);

        query = this.scopeFilter switch
        {
            ScopeFilterArmoireOnly => query.Where(static s => s.Entry.CanStoreInArmoire),
            ScopeFilterNonArmoireOnly => query.Where(static s => !s.Entry.CanStoreInArmoire),
            _ => query,
        };

        var term = this.searchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(s =>
                s.Entry.AchievementName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || s.Entry.ItemName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || s.Entry.ItemUiCategoryName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || s.Entry.AchievementId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal)
                || s.Entry.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal)
                || (s.Entry.RepurchaseShopName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || s.HeldLocations.Any(loc => loc.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        query = this.statusFilter switch
        {
            StatusFilterUnclaimed => query.Where(static s => s.State == AchievementRewardState.Unclaimed),
            StatusFilterPendingStore => query.Where(static s => s.State == AchievementRewardState.ClaimedPendingStore),
            StatusFilterUnused => query.Where(static s => s.State == AchievementRewardState.ClaimedUnused),
            StatusFilterMissing => query.Where(static s => s.State == AchievementRewardState.ClaimedMissing),
            StatusFilterCabinetUnknown => query.Where(static s => s.State == AchievementRewardState.ClaimedCabinetUnknown),
            StatusFilterInArmoire => query.Where(static s => s.State == AchievementRewardState.InArmoire),
            StatusFilterCompletedResolved => query.Where(static s => s.State == AchievementRewardState.CompletedResolved),
            StatusFilterAllCompleted => query,
            _ => query.Where(static s => s.State is AchievementRewardState.Unclaimed
                or AchievementRewardState.ClaimedPendingStore
                or AchievementRewardState.ClaimedUnused
                or AchievementRewardState.ClaimedMissing
                or AchievementRewardState.ClaimedCabinetUnknown),
        };

        if (this.kindFilter != 0)
        {
            var kindId = this.kindFilter;
            query = query.Where(s => s.Entry.KindId == kindId);
        }

        if (this.repurchaseShopFilter == ShopFilterRepurchasableOnly)
        {
            query = query.Where(static s => s.Entry.CanRepurchase);
        }
        else if (!string.IsNullOrEmpty(this.repurchaseShopFilter))
        {
            var targetShop = this.repurchaseShopFilter;
            query = query.Where(s => string.Equals(s.Entry.RepurchaseShopName, targetShop, StringComparison.Ordinal));
        }

        visible = this.sortMode switch
        {
            SortByCatalogOrder => query.ToList(),
            SortByItemName => query
                .OrderBy(static s => s.Entry.ItemName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static s => s.Entry.AchievementId)
                .ToList(),
            SortByRepurchasePrice => query
                .OrderByDescending(static s => s.Entry.CanRepurchase ? s.Entry.RepurchasePrice : 0u)
                .ThenBy(static s => GetStatePriority(s.State))
                .ToList(),
            SortByRepurchaseShop => query
                .OrderByDescending(static s => s.Entry.CanRepurchase)
                .ThenBy(static s => s.Entry.RepurchaseShopName ?? string.Empty, StringComparer.CurrentCulture)
                .ThenBy(static s => GetStatePriority(s.State))
                .ThenByDescending(static s => s.Entry.RepurchasePrice)
                .ThenBy(static s => s.Entry.ItemName, StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            _ => query
                .OrderBy(static s => GetStatePriority(s.State))
                .ThenByDescending(static s => s.Entry.CanStoreInArmoire)
                .ToList(),
        };

        // 第 3 行：操作按钮与当前结果计数
        ImGui.AlignTextToFramePadding();
        if (ImGui.Button("打开游戏成就界面##armoireOpenAch"u8))
        {
            if (!service.OpenAchievementUi())
            {
                this.ShowToast("请在游戏内打开「角色 → 成就」。");
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button("复制待处理清单##armoireCopy"u8))
        {
            this.CopyActionableList(report);
        }

        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        if (ImGui.Button("刷新##armoireRefresh"u8))
        {
            this.plugin.Inventory.RequestImmediateRefresh();
            service.Invalidate();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(
            visible.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            $"显示 {visible.Count} 项 / 已达成 {report.CompletedCount} 项");
    }

    private void DrawToast()
    {
        if (this.toastMessage is null)
        {
            return;
        }

        if (DateTime.UtcNow > this.toastUntilUtc)
        {
            this.toastMessage = null;
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorSuccess, this.toastMessage);
    }

    private void ShowToast(string message)
    {
        this.toastMessage = message;
        this.toastUntilUtc = DateTime.UtcNow.AddSeconds(ToastSeconds);
    }

    private string ResolveRepurchaseShopLabel() => this.repurchaseShopFilter switch
    {
        ShopFilterAll => "全部商店",
        ShopFilterRepurchasableOnly => "可向失物管理人回购",
        _ => this.repurchaseShopFilter,
    };

    private string ResolveKindLabel(AchievementArmoireReport report)
    {
        if (this.kindFilter == 0)
        {
            return "全部分类";
        }

        var matched = report.KindOptions.FirstOrDefault(k => k.KindId == this.kindFilter);
        return matched is not null ? matched.Name : "全部分类";
    }

    private static string FormatShortLocalTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Now.Date
            ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private static void DrawIntOption(
        int value,
        int current,
        Func<int, string> labelGetter,
        Action<int> setter,
        string idPrefix)
    {
        if (ImGui.Selectable($"{labelGetter(value)}##armoire_{idPrefix}_{value}", current == value))
        {
            setter(value);
        }
    }

    private static string GetScopeFilterLabel(int value) => value switch
    {
        ScopeFilterArmoireOnly => "可存入收藏柜",
        ScopeFilterNonArmoireOnly => "其他奖励",
        _ => "全部奖励",
    };

    private static string GetStatusFilterLabel(int value) => value switch
    {
        StatusFilterUnclaimed => "待领取",
        StatusFilterPendingStore => "待存入收藏柜",
        StatusFilterUnused => "已领取待使用",
        StatusFilterMissing => "下落待查",
        StatusFilterCabinetUnknown => "待核对收藏柜",
        StatusFilterInArmoire => "已存入收藏柜",
        StatusFilterCompletedResolved => "已领取 / 已解锁",
        StatusFilterAllCompleted => "全部已达成的成就",
        _ => "全部待处理",
    };

    private static string GetSortModeLabel(int value) => value switch
    {
        SortByRepurchaseShop => "按失物管理人商店",
        SortByCatalogOrder => "按成就分类",
        SortByItemName => "按道具名称",
        SortByRepurchasePrice => "按回购价格",
        _ => "待处理优先",
    };
}
