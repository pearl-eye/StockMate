using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Achievements;
using StockMate.Presentation;

namespace StockMate.Windows;

/// <summary>
/// 【成就收藏柜】页面：展示当前角色已达成的道具奖励成就，
/// 区分待领取、待存入收藏柜、已领取待使用、可回购或下落待查、待核对收藏柜及已处理状态，
/// 并支持定位游戏内对应成就。
/// </summary>
internal sealed partial class AchievementArmoireView
{
    private const int ScopeFilterAll = 0;
    private const int ScopeFilterArmoireOnly = 1;
    private const int ScopeFilterNonArmoireOnly = 2;

    private const int SortByPriority = 0;
    private const int SortByCatalogOrder = 1;
    private const int SortByItemName = 2;
    private const int SortByRepurchasePrice = 3;
    private const int SortByRepurchaseShop = 4;

    private const string ShopFilterAll = "";
    private const string ShopFilterRepurchasableOnly = "__REPURCHASABLE__";

    private const double ToastSeconds = 3.5d;
    private const long RetainerSampleIntervalMs = 1000L;

    private readonly Plugin plugin;
    private string searchText = string.Empty;
    private int scopeFilter = ScopeFilterAll;
    private AchievementArmoireStatusFilter statusFilter = AchievementArmoireStatusFilter.AllActionable;
    private uint kindFilter;
    private string repurchaseShopFilter = ShopFilterAll;
    private int sortMode = SortByPriority;
    private bool groupRepurchaseByShop;
    private string? toastMessage;
    private DateTime toastUntilUtc = DateTime.MinValue;
    private long lastRetainerSnapshotRevision = -1;
    private long lastRetainerSampleTick;
    private int cachedRetainerCount;
    private int totalRetainerCount;

    public AchievementArmoireView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        var service = this.plugin.AchievementArmoire;
        service.EnsureAchievementDataRequested();
        var report = service.GetReport();

        this.DrawHeader(report, service);

