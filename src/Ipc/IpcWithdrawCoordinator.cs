using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using StockMate.Automation;
using StockMate.Inventory;

namespace StockMate.Ipc;

/// <summary>
/// 编排 IPC 发起的跨容器提取（先陆行鸟鞍囊，再雇员仓库）与按需全雇员扫描，并提供统一的状态与停止控制。
/// </summary>
public sealed class IpcWithdrawCoordinator : IDisposable
{
    private enum JobKind { None = 0, Withdraw = 1, RetainerScan = 2 }
    private enum WithdrawStage { Idle = 0, SaddleBag = 1, Retainer = 2 }

    private static readonly GameInventoryType[] PlayerBagTypes =
    [
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    ];

    private readonly IFramework framework;
    private readonly IGameInventory gameInventory;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly SaddleBagWithdrawService saddleBagWithdraw;
    private readonly RecipeRestockService recipeRestock;
    private readonly RetainerAutoScanService retainerAutoScan;
    private readonly BellInteractService bellInteract;
    private readonly Func<bool> isOtherAutomationRunning;

    private JobKind activeKind;
    private WithdrawStage stage;
    private string label = string.Empty;
    private List<IpcWithdrawItemRequest> pendingRequests = [];
    private Dictionary<(uint ItemId, bool RequireHq), int> bagCountsBeforeSaddle = [];
    private readonly List<string> aggregatedSkipped = [];
    private int priorCompletedMoves;
    private int priorTotalMoves;
    private string finalStatus = "Idle";
    private string finalStep = "空闲";
    private string finalSummary = "暂无任务记录。";
    private bool disposed;

    public IpcWithdrawCoordinator(
        IFramework framework,
        IGameInventory gameInventory,
        IPluginLog log,
        InventoryScanService inventory,
        SaddleBagWithdrawService saddleBagWithdraw,
        RecipeRestockService recipeRestock,
        RetainerAutoScanService retainerAutoScan,
        BellInteractService bellInteract,
        Func<bool> isOtherAutomationRunning)
    {
        this.framework = framework;
        this.gameInventory = gameInventory;
        this.log = log;
        this.inventory = inventory;
        this.saddleBagWithdraw = saddleBagWithdraw;
        this.recipeRestock = recipeRestock;
        this.retainerAutoScan = retainerAutoScan;
        this.bellInteract = bellInteract;
        this.isOtherAutomationRunning = isOtherAutomationRunning;
        this.framework.Update += this.OnUpdate;
    }

    public bool IsRunning => this.activeKind == JobKind.Withdraw && this.stage != WithdrawStage.Idle;

    public bool TryStartWithdraw(IpcWithdrawStartRequest? request, out string message)
    {
        if (this.disposed)
        {
            message = "提取服务已关闭。";
            return false;
        }

        if (this.IsRunning || this.isOtherAutomationRunning())
        {
            message = "当前有其他自动任务正在运行，请稍后重试。";
            return false;
        }

        if (!this.inventory.IsCurrentCharacterReady)
        {
            message = "当前角色尚未加载完成或暂无库存缓存。";
            return false;
        }

        var normalized = StockMateIpcPlanner.NormalizeRequests(request?.Requests);
        if (normalized.Count == 0)
        {
            message = "提取清单为空或不包含有效物品。";
            return false;
        }

        var taskLabel = string.IsNullOrWhiteSpace(request?.Label) ? "外部提取" : request!.Label!.Trim();
        var snapshot = this.inventory.CurrentSnapshot;
        var liveContext = this.inventory.GetLiveContext();
        var liveRetainerMap = this.BuildLiveRetainerMap();
        var saddleTasks = StockMateIpcPlanner.BuildSaddleBagTasks(
            normalized,
            snapshot,
            this.inventory.GetItemMetadata,
            this.ReadLiveSaddleOverrides(liveContext),
            liveContext);
        var initialRetainerTasks = StockMateIpcPlanner.BuildRetainerTasks(
            normalized,
            snapshot,
            this.inventory.GetItemMetadata,
            liveRetainerMap,
            liveContext: liveContext);

        if (saddleTasks.Count == 0 && initialRetainerTasks.Count == 0)
        {
            message = "陆行鸟鞍囊和雇员仓库中没有可提取的目标物品。";
            return false;
        }

        this.label = taskLabel;
        this.pendingRequests = normalized;
        this.aggregatedSkipped.Clear();
        this.priorCompletedMoves = 0;
        this.priorTotalMoves = 0;

        if (saddleTasks.Count > 0)
        {
            this.bagCountsBeforeSaddle = this.CaptureLiveBagCounts(normalized);
            if (!this.saddleBagWithdraw.TryStart(taskLabel, saddleTasks, out message, StockMateIpcJson.IpcEmptyBagSlotReserve))
            {
                return false;
            }

            this.activeKind = JobKind.Withdraw;
            this.stage = WithdrawStage.SaddleBag;
            this.finalStatus = "Running";
            this.finalStep = this.saddleBagWithdraw.CurrentStepDescription;
            this.finalSummary = message;
            return true;
        }

        if (!this.recipeRestock.TryStart(
                taskLabel,
                initialRetainerTasks,
                out message,
                forceAutoBell: true,
                emptySlotReserve: StockMateIpcJson.IpcEmptyBagSlotReserve))
        {
            return false;
        }

        this.activeKind = JobKind.Withdraw;
        this.stage = WithdrawStage.Retainer;
        this.finalStatus = "Running";
        this.finalStep = this.recipeRestock.CurrentStepDescription;
        this.finalSummary = message;
        return true;
    }

