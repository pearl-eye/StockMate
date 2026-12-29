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
/// 雇员自动扫描、分散堆叠合并与批量任务监控。
/// </summary>
internal sealed partial class FeaturesView
{
    private const string LowerQualityConfirmPopupId = "确认降低品质并合并？###StockMateLowerQualityConfirmModal";

    private readonly Plugin plugin;
    private readonly AutoBellButton autoBell = new();
    private string? lastActionError;
    private string auditSearchText = string.Empty;
    private int auditKindFilter; // 0=全部异常, 1=跨处分散, 2=同处碎格, 3=NQ+HQ双占格
    private int auditScopeFilter = -1; // -1=全部范围, 0..3=InventoryScope
    private bool auditOnlyCraftingMaterials = true;
    private int auditSortField; // 0=可省格数, 1=分布处数, 2=总数量, 3=名称
    private bool auditSortDescending = true;
    private readonly HashSet<(uint ItemId, bool? IsHq)> selectedMergeKeys = [];
    private readonly Dictionary<(uint ItemId, bool? IsHq), string> targetLocationOverrides = [];
    private bool allowLowerQualityMerge;
    private LowerQualityExpansionScope lowerQualityScope = LowerQualityExpansionScope.LegacyUpTo6x;
    private bool requestLowerQualityConfirmPopup;
    private bool lowerQualityConfirmPopupOpen;
    private bool lowerQualityConfirmAcknowledged;
    private StackMergeMode pendingMergeMode;
    private bool pendingOpenTargetAfterRetrieve;
    private List<StackMergeItemRequest> pendingMergeRequests = [];
    private List<LowerQualityConfirmPreviewRow> pendingLowerPreviewRows = [];
    private string? auditCharKey;
    private DateTime auditSessionStartedAt;
    private string pendingConfirmCharKey = string.Empty;
    private DateTime pendingConfirmSessionStartedAt;
    private long pendingConfirmSnapshotRev;
    private long pendingConfirmOverrideRev;
    private string? lastMergeError;
    private int selectedTaskLogCategory;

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

        var auditReport = this.plugin.Inventory.GetStackFragmentationReport();
        this.RefreshAuditScope(auditReport);
        var tabSaveable = this.auditOnlyCraftingMaterials && this.plugin.Knowledge.IsReady
            ? this.auditMergeSaveSlots
            : auditReport.TotalMergeableSaveableSlots;
        var auditTabLabel = tabSaveable > 0
            ? $"合并物品（可节省 {tabSaveable} 格）###StackAuditTab"
            : "合并物品###StackAuditTab";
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

        UiFormat.DrawSectionHeader("雇员自动扫描", "使用传唤铃打开雇员列表，点击“一键扫描全部雇员”更新库存。");
        if (autoScan.IsRunning)
        {
            UiFormat.DrawStatusPill("扫描中", UiFormat.ColorAccent);
        }
        else if (inventory.IsRetainerListOpen)
        {
            UiFormat.DrawStatusPill("雇员列表已打开", UiFormat.ColorSuccess);
        }
        else if (!string.IsNullOrEmpty(inventory.ActiveRetainerName))
        {
            UiFormat.DrawStatusPill("请返回雇员列表", UiFormat.ColorWarning);
        }
        else
        {
            UiFormat.DrawStatusPill("请使用传唤铃", UiFormat.ColorWarning);
        }

        this.autoBell.Draw(this.plugin, sameLine: true);

        ImGui.Spacing();

