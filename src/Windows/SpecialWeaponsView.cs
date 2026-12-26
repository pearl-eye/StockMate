using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.SpecialWeapons;

namespace StockMate.Windows;

/// <summary>
/// 一级页面【特殊武器】：
/// 收录 25 个特殊武器系列（绝境战、六代战职肝武、三代生产采集肝武、深宫、发光蛮神及其他稀有外观），
/// 复用本地库存/雇员/收藏柜/投影台/兵装库与角色成就数据实时核对收录状态，零外部插件依赖。
/// </summary>
internal sealed partial class SpecialWeaponsView
{
    private const string SlotContextPopupId = "StockMateSpecialWeaponSlotCtx";
    private const double ToastSeconds = 3.5d;

    private static readonly SpecialWeaponSeriesGroup[] AllGroups =
    [
        SpecialWeaponSeriesGroup.Ultimate,
        SpecialWeaponSeriesGroup.CombatRelic,
        SpecialWeaponSeriesGroup.CrafterGathererRelic,
        SpecialWeaponSeriesGroup.DeepDungeonAndPrimal,
        SpecialWeaponSeriesGroup.OtherRare,
    ];

    private enum CollectFilterMode
    {
        All = 0,
        CollectedOnly = 1,
        UncollectedOnly = 2,
    }

    private readonly Plugin plugin;
    private SpecialWeaponSeriesGroup activeGroup = SpecialWeaponSeriesGroup.Ultimate;
    private string selectedSeriesCode = "Ultimate";
    private string searchText = string.Empty;
    private CollectFilterMode collectFilter = CollectFilterMode.All;

    private string? toastMessage;
    private DateTime toastUntilUtc = DateTime.MinValue;

    // 右键菜单上下文（提升到表格外部绘制，避免滚动裁剪关闭弹窗）
    private SlotContextData? contextSlot;
    private bool openContextPopup;

    private sealed record SlotContextData(
        uint ItemId,
        string ItemName,
        uint ShieldItemId,
        string ShieldName,
        string SeriesName,
        string StageFullName,
        IReadOnlyList<uint> RelatedAchievementIds);

    public SpecialWeaponsView(Plugin plugin)
    {
        this.plugin = plugin;
        this.activeGroup = plugin.Configuration.SpecialWeaponActiveGroup;
        this.selectedSeriesCode = string.IsNullOrWhiteSpace(plugin.Configuration.SpecialWeaponSelectedSeriesCode)
            ? "Ultimate"
            : plugin.Configuration.SpecialWeaponSelectedSeriesCode;
    }

    public void Draw()
    {
        var service = this.plugin.SpecialWeapons;
        service.EnsureAchievementDataRequested();

        var config = this.plugin.Configuration;
        var report = service.GetReport(config.SpecialWeaponLinearProgress);

        this.DrawHeader(report);
        if (!report.CatalogReady || report.SeriesProgress.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, "暂时无法显示特殊武器，请稍后刷新。");
            return;
        }

        this.DrawSyncStatusBar(report, service);
        ImGui.Separator();

        var activeSeries = this.DrawSeriesNavigation(report);
        ImGui.Separator();

        this.DrawToolbarAndLegend(activeSeries, config);
        this.DrawToast();
        ImGui.Spacing();

        if (activeSeries.Series.IsMultiStage)
        {
            this.DrawMultiStageMatrix(activeSeries, service);
        }
        else
        {
            this.DrawSingleStageGrid(activeSeries, service);
        }

