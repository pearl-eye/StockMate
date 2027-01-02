using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;

namespace StockMate.Automation;

public enum BatchDisposalAction
{
    SellToNpcForGil = 0,
    Discard = 1,
}

public enum BatchDisposalStatus
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,
    Aborted = 4,
}

/// <summary>
/// 单个待处置槽位的请求信息（不含原始 RetainerId）。
/// </summary>
public sealed record BatchDisposalSlotRequest(
    InventoryScope Scope,
    string? RetainerKey,
    string RetainerName,
    int Page,
    int Slot,
    uint ItemId,
    string ItemName,
    bool IsHq,
    int ExpectedQuantity,
    uint NpcSellPrice,
    bool IsIndisposable,
    bool ExpectedIsCollectable = false);

/// <summary>
/// 雇员库存 npc商店售卖与四类容器批量丢弃执行器，雇员库存按顺序自动切换各雇员执行。
/// </summary>
public sealed partial class BatchDisposalService : IDisposable
{
    private const double SlotCooldownSeconds = 0.28d;
    private const double SlotVerifyTimeoutSeconds = 3.5d;
    private const double ContextMenuTimeoutSeconds = 3.0d;

    private readonly TimeProvider clock;
    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly Func<bool> isAutoScanRunning;
    private readonly Func<uint, bool> isItemProtected;
    private readonly AutomationTaskLog taskLog = new();
    private readonly RetainerNavigationDriver navigation;

    private BatchDisposalAction activeAction;
    private InventoryScope activeScope;
    private ExecState state = ExecState.Idle;
    private List<RetainerSlotGroup> retainerGroups = [];
    private List<PlannedSlot> directSlots = [];
    private int currentGroupIndex;
    private int currentSlotIndex;
    private ulong startContentId;
    private DateTime stateEnteredAtUtc;
    private DateTime nextSlotReadyAtUtc;
    private DateTime bellLostSinceUtc;
    public long CompletedQuantity { get; private set; }
    public int UnconfirmedQuantity { get; private set; }

    public BatchDisposalService(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IClientState clientState,
        IPlayerState playerState,
        IChatGui chatGui,
        IPluginLog log,
        InventoryScanService inventory,
        Func<bool> isAutoScanRunning,
        IGameInventory gameInventory,
        Func<uint, string> menuLabel,
        Func<uint, bool>? isItemProtected = null,
        CancellationToken shutdownToken = default,
        TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.shutdownToken = shutdownToken;
        this.gameInventory = gameInventory;
        this.menuLabel = menuLabel;
        this.framework = framework;
        this.gameGui = gameGui;
        this.condition = condition;
        this.clientState = clientState;
        this.playerState = playerState;
        this.chatGui = chatGui;
        this.log = log;
        this.inventory = inventory;
        this.navigation = new RetainerNavigationDriver(gameGui, inventory, log, ListSelectionPolicy.ActiveOnly)
        {
            GuardedWarehouseOpen = this.OpenDisposalWarehouse,
            GuardedWarehouseClose = this.CloseDisposalWarehouse,
            GuardedTalk = this.AdvanceDisposalTalk,
        };
        this.isAutoScanRunning = isAutoScanRunning;
        this.isItemProtected = isItemProtected ?? (static _ => false);

        this.framework.Update += this.OnFrameworkUpdate;
        try
        {
            this.gameInventory.InventoryChanged += this.OnInventoryChanged;
        }
        catch
        {
            this.framework.Update -= this.OnFrameworkUpdate;
            throw;
        }
    }

    private enum ExecState
    {
        Idle = 0,
        DirectDiscardSlot = 1,
        DirectWaitSlotCleared = 2,
        NavigatingToRetainer = 3,
        RetainerExecuteSlot = 7,
        RetainerSelectSellMenu = 8,
        RetainerWaitSlotCleared = 9,
        RetainerSettleAndRefresh = 10,
        ClosingRetainer = 11,
    }

    private sealed record PlannedSlot(
        InventoryScope Scope,
        InventoryType InventoryType,
        int Page,
        int Slot,
        uint ItemId,
        string ItemName,
        bool IsHq,
        int ExpectedQuantity,
        uint NpcSellPrice,
        bool IsIndisposable,
        string RetainerName,
        bool ExpectedIsCollectable);

    private sealed record RetainerSlotGroup(
        int SortOrder,
        ulong RetainerId,
        string RetainerKey,
        string Name,
        List<PlannedSlot> Slots);

    public BatchDisposalStatus Status { get; private set; } = BatchDisposalStatus.Idle;