        if (!report.CatalogReady)
        {
            ImGui.Spacing();
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, "暂时无法显示成就奖励，请稍后刷新。");
            return;
        }

        if (!report.AchievementDataLoaded)
        {
            ImGui.Spacing();
            this.DrawAchievementDataPrompt(service, report);
            this.DrawToast();
            return;
        }

        this.DrawSyncStatusBar(report);

        this.statusFilter = AchievementArmoireUiHelpers.NormalizeStatusFilter(
            this.statusFilter,
            report.ClaimedCabinetUnknownCount,
            report.HasCabinetData);

        var visible = this.GetVisibleEntries(report);
        this.DrawStatusPillBar(report, visible.Count);
        ImGui.Spacing();
        ImGui.Separator();

        this.DrawFilterBar(report);
        visible = this.GetVisibleEntries(report);

        this.DrawToast();
        ImGui.Separator();

        this.DrawTable(visible, report, service);
    }

    private void DrawHeader(AchievementArmoireReport report, AchievementArmoireService service)
    {
        UiFormat.DrawColoredText(UiFormat.ColorGold, "成就收藏柜");
        ImGui.SameLine(0f, UiTheme.Scaled(12f));

        if (!report.AchievementDataLoaded)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "等待读取成就");
            return;
        }

        UiFormat.DrawColoredText(
            UiFormat.ColorMuted,
            $"已达成 {InventoryUiHelpers.FormatCount(report.CompletedCount)} 项（可存入收藏柜 {InventoryUiHelpers.FormatCount(report.CompletedArmoireCount)} / 其他 {InventoryUiHelpers.FormatCount(report.CompletedNonArmoireCount)}）  |  待处理 {InventoryUiHelpers.FormatCount(report.ActionableCount)}");

        var rowRightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var framePadX = ImGui.GetStyle().FramePadding.X * 2f;
        var gap = UiTheme.Scaled(6f);
        var actionsGap = UiTheme.Scaled(12f);
        var refreshWidth = ImGui.CalcTextSize("刷新").X + framePadX;
        var openAchWidth = ImGui.CalcTextSize("打开游戏成就界面").X + framePadX;
        var totalActionsWidth = refreshWidth + gap + openAchWidth;
        if (!InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, totalActionsWidth, rowRightEdge, isFirstInRow: false, actionsGap))
        {
            ImGui.SameLine(0f, actionsGap);
        }

        if (ImGui.SmallButton("刷新##armoireRefresh"u8))
        {
            this.plugin.Inventory.RequestImmediateRefresh();
            service.Invalidate();
            this.ShowToast("正在刷新成就奖励状态。");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("根据当前库存和成就记录更新奖励状态。雇员物品以上次扫描结果为准。");
        }

        ImGui.SameLine(0f, gap);
        if (ImGui.SmallButton("打开游戏成就界面##armoireOpenAch"u8))
        {
            if (!service.OpenAchievementUi())
            {
                this.ShowToast("请在游戏内打开「角色 → 成就」。");
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("打开游戏内的「角色 → 成就」界面。");
        }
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
                "点击「读取成就数据」查看奖励。若一直没有显示，请打开游戏内的「角色 → 成就」。");
        }

        ImGui.Spacing();
        ImGui.BeginDisabled(!loggedIn);
        UiFormat.PushGoldButtonStyle();
        var requestClicked = ImGui.Button("读取成就数据###armoireRequestData"u8);
        UiFormat.PopButtonStyle();
        if (requestClicked && !service.RequestAchievementData())
        {
            this.ShowToast("请稍后重试，或打开游戏内的「角色 → 成就」。");
        }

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
            $"共 {report.TotalCount} 件奖励，其中 {report.ArmoireCatalogCount} 件可存入收藏柜。");
    }

    private void DrawSyncStatusBar(AchievementArmoireReport report)
    {
        var rowRightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var sepGap = UiTheme.Scaled(8f);
        var sepWidth = ImGui.CalcTextSize("|").X + (sepGap * 2f);

        var achTime = report.AchievementCachedAtUtc != default ? FormatShortLocalTime(report.AchievementCachedAtUtc) : null;
        var achText = AchievementArmoireUiHelpers.FormatDataSourceLabel("成就", report.AchievementDataLive, achTime);
        var achColor = report.AchievementDataLive ? UiFormat.ColorSuccess : UiFormat.ColorTextSoft;

        var cabTime = report.CabinetCachedAtUtc != default ? FormatShortLocalTime(report.CabinetCachedAtUtc) : null;
        var cabText = AchievementArmoireUiHelpers.FormatDataSourceLabel("收藏柜", report.CabinetDataLive, cabTime);
        var cabColor = report.CabinetDataLive
            ? UiFormat.ColorSuccess
            : cabTime is not null ? UiFormat.ColorTextSoft : UiFormat.ColorWarning;

        var dresserTime = report.GlamourDresserCachedAtUtc != default ? FormatShortLocalTime(report.GlamourDresserCachedAtUtc) : null;
        var dresserText = AchievementArmoireUiHelpers.FormatDataSourceLabel("投影台", report.GlamourDresserDataLive, dresserTime);
        var dresserColor = report.GlamourDresserDataLive
            ? UiFormat.ColorSuccess
            : dresserTime is not null ? UiFormat.ColorTextSoft : UiFormat.ColorMuted;

        var (cachedRetainers, totalRetainers) = this.GetRetainerScanCounts();
        var retainerText = AchievementArmoireUiHelpers.FormatRetainerSyncLabel(cachedRetainers, totalRetainers);
        var retainerColor = cachedRetainers > 0 ? UiFormat.ColorTextSoft : UiFormat.ColorMuted;

        UiFormat.DrawColoredText(UiFormat.ColorMuted, "来源：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        UiFormat.DrawColoredText(achColor, achText);

        DrawFlowSourceSegment(cabColor, cabText, rowRightEdge, sepGap, sepWidth);
        DrawFlowSourceSegment(dresserColor, dresserText, rowRightEdge, sepGap, sepWidth);
        DrawFlowSourceSegment(retainerColor, retainerText, rowRightEdge, sepGap, sepWidth);

        if (!report.HasCabinetData)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "请在旅馆房间打开收藏柜和投影台，记录其中的装备。");
        }

        ImGui.Spacing();
    }

    private (int CachedRetainers, int TotalRetainers) GetRetainerScanCounts()
    {
        var inventory = this.plugin.Inventory;
        var revision = inventory.SnapshotRevision;
        var nowTick = Environment.TickCount64;
        if (this.lastRetainerSnapshotRevision != revision || nowTick - this.lastRetainerSampleTick >= RetainerSampleIntervalMs)
        {
            var retainers = inventory.GetRetainers();
            this.totalRetainerCount = retainers.Count;
            var cached = 0;
            if (retainers.Count > 0)
            {
                for (var i = 0; i < retainers.Count; i++)
                {
                    if (retainers[i].LastScannedAtUtc.HasValue)
                    {
                        cached++;
                    }
                }
            }
            else if (inventory.CurrentSnapshot is { } snapshot)
            {
                var cachedKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var c in snapshot.Containers)
                {
                    if (c.Scope == Inventory.InventoryScope.Retainer && !string.IsNullOrWhiteSpace(c.RetainerKey))
                    {
                        cachedKeys.Add(c.RetainerKey);
                    }
                }

                foreach (var key in snapshot.RetainerEquippedByKey.Keys)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        cachedKeys.Add(key);
                    }
                }

                cached = cachedKeys.Count;
            }

            this.cachedRetainerCount = cached;
            this.lastRetainerSnapshotRevision = revision;
            this.lastRetainerSampleTick = nowTick;
        }

        return (this.cachedRetainerCount, this.totalRetainerCount);
    }

    private static void DrawFlowSourceSegment(Vector4 color, string text, float rowRightEdge, float sepGap, float sepWidth)
    {
        var segWidth = ImGui.CalcTextSize(text).X;
        var prevRight = ImGui.GetItemRectMax().X;
        if (!InventoryUiHelpers.ShouldWrapFlowItem(prevRight, sepWidth + segWidth, rowRightEdge, isFirstInRow: false, 0f))
        {
            ImGui.SameLine(0f, sepGap);
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "|");
            ImGui.SameLine(0f, sepGap);
        }

        UiFormat.DrawColoredText(color, text);
    }

    private void DrawStatusPillBar(AchievementArmoireReport report, int visibleCount)
    {
        var pills = AchievementArmoireUiHelpers.BuildStatusPills(
            report.ActionableCount,
            report.UnclaimedCount,
            report.ClaimedPendingStoreCount,
            report.ClaimedUnusedCount,
            report.ClaimedMissingCount,
            report.ClaimedCabinetUnknownCount,
            report.HasCabinetData,
            report.InArmoireCount,
            report.CompletedResolvedCount,
            report.CompletedCount);

        var rowRightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var pillGap = UiTheme.Scaled(6f);
        var pillPadX = UiTheme.Scaled(16f);
        var dividerGap = UiTheme.Scaled(6f);
        var dividerWidth = ImGui.CalcTextSize("|").X + (dividerGap * 2f);
        var firstInRow = true;
        var drewGroupDivider = false;
        var rowTopY = ImGui.GetCursorPosY();

        for (var i = 0; i < pills.Count; i++)
        {
            var pill = pills[i];
            var label = $"{pill.ShortName} {InventoryUiHelpers.FormatCount(pill.Count)}";
            var pillWidth = ImGui.CalcTextSize(label).X + pillPadX;

            if (pill.IsCompletedGroup && !drewGroupDivider)
            {
                drewGroupDivider = true;
                if (!firstInRow)
                {
                    var prevRight = ImGui.GetItemRectMax().X;
                    if (!InventoryUiHelpers.ShouldWrapFlowItem(prevRight, dividerWidth + pillWidth, rowRightEdge, isFirstInRow: false, dividerGap))
                    {
                        ImGui.SameLine(0f, dividerGap);
                        ImGui.SetCursorPosY(rowTopY + UiTheme.Scaled(3f));
                        UiFormat.DrawColoredText(UiFormat.ColorMuted, "|");
                        ImGui.SameLine(0f, dividerGap);
                        ImGui.SetCursorPosY(rowTopY);
                    }
                    else
                    {
                        rowTopY = ImGui.GetCursorPosY();
                    }
                }
            }
            else if (!firstInRow)
            {
                var prevRight = ImGui.GetItemRectMax().X;
                if (!InventoryUiHelpers.ShouldWrapFlowItem(prevRight, pillWidth, rowRightEdge, isFirstInRow: false, pillGap))
                {
                    ImGui.SameLine(0f, pillGap);
                    ImGui.SetCursorPosY(rowTopY);
                }
                else
                {
                    rowTopY = ImGui.GetCursorPosY();
                }
            }

            firstInRow = false;
            var active = this.statusFilter == pill.Filter;
            var tone = AchievementArmoireUiHelpers.ResolvePillColorTone(pill.Count, pill.Filter, pill.BaseTone, active);
            var color = ResolvePillToneColor(tone);
            if (UiFormat.DrawFilterPill(pill.Id, label, color, active))
            {
                this.statusFilter = AchievementArmoireUiHelpers.ToggleStatusFilter(this.statusFilter, pill.Filter);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(BuildPillTooltip(pill, report, active));
            }
        }

        // 行尾高亮结果计数（与库存页保持一致）
        var visibleText = InventoryUiHelpers.FormatCount(visibleCount);
        var completedText = InventoryUiHelpers.FormatCount(report.CompletedCount);
        var summaryFullText = $"当前显示 {visibleText} / {completedText} 项";
        var summaryWidth = ImGui.CalcTextSize(summaryFullText).X;
        var summaryGap = UiTheme.Scaled(12f);
        var wrapSummary = InventoryUiHelpers.ShouldWrapFlowItem(
            ImGui.GetItemRectMax().X, summaryWidth, rowRightEdge, isFirstInRow: false, summaryGap);
        float textY;
        if (wrapSummary)
        {
            textY = ImGui.GetCursorPosY();
        }
        else
        {
            ImGui.SameLine(0f, summaryGap);
            textY = rowTopY + UiTheme.Scaled(3f);
            ImGui.SetCursorPosY(textY);
        }

        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, "当前显示 ");
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(visibleCount > 0 ? UiFormat.ColorAccent : UiFormat.ColorMuted, visibleText);
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(UiFormat.ColorMuted, " / ");
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorPosY(textY);
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, $"{completedText} 项");

        if (report.RepurchasableMissingCount > 0)
        {
            var repurchaseText = $"可回购 {InventoryUiHelpers.FormatCount(report.RepurchasableMissingCount)} 项 · 约 {UiFormat.FormatGil(report.MissingRepurchaseGil)}";
            var repurchaseWidth = ImGui.CalcTextSize(repurchaseText).X;
            var repurchaseGap = UiTheme.Scaled(12f);
            if (!InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, repurchaseWidth, rowRightEdge, isFirstInRow: false, repurchaseGap))
            {
                ImGui.SameLine(0f, repurchaseGap);
                ImGui.SetCursorPosY(textY);
            }

            UiFormat.DrawColoredText(UiFormat.ColorGoldMuted, repurchaseText);
        }
    }

    private static string BuildPillTooltip(AchievementStatusPillItem pill, AchievementArmoireReport report, bool active)
    {
        var extra = pill.Filter == AchievementArmoireStatusFilter.Unclaimed && report.UnclaimedCount > 0
            ? $"\n包含可存入收藏柜 {InventoryUiHelpers.FormatCount(report.UnclaimedArmoireCount)} 项，其他奖励 {InventoryUiHelpers.FormatCount(report.UnclaimedNonArmoireCount)} 项。"
            : string.Empty;

        if (pill.Filter == AchievementArmoireStatusFilter.AllActionable)
        {
            return active
                ? "显示全部待处理奖励。"
                : "点击查看全部待处理奖励。";
        }

        return active
            ? $"点击返回「待处理」。{extra}"
            : $"点击查看「{pill.ShortName}」，再次点击返回「待处理」。{extra}";
    }

    private static Vector4 ResolvePillToneColor(AchievementStatusPillTone tone) => tone switch
    {
        AchievementStatusPillTone.Gold => UiFormat.ColorGold,
        AchievementStatusPillTone.Accent => UiFormat.ColorAccent,
        AchievementStatusPillTone.Warning => UiFormat.ColorWarning,
        AchievementStatusPillTone.Success => UiFormat.ColorSuccess,
        AchievementStatusPillTone.Neutral => UiFormat.ColorTextSoft,
        _ => UiFormat.ColorMuted,
    };

    private static void BeginFlowGroup(ref bool firstInRow, float groupWidth, float rowRightEdge, float spacing)
    {
        if (firstInRow)
        {
            firstInRow = false;
            return;
        }

        var prevRight = ImGui.GetItemRectMax().X;
        if (!InventoryUiHelpers.ShouldWrapFlowItem(prevRight, groupWidth, rowRightEdge, isFirstInRow: false, spacing))
        {
            ImGui.SameLine(0f, spacing);
        }
    }

    private static float MeasureLabeledControl(string label, float controlWidth) =>
        ImGui.CalcTextSize(label).X + UiTheme.Scaled(4f) + controlWidth;

    private void DrawFilterBar(AchievementArmoireReport report)
    {
        ImGui.Spacing();
        var rowRightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var itemGap = UiTheme.Scaled(10f);
        var framePadX = ImGui.GetStyle().FramePadding.X * 2f;

        var firstInRow = true;

        var searchWidth = UiTheme.Scaled(168f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("搜索：", searchWidth), rowRightEdge, itemGap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##armoireSearch"u8, "成就、道具或位置"u8, ref this.searchText, 128);

        var scopeWidth = UiTheme.Scaled(124f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("范围：", scopeWidth), rowRightEdge, itemGap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("范围："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(scopeWidth);
        if (ImGui.BeginCombo("##armoireScopeFilter"u8, GetScopeFilterLabel(this.scopeFilter)))
        {
            DrawIntOption(ScopeFilterAll, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            DrawIntOption(ScopeFilterArmoireOnly, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            DrawIntOption(ScopeFilterNonArmoireOnly, this.scopeFilter, GetScopeFilterLabel, v => this.scopeFilter = v, "scope");
            ImGui.EndCombo();
        }

        var kindWidth = UiTheme.Scaled(116f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("分类：", kindWidth), rowRightEdge, itemGap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("分类："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(kindWidth);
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

        var shopWidth = UiTheme.Scaled(152f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("回购商店：", shopWidth), rowRightEdge, itemGap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("回购商店："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(shopWidth);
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

        ImGui.Spacing();
        firstInRow = true;

        var sortWidth = UiTheme.Scaled(134f);
        BeginFlowGroup(ref firstInRow, MeasureLabeledControl("排序：", sortWidth), rowRightEdge, itemGap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序："u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(sortWidth);
        if (ImGui.BeginCombo("##armoireSortMode"u8, GetSortModeLabel(this.sortMode)))
        {
            DrawIntOption(SortByPriority, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByRepurchaseShop, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByCatalogOrder, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByItemName, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            DrawIntOption(SortByRepurchasePrice, this.sortMode, GetSortModeLabel, v => this.sortMode = v, "sort");
            ImGui.EndCombo();
        }

        var groupBoxWidth = ImGui.GetFrameHeight() + UiTheme.Scaled(6f) + ImGui.CalcTextSize("按商店分组").X;
        BeginFlowGroup(ref firstInRow, groupBoxWidth, rowRightEdge, itemGap);
        ImGui.Checkbox("按商店分组##armoireGroupByShop"u8, ref this.groupRepurchaseByShop);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按失物管理人的商店分页列出奖励，并分别计算回购总价。");
        }

        var resetWidth = ImGui.CalcTextSize("重置筛选").X + framePadX;
        BeginFlowGroup(ref firstInRow, resetWidth, rowRightEdge, itemGap);
        if (ImGui.Button("重置筛选##armoireReset"u8))
        {
            this.ResetFilters();
        }

        var copyWidth = ImGui.CalcTextSize("复制待处理清单").X + framePadX;
        BeginFlowGroup(ref firstInRow, copyWidth, rowRightEdge, itemGap);
        var hasActionable = report.ActionableCount > 0;
        if (!hasActionable)
        {
            ImGui.BeginDisabled(true);
            UiFormat.PushMutedButtonStyle();
            ImGui.Button("复制待处理清单##armoireCopy"u8);
            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("当前没有待处理的成就奖励。");
            }
        }
        else
        {
            if (ImGui.Button("复制待处理清单##armoireCopy"u8))
            {
                this.CopyActionableList(report);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("将所有待处理奖励及回购清单复制到剪贴板。");
            }
        }

        ImGui.Spacing();
    }

    private void ResetFilters()
    {
        this.searchText = string.Empty;
        this.scopeFilter = ScopeFilterAll;
        this.statusFilter = AchievementArmoireStatusFilter.AllActionable;
        this.kindFilter = 0;
        this.repurchaseShopFilter = ShopFilterAll;
        this.sortMode = SortByPriority;
        this.groupRepurchaseByShop = false;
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

    private static string GetSortModeLabel(int value) => value switch
    {
        SortByRepurchaseShop => "按失物管理人商店",
        SortByCatalogOrder => "按成就分类",
        SortByItemName => "按道具名称",
        SortByRepurchasePrice => "按回购价格",
        _ => "待处理优先",
    };
}
