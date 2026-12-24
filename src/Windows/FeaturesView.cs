using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

/// <summary>
/// 第六页【功能】：收编雇员自动扫描、规则策略配置与批量任务监控。
/// </summary>
internal sealed class FeaturesView
{
    private const string ResetPopupId = "确认恢复默认策略？###StockMateResetPopup";
    private const string LowerQualityConfirmPopupId = "确认降低品质并合并？###StockMateLowerQualityConfirmModal";

    private static readonly Vector2 CardHandleSize = new(32f, 0f);
    private static readonly Vector2 WeightInputWidth = new(96f, 0f);
    private static readonly Vector2 EmptyDropZoneHeight = new(0f, 44f);
    private static readonly Vector2 PopupButtonSize = new(120f, 0f);

    private readonly Plugin plugin;
    private bool requestResetPopup;
    private bool resetPopupOpen;
    private string? lastActionError;
    private string auditSearchText = string.Empty;
    private int auditKindFilter; // 0=全部异常, 1=跨处分散, 2=同处碎格, 3=NQ+HQ双占格
    private int auditScopeFilter = -1; // -1=全部范围, 0..3=InventoryScope
    private bool auditOnlyCraftingMaterials = true;
    private int auditSortField; // 0=可省格数, 1=分布处数, 2=总数量, 3=名称
    private bool auditSortDescending = true;
    private readonly HashSet<(uint ItemId, bool? IsHq)> selectedMergeKeys = [];
    private readonly Dictionary<(uint ItemId, bool? IsHq), string> targetLocationOverrides = [];
    private bool mergeIncludePlayerBagPartials = true;
    private bool mergeOpenTargetAfterRetrieve = true;
    private bool allowLowerQualityMerge;
    private LowerQualityExpansionScope lowerQualityScope = LowerQualityExpansionScope.LegacyUpTo6x;
    private bool requestLowerQualityConfirmPopup;
    private bool lowerQualityConfirmPopupOpen;
    private bool lowerQualityConfirmAcknowledged;
    private StackMergeMode pendingMergeMode;
    private bool pendingOpenTargetAfterRetrieve;
    private List<StackMergeItemRequest> pendingMergeRequests = [];
    private List<LowerQualityConfirmPreviewRow> pendingLowerPreviewRows = [];
    private string? lastMergeError;

    private sealed record LowerQualityConfirmPreviewRow(
        uint ItemId,
        uint IconId,
        string DisplayName,
        UsageExpansionBand MaxExpansionBand,
        int HqQuantity,
        int HqSlotCount,
        int NqQuantity,
        int NqSlotCount,
        int TotalSaveableSlots,
        string TargetDisplayName);

    public FeaturesView(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Draw()
    {
        UiFormat.DrawColoredText(UiFormat.ColorAccent, "功能中心");
        ImGui.Spacing();

        if (!ImGui.BeginTabBar("StockMateFeaturesSubTabs"u8, ImGuiTabBarFlags.None))
        {
            return;
        }

        if (ImGui.BeginTabItem("雇员自动扫描"u8))
        {
            ImGui.Spacing();
            this.DrawAutoRetainerScanTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("规则策略"u8))
        {
            ImGui.Spacing();
            this.DrawRulesTab();
            ImGui.EndTabItem();
        }

        var auditReport = this.plugin.Inventory.GetStackFragmentationReport();
        var auditTabLabel = auditReport.TotalMergeableSaveableSlots > 0
            ? $"分散堆叠合并 (省 {auditReport.TotalMergeableSaveableSlots} 格)###StackAuditTab"
            : "分散堆叠合并###StackAuditTab";
        if (ImGui.BeginTabItem(auditTabLabel))
        {
            ImGui.Spacing();
            this.DrawStackAuditTab(auditReport);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("批量任务状态"u8))
        {
            ImGui.Spacing();
            this.DrawBatchTaskStatusTab();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawAutoRetainerScanTab()
    {
        var inventory = this.plugin.Inventory;
        var autoScan = this.plugin.RetainerAutoScan;

        ImGui.TextWrapped(
            "使用方式：先手动与传唤铃交互打开游戏内的雇员列表（RetainerList），再点击下方“一键全量扫描全部雇员”。插件会自动依次打开每个可用雇员、读取 7 页仓库并刷新缓存、关闭当前雇员后切换下一个，全部完成后停留在传唤铃列表。");
        ImGui.Spacing();

        if (inventory.IsRetainerListOpen)
        {
            UiFormat.DrawColoredText(UiFormat.ColorSuccess, "传唤铃状态：已检测到雇员列表（RetainerList 已打开）");
        }
        else if (autoScan.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "传唤铃状态：正在自动切换并扫描雇员……");
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "传唤铃状态：未检测到雇员列表（请先与传唤铃交互打开雇员列表）");
        }

        ImGui.Spacing();

        var canStart = autoScan.CanStart(out var startReason);
        ImGui.BeginDisabled(!canStart);
        if (ImGui.Button("一键全量扫描全部雇员"u8))
        {
            this.lastActionError = autoScan.TryStartFullScan(out var message) ? null : message;
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStart
                ? "按游戏内排序全量重扫全部可用雇员（自动打开 → 扫描 7 页 → 关闭 → 下一个），全程可随时点击“停止扫描”。"
                : startReason);
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(!autoScan.IsRunning);
        if (ImGui.Button("停止扫描"u8))
        {
            autoScan.Stop();
        }

        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(autoScan.IsRunning);
        if (ImGui.Button("刷新角色背包与当前雇员缓存"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(this.lastActionError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastActionError);
        }

        if (autoScan.IsRunning)
        {
            ImGui.Spacing();
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, autoScan.CurrentStepDescription);
            ImGui.ProgressBar(
                autoScan.Progress,
                new Vector2(-1f, 20f),
                $"{autoScan.ProcessedCount} / {autoScan.TotalCount}（成功 {autoScan.CompletedCount}，跳过 {autoScan.SkippedCount}）");
        }
        else if (autoScan.Status != AutoScanStatus.Idle)
        {
            ImGui.Spacing();
            var color = autoScan.Status switch
            {
                AutoScanStatus.Completed => UiFormat.ColorSuccess,
                AutoScanStatus.Stopped => UiFormat.ColorWarning,
                AutoScanStatus.Aborted => UiFormat.ColorDanger,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredTextWrapped(color, $"上次结果：{autoScan.LastSummaryMessage}");
        }

        ImGui.Separator();
        ImGui.Spacing();

        if (inventory.CurrentSnapshot is null)
        {
            ImGui.TextWrapped("等待角色登录与库存数据加载……");
            return;
        }

        var retainers = inventory.GetRetainers();
        if (retainers.Count == 0)
        {
            ImGui.TextWrapped("尚未从游戏内存读取到雇员列表。请先与传唤铃交互一次，再查看雇员状态。");
            return;
        }

        var scannedCount = retainers.Count(static retainer => retainer.IsScannedThisSession);
        ImGui.TextUnformatted($"当前角色雇员列表（本次会话已刷新：{scannedCount} / {retainers.Count}）");
        ImGui.Spacing();

        this.DrawRetainersTable(retainers, autoScan.CurrentRetainerKey);
    }

    private void DrawRetainersTable(IReadOnlyList<RetainerScanInfo> retainers, string? scanningRetainerKey)
    {
        var tableHeight = MathF.Max(160f, ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateRetainerListTableV2"u8,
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
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("序号"u8, ImGuiTableColumnFlags.WidthFixed, 52f);
        ImGui.TableSetupColumn("雇员名称"u8, ImGuiTableColumnFlags.WidthFixed, 160f);
        ImGui.TableSetupColumn("本次状态"u8, ImGuiTableColumnFlags.WidthFixed, 126f);
        ImGui.TableSetupColumn("可用性"u8, ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("上次读取时间"u8, ImGuiTableColumnFlags.WidthFixed, 164f);
        ImGui.TableSetupColumn("已缓存格数"u8, ImGuiTableColumnFlags.WidthFixed, 96f);
        ImGui.TableHeadersRow();

        foreach (var retainer in retainers)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted((retainer.SortOrder + 1).ToString(CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(retainer.Name);

            ImGui.TableNextColumn();
            if (!string.IsNullOrEmpty(scanningRetainerKey)
                && string.Equals(retainer.RetainerKey, scanningRetainerKey, StringComparison.Ordinal))
            {
                UiFormat.DrawColoredText(UiFormat.ColorAccent, "正在自动扫描…");
            }
            else if (retainer.IsActive)
            {
                UiFormat.DrawColoredText(UiFormat.ColorAccent, retainer.IsScannedThisSession ? "当前打开（已读）" : "当前打开");
            }
            else if (retainer.IsScannedThisSession)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, "本次已扫描");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "未扫描");
            }

            ImGui.TableNextColumn();
            if (retainer.IsAvailable)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, "可用");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorWarning, "不可用");
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(retainer.LastScannedAtUtc.HasValue
                ? UiFormat.FormatLocalTime(retainer.LastScannedAtUtc.Value)
                : "尚无缓存");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{retainer.CachedItemCount} 格");
        }

        ImGui.EndTable();
    }