    public bool IsRunning => this.Status == BatchDisposalStatus.Running;

    public BatchDisposalAction ActiveAction => this.activeAction;

    public InventoryScope ActiveScope => this.activeScope;

    public int TotalPlannedSlots { get; private set; }

    public int CompletedSlots { get; private set; }

    public int SkippedSlots { get; private set; }

    public int ProcessedSlots => this.CompletedSlots + this.SkippedSlots;

    public long EstimatedGilGained { get; private set; }

    public float Progress => this.TotalPlannedSlots > 0
        ? Math.Clamp((float)this.ProcessedSlots / this.TotalPlannedSlots, 0f, 1f)
        : 0f;

    public string CurrentStepDescription { get; private set; } = "空闲";

    private const string NoResult = "暂无npc商店售卖或丢弃记录。";
    public string LastSummaryMessage { get => this.OwnsResult ? field : NoResult; private set; } = NoResult;

    public IReadOnlyList<string> RecentLogs => this.OwnsResult ? this.taskLog.RecentLogs : [];

    public IReadOnlyList<string> SkippedDetails => this.OwnsResult ? this.taskLog.SkippedDetails : [];

    public string ActionDisplayName => this.activeAction == BatchDisposalAction.SellToNpcForGil
        ? "npc商店售卖"
        : "批量丢弃";

    public bool CanStart(BatchDisposalAction action, InventoryScope scope, out string reason) =>
        this.CanPrepare(action, scope, out reason) && this.SourceReady(scope, out reason);

    private bool CanPrepare(BatchDisposalAction action, InventoryScope scope, out string reason)
    {
        if (this.Unloading) { reason = "插件正在卸载。"; return false; }
        if (!AutomationGuards.CheckCommonStartPreconditions(
                this.clientState, this.playerState, this.inventory, this.condition,
                this.IsRunning, this.isAutoScanRunning, out reason))
        {
            return false;
        }

        if (!this.ValidCharacter || !Enum.IsDefined(action) || !Enum.IsDefined(scope))
        {
            reason = "角色、登录会话或处置方式无效。";
            return false;
        }
        if (this.BlockedByWindow(out reason) || RetainerAddonHelper.HasPendingInventoryOperations())
        {
            if (reason.Length == 0) reason = "请等待游戏完成库存操作。";
            return false;
        }
        if (action == BatchDisposalAction.SellToNpcForGil && scope != InventoryScope.Retainer)
        {
            reason = "请在【雇员库存】中选择物品进行npc商店售卖。";
            return false;
        }

        if (!this.CanUseSourceUi(scope))
        {
            reason = "游戏界面或场景不可用。";
            return false;
        }
        if (scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag
            && (LocalInventoryRuntime.IsSaddleBagUnlocked() != true
                || scope == InventoryScope.PremiumSaddleBag && this.inventory.GetLiveContext(true).PremiumSaddleBagAvailable != true))
        {
            reason = "当前无法使用对应的陆行鸟鞍囊。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private bool SourceReady(InventoryScope scope, out string reason)
    {
        if (scope == InventoryScope.Retainer)
        {
            if (!this.navigation.IsBellInterfaceAvailable())
            {
                reason = "正在等待传唤铃和雇员列表就绪。";
                return false;
            }
        }
        else if (!RetainerAddonHelper.TryGetDisposalWindow(this.gameGui, scope, this.sourceRevision, out _))
        {
            reason = scope == InventoryScope.PlayerBag ? "正在等待游戏背包就绪。" : "正在等待陆行鸟鞍囊就绪。";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private bool Start(
        BatchDisposalAction action,
        InventoryScope scope,
        IReadOnlyList<BatchDisposalSlotRequest> requests,
        out string message)
    {
        if (!this.CanStart(action, scope, out message))
        {
            return false;
        }

        if (requests.Count == 0)
        {
            message = "请勾选要处理的物品。";
            return false;
        }

        this.activeAction = action;
        this.activeScope = scope;
        this.CompletedSlots = 0;
        this.SkippedSlots = 0;
        this.EstimatedGilGained = 0;
        this.retainerGroups = [];
        this.directSlots = [];
        this.currentGroupIndex = 0;
        this.currentSlotIndex = 0;

        var preSkipped = 0;
        var validSlots = new List<(BatchDisposalSlotRequest Request, InventoryType InventoryType)>();
        foreach (var req in requests)
        {
            if (req.Scope != scope || !RetainerAddonHelper.TryMapInventoryType(req.Scope, req.Page, out var invType))
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "物品所在的页码有误");
                continue;
            }

            if (this.isItemProtected(req.ItemId))
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "物品已开启永久保护");
                continue;
            }

            if (action == BatchDisposalAction.SellToNpcForGil && req.NpcSellPrice == 0)
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "npc商店售卖价格为 0 金币");
                continue;
            }