    public bool TryStartRetainerScan(out string message)
    {
        if (this.disposed)
        {
            message = "扫描服务已关闭。";
            return false;
        }

        if (this.IsRunning || this.isOtherAutomationRunning())
        {
            message = "当前有其他自动任务正在运行，请稍后重试。";
            return false;
        }

        if (!this.inventory.IsCurrentCharacterReady)
        {
            message = "当前角色尚未加载完成或暂无库存缓存。";
            return false;
        }

        if (!this.retainerAutoScan.TryStartFullScan(out message, forceAutoBell: true))
        {
            return false;
        }

        this.activeKind = JobKind.RetainerScan;
        this.stage = WithdrawStage.Idle;
        this.aggregatedSkipped.Clear();
        this.finalStatus = "Running";
        this.finalStep = this.retainerAutoScan.CurrentStepDescription;
        this.finalSummary = message;
        return true;
    }

    public IpcWithdrawStatusResponse GetStatus()
    {
        if (this.activeKind == JobKind.RetainerScan)
        {
            var isOpening = this.retainerAutoScan.IsOpeningBell;
            var status = isOpening ? "Running" : MapScanStatus(this.retainerAutoScan.Status);
            var running = isOpening || this.retainerAutoScan.IsRunning;
            return new IpcWithdrawStatusResponse(
                status,
                running,
                this.retainerAutoScan.CompletedCount,
                this.retainerAutoScan.TotalCount,
                this.retainerAutoScan.CurrentStepDescription,
                this.retainerAutoScan.LastSummaryMessage,
                []);
        }

        if (this.activeKind == JobKind.Withdraw)
        {
            if (this.stage == WithdrawStage.SaddleBag)
            {
                return new IpcWithdrawStatusResponse(
                    "Running",
                    true,
                    this.saddleBagWithdraw.CompletedMoves,
                    this.saddleBagWithdraw.TotalPlannedMoves,
                    this.saddleBagWithdraw.CurrentStepDescription,
                    this.saddleBagWithdraw.LastSummaryMessage,
                    this.saddleBagWithdraw.SkippedDetails.ToArray());
            }

            if (this.stage == WithdrawStage.Retainer)
            {
                var skipped = this.aggregatedSkipped.Concat(this.recipeRestock.SkippedDetails).ToArray();
                return new IpcWithdrawStatusResponse(
                    "Running",
                    true,
                    this.priorCompletedMoves + this.recipeRestock.CompletedMoves,
                    this.priorTotalMoves + this.recipeRestock.TotalPlannedMoves,
                    this.recipeRestock.CurrentStepDescription,
                    this.recipeRestock.LastSummaryMessage,
                    skipped);
            }

            return new IpcWithdrawStatusResponse(
                this.finalStatus,
                false,
                this.priorCompletedMoves,
                this.priorTotalMoves,
                this.finalStep,
                this.finalSummary,
                this.aggregatedSkipped.ToArray());
        }

        return new IpcWithdrawStatusResponse("Idle", false, 0, 0, "空闲", "暂无任务记录。", []);
    }