    private void DrawRulesTab()
    {
        PendingMove? pendingMove = null;
        var policyChanged = false;

        ImGui.TextWrapped(
            "把来源卡片拖到不同档位。低难度捷径命中即判低难度，无视其他来源和权重；高难度加权按权重计分，0 表示不参与判定。");
        ImGui.TextWrapped(
            "同一物品命中多个高难度来源时，难度分取命中的最小权重。拖动卡片的上半部插到前面，下半部插到后面；改动会自动保存并实时重算全部库存结论。");
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "本地知识库正在后台异步构建中，完成后将自动显示统计并刷新结论…");
        }
        else
        {
            var stats = this.plugin.Knowledge.Stats;
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                $"本地知识库已就绪（{stats.BuildElapsedMs} ms）：制作材料 {stats.MaterialInScopeCount} 种（可递归子配方 {stats.CraftableRecipeItemCount}）  |  金币 {stats.GilShopItemCount}、随时采集 {stats.AnyTimeGatheringItemCount}、限时采集 {stats.TimedGatheringItemCount}、特殊货币 {stats.SpecialCurrencyItemCount}、怪物掉落 {stats.MonsterDropItemCount}、潜水艇/飞空艇 {stats.SubmarineAirshipItemCount}、雇员18h探索 {stats.RetainerVentureItemCount}、副本 {stats.DungeonDropItemCount}、分解/精选 {stats.DesynthOrReductionItemCount}、园艺 {stats.GardeningItemCount}。");
        }
        ImGui.Separator();

        var unconfigured = this.plugin.Policy.UnconfiguredRules;
        if (unconfigured.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                $"发现 {unconfigured.Count} 个新增精细来源尚未配置（为保护你的旧自定义策略，暂不参与判定）：可拖动下方卡片放入左/右栏，或点击右侧按钮一键按默认加入高难度档。");
            if (ImGui.SmallButton("一键按默认加入高难度档（权重 1）"u8))
            {
                if (this.plugin.Policy.AssignAllUnconfiguredToDefaults())
                {
                    policyChanged = true;
                }
            }

            ImGui.Spacing();
            for (var i = 0; i < unconfigured.Count; i++)
            {
                this.DrawRuleCard(RuleTier.Unconfigured, unconfigured, i, ref pendingMove, ref policyChanged);
                if (i < unconfigured.Count - 1)
                {
                    ImGui.Separator();
                }
            }

            ImGui.Separator();
        }

        var footerReserve = 42f;
        var scrollHeight = MathF.Max(180f, ImGui.GetContentRegionAvail().Y - footerReserve);
        if (ImGui.BeginChild("StockMateRulesScroll"u8, new Vector2(0f, scrollHeight), false, ImGuiWindowFlags.None))
        {
            if (ImGui.BeginTable("StockMateTierTable"u8, 2, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableSetupColumn("低难度捷径"u8, ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("高难度加权"u8, ImGuiTableColumnFlags.WidthStretch);

                ImGui.TableNextColumn();
                this.DrawTierColumn(
                    RuleTier.LowShortcut,
                    "低难度捷径（一票否决）",
                    "命中任意一个即判低难度，忽略高难度来源与权重。",
                    ref pendingMove,
                    ref policyChanged);

                ImGui.TableNextColumn();
                this.DrawTierColumn(
                    RuleTier.HighWeighted,
                    "高难度加权",
                    "权重越大越难、越值得优先保留；设为 0 表示该来源不参与判定。",
                    ref pendingMove,
                    ref policyChanged);

                ImGui.EndTable();
            }
        }

        ImGui.EndChild();

        if (pendingMove is not null)
        {
            this.plugin.Policy.MoveToTier(pendingMove.Type, pendingMove.Tier, pendingMove.Index);
            policyChanged = true;
        }

        if (policyChanged)
        {
            this.plugin.SaveConfiguration();
        }

        ImGui.Separator();
        if (ImGui.Button("恢复默认策略"u8))
        {
            this.requestResetPopup = true;
            this.resetPopupOpen = true;
        }

        ImGui.SameLine();
        ImGui.TextWrapped("只重置档位、排序与权重，不清除库存缓存。");

        if (this.requestResetPopup)
        {
            ImGui.OpenPopup(ResetPopupId);
            this.requestResetPopup = false;
        }

        if (ImGui.BeginPopupModal(ResetPopupId, ref this.resetPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("将把两档来源分布、同档排序和所有高难度权重恢复为初始默认值。");
            if (ImGui.Button("确认恢复"u8, PopupButtonSize))
            {
                this.plugin.ResetPolicyToDefaults();
                this.resetPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button("取消"u8, PopupButtonSize))
            {
                this.resetPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }
    }

    private void DrawStackAuditTab(StackFragmentationReport report)
    {
        var inventory = this.plugin.Inventory;
        var stackMerge = this.plugin.StackMerge;
        var snapshot = inventory.CurrentSnapshot;

        ImGui.TextWrapped(
            "扫描当前角色已缓存的全部雇员仓库、玩家背包、陆行鸟包与高级陆行鸟包，精确找出可合并省格的分散堆叠与 NQ+HQ 双占格物品；勾选可合并条目后可一键跨雇员自动合并，或仅取回零散堆叠到背包并打开主存雇员交由你核对（默认纯无损移动；老版本 NQ+HQ 双占格可按需开启下方带二次确认的「降低品质后合并」）。");

        if (snapshot is null)
        {
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "等待角色登录并读取库存快照。");
            return;
        }

        // 实时清理已合并/不再存在或已不再符合降质资格的勾选项与自定义目标
        var validMergeKeys = new HashSet<(uint ItemId, bool? IsHq)>();
        foreach (var g in report.MergeableGroups)
        {
            if (g.IsAutoMergeSupported && g.IsHq.HasValue)
            {
                validMergeKeys.Add((g.ItemId, g.IsHq.Value));
            }
        }

        if (this.allowLowerQualityMerge)
        {
            foreach (var g in report.MixedQualityGroups)
            {
                if (this.IsMixedGroupEligibleForLowerQuality(g, out _, out _))
                {
                    validMergeKeys.Add((g.ItemId, null));
                }
            }
        }

        this.selectedMergeKeys.RemoveWhere(k => !validMergeKeys.Contains(k));
        foreach (var staleKey in this.targetLocationOverrides.Keys.Where(k => !validMergeKeys.Contains(k)).ToList())
        {
            this.targetLocationOverrides.Remove(staleKey);
        }

        // 计算过滤后统计，避免仅看制作材料时顶部摘要与列表割裂
        var baseIssues = this.auditOnlyCraftingMaterials
            ? report.AllIssues.Where(g => this.plugin.Knowledge.GetProfile(g.ItemId).IsMaterialInScope).ToList()
            : report.AllIssues.ToList();

        var crossGroups = baseIssues.Count(static g => g.IssueKind == StackAuditIssueKind.CrossLocationFragmented);
        var sameGroups = baseIssues.Count(static g => g.IssueKind == StackAuditIssueKind.SameLocationFragmented);
        var mergeSaveSlots = baseIssues
            .Where(static g => g.IssueKind != StackAuditIssueKind.MixedQualitySplit)
            .Sum(static g => g.SaveableSlots);
        var mixedGroups = baseIssues.Count(static g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit);
        var mixedExtraSlots = baseIssues
            .Where(static g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit)
            .Sum(static g => g.SaveableSlots);

        var scopeLabel = this.auditOnlyCraftingMaterials ? "制作材料范围" : "全部物品范围";
        UiFormat.DrawColoredText(
            mergeSaveSlots > 0 ? UiFormat.ColorGold : UiFormat.ColorSuccess,
            $"体检汇总（{scopeLabel}）：跨处分散 {crossGroups} 组 + 同容器碎格 {sameGroups} 组，合并预计立省 {mergeSaveSlots} 格；另有 NQ+HQ 双占格 {mixedGroups} 种（降质合并可再省 {mixedExtraSlots} 格）。");
        ImGui.SameLine(0f, 12f);
        ImGui.BeginDisabled(stackMerge.IsRunning);
        if (ImGui.SmallButton("重新扫描##auditRefresh"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        // 第 1 行独立筛选：搜索 / 体检类型 / 涉及范围
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("搜索：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(176f);
        ImGui.InputTextWithHint("##auditSearch"u8, "名称或 ID..."u8, ref this.auditSearchText, 128);

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("体检类型：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(146f);
        var kindLabel = this.auditKindFilter switch
        {
            1 => "跨容器/跨雇员分散",
            2 => "同容器内碎格",
            3 => "NQ+HQ 双占格",
            _ => "全部体检项",
        };
        if (ImGui.BeginCombo("##auditKind"u8, kindLabel))
        {
            if (ImGui.Selectable("全部体检项"u8, this.auditKindFilter == 0))
            {
                this.auditKindFilter = 0;
            }

            if (ImGui.Selectable("跨容器/跨雇员分散"u8, this.auditKindFilter == 1))
            {
                this.auditKindFilter = 1;
            }

            if (ImGui.Selectable("同容器内碎格"u8, this.auditKindFilter == 2))
            {
                this.auditKindFilter = 2;
            }

            if (ImGui.Selectable("NQ+HQ 双占格"u8, this.auditKindFilter == 3))
            {
                this.auditKindFilter = 3;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("涉及范围：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(128f);
        var scopeFilterLabel = this.auditScopeFilter switch
        {
            (int)InventoryScope.Retainer => "含雇员仓库",
            (int)InventoryScope.PlayerBag => "含玩家背包",
            (int)InventoryScope.SaddleBag => "含陆行鸟包",
            (int)InventoryScope.PremiumSaddleBag => "含高级陆行鸟包",
            _ => "全部范围",
        };
        if (ImGui.BeginCombo("##auditScope"u8, scopeFilterLabel))
        {
            if (ImGui.Selectable("全部范围"u8, this.auditScopeFilter == -1))
            {
                this.auditScopeFilter = -1;
            }

            if (ImGui.Selectable("含雇员仓库"u8, this.auditScopeFilter == (int)InventoryScope.Retainer))
            {
                this.auditScopeFilter = (int)InventoryScope.Retainer;
            }

            if (ImGui.Selectable("含玩家背包"u8, this.auditScopeFilter == (int)InventoryScope.PlayerBag))
            {
                this.auditScopeFilter = (int)InventoryScope.PlayerBag;
            }

            if (ImGui.Selectable("含陆行鸟包"u8, this.auditScopeFilter == (int)InventoryScope.SaddleBag))
            {
                this.auditScopeFilter = (int)InventoryScope.SaddleBag;
            }

            if (ImGui.Selectable("含高级陆行鸟包"u8, this.auditScopeFilter == (int)InventoryScope.PremiumSaddleBag))
            {
                this.auditScopeFilter = (int)InventoryScope.PremiumSaddleBag;
            }

            ImGui.EndCombo();
        }

        // 第 2 行：排序 / 仅显示制作材料 / 重置筛选
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("排序：");
        ImGui.SameLine(0f, 4f);
        ImGui.SetNextItemWidth(132f);
        var sortLabel = this.auditSortField switch
        {
            1 => "按分布处数",
            2 => "按总数量",
            3 => "按名称顺序",
            _ => "按可省格数",
        };
        if (ImGui.BeginCombo("##auditSort"u8, sortLabel))
        {
            if (ImGui.Selectable("按可省格数"u8, this.auditSortField == 0))
            {
                this.auditSortField = 0;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按分布处数"u8, this.auditSortField == 1))
            {
                this.auditSortField = 1;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按总数量"u8, this.auditSortField == 2))
            {
                this.auditSortField = 2;
                this.auditSortDescending = true;
            }

            if (ImGui.Selectable("按名称顺序"u8, this.auditSortField == 3))
            {
                this.auditSortField = 3;
                this.auditSortDescending = false;
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button(this.auditSortDescending ? "降序 ▼##auditDir"u8 : "升序 ▲##auditDir"u8))
        {
            this.auditSortDescending = !this.auditSortDescending;
        }

        ImGui.SameLine(0f, 14f);
        ImGui.Checkbox("仅显示制作材料##auditOnlyMat"u8, ref this.auditOnlyCraftingMaterials);

        ImGui.SameLine(0f, 14f);
        if (ImGui.Button("重置筛选##auditReset"u8))
        {
            this.auditSearchText = string.Empty;
            this.auditKindFilter = 0;
            this.auditScopeFilter = -1;
            this.auditOnlyCraftingMaterials = true;
        }

        // 执行过滤与排序
        IEnumerable<StackMergeGroup> query = baseIssues;
        var term = this.auditSearchText.Trim();
        if (term.Length > 0)
        {
            query = query.Where(g =>
                g.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || g.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal));
        }

        query = this.auditKindFilter switch
        {
            1 => query.Where(static g => g.IssueKind == StackAuditIssueKind.CrossLocationFragmented),
            2 => query.Where(static g => g.IssueKind == StackAuditIssueKind.SameLocationFragmented),
            3 => query.Where(static g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit),
            _ => query,
        };

        if (this.auditScopeFilter >= 0 && Enum.IsDefined((InventoryScope)this.auditScopeFilter))
        {
            var targetScope = (InventoryScope)this.auditScopeFilter;
            query = query.Where(g => g.InvolvedScopes.Contains(targetScope));
        }

        var visible = query.ToList();
        visible.Sort((a, b) =>
        {
            var cmp = this.auditSortField switch
            {
                1 => a.DistinctLocationCount.CompareTo(b.DistinctLocationCount),
                2 => a.TotalQuantity.CompareTo(b.TotalQuantity),
                3 => StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName),
                _ => a.SaveableSlots.CompareTo(b.SaveableSlots),
            };
            if (cmp != 0)
            {
                return this.auditSortDescending ? -cmp : cmp;
            }

            cmp = b.SaveableSlots.CompareTo(a.SaveableSlots);
            return cmp != 0 ? cmp : StringComparer.CurrentCulture.Compare(a.DisplayName, b.DisplayName);
        });

        // 构造当前勾选的待合并请求列表（若同物品已选降质合并，则由降质合并统一处理其 NQ+HQ，避免重复条目）
        var selectedRequests = new List<StackMergeItemRequest>();
        var selectedLowerPreviewRows = new List<LowerQualityConfirmPreviewRow>();
        var selectedMixedItemIds = new HashSet<uint>();
        var selectedSaveSlots = 0;

        if (this.allowLowerQualityMerge)
        {
            foreach (var group in report.MixedQualityGroups)
            {
                if (!this.selectedMergeKeys.Contains((group.ItemId, null)))
                {
                    continue;
                }

                if (!this.IsMixedGroupEligibleForLowerQuality(group, out var usage, out _))
                {
                    continue;
                }

                var req = this.BuildMergeRequest(group, lowerQualityToNq: true);
                var totalSave = Math.Max(group.SaveableSlots, group.CurrentSlotCount - group.MinSlotsNeeded);
                selectedRequests.Add(req);
                selectedMixedItemIds.Add(group.ItemId);
                selectedSaveSlots += totalSave;
                selectedLowerPreviewRows.Add(new LowerQualityConfirmPreviewRow(
                    group.ItemId,
                    group.IconId,
                    group.DisplayName,
                    usage.MaxExpansionBand,
                    group.HqQuantity,
                    group.HqSlotCount,
                    group.NqQuantity,
                    group.NqSlotCount,
                    totalSave,
                    req.Target.DisplayName));
            }
        }

        foreach (var group in report.MergeableGroups)
        {
            if (!group.IsAutoMergeSupported || !group.IsHq.HasValue)
            {
                continue;
            }

            if (selectedMixedItemIds.Contains(group.ItemId))
            {
                continue;
            }

            var key = (group.ItemId, (bool?)group.IsHq.Value);
            if (!this.selectedMergeKeys.Contains(key))
            {
                continue;
            }

            selectedRequests.Add(this.BuildMergeRequest(group, lowerQualityToNq: false));
            selectedSaveSlots += group.SaveableSlots;
        }

        ImGui.Separator();

        // 老版本降质合并可选开关行（默认关闭 + 强制二次确认）
        ImGui.BeginDisabled(stackMerge.IsRunning);
        if (ImGui.Checkbox("允许老版本材料降低品质后合并（不可逆，需二次确认）##mergeAllowLowerQ"u8, ref this.allowLowerQualityMerge))
        {
            if (!this.allowLowerQualityMerge)
            {
                this.selectedMergeKeys.RemoveWhere(static k => !k.IsHq.HasValue);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(
                "默认关闭。开启后可勾选符合版本范围且未加入白名单永久保护的「NQ+HQ 双占格」老版本材料，\n"
                + "将未满 HQ 堆叠降为 NQ 再合并，直接把双占格减半。\n"
                + "• 永久保护白名单物品硬拦截禁止降质；\n"
                + "• 单格已满 999 的 HQ 满组绝不降质；\n"
                + "• 点击合并执行前必定弹出二次确认清单并要求手动勾选确认。");
        }

        if (this.allowLowerQualityMerge)
        {
            ImGui.SameLine(0f, 12f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("降质范围：");
            ImGui.SameLine(0f, 4f);
            ImGui.SetNextItemWidth(178f);
            if (ImGui.BeginCombo("##mergeLowerScope"u8, StackMergePlanner.GetLowerQualityScopeLabel(this.lowerQualityScope)))
            {
                foreach (var scopeOpt in Enum.GetValues<LowerQualityExpansionScope>())
                {
                    if (ImGui.Selectable(
                            $"{StackMergePlanner.GetLowerQualityScopeLabel(scopeOpt)}###lqScope_{(int)scopeOpt}",
                            this.lowerQualityScope == scopeOpt))
                    {
                        this.lowerQualityScope = scopeOpt;
                    }
                }

                ImGui.EndCombo();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("默认仅允许 2.x~6.x 老版本材料参与降质，排除当前 7.x 材料与无配方版本信息项。");
            }
        }

        ImGui.EndDisabled();

        // 合并助手快捷勾选行
        var bagEmptySlots = stackMerge.GetLivePlayerBagEmptySlots();
        var visibleMergeable = visible.Where(static g => g.IsAutoMergeSupported && g.IsHq.HasValue).ToList();
        var visibleEligibleMixed = this.allowLowerQualityMerge
            ? visible.Where(g => g.IssueKind == StackAuditIssueKind.MixedQualitySplit && this.IsMixedGroupEligibleForLowerQuality(g, out _, out _)).ToList()
            : [];
        ImGui.BeginDisabled(stackMerge.IsRunning);
        if (ImGui.SmallButton("全选当前可合并##mergeSelectAll"u8))
        {
            foreach (var g in visibleMergeable)
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.SmallButton("仅选跨处分散##mergeSelectCross"u8))
        {
            this.selectedMergeKeys.Clear();
            foreach (var g in visibleMergeable.Where(static x => x.IssueKind == StackAuditIssueKind.CrossLocationFragmented))
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.SmallButton("仅选同容器碎格##mergeSelectSame"u8))
        {
            this.selectedMergeKeys.Clear();
            foreach (var g in visibleMergeable.Where(static x => x.IssueKind == StackAuditIssueKind.SameLocationFragmented))
            {
                this.selectedMergeKeys.Add((g.ItemId, g.IsHq!.Value));
            }
        }

        if (this.allowLowerQualityMerge)
        {
            ImGui.SameLine(0f, 6f);
            ImGui.BeginDisabled(visibleEligibleMixed.Count == 0);
            if (ImGui.SmallButton($"勾选可降质老材料 ({visibleEligibleMixed.Count})##mergeSelectMixed"))
            {
                foreach (var g in visibleEligibleMixed)
                {
                    this.selectedMergeKeys.Add((g.ItemId, null));
                }
            }

            ImGui.EndDisabled();
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.SmallButton("清空勾选##mergeClear"u8))
        {
            this.selectedMergeKeys.Clear();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, 12f);
        var lowerCountText = selectedLowerPreviewRows.Count > 0
            ? $"，含降质 {selectedLowerPreviewRows.Count} 种"
            : string.Empty;
        UiFormat.DrawColoredText(
            selectedRequests.Count > 0 ? UiFormat.ColorGold : UiFormat.ColorMuted,
            $"已选 {selectedRequests.Count} 项（预计立省 {selectedSaveSlots} 格{lowerCountText}） | 当前背包空位：{bagEmptySlots} 格");

        // 合并助手执行按钮与半自动选项行
        var canStartMerge = stackMerge.CanStart(selectedRequests, out var mergeBlockedReason);
        ImGui.BeginDisabled(!canStartMerge);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.56f, 0.45f, 0.24f, 0.90f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.68f, 0.56f, 0.30f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.46f, 0.37f, 0.19f, 1.00f));
        if (ImGui.Button("一键自动合并选中项##mergeFullBtn"u8))
        {
            this.LaunchOrConfirmMerge(
                StackMergeMode.FullConsolidate,
                selectedRequests,
                selectedLowerPreviewRows,
                openTargetRetainerAfterRetrieve: false);
        }

        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStartMerge
                ? "全自动合并：先原地整理背包碎格，再依次从源雇员取回零散未满堆叠并自动汇入目标雇员（背包满时自动分批中转；若勾选了降质项将先弹二次确认清单）。"
                : mergeBlockedReason);
        }

        ImGui.SameLine(0f, 8f);
        ImGui.BeginDisabled(!canStartMerge);
        if (ImGui.Button("仅取回至背包（半自动）##mergeRetrieveBtn"u8))
        {
            this.LaunchOrConfirmMerge(
                StackMergeMode.RetrieveToBagOnly,
                selectedRequests,
                selectedLowerPreviewRows,
                this.mergeOpenTargetAfterRetrieve);
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStartMerge
                ? "半自动分步模式：只把各源雇员上的零散堆叠取回并合并到玩家背包（若勾选降质项将先弹二次确认），不自动存入目标雇员。"
                : mergeBlockedReason);
        }

        ImGui.SameLine(0f, 8f);
        ImGui.BeginDisabled(!stackMerge.IsRunning);
        if (ImGui.Button("停止合并##mergeStopBtn"u8))
        {
            stackMerge.Stop();
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0f, 12f);
        ImGui.BeginDisabled(stackMerge.IsRunning);
        ImGui.Checkbox("取回后打开主存雇员##mergeOpenTarget"u8, ref this.mergeOpenTargetAfterRetrieve);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("仅在“仅取回至背包（半自动）”模式下生效：取回完成后自动打开待存入材料最多的主存雇员仓库并停在那里由你核对。");
        }

        ImGui.SameLine(0f, 10f);
        ImGui.Checkbox("同步汇入背包碎格##mergeIncludeBag"u8, ref this.mergeIncludePlayerBagPartials);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("当目标为雇员且玩家背包中也持有该材料的未满零散堆叠时，一并汇入目标雇员（背包原有满组始终受保护不会被误存）。");
        }

        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(this.lastMergeError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, this.lastMergeError);
        }

        if (stackMerge.IsRunning)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorAccent, stackMerge.CurrentStepDescription);
            var progressLabel = stackMerge.LoweredStacksCount > 0
                ? $"已降质 {stackMerge.LoweredStacksCount} 组，已移动 {stackMerge.CompletedMoves} 次，已腾出 {stackMerge.ActualSlotsSaved} 格"
                : $"已移动 {stackMerge.CompletedMoves} 次，已腾出 {stackMerge.ActualSlotsSaved} 格";
            ImGui.ProgressBar(
                stackMerge.Progress,
                new Vector2(-1f, 18f),
                progressLabel);
        }
        else if (stackMerge.Status != StackMergeStatus.Idle)
        {
            var statusColor = stackMerge.Status switch
            {
                StackMergeStatus.Completed => UiFormat.ColorSuccess,
                StackMergeStatus.Stopped => UiFormat.ColorWarning,
                StackMergeStatus.Aborted => UiFormat.ColorDanger,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredTextWrapped(statusColor, $"上次合并：{stackMerge.LastSummaryMessage}");
            if (stackMerge.SkippedDetails.Count > 0)
            {
                UiFormat.DrawColoredTextWrapped(
                    UiFormat.ColorWarning,
                    $"提示 / 跳过（{stackMerge.SkippedDetails.Count}）：{string.Join("；", stackMerge.SkippedDetails.Take(3))}{(stackMerge.SkippedDetails.Count > 3 ? "……（完整明细见“批量任务状态”页）" : string.Empty)}");
            }
        }

        ImGui.Separator();

        if (visible.Count == 0)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorSuccess,
                baseIssues.Count == 0
                    ? "太整洁了！当前范围内未发现可合并省格的分散堆叠或 NQ+HQ 双占格物品。"
                    : "当前筛选条件下没有匹配的分散堆叠体检项。");
            this.DrawLowerQualityConfirmModal();
            return;
        }

        var tableHeight = MathF.Max(180f, ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateStackAuditTableV2"u8,
                8,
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
        ImGui.TableSetupColumn("勾选"u8, ImGuiTableColumnFlags.WidthFixed, 54f);
        ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, 188f);
        ImGui.TableSetupColumn("品质"u8, ImGuiTableColumnFlags.WidthFixed, 54f);
        ImGui.TableSetupColumn("体检类型"u8, ImGuiTableColumnFlags.WidthFixed, 108f);
        ImGui.TableSetupColumn("占格 → 最少"u8, ImGuiTableColumnFlags.WidthFixed, 92f);
        ImGui.TableSetupColumn("可省格数"u8, ImGuiTableColumnFlags.WidthFixed, 76f);
        ImGui.TableSetupColumn("汇入目标"u8, ImGuiTableColumnFlags.WidthFixed, 152f);
        ImGui.TableSetupColumn("全部分布位置"u8, ImGuiTableColumnFlags.WidthFixed, 300f);
        ImGui.TableHeadersRow();

        foreach (var group in visible)
        {
            ImGui.TableNextRow();
            ImGui.PushID($"{group.ItemId}_{(int)group.IssueKind}_{(group.IsHq.HasValue ? (group.IsHq.Value ? 1 : 0) : 2)}");

            // 1. 勾选
            ImGui.TableNextColumn();
            var mixedEligible = false;
            var mixedBlockedReason = string.Empty;
            var isItemProtected = this.plugin.ManualOverrides.IsProtected(group.ItemId);
            if (group.IsAutoMergeSupported && group.IsHq.HasValue)
            {
                var key = (group.ItemId, (bool?)group.IsHq.Value);
                var isChecked = this.selectedMergeKeys.Contains(key);
                ImGui.BeginDisabled(stackMerge.IsRunning);
                if (ImGui.Checkbox("##mergeSel"u8, ref isChecked))
                {
                    if (isChecked)
                    {
                        this.selectedMergeKeys.Add(key);
                    }
                    else
                    {
                        this.selectedMergeKeys.Remove(key);
                    }
                }

                ImGui.EndDisabled();
            }
            else if (group.IssueKind == StackAuditIssueKind.MixedQualitySplit && this.allowLowerQualityMerge)
            {
                mixedEligible = this.IsMixedGroupEligibleForLowerQuality(group, out _, out mixedBlockedReason);
                if (mixedEligible)
                {
                    var key = (group.ItemId, (bool?)null);
                    var isChecked = this.selectedMergeKeys.Contains(key);
                    ImGui.BeginDisabled(stackMerge.IsRunning);
                    if (ImGui.Checkbox("##mergeSel"u8, ref isChecked))
                    {
                        if (isChecked)
                        {
                            this.selectedMergeKeys.Add(key);
                        }
                        else
                        {
                            this.selectedMergeKeys.Remove(key);
                        }
                    }

                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("勾选后将把该材料的未满 HQ 堆叠降低品质为 NQ 并合并（执行前需经二次确认弹窗）。");
                    }
                }
                else if (isItemProtected)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorGold, "保护");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(mixedBlockedReason);
                    }
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "留HQ");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(mixedBlockedReason);
                    }
                }
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "手动");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("NQ+HQ 双占格默认不自动降质；如需对老版本材料降质合并，可开启上方“允许老版本材料降低品质后合并”开关。");
                }
            }

            // 2. 物品
            ImGui.TableNextColumn();
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, group.IconId, group.IsHq == true, 18f);
            ImGui.SameLine(0f, 6f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(group.DisplayName);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"{group.DisplayName}（ID：{group.ItemId}，堆叠上限 {group.StackSize}）\n\n{group.FormatTooltip()}");
            }

            // 3. 品质
            ImGui.TableNextColumn();
            var qColor = group.IsHq switch
            {
                true => UiFormat.ColorHq,
                null => UiFormat.ColorGold,
                _ => UiFormat.ColorMuted,
            };
            UiFormat.DrawColoredText(qColor, group.QualityLabel);

            // 4. 体检类型
            ImGui.TableNextColumn();
            var kColor = group.IssueKind switch
            {
                StackAuditIssueKind.CrossLocationFragmented => UiFormat.ColorAccent,
                StackAuditIssueKind.SameLocationFragmented => UiFormat.ColorWarning,
                _ => UiFormat.ColorGold,
            };
            UiFormat.DrawColoredText(kColor, group.FormatIssueKindLabel());

            // 5. 当前占格 -> 最少
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{group.CurrentSlotCount} 格 → {group.MinSlotsNeeded} 格");

            // 6. 可省格数
            ImGui.TableNextColumn();
            var saveText = group.IssueKind == StackAuditIssueKind.MixedQualitySplit
                ? $"降质省 {group.SaveableSlots}"
                : $"省 {group.SaveableSlots} 格";
            UiFormat.DrawColoredText(UiFormat.ColorGold, saveText);

            // 7. 汇入目标（支持跨处分散与已启用降质的 NQ+HQ 双占格自选目标位置）
            ImGui.TableNextColumn();
            if (group.IssueKind == StackAuditIssueKind.MixedQualitySplit)
            {
                if (this.allowLowerQualityMerge && mixedEligible)
                {
                    var key = (group.ItemId, (bool?)null);
                    var currentTarget = this.ResolveTargetForGroup(group);
                    var distinctLocations = group.Locations
                        .GroupBy(static l => l.BaseLocationKey, StringComparer.Ordinal)
                        .Select(static g => g.First())
                        .ToList();
                    ImGui.BeginDisabled(stackMerge.IsRunning);
                    ImGui.SetNextItemWidth(-1f);
                    if (ImGui.BeginCombo("##mergeTarget"u8, currentTarget.DisplayName))
                    {
                        foreach (var loc in distinctLocations)
                        {
                            var isSelected = string.Equals(currentTarget.LocationKey, loc.BaseLocationKey, StringComparison.Ordinal);
                            var suffix = string.Equals(loc.BaseLocationKey, group.RecommendedTargetKey, StringComparison.Ordinal)
                                ? "（推荐）"
                                : string.Empty;
                            if (ImGui.Selectable($"{loc.BaseLocationName}{suffix}##opt_{loc.BaseLocationKey}", isSelected))
                            {
                                this.targetLocationOverrides[key] = loc.BaseLocationKey;
                            }
                        }

                        if (!distinctLocations.Any(static l => l.Scope == InventoryScope.PlayerBag))
                        {
                            var isBagSelected = string.Equals(currentTarget.LocationKey, "bag", StringComparison.Ordinal);
                            if (ImGui.Selectable("背包（集中取回）##opt_bag", isBagSelected))
                            {
                                this.targetLocationOverrides[key] = "bag";
                            }
                        }

                        ImGui.EndCombo();
                    }

                    ImGui.EndDisabled();
                }
                else
                {
                    UiFormat.DrawColoredText(
                        UiFormat.ColorMuted,
                        this.allowLowerQualityMerge ? (isItemProtected ? "白名单保护" : "保留 HQ") : "按需手动降质");
                }
            }
            else if (group.IssueKind == StackAuditIssueKind.SameLocationFragmented)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"原地（{group.RecommendedTargetName}）");
            }
            else if (group.IsHq.HasValue)
            {
                var key = (group.ItemId, (bool?)group.IsHq.Value);
                var currentTarget = this.ResolveTargetForGroup(group);
                ImGui.BeginDisabled(stackMerge.IsRunning);
                ImGui.SetNextItemWidth(-1f);
                if (ImGui.BeginCombo("##mergeTarget"u8, currentTarget.DisplayName))
                {
                    foreach (var loc in group.Locations)
                    {
                        var isSelected = string.Equals(currentTarget.LocationKey, loc.LocationKey, StringComparison.Ordinal);
                        var suffix = string.Equals(loc.LocationKey, group.RecommendedTargetKey, StringComparison.Ordinal)
                            ? "（推荐）"
                            : string.Empty;
                        if (ImGui.Selectable($"{loc.LocationName}{suffix}##opt_{loc.LocationKey}", isSelected))
                        {
                            this.targetLocationOverrides[key] = loc.LocationKey;
                        }
                    }

                    if (!group.Locations.Any(static l => l.Scope == InventoryScope.PlayerBag))
                    {
                        var isBagSelected = string.Equals(currentTarget.LocationKey, "bag", StringComparison.Ordinal);
                        if (ImGui.Selectable("背包（集中取回）##opt_bag", isBagSelected))
                        {
                            this.targetLocationOverrides[key] = "bag";
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.EndDisabled();
            }

            // 8. 全部分布位置
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(group.FormatDistributionSummary());
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(group.FormatTooltip());
            }

            ImGui.PopID();
        }

        ImGui.EndTable();

        this.DrawLowerQualityConfirmModal();
    }

    private bool IsMixedGroupEligibleForLowerQuality(
        StackMergeGroup group,
        out MaterialUsageSummary usage,
        out string blockedReason)
    {
        var profile = this.plugin.Knowledge.GetProfile(group.ItemId);
        usage = profile.Usage;
        var isProtected = this.plugin.ManualOverrides.IsProtected(group.ItemId);
        return StackMergePlanner.IsEligibleForLowerQuality(
            usage.MaxExpansionBand,
            this.lowerQualityScope,
            isProtected,
            this.plugin.Knowledge.IsReady,
            out blockedReason);
    }

    private void LaunchOrConfirmMerge(
        StackMergeMode mode,
        List<StackMergeItemRequest> requests,
        List<LowerQualityConfirmPreviewRow> lowerPreviewRows,
        bool openTargetRetainerAfterRetrieve)
    {
        if (lowerPreviewRows.Count > 0)
        {
            this.pendingMergeMode = mode;
            this.pendingOpenTargetAfterRetrieve = openTargetRetainerAfterRetrieve;
            this.pendingMergeRequests = requests.ToList();
            this.pendingLowerPreviewRows = lowerPreviewRows.ToList();
            this.lowerQualityConfirmAcknowledged = false;
            this.requestLowerQualityConfirmPopup = true;
            this.lowerQualityConfirmPopupOpen = true;
            return;
        }

        this.lastMergeError = this.plugin.StackMerge.TryStart(
            mode,
            requests,
            openTargetRetainerAfterRetrieve,
            out var err)
            ? null
            : err;
    }

    private void DrawLowerQualityConfirmModal()
    {
        if (this.requestLowerQualityConfirmPopup)
        {
            ImGui.OpenPopup(LowerQualityConfirmPopupId);
            this.requestLowerQualityConfirmPopup = false;
        }

        ImGui.SetNextWindowSize(new Vector2(680f, 430f), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal(LowerQualityConfirmPopupId, ref this.lowerQualityConfirmPopupOpen, ImGuiWindowFlags.None))
        {
            return;
        }

        var lowerCount = this.pendingLowerPreviewRows.Count;
        var normalCount = this.pendingMergeRequests.Count - lowerCount;
        var totalHqQty = this.pendingLowerPreviewRows.Sum(static r => r.HqQuantity);
        var totalSaveSlots = this.pendingLowerPreviewRows.Sum(static r => r.TotalSaveableSlots);

        UiFormat.DrawColoredText(UiFormat.ColorDanger, "二次确认：即将对以下老版本材料的未满 HQ 堆叠执行「降低品质（HQ → NQ）」并合并");
        ImGui.Separator();
        ImGui.TextWrapped("• 降低品质为不可逆操作，HQ 降为 NQ 后无法恢复；请务必核对清单。");
        ImGui.TextWrapped("• 已加入【白名单永久保护】的物品会被硬拦截跳过；单格已满 999 的 HQ 满组绝不降质。");
        ImGui.TextWrapped("• 雇员/陆行鸟包中的未满 HQ 会先安全取出至玩家背包，在背包内调用游戏原生「降低品质」后再合并汇入目标。");
        ImGui.Spacing();
        UiFormat.DrawColoredText(
            UiFormat.ColorGold,
            $"本次降质合并 {lowerCount} 种材料（当前共 {totalHqQty} 件 HQ，降质合并预计省 {totalSaveSlots} 格）"
            + (normalCount > 0 ? $"  |  同批另含普通无损合并 {normalCount} 项" : string.Empty));
        ImGui.Spacing();

        var tableHeight = MathF.Max(140f, ImGui.GetContentRegionAvail().Y - 76f);
        if (ImGui.BeginTable(
                "StockMateLowerQualityConfirmTable"u8,
                6,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("物品"u8, ImGuiTableColumnFlags.WidthFixed, 190f);
            ImGui.TableSetupColumn("用途版本"u8, ImGuiTableColumnFlags.WidthFixed, 76f);
            ImGui.TableSetupColumn("HQ 存量"u8, ImGuiTableColumnFlags.WidthFixed, 92f);
            ImGui.TableSetupColumn("NQ 存量"u8, ImGuiTableColumnFlags.WidthFixed, 92f);
            ImGui.TableSetupColumn("预计省格"u8, ImGuiTableColumnFlags.WidthFixed, 72f);
            ImGui.TableSetupColumn("汇入目标"u8, ImGuiTableColumnFlags.WidthStretch, 110f);
            ImGui.TableHeadersRow();

            foreach (var row in this.pendingLowerPreviewRows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, true, 16f);
                ImGui.SameLine(0f, 5f);
                ImGui.TextUnformatted(row.DisplayName);

                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(
                    UiFormat.GetExpansionColor(row.MaxExpansionBand),
                    MaterialUsageSummary.GetExpansionShortLabel(row.MaxExpansionBand));

                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(UiFormat.ColorHq, $"{row.HqQuantity}（{row.HqSlotCount}格）");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{row.NqQuantity}（{row.NqSlotCount}格）");

                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(UiFormat.ColorGold, $"省 {row.TotalSaveableSlots} 格");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.TargetDisplayName);
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.Checkbox("我已知晓降低品质为不可逆操作，且已核对上方清单，确认执行##confirmLowerAck"u8, ref this.lowerQualityConfirmAcknowledged);
        ImGui.Spacing();

        ImGui.BeginDisabled(!this.lowerQualityConfirmAcknowledged);
        UiFormat.PushAmberButtonStyle();
        if (ImGui.Button("确认降质并开始合并"u8, new Vector2(180f, 0f)))
        {
            this.lastMergeError = this.plugin.StackMerge.TryStart(
                this.pendingMergeMode,
                this.pendingMergeRequests,
                this.pendingOpenTargetAfterRetrieve,
                out var err)
                ? null
                : err;
            this.lowerQualityConfirmPopupOpen = false;
            this.pendingMergeRequests = [];
            this.pendingLowerPreviewRows = [];
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine(0f, 10f);
        if (ImGui.Button("取消"u8, PopupButtonSize))
        {
            this.lowerQualityConfirmPopupOpen = false;
            this.pendingMergeRequests = [];
            this.pendingLowerPreviewRows = [];
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private StackMergeTarget ResolveTargetForGroup(StackMergeGroup group)
    {
        var key = (group.ItemId, group.IsHq);
        if (this.targetLocationOverrides.TryGetValue(key, out var overrideKey))
        {
            if (string.Equals(overrideKey, "bag", StringComparison.Ordinal))
            {
                return new StackMergeTarget(InventoryScope.PlayerBag, "bag", null, "背包");
            }

            var matched = group.Locations.FirstOrDefault(
                l => string.Equals(l.BaseLocationKey, overrideKey, StringComparison.Ordinal));
            if (matched is not null)
            {
                return new StackMergeTarget(matched.Scope, matched.BaseLocationKey, matched.RetainerKey, matched.BaseLocationName);
            }
        }

        var recommended = group.Locations.FirstOrDefault(
            l => string.Equals(l.BaseLocationKey, group.RecommendedTargetKey, StringComparison.Ordinal))
            ?? group.Locations[0];
        return new StackMergeTarget(recommended.Scope, recommended.BaseLocationKey, recommended.RetainerKey, recommended.BaseLocationName);
    }

    private StackMergeItemRequest BuildMergeRequest(StackMergeGroup group, bool lowerQualityToNq)
    {
        var target = this.ResolveTargetForGroup(group);
        var saveSlots = lowerQualityToNq
            ? Math.Max(group.SaveableSlots, group.CurrentSlotCount - group.MinSlotsNeeded)
            : group.SaveableSlots;
        return new StackMergeItemRequest(
            group.ItemId,
            group.DisplayName,
            lowerQualityToNq ? false : group.IsHq == true,
            group.StackSize,
            target,
            group.Locations,
            saveSlots,
            this.mergeIncludePlayerBagPartials,
            lowerQualityToNq);
    }

    private void DrawBatchTaskStatusTab()
    {
        var autoScan = this.plugin.RetainerAutoScan;
        var disposal = this.plugin.BatchDisposal;
        var stackMerge = this.plugin.StackMerge;
        var orgExec = this.plugin.RetainerOrganization;
        var swapExec = this.plugin.RetainerSwap;

        ImGui.TextWrapped("本页用于监控雇员自动扫描、分仓整理、整仓对换、堆叠合并与批量处置任务，并提供停止入口与跳过项明细。");
        ImGui.Separator();
        ImGui.Spacing();

        if (disposal.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"当前运行任务：批量{disposal.ActionDisplayName}（{UiFormat.GetScopeTitle(disposal.ActiveScope)}）");
            ImGui.TextWrapped($"当前步骤：{disposal.CurrentStepDescription}");
            ImGui.ProgressBar(
                disposal.Progress,
                new Vector2(-1f, 20f),
                $"{disposal.ProcessedSlots} / {disposal.TotalPlannedSlots}（成功 {disposal.CompletedSlots}，跳过 {disposal.SkippedSlots}）");
            if (disposal.ActiveAction == BatchDisposalAction.SellToNpcForGil && disposal.EstimatedGilGained > 0)
            {
                ImGui.TextUnformatted($"本次累计预计回收：{UiFormat.FormatGil(disposal.EstimatedGilGained)}");
            }

            if (ImGui.Button("立即停止当前批量处置任务"u8))
            {
                disposal.Stop();
            }
        }
        else if (stackMerge.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"当前运行任务：分散堆叠合并（{stackMerge.ModeDisplayName}）");
            ImGui.TextWrapped($"当前步骤：{stackMerge.CurrentStepDescription}");
            ImGui.ProgressBar(
                stackMerge.Progress,
                new Vector2(-1f, 20f),
                $"已完成 {stackMerge.CompletedMoves} 次移动，实际腾出 {stackMerge.ActualSlotsSaved} 格");

            if (ImGui.Button("立即停止当前堆叠合并任务"u8))
            {
                stackMerge.Stop();
            }
        }
        else if (orgExec.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"当前运行任务：雇员分仓整理（{orgExec.ModeDisplayName}）");
            ImGui.TextWrapped($"当前步骤：{orgExec.CurrentStepDescription}");
            ImGui.ProgressBar(
                orgExec.Progress,
                new Vector2(-1f, 20f),
                $"已完成 {orgExec.CompletedMoves} 次移动（叠加省格 {orgExec.StackedSaves} 次）");

            if (ImGui.Button("立即停止当前分仓整理任务"u8))
            {
                orgExec.Stop();
            }
        }
        else if (swapExec.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, "当前运行任务：雇员整仓对换");
            ImGui.TextWrapped($"当前步骤：{swapExec.CurrentStepDescription}");
            ImGui.ProgressBar(swapExec.Progress, new Vector2(-1f, 20f),
                $"已完成 {swapExec.CompletedMoves} / {swapExec.TotalPlannedMoves} 次移动（已访问 {swapExec.CompletedVisits} 次）");
            if (ImGui.Button("立即停止当前整仓对换任务"u8))
            {
                swapExec.Stop();
            }
        }
        else if (autoScan.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "当前运行任务：传唤铃全量扫描全部雇员");
            ImGui.TextWrapped($"当前步骤：{autoScan.CurrentStepDescription}");
            ImGui.ProgressBar(
                autoScan.Progress,
                new Vector2(-1f, 20f),
                $"{autoScan.ProcessedCount} / {autoScan.TotalCount}（成功 {autoScan.CompletedCount}，跳过 {autoScan.SkippedCount}）");

            if (ImGui.Button("立即停止当前自动扫描任务"u8))
            {
                autoScan.Stop();
            }
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "当前任务状态：空闲（无正在执行的自动化任务）");
            ImGui.TextWrapped($"最近扫描：{autoScan.LastSummaryMessage}");
            ImGui.TextWrapped($"最近分仓：{orgExec.LastSummaryMessage}");
            ImGui.TextWrapped($"最近对换：{swapExec.LastSummaryMessage}");
            ImGui.TextWrapped($"最近合并：{stackMerge.LastSummaryMessage}");
            ImGui.TextWrapped($"最近处置：{disposal.LastSummaryMessage}");
        }

        if (orgExec.SkippedDetails.Count > 0)
        {
            ImGui.Spacing();
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"最近一次分仓整理提示 / 跳过明细（{orgExec.SkippedDetails.Count} 项）");
            var orgSkipHeight = MathF.Min(100f, (orgExec.SkippedDetails.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateOrgSkippedDetails"u8, new Vector2(0f, orgSkipHeight), true, ImGuiWindowFlags.None))
            {
                foreach (var detail in orgExec.SkippedDetails)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextWrapped(detail);
                }
            }

            ImGui.EndChild();
        }

        if (stackMerge.SkippedDetails.Count > 0)
        {
            ImGui.Spacing();
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"最近一次堆叠合并提示 / 跳过明细（{stackMerge.SkippedDetails.Count} 项）");
            var mergeSkipHeight = MathF.Min(100f, (stackMerge.SkippedDetails.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateMergeSkippedDetails"u8, new Vector2(0f, mergeSkipHeight), true, ImGuiWindowFlags.None))
            {
                foreach (var detail in stackMerge.SkippedDetails)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextWrapped(detail);
                }
            }

            ImGui.EndChild();
        }

        if (disposal.SkippedDetails.Count > 0)
        {
            ImGui.Spacing();
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"最近一次批量处置自动跳过明细（{disposal.SkippedDetails.Count} 项）");
            var skipHeight = MathF.Min(110f, (disposal.SkippedDetails.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateSkippedDetails"u8, new Vector2(0f, skipHeight), true, ImGuiWindowFlags.None))
            {
                foreach (var detail in disposal.SkippedDetails)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextWrapped(detail);
                }
            }

            ImGui.EndChild();
        }

        if (swapExec.SkippedDetails.Count > 0)
        {
            ImGui.Spacing();
            ImGui.Separator();
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"最近一次整仓对换跳过明细（{swapExec.SkippedDetails.Count} 项）");
            var height = MathF.Min(110f, (swapExec.SkippedDetails.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateSwapStatusSkipped"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                foreach (var detail in swapExec.SkippedDetails)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextWrapped(detail);
                }
            }

            ImGui.EndChild();
        }

        ImGui.Spacing();
        ImGui.Separator();
        UiFormat.DrawColoredText(UiFormat.ColorAccent, "最近执行记录");
        if (swapExec.RecentLogs.Count > 0 && ImGui.CollapsingHeader("雇员整仓对换记录###FeaturesSwapLogs"u8))
        {
            var height = MathF.Min(140f, (swapExec.RecentLogs.Count * 20f) + 14f);
            if (ImGui.BeginChild("StockMateSwapStatusLogs"u8, new Vector2(0f, height), true, ImGuiWindowFlags.None))
            {
                DrawLogList(swapExec.RecentLogs, "暂无整仓对换记录。");
            }

            ImGui.EndChild();
        }

        ImGui.Spacing();

        var logHeight = MathF.Max(140f, ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginTable("StockMateTaskLogsTableV3"u8, 4, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableSetupColumn("分仓整理记录"u8, ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("分散堆叠合并记录"u8, ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("批量卖店 / 丢弃记录"u8, ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("雇员自动扫描记录"u8, ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();

            ImGui.TableNextColumn();
            if (ImGui.BeginChild("StockMateOrgLogs"u8, new Vector2(0f, logHeight), false, ImGuiWindowFlags.None))
            {
                DrawLogList(orgExec.RecentLogs, "暂无分仓整理记录。");
            }

            ImGui.EndChild();

            ImGui.TableNextColumn();
            if (ImGui.BeginChild("StockMateMergeLogs"u8, new Vector2(0f, logHeight), false, ImGuiWindowFlags.None))
            {
                DrawLogList(stackMerge.RecentLogs, "暂无分散堆叠合并记录。");
            }

            ImGui.EndChild();

            ImGui.TableNextColumn();
            if (ImGui.BeginChild("StockMateDisposalLogs"u8, new Vector2(0f, logHeight), false, ImGuiWindowFlags.None))
            {
                DrawLogList(disposal.RecentLogs, "暂无批量卖店或丢弃记录。");
            }

            ImGui.EndChild();

            ImGui.TableNextColumn();
            if (ImGui.BeginChild("StockMateScanLogs"u8, new Vector2(0f, logHeight), false, ImGuiWindowFlags.None))
            {
                DrawLogList(autoScan.RecentLogs, "暂无自动扫描记录。");
            }

            ImGui.EndChild();

            ImGui.EndTable();
        }
    }

    private static void DrawLogList(IReadOnlyList<string> logs, string emptyText)
    {
        if (logs.Count == 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, emptyText);
            return;
        }

        for (var i = logs.Count - 1; i >= 0; i--)
        {
            ImGui.TextWrapped(logs[i]);
        }
    }

    private void DrawTierColumn(
        RuleTier tier,
        string title,
        string hint,
        ref PendingMove? pendingMove,
        ref bool policyChanged)
    {
        ImGui.TextUnformatted(title);
        ImGui.TextWrapped(hint);
        ImGui.Separator();

        var rules = tier == RuleTier.LowShortcut
            ? this.plugin.Policy.LowShortcutRules
            : this.plugin.Policy.HighWeightedRules;

        if (rules.Count == 0)
        {
            if (ImGui.Button(
                    tier == RuleTier.LowShortcut
                        ? "把来源拖到这里###StockMateEmptyLow"u8
                        : "把来源拖到这里###StockMateEmptyHigh"u8,
                    new Vector2(-1f, EmptyDropZoneHeight.Y)))
            {
                // 仅作为拖放目标使用。
            }

            if (pendingMove is null && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptSourcePayload(out var sourceType, ImGuiDragDropFlags.AcceptBeforeDelivery))
                {
                    pendingMove = new PendingMove(sourceType, tier, 0);
                }

                ImGui.EndDragDropTarget();
            }

            return;
        }

        for (var index = 0; index < rules.Count; index++)
        {
            this.DrawRuleCard(tier, rules, index, ref pendingMove, ref policyChanged);
            if (index < rules.Count - 1)
            {
                ImGui.Separator();
            }
        }

        ImGui.Spacing();
        ImGui.TextDisabled("拖到卡片上半部插到它前面，下半部插到它后面。");
    }

    private void DrawRuleCard(
        RuleTier tier,
        IReadOnlyList<SourceRule> rules,
        int index,
        ref PendingMove? pendingMove,
        ref bool policyChanged)
    {
        var rule = rules[index];
        var displayName = RulePolicy.GetDisplayName(rule.Type);

        ImGui.PushID((int)rule.Type);
        ImGui.BeginGroup();

        if (ImGui.Button("::##drag"u8, CardHandleSize))
        {
            // 仅作为拖拽把手使用。
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按住拖动到另一档，或拖到同档其他位置");
        }

        if (ImGui.BeginDragDropSource())
        {
            ImGuiDragDrop.SetSourcePayload(rule.Type);
            ImGui.TextUnformatted($"移动：{displayName}");
            ImGui.EndDragDropSource();
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(displayName);

        ImGui.TextWrapped(GetSourceDescription(rule.Type));

        if (tier == RuleTier.HighWeighted)
        {
            var weight = rule.Weight;
            ImGui.SetNextItemWidth(WeightInputWidth.X);
            if (ImGui.InputDouble("权重##weight"u8, ref weight, 0.5, 1.0, "%.2f"))
            {
                if (this.plugin.Policy.TrySetWeight(rule.Type, weight))
                {
                    policyChanged = true;
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("权重越大越难；0 表示该来源不参与判定。");
            }

            if (rule.Weight <= RulePolicy.DisabledWeight)
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("不参与判定");
            }
        }
        else if (tier == RuleTier.Unconfigured)
        {
            ImGui.TextDisabled("待配置新来源：拖动到左栏或右栏后开始参与判定。");
        }
        else
        {
            ImGui.TextDisabled("绝对低难度，权重不生效（切回高难度时保留当前数值）。");
        }

        ImGui.EndGroup();

        if (pendingMove is not null)
        {
            ImGui.PopID();
            return;
        }

        var cardCenterY = (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) * 0.5f;
        if (ImGui.BeginDragDropTarget())
        {
            if (ImGuiDragDrop.TryAcceptSourcePayload(out var sourceType, ImGuiDragDropFlags.AcceptBeforeDelivery))
            {
                var sameTier = false;
                var sourceIndex = -1;
                for (var i = 0; i < rules.Count; i++)
                {
                    if (rules[i].Type != sourceType)
                    {
                        continue;
                    }

                    sameTier = true;
                    sourceIndex = i;
                    break;
                }

                if (!sameTier || sourceIndex != index)
                {
                    var insertAfter = ImGui.GetMousePos().Y > cardCenterY;
                    var baseIndex = index - (sameTier && sourceIndex < index ? 1 : 0);
                    pendingMove = new PendingMove(sourceType, tier, insertAfter ? baseIndex + 1 : baseIndex);
                }
            }

            ImGui.EndDragDropTarget();
        }

        ImGui.PopID();
    }

    private static string GetSourceDescription(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => "在 NPC 商店用金币直接购买。",
        AcquisitionSourceType.AnyTimeGathering => "无时间或天气门槛，任意时段都能采集（含普通钓场捕鱼与常规刺鱼）。",
        AcquisitionSourceType.TimedGathering => "只在特定时间窗出现，或需要特定条件/鱼影/传承录的采集与捕鱼。",
        AcquisitionSourceType.SpecialCurrencyExchange => "需用双色宝石、军票、工票、神典石等非金币货币兑换。",
        AcquisitionSourceType.MonsterDrop => "通过击败野外怪物掉落获得（含游戏表雇员狩猎筹集确认）。",
        AcquisitionSourceType.SubmarineAirship => "通过部队潜水艇或飞空艇远航探索带回。",
        AcquisitionSourceType.RetainerVenture => "通过雇员 18 小时探索委托（平地/森林/山岳/水岸）获得（已排除快速探索随机池）。",
        AcquisitionSourceType.DungeonDrop => "通过迷宫、讨伐歼灭战或大型任务等副本掉落及宝箱获得。",
        AcquisitionSourceType.DesynthOrReduction => "通过分解装备/水产或精选限时收藏品（如各类灵砂）获得。",
        AcquisitionSourceType.Gardening => "通过房屋田地园艺栽培或杂交收获获得。",
        _ => string.Empty,
    };

    private sealed record PendingMove(AcquisitionSourceType Type, RuleTier Tier, int Index);
}