        this.DrawSlotContextMenu(service);
    }

    private void DrawHeader(SpecialWeaponReport report)
    {
        UiFormat.DrawColoredText(UiFormat.ColorGold, "特殊武器");
        ImGui.SameLine(0f, UiTheme.Scaled(12f));

        if (report.CatalogReady && report.TotalAvailableSlots > 0)
        {
            var pct = report.TotalCollectedSlots * 100f / report.TotalAvailableSlots;
            UiFormat.DrawStatusPill(
                $"已收录 {report.TotalCollectedSlots} / {report.TotalAvailableSlots}（{pct:0.0}%）",
                UiFormat.ColorGold);
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                $"共 {report.SeriesProgress.Count} 个系列 · 实际持有 {report.TotalDirectOwnedSlots} 把 · 左键点击图标或名称可复制武器全称");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "按系列、职业和名称查找特殊武器");
        }

        ImGui.Spacing();
    }

    private void DrawSyncStatusBar(SpecialWeaponReport report, SpecialWeaponService service)
    {
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "查询范围：");
        ImGui.SameLine(0f, UiTheme.Scaled(6f));

        // 1. 成就状态
        if (report.AchievementDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "成就（实时）");
        }
        else if (report.AchievementDataLoaded && report.AchievementCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(UiFormat.ColorTextSoft, $"成就（上次记录 {FormatShortTime(report.AchievementCachedAtUtc)}）");
            if (service.IsAchievementRequestPending)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                UiFormat.DrawColoredText(UiFormat.ColorAccent, "同步中…");
            }
            else
            {
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                ImGui.BeginDisabled(!this.plugin.Inventory.IsLoggedIn);
                if (ImGui.SmallButton("刷新成就###swReqAch"u8))
                {
                    if (!service.RequestAchievementData())
                    {
                        this.ShowToast("请稍后重试，或打开游戏内的「角色 → 成就」。");
                    }
                }

                ImGui.EndDisabled();
            }
        }
        else if (service.IsAchievementRequestPending)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "成就（读取中…）");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "成就（未读取）");
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.BeginDisabled(!this.plugin.Inventory.IsLoggedIn);
            if (ImGui.SmallButton("读取成就###swReqAch"u8))
            {
                if (!service.RequestAchievementData())
                {
                    this.ShowToast("请稍后重试，或打开游戏内的「角色 → 成就」。");
                }
            }

            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("根据已达成的成就补充武器收录记录，包括升级或丢弃前获得的武器。");
            }
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "|");
        ImGui.SameLine(0f, UiTheme.Scaled(12f));

        // 2. 收藏柜
        if (report.CabinetDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "收藏柜（实时）");
        }
        else if (report.CabinetCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(UiFormat.ColorTextSoft, $"收藏柜（上次记录 {FormatShortTime(report.CabinetCachedAtUtc)}）");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "收藏柜（未同步）");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        // 3. 投影台
        if (report.GlamourDresserDataLive)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "投影台（实时）");
        }
        else if (report.GlamourDresserCachedAtUtc != default)
        {
            UiFormat.DrawColoredText(UiFormat.ColorTextSoft, $"投影台（上次记录 {FormatShortTime(report.GlamourDresserCachedAtUtc)}）");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "投影台（未同步）");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));

        // 4. 雇员缓存
        var retainerColor = report.CachedRetainerCount > 0 ? UiFormat.ColorTextSoft : UiFormat.ColorMuted;
        UiFormat.DrawColoredText(
            retainerColor,
            report.CachedRetainerCount > 0 ? $"雇员（已扫描 {report.CachedRetainerCount} 名）" : "雇员（未扫描）");

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        if (ImGui.SmallButton("刷新###swRefresh"u8))
        {
            this.plugin.Inventory.RequestImmediateRefresh();
            service.Invalidate();
            this.ShowToast("已更新库存、投影台、收藏柜和成就记录。");
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("查询范围包括已装备的物品、兵装库、背包、陆行鸟包、高级陆行鸟包、已扫描的雇员库存和装备、收藏柜、投影台及角色成就。");
        }
    }

    private SpecialWeaponSeriesProgress DrawSeriesNavigation(SpecialWeaponReport report)
    {
        // 第一排：5 个大类分组按钮
        for (var i = 0; i < AllGroups.Length; i++)
        {
            var group = AllGroups[i];
            if (i > 0)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
            }

            var groupCollected = 0;
            var groupTotal = 0;
            foreach (var sp in report.SeriesProgress)
            {
                if (sp.Series.Group == group)
                {
                    groupCollected += sp.CollectedCount;
                    groupTotal += sp.TotalAvailableCount;
                }
            }

            var isActive = this.activeGroup == group;
            if (isActive)
            {
                UiFormat.PushGoldButtonStyle();
            }

            var label = $"{SpecialWeaponClassification.GetGroupDisplayName(group)} ({groupCollected}/{groupTotal})###swGrp_{(int)group}";
            if (ImGui.Button(label))
            {
                this.activeGroup = group;
                var firstInGroup = report.SeriesProgress.FirstOrDefault(sp => sp.Series.Group == group);
                if (firstInGroup is not null)
                {
                    this.selectedSeriesCode = firstInGroup.Series.Code;
                }

                this.SaveBrowseSelection();
            }

            if (isActive)
            {
                UiFormat.PopButtonStyle();
            }
        }

        var groupSeries = report.SeriesProgress.Where(sp => sp.Series.Group == this.activeGroup).ToList();
        if (groupSeries.Count == 0)
        {
            groupSeries = report.SeriesProgress.ToList();
        }

        var selected = groupSeries.FirstOrDefault(sp => string.Equals(sp.Series.Code, this.selectedSeriesCode, StringComparison.Ordinal))
            ?? groupSeries[0];
        this.selectedSeriesCode = selected.Series.Code;

        // 第二排：同组下的系列按钮（绝境战只有 1 个系列，改为直接展示各绝本低保图腾汇总条）
        if (groupSeries.Count > 1)
        {
            ImGui.Spacing();
            var availX = ImGui.GetContentRegionAvail().X;
            var lineUsed = 0f;
            var spacingX = UiTheme.Scaled(6f);
            for (var i = 0; i < groupSeries.Count; i++)
            {
                var sp = groupSeries[i];
                var btnLabel = $"{sp.Series.Name} ({sp.CollectedCount}/{sp.TotalAvailableCount})###swSer_{sp.Series.Code}";
                var textW = ImGui.CalcTextSize($"{sp.Series.Name} ({sp.CollectedCount}/{sp.TotalAvailableCount})").X
                    + (ImGui.GetStyle().FramePadding.X * 2f) + UiTheme.Scaled(4f);
                if (i > 0 && lineUsed + spacingX + textW <= availX)
                {
                    ImGui.SameLine(0f, spacingX);
                    lineUsed += spacingX + textW;
                }
                else
                {
                    lineUsed = textW;
                }

                var isSel = ReferenceEquals(sp, selected);
                if (isSel)
                {
                    UiFormat.PushGoldButtonStyle();
                }

                if (ImGui.SmallButton(btnLabel))
                {
                    this.selectedSeriesCode = sp.Series.Code;
                    selected = sp;
                    this.SaveBrowseSelection();
                }

                if (isSel)
                {
                    UiFormat.PopButtonStyle();
                }

                if (ImGui.IsItemHovered())
                {
                    var linearNote = sp.Series.IsLinearProgression ? " · 逐步升级" : string.Empty;
                    ImGui.SetTooltip(
                        $"{sp.Series.Name}（{sp.Series.Stages.Count} 个阶段 / {sp.Series.JobIds.Count} 个职业{linearNote}）\n已收录 {sp.CollectedCount} / {sp.TotalAvailableCount}（实际持有 {sp.DirectOwnedCount}）");
                }
            }
        }
        else if (string.Equals(selected.Series.Code, "Ultimate", StringComparison.Ordinal))
        {
            ImGui.Spacing();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "兑换图腾：");
            for (var i = 0; i < selected.StageProgress.Count; i++)
            {
                var sp = selected.StageProgress[i];
                if (sp.Stage.TotemItemId == 0)
                {
                    continue;
                }

                ImGui.SameLine(0f, UiTheme.Scaled(8f));
                var totemMeta = this.plugin.Inventory.GetItemMetadata(sp.Stage.TotemItemId);
                var totemColor = sp.TotemQuantity > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted;
                UiFormat.DrawColoredText(totemColor, $"{sp.Stage.Name}×{sp.TotemQuantity}");
                if (ImGui.IsItemHovered())
                {
                    var totemName = UiFormat.ResolveItemDisplayName(sp.Stage.TotemItemId, totemMeta.Name);
                    var locLine = sp.TotemLocations.Count > 0
                        ? $"存放位置：{string.Join("、", sp.TotemLocations)}"
                        : "图腾库存为零";
                    ImGui.SetTooltip($"{sp.Stage.FullName}\n兑换道具：{totemName} ×{sp.TotemQuantity}\n{locLine}\n左键点击复制图腾名称");
                }

                if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                {
                    UiFormat.CopyItemName(UiFormat.ResolveItemDisplayName(sp.Stage.TotemItemId, totemMeta.Name));
                }
            }
        }

        return selected;
    }

    private void DrawToolbarAndLegend(SpecialWeaponSeriesProgress activeSeries, Configuration config)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(186f));
        ImGui.InputTextWithHint("##swSearch"u8, "武器名称、职业或编号"u8, ref this.searchText, 96);

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("状态：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(104f));
        var filterLabel = this.collectFilter switch
        {
            CollectFilterMode.CollectedOnly => "仅看已收录",
            CollectFilterMode.UncollectedOnly => "仅看未收录",
            _ => "全部",
        };
        if (ImGui.BeginCombo("##swCollectFilter"u8, filterLabel))
        {
            if (ImGui.Selectable("全部"u8, this.collectFilter == CollectFilterMode.All))
            {
                this.collectFilter = CollectFilterMode.All;
            }

            if (ImGui.Selectable("仅看已收录"u8, this.collectFilter == CollectFilterMode.CollectedOnly))
            {
                this.collectFilter = CollectFilterMode.CollectedOnly;
            }

            if (ImGui.Selectable("仅看未收录"u8, this.collectFilter == CollectFilterMode.UncollectedOnly))
            {
                this.collectFilter = CollectFilterMode.UncollectedOnly;
            }

            ImGui.EndCombo();
        }

        if (activeSeries.Series.IsLinearProgression)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(14f));
            var linear = config.SpecialWeaponLinearProgress;
            if (UiControls.ToggleSwitch("推演前置阶段进度##swLinearToggle", ref linear))
            {
                config.SpecialWeaponLinearProgress = linear;
                this.plugin.SaveConfiguration();
                this.plugin.SpecialWeapons.Invalidate();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("开启后，获得同一职业的高阶武器或达成对应成就时，之前各阶段的武器也会计入收录进度。");
            }
        }

        if (!string.IsNullOrEmpty(this.searchText) || this.collectFilter != CollectFilterMode.All)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(10f));
            if (ImGui.SmallButton("重置筛选###swResetFilter"u8))
            {
                this.searchText = string.Empty;
                this.collectFilter = CollectFilterMode.All;
            }
        }

        // 图例说明条
        ImGui.Spacing();
        var pct = activeSeries.TotalAvailableCount > 0
            ? activeSeries.CollectedCount * 100f / activeSeries.TotalAvailableCount
            : 0f;
        UiFormat.DrawColoredText(
            UiFormat.ColorTextSoft,
            $"【{activeSeries.Series.Name}】已收录 {activeSeries.CollectedCount} / {activeSeries.TotalAvailableCount}（{pct:0.0}%）");
        ImGui.SameLine(0f, UiTheme.Scaled(14f));
        UiFormat.DrawStatusPill("实际持有", UiFormat.ColorSuccess);
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        UiFormat.DrawStatusPill("持有复刻", UiFormat.ColorGold);
        ImGui.SameLine(0f, UiTheme.Scaled(6f));
        UiFormat.DrawStatusPill("成就已得", UiFormat.ColorAccent);
        if (activeSeries.Series.IsLinearProgression)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.DrawStatusPill("前置推演", UiFormat.ColorWarning);
        }
    }

    private void DrawToast()
    {
        if (string.IsNullOrEmpty(this.toastMessage))
        {
            return;
        }

        if (DateTime.UtcNow > this.toastUntilUtc)
        {
            this.toastMessage = null;
            return;
        }

        ImGui.Spacing();
        UiFormat.DrawColoredText(UiFormat.ColorGold, this.toastMessage);
    }

    private void ShowToast(string message)
    {
        this.toastMessage = message;
        this.toastUntilUtc = DateTime.UtcNow.AddSeconds(ToastSeconds);
    }

    private void SaveBrowseSelection()
    {
        var config = this.plugin.Configuration;
        if (config.SpecialWeaponActiveGroup == this.activeGroup
            && string.Equals(config.SpecialWeaponSelectedSeriesCode, this.selectedSeriesCode, StringComparison.Ordinal))
        {
            return;
        }

        config.SpecialWeaponActiveGroup = this.activeGroup;
        config.SpecialWeaponSelectedSeriesCode = this.selectedSeriesCode;
        this.plugin.SaveConfiguration();
    }

    private static string FormatShortTime(DateTime utc)
        => utc == default ? "未同步" : utc.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
}