        var canStart = autoScan.CanStart(out var startReason);
        ImGui.BeginDisabled(!canStart);
        if (ImGui.Button("一键扫描全部雇员"u8))
        {
            this.lastActionError = autoScan.TryStartFullScan(out var message) ? null : message;
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canStart
                ? "依次扫描每名可用雇员的 7 页仓库，可随时停止。"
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
        if (ImGui.Button("刷新当前已加载库存"u8))
        {
            inventory.RequestImmediateRefresh();
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("刷新当前内存中已加载的背包、鞍囊、兵装库与已打开雇员仓库，不会自动开关窗口。");
        }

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
                new Vector2(-1f, UiTheme.Scaled(20f)),
                $"{autoScan.ProcessedCount} / {autoScan.TotalCount}（成功 {autoScan.CompletedCount}，跳过 {autoScan.SkippedCount}）");
        }
        else if (autoScan.Status != AutoScanStatus.Idle)
        {
            ImGui.Spacing();
            var color = UiFormat.GetTaskStatusColor(autoScan.Status);
            UiFormat.DrawColoredTextWrapped(color, $"上次结果：{autoScan.LastSummaryMessage}");
        }

        ImGui.Separator();
        ImGui.Spacing();

        if (inventory.CurrentSnapshot is null)
        {
            ImGui.TextWrapped("登录角色后自动读取库存。");
            return;
        }

        var retainers = inventory.GetRetainers();
        if (retainers.Count == 0)
        {
            var cachedRetainers = BuildCachedRetainersPreview(inventory.CurrentSnapshot, inventory.SessionStartedAtUtc);
            if (cachedRetainers.Count == 0)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "暂无已缓存的雇员记录，打开传唤铃后可点击上方按钮执行全量扫描。");
                return;
            }

            UiFormat.DrawColoredText(UiFormat.ColorMuted, $"当前展示上次缓存的 {cachedRetainers.Count} 名雇员记录（打开传唤铃后可一键重新扫描）。");
            ImGui.Spacing();
            this.DrawRetainersTable(cachedRetainers, scanningRetainerKey: null, isCachedPreview: true);
            return;
        }

        var scannedCount = retainers.Count(static retainer => retainer.IsScannedThisSession);
        ImGui.TextUnformatted($"本次登录已扫描 {scannedCount} / {retainers.Count} 名雇员");
        ImGui.Spacing();

        this.DrawRetainersTable(retainers, autoScan.CurrentRetainerKey, isCachedPreview: false);
    }

    private static List<RetainerScanInfo> BuildCachedRetainersPreview(CharacterInventorySnapshot snapshot, DateTime sessionStartUtc)
    {
        var byKey = new Dictionary<string, (string Name, int Order, DateTime? Latest, int Slots, int FreshPages)>(StringComparer.Ordinal);
        foreach (var c in snapshot.Containers)
        {
            if (c.Scope != InventoryScope.Retainer || string.IsNullOrWhiteSpace(c.RetainerKey))
            {
                continue;
            }

            byKey.TryGetValue(c.RetainerKey, out var cur);
            var name = !string.IsNullOrWhiteSpace(c.RetainerName) ? c.RetainerName! : cur.Name;
            var order = c.RetainerOrder ?? (cur.Order == 0 ? int.MaxValue : cur.Order);
            var latest = c.LastScannedAtUtc != default && (!cur.Latest.HasValue || c.LastScannedAtUtc > cur.Latest.Value)
                ? c.LastScannedAtUtc
                : cur.Latest;
            var fresh = InventoryValidityEvaluator.IsPageFresh(c, sessionStartUtc) ? cur.FreshPages + 1 : cur.FreshPages;
            byKey[c.RetainerKey] = (name, order, latest, cur.Slots + c.Items.Count, fresh);
        }

        var list = new List<RetainerScanInfo>(byKey.Count);
        foreach (var (key, info) in byKey)
        {
            list.Add(new RetainerScanInfo(
                info.Order,
                key,
                string.IsNullOrWhiteSpace(info.Name) ? "未命名雇员" : info.Name,
                IsAvailable: true,
                IsActive: false,
                IsScannedThisSession: info.FreshPages >= InventoryValidityEvaluator.RetainerPageCount,
                LastScannedAtUtc: info.Latest,
                CachedItemCount: info.Slots));
        }

        list.Sort(static (a, b) =>
        {
            var cmp = a.SortOrder.CompareTo(b.SortOrder);
            return cmp != 0 ? cmp : StringComparer.CurrentCulture.Compare(a.Name, b.Name);
        });
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].SortOrder == int.MaxValue)
            {
                list[i] = list[i] with { SortOrder = i };
            }
        }

        return list;
    }

    private void DrawRetainersTable(IReadOnlyList<RetainerScanInfo> retainers, string? scanningRetainerKey, bool isCachedPreview)
    {
        var tableHeight = MathF.Max(UiTheme.Scaled(160f), ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable(
                "StockMateRetainerListTableV3"u8,
                6,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight)))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("序号"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(52f));
        ImGui.TableSetupColumn("雇员名称"u8, ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("扫描状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(126f));
        ImGui.TableSetupColumn("当前状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
        ImGui.TableSetupColumn("上次更新"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(164f));
        ImGui.TableSetupColumn("已用格数"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(88f));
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
                UiFormat.DrawColoredText(UiFormat.ColorAccent, retainer.IsScannedThisSession ? "已打开并扫描" : "已打开");
            }
            else if (retainer.IsScannedThisSession)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, "本次已扫描");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, isCachedPreview ? "上次记录" : "未扫描");
            }

            ImGui.TableNextColumn();
            if (isCachedPreview)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "待开传唤铃");
            }
            else if (retainer.IsAvailable)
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
                : "暂无记录");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{retainer.CachedItemCount} 格");
        }

        ImGui.EndTable();
    }

    private void DrawBatchTaskStatusTab()
    {
        var autoScan = this.plugin.RetainerAutoScan;
        var disposal = this.plugin.BatchDisposal;
        var stackMerge = this.plugin.StackMerge;
        var restock = this.plugin.RecipeRestock;
        var orgExec = this.plugin.RetainerOrganization;
        var swapExec = this.plugin.RetainerSwap;

        UiFormat.DrawSectionHeader("批量任务状态", "可在这里停止正在执行的任务，或查看跳过原因。");
        var running = disposal.IsRunning || orgExec.IsRunning || swapExec.IsRunning
            || stackMerge.IsRunning || restock.IsRunning || autoScan.IsRunning;
        UiFormat.DrawStatusPill(running ? "执行中" : "空闲", running ? UiFormat.ColorAccent : UiFormat.ColorMuted);
        ImGui.Spacing();

        if (disposal.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, $"当前任务：{disposal.ActionDisplayName}（{UiFormat.GetScopeTitle(disposal.ActiveScope)}）");
            ImGui.TextWrapped($"当前步骤：{disposal.CurrentStepDescription}");
            ImGui.ProgressBar(
                disposal.Progress,
                new Vector2(-1f, UiTheme.Scaled(20f)),
                $"{disposal.ProcessedSlots} / {disposal.TotalPlannedSlots}（成功 {disposal.CompletedSlots}，跳过 {disposal.SkippedSlots}）");
            if (disposal.ActiveAction == BatchDisposalAction.SellToNpcForGil && disposal.EstimatedGilGained > 0)
            {
                ImGui.TextUnformatted($"预计获得：{UiFormat.FormatGil(disposal.EstimatedGilGained)}");
            }

            if (ImGui.Button("停止批量处理"u8))
            {
                disposal.Stop();
            }
        }
        else if (stackMerge.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"当前任务：合并物品（{stackMerge.ModeDisplayName}）");
            ImGui.TextWrapped($"当前步骤：{stackMerge.CurrentStepDescription}");
            ImGui.ProgressBar(
                stackMerge.Progress,
                new Vector2(-1f, UiTheme.Scaled(20f)),
                $"已完成 {stackMerge.CompletedMoves} 次移动，实际腾出 {stackMerge.ActualSlotsSaved} 格");

            if (ImGui.Button("停止合并"u8))
            {
                stackMerge.Stop();
            }
        }
        else if (restock.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, "当前任务：按制作笔记取出材料");
            ImGui.TextWrapped($"当前步骤：{restock.CurrentStepDescription}");
            ImGui.ProgressBar(restock.Progress, new Vector2(-1f, UiTheme.Scaled(20f)),
                $"已完成 {restock.CompletedMoves} / {restock.TotalPlannedMoves} 次移动");
            if (ImGui.Button("停止取出材料"u8))
            {
                restock.Stop();
            }
        }
        else if (orgExec.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, $"当前任务：分仓整理（{orgExec.ModeDisplayName}）");
            ImGui.TextWrapped($"当前步骤：{orgExec.CurrentStepDescription}");
            ImGui.ProgressBar(
                orgExec.Progress,
                new Vector2(-1f, UiTheme.Scaled(20f)),
                $"已完成 {orgExec.CompletedQuantity} / {orgExec.TotalPlannedQuantity} 件，跳过 {orgExec.SkippedCount} 项");

            if (ImGui.Button("停止分仓整理"u8))
            {
                orgExec.Stop();
            }
        }
        else if (swapExec.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorGold, "当前任务：雇员整仓对换");
            ImGui.TextWrapped($"当前步骤：{swapExec.CurrentStepDescription}");
            ImGui.ProgressBar(swapExec.Progress, new Vector2(-1f, UiTheme.Scaled(20f)),
                $"已完成 {swapExec.CompletedMoves} / {swapExec.TotalPlannedMoves} 次移动（已打开雇员仓库 {swapExec.CompletedVisits} 次）");
            if (ImGui.Button("停止对换"u8))
            {
                swapExec.Stop();
            }
        }
        else if (autoScan.IsRunning)
        {
            UiFormat.DrawColoredText(UiFormat.ColorAccent, "当前任务：一键扫描全部雇员");
            ImGui.TextWrapped($"当前步骤：{autoScan.CurrentStepDescription}");
            ImGui.ProgressBar(
                autoScan.Progress,
                new Vector2(-1f, UiTheme.Scaled(20f)),
                $"{autoScan.ProcessedCount} / {autoScan.TotalCount}（成功 {autoScan.CompletedCount}，跳过 {autoScan.SkippedCount}）");

            if (ImGui.Button("停止扫描"u8))
            {
                autoScan.Stop();
            }
        }
        else
        {
            if (ImGui.BeginTable("StockMateTaskSummaryGrid"u8, 2, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.SizingStretchSame))
            {
                DrawSummaryCell("雇员自动扫描", autoScan.LastSummaryMessage, UiFormat.GetTaskStatusColor(autoScan.Status));
                DrawSummaryCell("分仓整理", orgExec.LastSummaryMessage, UiFormat.GetTaskStatusColor(orgExec.Status));
                DrawSummaryCell("雇员整仓对换", swapExec.LastSummaryMessage, UiFormat.GetTaskStatusColor(swapExec.Status));
                DrawSummaryCell("合并物品", stackMerge.LastSummaryMessage, UiFormat.GetTaskStatusColor(stackMerge.Status));
                DrawSummaryCell("提取制作材料", restock.LastSummaryMessage, UiFormat.GetTaskStatusColor(restock.Status));
                DrawSummaryCell("售卖 / 丢弃", disposal.LastSummaryMessage, disposal.Status == BatchDisposalStatus.Completed ? UiFormat.ColorSuccess : disposal.Status == BatchDisposalStatus.Idle ? UiFormat.ColorMuted : UiFormat.ColorWarning);
                ImGui.EndTable();
            }

            static void DrawSummaryCell(string name, string message, Vector4 color)
            {
                ImGui.TableNextColumn();
                UiFormat.DrawColoredText(UiFormat.ColorGold, name);
                ImGui.SameLine(0f, UiTheme.Scaled(8f));
                UiFormat.DrawColoredTextWrapped(color, message);
            }
        }

        if (!orgExec.IsRunning)
        {
            UiFormat.DrawSkippedDetailsPanel("分仓中断时留在背包的物品", orgExec.RemainingTransitDetails, "StockMateOrgRemaining", UiFormat.ColorDanger);
        }

        UiFormat.DrawSkippedDetailsPanel("分仓整理的提示和跳过原因", orgExec.SkippedDetails, "StockMateOrgSkippedDetails", UiFormat.ColorGold, 100f);
        UiFormat.DrawSkippedDetailsPanel("上次合并物品的提示和跳过原因", stackMerge.SkippedDetails, "StockMateMergeSkippedDetails", UiFormat.ColorGold, 100f);
        UiFormat.DrawSkippedDetailsPanel("上次取出材料的提示和跳过原因", restock.SkippedDetails, "StockMateRestockSkippedDetails", UiFormat.ColorGold);
        UiFormat.DrawSkippedDetailsPanel("上次批量处理跳过的物品", disposal.SkippedDetails, "StockMateSkippedDetails", UiFormat.ColorWarning);
        UiFormat.DrawSkippedDetailsPanel("上次整仓对换跳过的物品", swapExec.SkippedDetails, "StockMateSwapStatusSkipped", UiFormat.ColorWarning);

        ImGui.Spacing();
        ImGui.Separator();
        UiFormat.DrawColoredText(UiFormat.ColorAccent, "最近执行记录");
        ImGui.Spacing();

        var logCategories = new (string Label, IReadOnlyList<string> Logs)[]
        {
            ("分仓整理", orgExec.RecentLogs),
            ("合并物品", stackMerge.RecentLogs),
            ("售卖 / 丢弃", disposal.RecentLogs),
            ("雇员扫描", autoScan.RecentLogs),
            ("整仓对换", swapExec.RecentLogs),
            ("提取材料", restock.RecentLogs),
        };
        var totalLogCount = logCategories.Sum(static c => c.Logs.Count);
        DrawLogCategoryPill(0, totalLogCount > 0 ? $"全部 ({totalLogCount})" : "全部");
        for (var i = 0; i < logCategories.Length; i++)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var count = logCategories[i].Logs.Count;
            DrawLogCategoryPill(i + 1, count > 0 ? $"{logCategories[i].Label} ({count})" : logCategories[i].Label);
        }

        void DrawLogCategoryPill(int id, string text)
        {
            var active = this.selectedTaskLogCategory == id;
            if (UiFormat.DrawFilterPill($"##taskLogCat_{id}", text, active ? UiFormat.ColorGold : UiFormat.ColorTextSoft, active))
            {
                this.selectedTaskLogCategory = id;
            }
        }

        ImGui.Spacing();
        var logHeight = MathF.Max(UiTheme.Scaled(140f), ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginChild("StockMateUnifiedTaskLogs"u8, new Vector2(0f, logHeight), true, ImGuiWindowFlags.None))
        {
            if (this.selectedTaskLogCategory == 0)
            {
                var anyLogs = false;
                for (var i = 0; i < logCategories.Length; i++)
                {
                    if (logCategories[i].Logs.Count == 0)
                    {
                        continue;
                    }

                    anyLogs = true;
                    UiFormat.DrawColoredText(UiFormat.ColorGold, $"[{logCategories[i].Label}]");
                    DrawLogList(logCategories[i].Logs, string.Empty);
                    ImGui.Spacing();
                }

                if (!anyLogs)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "暂无批量任务执行记录。");
                }
            }
            else if (this.selectedTaskLogCategory >= 1 && this.selectedTaskLogCategory <= logCategories.Length)
            {
                var chosen = logCategories[this.selectedTaskLogCategory - 1];
                DrawLogList(chosen.Logs, $"暂无{chosen.Label}记录。");
            }
        }

        ImGui.EndChild();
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
}

