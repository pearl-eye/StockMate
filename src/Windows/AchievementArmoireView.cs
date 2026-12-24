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
internal sealed class AchievementArmoireView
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
        ImGui.SameLine(0f, 14f);
        var snapshot = this.plugin.Inventory.CurrentSnapshot;
        if (snapshot is not null)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, $"角色：{snapshot.CharacterName}");
            ImGui.SameLine(0f, 12f);
        }

        if (!report.AchievementDataLoaded)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                $"收录道具奖励成就 {report.TotalCount} 个（收藏柜 {report.ArmoireCatalogCount} / 其他 {report.NonArmoireCatalogCount}）  |  尚未读取角色成就数据");
        }
        else
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                $"已达成 {report.CompletedCount} 个（收藏柜 {report.CompletedArmoireCount} / 其他 {report.CompletedNonArmoireCount}）  |  已入收藏柜 {report.InArmoireCount}  |  待处理 {report.ActionableCount}");
        }

        ImGui.Spacing();
        ImGui.TextWrapped(
            "仅展示当前角色已达成的道具奖励成就（覆盖全部 192 个成就界面奖励）：标出「已完成未领取」「已领取待存入收藏柜」「已领取未使用」以及「疑似丢弃（附失物管理人回购指引）」。本页只做检索与定位，不会自动领取奖励或移动物品。");
        ImGui.Spacing();

        if (!report.CatalogReady)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, "成就奖励目录尚未就绪或加载失败，请查看插件日志。");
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
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, "请先登录角色：成就数据需要在游戏内角色登录后才能读取。");
        }
        else if (service.IsAchievementRequestPending)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, "正在等待服务器返回角色成就数据……");
        }
        else
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "尚未读取当前角色的成就数据。点击下方「读取成就数据」即可请求（等同于打开一次游戏内成就界面）；若长时间没有反应，请手动打开游戏内「角色 → 成就」界面一次，再返回本页查看。");
        }

        ImGui.Spacing();
        ImGui.BeginDisabled(!loggedIn);
        UiFormat.PushGoldButtonStyle();
        if (ImGui.Button("读取成就数据###armoireRequestData"u8))
        {
            if (!service.RequestAchievementData())
            {
                this.ShowToast("当前无法请求成就数据，请稍后再试或打开游戏成就界面。");
            }
        }

        UiFormat.PopButtonStyle();

        ImGui.SameLine(0f, 8f);
        if (ImGui.Button("打开游戏成就界面###armoireOpenAchievementUi"u8))
        {
            if (!service.OpenAchievementUi())
            {
                this.ShowToast("无法打开游戏成就界面，请手动打开「角色 → 成就」。");
            }
        }

        ImGui.SameLine(0f, 8f);
        if (ImGui.Button("刷新###armoireRefreshPrompt"u8))
        {
            this.plugin.Inventory.RequestImmediateRefresh();
            service.Invalidate();
        }

        ImGui.EndDisabled();
        ImGui.Spacing();
        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorMuted,
            $"目录共收录 {report.TotalCount} 个成就界面道具奖励（{report.ArmoireCatalogCount} 个可入收藏柜 + {report.NonArmoireCatalogCount} 个坐骑/宠物/鸟甲/幻卡等）。读取角色成就后仅展示你已达成的条目。");
    }

    private void DrawSyncStatusBar(AchievementArmoireReport report)
    {
        // 收藏柜同步状态
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "数据同步：");
        ImGui.SameLine(0f, 6f);
        if (report.CabinetDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "收藏柜（实时）");
        }
        else if (report.CabinetCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorTextSoft,
                $"收藏柜（缓存 {FormatShortLocalTime(report.CabinetCachedAtUtc)}）");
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
                $"投影台（缓存 {FormatShortLocalTime(report.GlamourDresserCachedAtUtc)}）");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "投影台（未同步）");
        }

        DrawSeparator();

        var cachedRetainers = this.plugin.Inventory.GetRetainers().Count(static r => r.LastScannedAtUtc.HasValue);
        var totalRetainers = this.plugin.Inventory.GetRetainers().Count;
        var retainerText = totalRetainers > 0
            ? $"雇员缓存 {cachedRetainers}/{totalRetainers}"
            : "雇员缓存（打开传唤铃后统计）";
        UiFormat.DrawColoredText(UiFormat.ColorMuted, retainerText);

        if (!report.HasCabinetData)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "提示：当前角色尚未同步过收藏柜数据。请回旅馆房间打开一次收藏柜（顺带打开一次投影台），插件会自动持久化缓存，之后切图或重登无需重复打开。");
        }
        else if (!report.HasGlamourDresserData)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "持有判定范围：背包、陆行鸟包、高级陆行鸟包、实时兵装库 / 装备栏、已缓存雇员仓库与雇员装备栏（投影台尚未同步过，若装备放在投影台请打开一次投影台以便自动缓存，避免误报丢失）。");
        }
        else
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "持有判定范围：背包、陆行鸟包、高级陆行鸟包、实时兵装库 / 装备栏、已缓存雇员仓库与雇员装备栏、投影台（已缓存）；未扫描过的雇员、邮箱与房屋摆放未计入。");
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
        UiFormat.DrawColoredText(UiFormat.ColorAccent, $"已领取·未使用 {report.ClaimedUnusedCount}");
        DrawSeparator();
        UiFormat.DrawColoredText(UiFormat.ColorWarning, $"疑似丢弃 {report.ClaimedMissingCount}");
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
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"待确认收藏柜 {report.ClaimedCabinetUnknownCount}");
            DrawSeparator();
        }

        UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"已入收藏柜 {report.InArmoireCount}");
        DrawSeparator();
        UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"已领取 / 已解锁（非入柜） {report.CompletedResolvedCount}");
        ImGui.Spacing();
    }

    private static void DrawSeparator()
    {
        ImGui.SameLine(0f, 8f);
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "|");
        ImGui.SameLine(0f, 8f);
    }

    private void DrawFilterBar(AchievementArmoireReport report, out List<AchievementRewardStatus> visible)
    {
        var service = this.plugin.AchievementArmoire;

        // 第 1 行：独立筛选条件（搜索 / 范围 / 状态）
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索："u8);
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(175f);
        ImGui.InputTextWithHint("##armoireSearch"u8, "成就名 / 道具名 / 位置 / ID..."u8, ref this.searchText, 128);

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("范围："u8);
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(134f);
        if (ImGui.BeginCombo("##armoireScopeFilter"u8, GetScopeFilterLabel(this.scopeFilter)))
        {
            DrawIntOption(ScopeFilterAll, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            DrawIntOption(ScopeFilterArmoireOnly, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            DrawIntOption(ScopeFilterNonArmoireOnly, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("状态："u8);
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(164f);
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
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(120f);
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

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("回购商店："u8);
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(164f);
        var shopLabel = this.ResolveRepurchaseShopLabel();
        if (ImGui.BeginCombo("##armoireShopFilter"u8, shopLabel))
        {
            if (ImGui.Selectable("全部商店##armoireShopAll"u8, this.repurchaseShopFilter == ShopFilterAll))
            {
                this.repurchaseShopFilter = ShopFilterAll;
            }

            if (ImGui.Selectable("仅可失物管理人回购##armoireShopOnlyRep"u8, this.repurchaseShopFilter == ShopFilterRepurchasableOnly))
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
            ImGui.SetTooltip("按主城失物管理人的商店页签（如「再次购买成就报酬1/2/3」）独立筛选，方便去 NPC 处按页签逐一买齐。");
        }

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序："u8);
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(138f);
        if (ImGui.BeginCombo("##armoireSortMode"u8, GetSortModeLabel(this.sortMode)))
        {
            DrawIntOption(SortByPriority, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByRepurchaseShop, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByCatalogOrder, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByItemName, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByRepurchasePrice, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, 10f);
        ImGui.Checkbox("按商店分组##armoireGroupByShop"u8, ref this.groupRepurchaseByShop);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("勾选后表格将按失物管理人回购商店页签（如「再次购买成就报酬1/2/3」）分组并显示各页签金币小计。");
        }

        ImGui.SameLine(0f, 10f);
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
                this.ShowToast("无法打开游戏成就界面，请手动打开「角色 → 成就」。");
            }
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.Button("复制待处理清单##armoireCopy"u8))
        {
            this.CopyActionableList(report);
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.Button("刷新##armoireRefresh"u8))
        {
            this.plugin.Inventory.RequestImmediateRefresh();
            service.Invalidate();
        }

        ImGui.SameLine(0f, 12f);
        UiFormat.DrawColoredText(
            visible.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            $"当前显示 {visible.Count} / 已达成 {report.CompletedCount} 条");
    }

    private void DrawTable(
        List<AchievementRewardStatus> visible,
        AchievementArmoireReport report,
        AchievementArmoireService service)
    {
        if (visible.Count == 0)
        {
            var emptyText = report.CompletedCount == 0
                ? "当前角色尚未达成任何带道具奖励的成就。"
                : report.ActionableCount == 0
                    && this.statusFilter == StatusFilterAllActionable
                    && this.scopeFilter == ScopeFilterAll
                    && this.kindFilter == 0
                    && string.IsNullOrEmpty(this.repurchaseShopFilter)
                    && this.searchText.Trim().Length == 0
                    ? "太棒了！所有已达成的道具奖励成就都已领取并妥善存入收藏柜或解锁使用，暂无待处理条目。"
                    : "当前筛选条件下没有匹配的已达成成就条目。";
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, emptyText);
            return;
        }

        var tableHeight = MathF.Max(200f, ImGui.GetContentRegionAvail().Y);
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
        ImGui.TableSetupColumn("状态"u8, ImGuiTableColumnFlags.WidthFixed, 96f);
        ImGui.TableSetupColumn("奖励道具"u8, ImGuiTableColumnFlags.WidthFixed, 196f);
        ImGui.TableSetupColumn("成就"u8, ImGuiTableColumnFlags.WidthFixed, 162f);
        ImGui.TableSetupColumn("分类"u8, ImGuiTableColumnFlags.WidthFixed, 112f);
        ImGui.TableSetupColumn("当前持有"u8, ImGuiTableColumnFlags.WidthFixed, 132f);
        ImGui.TableSetupColumn("处理建议 / 回购信息"u8, ImGuiTableColumnFlags.WidthStretch, 240f);
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, 56f);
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
                DrawShopGroupHeaderRow("非失物管理人回购项", $"共 {nonRepurchasable.Count} 项");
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
        ImGui.SameLine(0f, 6f);
        ImGui.AlignTextToFramePadding();
        var typeTag = entry.CanStoreInArmoire
            ? "[收藏柜]"
            : entry.ItemUiCategoryName.Length > 0 ? $"[{entry.ItemUiCategoryName}]" : "[其他]";
        ImGui.TextUnformatted($"{entry.ItemName} ");
        ImGui.SameLine(0f, 0f);
        UiFormat.DrawColoredText(
            entry.CanStoreInArmoire ? UiFormat.ColorGoldMuted : UiFormat.ColorMuted,
            typeTag);
        if (ImGui.IsItemHovered())
        {
            var storeInfo = entry.CanStoreInArmoire
                ? $"\n可放入收藏柜（收藏柜行号 {entry.CabinetRowId}" + (entry.CabinetSubCategoryName.Length > 0 ? $" · {entry.CabinetSubCategoryName}" : string.Empty) + "）"
                : "\n不可放入收藏柜（非收藏柜奖励）";
            var uiCat = entry.ItemUiCategoryName.Length > 0 ? $"\n物品类别：{entry.ItemUiCategoryName}" : string.Empty;
            ImGui.SetTooltip($"{entry.ItemName}（物品 ID：{entry.ItemId}）{uiCat}{storeInfo}");
        }

        // 3. 成就
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(entry.AchievementName);
        if (ImGui.IsItemHovered())
        {
            var description = entry.Description.Length > 0 ? $"\n{entry.Description}" : string.Empty;
            var rewardIndexText = entry.RewardIndex >= 0
                ? $"{entry.RewardIndex.ToString(CultureInfo.InvariantCulture)}（{entry.RewardBitmapSource}）"
                : "未知";
            ImGui.SetTooltip(
                $"{entry.AchievementName}（成就 ID：{entry.AchievementId}）\n{entry.CategoryPath} · {entry.Points} 点{description}\n奖励领取位：{rewardIndexText}  |  原始位值：{(status.RawRewardBit ? "1（已领取）" : "0（未领取）")}");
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
                    ? "\n\n该道具当前占用了投影台格位，可取出后转存到收藏柜释放空间。"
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
            ImGui.SetTooltip($"在游戏内打开成就界面并直接跳转到「{entry.AchievementName}」");
        }

        ImGui.PopID();
    }

    private void LocateAchievement(AchievementArmoireService service, AchievementRewardEntry entry)
    {
        if (!service.OpenAchievementById(entry.AchievementId))
        {
            this.ShowToast($"无法定位成就「{entry.AchievementName}」，请手动打开游戏内「角色 → 成就」。");
        }
    }

    private void DrawAdviceCell(AchievementRewardStatus status)
    {
        var entry = status.Entry;
        switch (status.State)
        {
            case AchievementRewardState.Unclaimed:
                var unclaimedText = entry.CanStoreInArmoire
                    ? "点击右侧「定位」领取后存入收藏柜"
                    : "点击右侧「定位」在成就界面领取";
                UiFormat.DrawColoredText(UiFormat.ColorGold, unclaimedText);
                if (ImGui.IsItemHovered())
                {
                    var followUp = entry.CanStoreInArmoire
                        ? "领取后再回旅馆房间打开收藏柜存入该道具。"
                        : "领取后按需右键使用解锁即可。";
                    ImGui.SetTooltip($"该成就已达成但奖励尚未领取：\n点击右侧「定位」按钮可直接跳转到游戏内对应成就领奖；{followUp}");
                }

                break;

            case AchievementRewardState.ClaimedPendingStore:
                if (status.HeldInGlamourDresser)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, "从投影台取出转存收藏柜（省投影台格位）");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(
                            $"该成就装备当前位于：{string.Join("、", status.HeldLocations)}。\n从投影台取出并改存收藏柜，既能完成收藏柜收录，又能省出 1 格投影台空间。");
                    }
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorAccent, "回旅馆打开收藏柜存入");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(
                            $"奖励已领取但尚未入收藏柜，当前找到的位置：{string.Join("、", status.HeldLocations)}。\n请前往旅馆房间打开收藏柜存入该道具（收藏柜每件道具只能存 1 件）。");
                    }
                }

                break;

            case AchievementRewardState.ClaimedUnused:
                UiFormat.DrawColoredText(UiFormat.ColorAccent, "道具已在持有中，右键使用解锁");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(
                        $"该非入柜成就奖励（{entry.ItemUiCategoryName}）已领取，当前位于：{string.Join("、", status.HeldLocations)}，但角色尚未解锁登记。\n取出后右键使用即可。");
                }

                break;

            case AchievementRewardState.ClaimedMissing:
                if (entry.CanRepurchase)
                {
                    var suffix = entry.CanStoreInArmoire ? "后入收藏柜" : string.Empty;
                    UiFormat.DrawColoredText(
                        UiFormat.ColorWarning,
                        $"失物管理人「{entry.RepurchaseShopName}」回购（{UiFormat.FormatGil(entry.RepurchasePrice)}）{suffix}");
                    if (ImGui.IsItemHovered())
                    {
                        var extraHint = entry.CanStoreInArmoire
                            ? "买回后再前往旅馆存入收藏柜。"
                            : "若该道具为庭具/家具且已摆放在房屋或个人房间中，则可忽略此提示。";
                        ImGui.SetTooltip(
                            $"奖励已领取，但未在已知持有位置找到（可能已被丢弃或出售）。\n可前往任一主城「失物管理人」（格里达尼亚旧街 / 利姆萨·罗敏萨上层甲板 / 乌尔达哈来生回廊）的「{entry.RepurchaseShopName}」处花 {UiFormat.FormatGil(entry.RepurchasePrice)} 回购。\n{extraHint}");
                    }
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorWarning, "尚未解锁且未在已知持有位置找到");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("奖励已领取，但角色尚未解锁且在当前已扫描容器中未找到该道具（请检查未扫描的雇员、邮箱或确认是否误丢）。");
                    }
                }

                break;

            case AchievementRewardState.ClaimedCabinetUnknown:
                var unknownText = status.HeldLocations.Count > 0
                    ? $"已在 {string.Join("、", status.HeldLocations)} 找到，请开一次收藏柜确认并存入"
                    : "回旅馆打开一次收藏柜后刷新确认";
                UiFormat.DrawColoredText(UiFormat.ColorWarning, unknownText);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(
                        "奖励已领取，但当前角色尚未同步过收藏柜数据，无法确认是否已经入柜。\n前往旅馆房间打开一次收藏柜即可自动缓存并刷新状态。");
                }

                break;

            case AchievementRewardState.InArmoire:
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, "已入收藏柜，无需处理");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("该道具已在收藏柜中，无需再领取或回购。");
                }

                break;

            case AchievementRewardState.CompletedResolved:
                var resolvedText = status.UnlockStatus == ItemUnlockStatus.Unlocked
                    ? "已解锁使用，无需处理"
                    : "已领取（非收藏柜道具）";
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, resolvedText);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(
                        status.UnlockStatus == ItemUnlockStatus.Unlocked
                            ? "该成就奖励已领取并完成解锁/登记。"
                            : "该非收藏柜成就奖励已领取。");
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
            this.ShowToast("当前没有待处理的成就奖励条目。");
            return;
        }

        var lines = new List<string>
        {
            $"StockMate 成就奖励待处理清单（待领取 {report.UnclaimedCount} / 待存入收藏柜 {report.ClaimedPendingStoreCount} / 已领取未使用 {report.ClaimedUnusedCount} / 疑似丢弃 {report.ClaimedMissingCount} / 待确认收藏柜 {report.ClaimedCabinetUnknownCount}）",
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
                    $"已领取未使用：当前在 {string.Join("、", status.HeldLocations)}，右键使用解锁",
                AchievementRewardState.ClaimedCabinetUnknown => status.HeldLocations.Count > 0
                    ? $"待确认收藏柜：当前在 {string.Join("、", status.HeldLocations)}，请打开一次收藏柜确认"
                    : "待确认收藏柜：请打开一次收藏柜后刷新",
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
            lines.Add("== 其他未定位项 ==");
            foreach (var status in missingOther)
            {
                lines.Add($"- [疑似丢弃] {status.Entry.AchievementName} → {status.Entry.ItemName}（尚未解锁且未在已知持有位置找到）");
            }
        }

        ImGui.SetClipboardText(string.Join(Environment.NewLine, lines));
        this.ShowToast($"已复制 {actionable.Count} 条待处理条目到剪贴板（失物回购已按商店分组）。");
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
        ShopFilterRepurchasableOnly => "仅可失物管理人回购",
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
        ScopeFilterArmoireOnly => "仅可入收藏柜",
        ScopeFilterNonArmoireOnly => "非收藏柜奖励",
        _ => "全部奖励成就",
    };

    private static string GetStatusFilterLabel(int value) => value switch
    {
        StatusFilterUnclaimed => "待领取（未领奖励）",
        StatusFilterPendingStore => "待存入收藏柜",
        StatusFilterUnused => "已领取·未使用",
        StatusFilterMissing => "疑似丢弃·可回购",
        StatusFilterCabinetUnknown => "待确认收藏柜",
        StatusFilterInArmoire => "已入收藏柜",
        StatusFilterCompletedResolved => "已领取 / 已解锁",
        StatusFilterAllCompleted => "全部已达成",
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
        AchievementRewardState.ClaimedUnused => "已领取·未使用",
        AchievementRewardState.ClaimedMissing => status.Entry.CanRepurchase ? "疑似丢弃·可回购" : "疑似丢弃",
        AchievementRewardState.ClaimedCabinetUnknown => "待确认收藏柜",
        AchievementRewardState.InArmoire => "已入收藏柜",
        AchievementRewardState.CompletedResolved => status.UnlockStatus == ItemUnlockStatus.Unlocked ? "已解锁使用" : "已领取",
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
        AchievementRewardState.Unclaimed => "成就已达成，但奖励还未在成就界面领取。",
        AchievementRewardState.ClaimedPendingStore => "奖励已领取但尚未放入收藏柜；当前在已知持有位置中找到了该道具。",
        AchievementRewardState.ClaimedUnused => "非收藏柜奖励已领取且在持有中，但角色尚未右键使用解锁。",
        AchievementRewardState.ClaimedMissing => status.Entry.CanRepurchase
            ? "奖励已领取，但未在收藏柜与已知持有位置中找到（疑似已丢弃或出售，可去失物管理人回购）。"
            : "奖励已领取，但角色尚未解锁且在当前已知持有位置中未找到。",
        AchievementRewardState.ClaimedCabinetUnknown => "奖励已领取，但当前角色尚未同步过收藏柜数据，无法确认是否已放入收藏柜。",
        AchievementRewardState.InArmoire => "该道具已放入收藏柜。",
        AchievementRewardState.CompletedResolved => status.UnlockStatus == ItemUnlockStatus.Unlocked
            ? "该非收藏柜奖励已领取并完成解锁/登记。"
            : "该非收藏柜奖励已领取。",
        _ => "尚未达成该成就。",
    };
}