            if (action == BatchDisposalAction.Discard && req.IsIndisposable)
            {
                preSkipped++;
                this.RecordSkipped($"{req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]", "该物品无法丢弃");
                continue;
            }

            validSlots.Add((req, invType));
        }

        var now = this.clock.GetUtcNow().UtcDateTime;

        if (scope == InventoryScope.Retainer)
        {
            var liveRetainers = this.inventory.GetRetainerTargetsForAutoScan()
                .ToDictionary(static t => t.RetainerKey, StringComparer.Ordinal);
            var groupMap = new Dictionary<string, RetainerSlotGroup>(StringComparer.Ordinal);

            foreach (var (req, invType) in validSlots)
            {
                if (string.IsNullOrEmpty(req.RetainerKey)
                    || !liveRetainers.TryGetValue(req.RetainerKey, out var target)
                    || !target.IsAvailable)
                {
                    preSkipped++;
                    this.RecordSkipped(
                        $"{req.RetainerName} · {req.ItemName}[{(req.IsHq ? "HQ" : "NQ")}]",
                        "无法在雇员列表中选择该雇员");
                    continue;
                }

                if (!groupMap.TryGetValue(target.RetainerKey, out var group))
                {
                    group = new RetainerSlotGroup(target.SortOrder, target.RetainerId, target.RetainerKey, target.Name, []);
                    groupMap.Add(target.RetainerKey, group);
                }

                group.Slots.Add(new PlannedSlot(
                    req.Scope,
                    invType,
                    req.Page,
                    req.Slot,
                    req.ItemId,
                    req.ItemName,
                    req.IsHq,
                    req.ExpectedQuantity,
                    req.NpcSellPrice,
                    req.IsIndisposable,
                    target.Name,
                    req.ExpectedIsCollectable));
            }

            foreach (var group in groupMap.Values)
            {
                group.Slots.Sort(static (a, b) =>
                {
                    var cmp = a.Page.CompareTo(b.Page);
                    return cmp != 0 ? cmp : a.Slot.CompareTo(b.Slot);
                });
            }

            this.retainerGroups = groupMap.Values
                .OrderBy(static g => g.SortOrder)
                .ThenBy(static g => g.Name, StringComparer.CurrentCulture)
                .ToList();

            var actionableCount = this.retainerGroups.Sum(static g => g.Slots.Count);
            if (actionableCount == 0)
            {
                message = "所选雇员仓库物品已全部跳过，请查看跳过原因。";
                return false;
            }

            this.SkippedSlots = preSkipped;
            this.TotalPlannedSlots = preSkipped + actionableCount;
            this.startContentId = this.playerState.ContentId;
            this.bellLostSinceUtc = default;
            this.Status = BatchDisposalStatus.Running;
            this.inventory.SuspendPassiveRetainerScan = true;

            this.BeginGroupNavigation(now);
            if (!this.IsRunning)
            {
                message = this.LastSummaryMessage;
                return false;
            }

            this.AppendLog(
                $"开始【{this.ActionDisplayName}】：待处理 {actionableCount} 格（涉及 {this.retainerGroups.Count} 名雇员）"
                + (preSkipped > 0 ? $"，已跳过 {preSkipped} 格" : string.Empty)
                + "。");
            this.log.Information(
                $"[StockMate] 启动雇员批量处置（{this.ActionDisplayName}）：{actionableCount} 格，{this.retainerGroups.Count} 名雇员。");
            message = $"已启动{this.ActionDisplayName}任务（待处理 {actionableCount} 格）。";
            return true;
        }
        else
        {
            this.directSlots = validSlots
                .Select(static pair => new PlannedSlot(
                    pair.Request.Scope,
                    pair.InventoryType,
                    pair.Request.Page,
                    pair.Request.Slot,
                    pair.Request.ItemId,
                    pair.Request.ItemName,
                    pair.Request.IsHq,
                    pair.Request.ExpectedQuantity,
                    pair.Request.NpcSellPrice,
                    pair.Request.IsIndisposable,
                    string.Empty,
                    pair.Request.ExpectedIsCollectable))
                .OrderBy(static s => s.Page)
                .ThenBy(static s => s.Slot)
                .ToList();

            if (this.directSlots.Count == 0)
            {
                message = "所选物品均无法丢弃。";
                return false;
            }

            this.SkippedSlots = preSkipped;
            this.TotalPlannedSlots = preSkipped + this.directSlots.Count;
            this.startContentId = this.playerState.ContentId;
            this.Status = BatchDisposalStatus.Running;
            this.nextSlotReadyAtUtc = now;
            this.EnterState(ExecState.DirectDiscardSlot, now);

            this.AppendLog(
                $"开始【{this.ActionDisplayName}】，{(scope == InventoryScope.SaddleBag ? "陆行鸟鞍囊" : scope == InventoryScope.PremiumSaddleBag ? "高级陆行鸟鞍囊" : "背包")}中待丢弃 {this.directSlots.Count} 格"
                + (preSkipped > 0 ? $"，已跳过 {preSkipped} 格" : string.Empty)
                + "。");
            this.log.Information($"[StockMate] 启动容器批量丢弃（{scope}）：{this.directSlots.Count} 格。");
            message = $"已启动批量丢弃任务（待处理 {this.directSlots.Count} 格）。";
            return true;
        }
    }

    public void Stop(string reason = "已手动停止批量处理物品。")
    {
        if (!this.IsRunning) return;
        this.stopping = true;
        this.revoked ??= reason;
        if (this.operation is { Issued: true })
        {
            this.CurrentStepDescription = "已请求停止，仅核实最后一笔处置结果……";
            return;
        }
        if (!this.updating) this.Interrupt(reason);
    }

    public void Dispose()
    {
        if (this.disposed) return;
        this.disposed = true;
        this.EndPreparation();
        try { this.framework.Update -= this.OnFrameworkUpdate; }
        catch (Exception ex) { this.log.Error(ex, "[StockMate] 处置任务取消框架监听失败。"); }
        try { this.gameInventory.InventoryChanged -= this.OnInventoryChanged; }
        catch (Exception ex) { this.log.Error(ex, "[StockMate] 处置任务取消库存监听失败。"); }
        if (this.IsRunning) this.Interrupt("插件正在卸载。");
        this.inventory.SuspendPassiveRetainerScan = false;
    }

    private void OnFrameworkUpdate(IFramework sender)
    {
        if (this.updating || !this.IsRunning && this.preparation is not { Failure: null, Ready: false }) return;
        this.updating = true;
        var now = this.clock.GetUtcNow().UtcDateTime;

        try
        {
            if (!this.IsRunning)
            {
                if (this.preparation is { } current && !this.PreparationIsCurrent(current))
                    this.FailPreparation("窗口准备超时或运行环境已变化。", out _);
                return;
            }
            if (this.CheckAbortConditions(now))
            {
                return;
            }

            switch (this.state)
            {
                case ExecState.DirectDiscardSlot:
                    this.TickDirectDiscardSlot(now);
                    break;

                case ExecState.DirectWaitSlotCleared:
                    this.TickWaitSlotCleared(now);
                    break;

                case ExecState.NavigatingToRetainer:
                    this.TickNavigatingToRetainer(now);
                    break;

                case ExecState.RetainerExecuteSlot:
                    this.TickRetainerExecuteSlot(now);
                    break;

                case ExecState.RetainerSelectSellMenu:
                    this.TickRetainerSelectSellMenu(now);
                    break;

                case ExecState.RetainerWaitSlotCleared:
                    this.TickWaitSlotCleared(now);
                    break;

                case ExecState.RetainerSettleAndRefresh:
                    this.TickRetainerSettleAndRefresh(now);
                    break;

                case ExecState.ClosingRetainer:
                    this.TickClosingRetainer(now);
                    break;
            }
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 批量处置状态机发生异常。");
            if (!this.IsRunning && this.preparation != null)
                this.FailPreparation("无法核实窗口准备状态。", out _);
            else if (this.operation is { Issued: true } && !this.Unloading && this.IsRunning
                && (now - this.stateEnteredAtUtc).TotalSeconds < SlotVerifyTimeoutSeconds)
                this.revoked ??= "处置回调或读取发生异常，仅核实已发请求。";
            else if (this.IsRunning) this.Interrupt("处置时发生异常。");
        }
        finally
        {
            this.updating = false;
        }
    }

    private bool CheckAbortConditions(DateTime now)
    {
        if (this.Unloading) { this.Interrupt("插件正在卸载。"); return true; }
        var requireBell = this.activeScope == InventoryScope.Retainer;
        if (!AutomationGuards.CheckCommonRuntimeSafety(
                this.clientState, this.playerState, this.condition, this.gameGui,
                this.startContentId, now,
                this.state is ExecState.NavigatingToRetainer or ExecState.ClosingRetainer
                    ? this.navigation.PhaseEnteredAtUtc : this.stateEnteredAtUtc,
                ref this.bellLostSinceUtc,
                requireBell, true,
                this.CurrentStepDescription, out var reason, this.inventory.ActiveRetainerId != 0))
        {
            this.Interrupt(reason);
            return true;
        }

        if (this.Unloading || this.authorization is not { } ticket || !this.SameSession(ticket))
        {
            this.Interrupt("插件正在卸载或角色、登录会话、地图已变化。");
            return true;
        }
        this.CheckProtection();
        if (!this.CanUseSourceUi(this.activeScope)) this.revoked ??= "游戏界面已隐藏或出现其他交互。";
        if (this.isAutoScanRunning()) this.revoked ??= "其他自动任务已启动。";
        if (this.BlockedByWindow(out reason))
        {
            this.Interrupt(reason);
            return true;
        }
        if (this.state is ExecState.NavigatingToRetainer or ExecState.ClosingRetainer)
            this.CheckTalk(this.TalkOwner);
        if (this.Closing && !this.ValidReturn())
        {
            this.Interrupt("雇员返回期间窗口或雇员已变化，请自行核对游戏窗口。");
            return true;
        }
        if (this.boundSource != null && !this.SameSource(out _))
        {
            this.Interrupt("来源窗口或雇员已变化。");
            return true;
        }
        if (this.state == ExecState.NavigatingToRetainer && this.revoked == null) this.ObserveNavigationStock();
        if (this.boundSource != null && this.CurrentSlot != null && now < this.nextSlotReadyAtUtc
            && this.state is ExecState.DirectDiscardSlot or ExecState.RetainerExecuteSlot)
        {
            RetainerAddonHelper.TryReadDisposalStock(this.activeScope, out var observed);
            if (this.ChangedSelection(observed)) this.revoked ??= "冷却期间待处置格位已变化。";
        }
        if (this.revoked != null && this.operation is not { Issued: true })
        {
            this.Interrupt(this.revoked);
            return true;
        }
        return false;
    }

    private void CompleteDirectTask()
    {
        this.inventory.RequestImmediateRefresh();
        this.Finish(BatchDisposalStatus.Completed, $"【{this.ActionDisplayName}】完成。", printChat: true);
    }

    private void CompleteRetainerTask()
    {
        this.inventory.RequestImmediateRefresh();
        this.inventory.FlushSaveNow();
        var gil = this.activeAction == BatchDisposalAction.SellToNpcForGil
            ? $"预计获得 {this.EstimatedGilGained.ToString("N0", CultureInfo.InvariantCulture)} 金币。" : string.Empty;
        this.Finish(BatchDisposalStatus.Completed, $"【{this.ActionDisplayName}】完成。{gil}", printChat: true);
    }

    private void Finish(BatchDisposalStatus status, string summary, bool printChat)
    {
        this.Status = status;
        this.state = ExecState.Idle;
        this.authorization = null;
        this.operation = null;
        this.boundSource = null;
        this.talkWindow = null;
        this.returnWindow = null;
        this.returnOwner = 0;
        this.directSlots = [];
        this.retainerGroups = [];
        this.revoked = null;
        this.inventory.SuspendPassiveRetainerScan = false;
        if (!this.Unloading && status != BatchDisposalStatus.Completed && this.CompletedSlots > 0 && this.OwnsResult)
        {
            this.inventory.RequestImmediateRefresh();
        }
        this.CurrentStepDescription = status switch
        {
            BatchDisposalStatus.Completed => "已完成",
            BatchDisposalStatus.Stopped => "已手动停止",
            BatchDisposalStatus.Aborted => "已中止",
            _ => "空闲",
        };
        summary += $" 已核实 {this.CompletedSlots} 格、{this.CompletedQuantity} 件，跳过 {this.SkippedSlots} 格，未处理或待核对 {this.TotalPlannedSlots - this.ProcessedSlots} 格。";
        this.LastSummaryMessage = summary;
        this.AppendLog(summary);
        this.log.Information($"[StockMate] {summary}");

        if (printChat && !this.Unloading && this.OwnsResult)
        {
            this.chatGui.Print($"[StockMate] {summary}");
        }
    }

    private void EnterState(ExecState nextState, DateTime now)
    {
        this.state = nextState;
        this.stateEnteredAtUtc = now;
    }

    private void RecordSkipped(string label, string reason) => this.taskLog.RecordSkipped($"{label}：{reason}");

    private void AppendLog(string message) => this.taskLog.AppendLog(message);
}