    public void StopAll()
    {
        var wasRunning = this.IsRunning;
        if (this.saddleBagWithdraw.IsRunning)
        {
            this.saddleBagWithdraw.Stop();
        }

        if (this.recipeRestock.IsRunning || this.recipeRestock.IsOpeningBell)
        {
            this.recipeRestock.Stop();
        }

        if (this.retainerAutoScan.IsRunning || this.retainerAutoScan.IsOpeningBell)
        {
            this.retainerAutoScan.Stop();
        }

        if (this.bellInteract.IsPending)
        {
            this.bellInteract.Stop();
        }

        if (wasRunning)
        {
            this.stage = WithdrawStage.Idle;
            this.finalStatus = "Stopped";
            this.finalStep = "已停止";
            this.finalSummary = $"{this.label}：已停止提取任务。";
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.framework.Update -= this.OnUpdate;
        this.StopAll();
    }

    private void OnUpdate(IFramework _)
    {
        if (this.activeKind != JobKind.Withdraw || this.stage == WithdrawStage.Idle)
        {
            return;
        }

        try
        {
            if (this.stage == WithdrawStage.SaddleBag && !this.saddleBagWithdraw.IsRunning)
            {
                this.HandleSaddleBagFinished();
            }
            else if (this.stage == WithdrawStage.Retainer && !this.recipeRestock.IsRunning && !this.recipeRestock.IsOpeningBell)
            {
                this.HandleRetainerFinished();
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] IPC 提取协调器发生异常");
            this.stage = WithdrawStage.Idle;
            this.finalStatus = "Aborted";
            this.finalStep = "提取任务发生异常";
            this.finalSummary = $"{this.label}：提取任务发生异常，已中止。";
        }
    }

    private void HandleSaddleBagFinished()
    {
        this.priorCompletedMoves = this.saddleBagWithdraw.CompletedMoves;
        this.priorTotalMoves = this.saddleBagWithdraw.TotalPlannedMoves;
        this.aggregatedSkipped.AddRange(this.saddleBagWithdraw.SkippedDetails);

        if (this.saddleBagWithdraw.Status != SaddleBagWithdrawStatus.Completed)
        {
            this.stage = WithdrawStage.Idle;
            this.finalStatus = MapSaddleStatus(this.saddleBagWithdraw.Status);
            this.finalStep = this.saddleBagWithdraw.CurrentStepDescription;
            this.finalSummary = this.saddleBagWithdraw.LastSummaryMessage;
            return;
        }

        var afterBag = this.CaptureLiveBagCounts(this.pendingRequests);
        var satisfied = new Dictionary<(uint ItemId, bool RequireHq), int>();
        foreach (var req in this.pendingRequests)
        {
            var key = (req.ItemId, req.RequireHq);
            var before = this.bagCountsBeforeSaddle.GetValueOrDefault(key);
            var after = afterBag.GetValueOrDefault(key);
            satisfied[key] = Math.Max(0, after - before);
        }

        var liveContext = this.inventory.GetLiveContext();
        var retainerTasks = StockMateIpcPlanner.BuildRetainerTasks(
            this.pendingRequests,
            this.inventory.CurrentSnapshot,
            this.inventory.GetItemMetadata,
            this.BuildLiveRetainerMap(),
            satisfied,
            liveContext: liveContext);

        if (retainerTasks.Count == 0)
        {
            this.stage = WithdrawStage.Idle;
            this.finalStatus = "Completed";
            this.finalStep = "提取完成";
            this.finalSummary = $"{this.label}：已完成陆行鸟鞍囊提取，共移动 {this.priorCompletedMoves} 次。";
            return;
        }

        if (!this.recipeRestock.TryStart(
                this.label,
                retainerTasks,
                out var startMessage,
                forceAutoBell: true,
                emptySlotReserve: StockMateIpcJson.IpcEmptyBagSlotReserve))
        {
            this.stage = WithdrawStage.Idle;
            this.finalStatus = "Aborted";
            this.finalStep = startMessage;
            this.finalSummary = $"{this.label}：陆行鸟鞍囊提取已完成，但启动雇员提取失败：{startMessage}";
            return;
        }

        this.stage = WithdrawStage.Retainer;
        this.finalStep = this.recipeRestock.CurrentStepDescription;
        this.finalSummary = startMessage;
    }

    private void HandleRetainerFinished()
    {
        this.priorCompletedMoves += this.recipeRestock.CompletedMoves;
        this.priorTotalMoves += this.recipeRestock.TotalPlannedMoves;
        this.aggregatedSkipped.AddRange(this.recipeRestock.SkippedDetails);
        this.stage = WithdrawStage.Idle;
        this.finalStatus = MapRestockStatus(this.recipeRestock.Status);
        this.finalStep = this.recipeRestock.CurrentStepDescription;
        this.finalSummary = this.recipeRestock.LastSummaryMessage;
    }

    private Dictionary<string, (int SortOrder, string Name)> BuildLiveRetainerMap() =>
        this.inventory.GetRetainers()
            .ToDictionary(static r => r.RetainerKey, static r => (r.SortOrder, r.Name), StringComparer.Ordinal);

    private Dictionary<(uint ItemId, bool RequireHq), int> CaptureLiveBagCounts(IReadOnlyList<IpcWithdrawItemRequest> requests)
    {
        var result = new Dictionary<(uint ItemId, bool RequireHq), int>();
        var wantedIds = requests.Select(static r => r.ItemId).ToHashSet();
        var bagByItem = new Dictionary<uint, (int Nq, int Hq)>();

        foreach (var bagType in PlayerBagTypes)
        {
            foreach (var item in this.gameInventory.GetInventoryItems(bagType))
            {
                if (item.IsEmpty || item.Quantity <= 0 || !wantedIds.Contains(item.BaseItemId))
                {
                    continue;
                }

                bagByItem.TryGetValue(item.BaseItemId, out var cur);
                bagByItem[item.BaseItemId] = item.IsHq
                    ? (cur.Nq, cur.Hq + item.Quantity)
                    : (cur.Nq + item.Quantity, cur.Hq);
            }
        }

        foreach (var req in requests)
        {
            var c = bagByItem.GetValueOrDefault(req.ItemId);
            result[(req.ItemId, req.RequireHq)] = req.RequireHq ? c.Hq : c.Nq + c.Hq;
        }

        return result;
    }

    private Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>? ReadLiveSaddleOverrides(InventoryLiveContext liveContext)
    {
        var overrides = new Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)>();
        this.ReadLiveScope(InventoryScope.SaddleBag, [GameInventoryType.SaddleBag1, GameInventoryType.SaddleBag2], overrides);
        if (liveContext.PremiumSaddleBagAvailable != false)
        {
            this.ReadLiveScope(InventoryScope.PremiumSaddleBag, [GameInventoryType.PremiumSaddleBag1, GameInventoryType.PremiumSaddleBag2], overrides);
        }

        return overrides.Count > 0 ? overrides : null;
    }