internal sealed class AutoBellButton
{
    private string? error;

    public void Draw(Plugin plugin, bool sameLine = false)
    {
        if (!plugin.Configuration.EnableAutoBellInteract || plugin.Inventory.IsRetainerListOpen ||
            !string.IsNullOrEmpty(plugin.Inventory.ActiveRetainerName))
        {
            this.error = null;
            return;
        }

        var bell = plugin.BellInteract;
        if (bell.IsPending || bell.IsSearching)
        {
            this.error = null;
        }

        var showButton = bell.IsSearching || !bell.IsPending;
        if (sameLine && (showButton || !string.IsNullOrEmpty(bell.StatusMessage)))
        {
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
        }

        if (bell.IsSearching)
        {
            if (ImGui.Button("停止寻找传唤铃"u8))
            {
                bell.Stop("已停止寻找传唤铃。");
            }
        }
        else if (!bell.IsPending)
        {
            ImGui.BeginDisabled(plugin.IsAnyAutomationRunning);
            UiFormat.PushGoldButtonStyle();
            if (ImGui.Button("自动打开传唤铃"u8))
            {
                this.error = bell.TryStartAutoOpen(out var err) ? null : err;
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();
        }

        var status = bell.StatusMessage;
        if (!string.IsNullOrEmpty(status))
        {
            if (showButton)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(8f));
            }

            UiFormat.DrawColoredTextWrapped(bell.IsPending || bell.IsSearching ? UiFormat.ColorGold : UiFormat.ColorWarning, status);
        }

        if (!string.IsNullOrEmpty(this.error) && this.error != status)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, this.error);
        }
    }
}