    private void ReadLiveScope(
        InventoryScope scope,
        GameInventoryType[] types,
        Dictionary<(InventoryScope Scope, uint ItemId), (int Nq, int Hq)> target)
    {
        RetainerAddonHelper.CountEmptySlotsInScope(scope, out var ready);
        if (!ready)
        {
            return;
        }

        foreach (var type in types)
        {
            foreach (var item in this.gameInventory.GetInventoryItems(type))
            {
                if (item.IsEmpty || item.Quantity <= 0 || item.BaseItemId == 0)
                {
                    continue;
                }

                var key = (scope, item.BaseItemId);
                target.TryGetValue(key, out var cur);
                target[key] = item.IsHq ? (cur.Nq, cur.Hq + item.Quantity) : (cur.Nq + item.Quantity, cur.Hq);
            }
        }
    }

    private static string MapScanStatus(AutoScanStatus status) => status switch
    {
        AutoScanStatus.Running => "Running",
        AutoScanStatus.Completed => "Completed",
        AutoScanStatus.Stopped => "Stopped",
        AutoScanStatus.Aborted => "Aborted",
        _ => "Idle",
    };

    private static string MapSaddleStatus(SaddleBagWithdrawStatus status) => status switch
    {
        SaddleBagWithdrawStatus.Running => "Running",
        SaddleBagWithdrawStatus.Completed => "Completed",
        SaddleBagWithdrawStatus.Stopped => "Stopped",
        SaddleBagWithdrawStatus.Aborted => "Aborted",
        _ => "Idle",
    };

    private static string MapRestockStatus(RecipeRestockStatus status) => status switch
    {
        RecipeRestockStatus.Running => "Running",
        RecipeRestockStatus.Completed => "Completed",
        RecipeRestockStatus.Stopped => "Stopped",
        RecipeRestockStatus.Aborted => "Aborted",
        _ => "Idle",
    };
}
