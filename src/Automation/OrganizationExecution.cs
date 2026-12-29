using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static StockMate.Automation.OrganizationTransfer;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

public enum OrganizationExecStatus { Idle, Running, Completed, Stopped, Aborted }

internal interface IOrganizationRuntime
{
    bool Pending { get; }
    bool Check(out string reason);
    bool Extend(string key, out string reason);
    bool CanWithdrawTo(string target, bool fromSaddle, out string reason);
    bool CanCarryUnique(uint itemId, out string reason);
    bool CanReceiveUnique(string key, uint itemId, out string reason);
    string Name(string key);
    bool Ensure(string key, DateTime now, out string step, out string error);
    bool Restore(DateTime now, out string step, out string error);
    bool Read(string key, out OrganizationSlot[] slots);
    bool Capture(string key);
    bool Move(OrganizationMoveEntry item, LiveSlotSpec source, LiveSlotSpec destination, out int code);
    bool Sort(string key);
    bool SortFinished(string key);
}

/// <summary>由 Framework 推动，每次只发送一条指令。等待期间固定访问目标，核验完成前不切换窗口。</summary>
internal sealed class OrganizationExecution
{
    private enum Operation { Inspect, Direct, Withdraw, Deposit, Sort, Restore }

    private readonly IOrganizationRuntime game;
    private readonly List<OrganizationTransfer> routes;
    private readonly bool autoSort;
    private readonly Dictionary<string, OrganizationSlot[]> known = new(StringComparer.Ordinal);
    private readonly HashSet<string> changed = new(StringComparer.Ordinal);
    private readonly HashSet<string> checkedTransferSources = new(StringComparer.Ordinal);
    private readonly DateTime started;
    private readonly List<string> transitNotes = [];
    private OrganizationTransfer? route;
    private Operation operation;
    private string key = Bag;
    private string lastWindow = Bag;
    private DateTime entered;
    private DateTime sortSent;
    private DateTime nextCheck;
    private OrganizationMove? pending;
    private bool draining;
    private bool stop;
    private OrganizationExecStatus ending;
    private string reason = string.Empty;
    private int sortFailures;

    internal OrganizationExecution(IOrganizationRuntime game, IReadOnlyList<OrganizationMoveEntry> selected,
        bool autoSort, DateTime now, InventoryTransferPlan? transfer = null)
    {
        this.game = game;
        this.autoSort = autoSort;
        this.routes = selected.Select(e => new OrganizationTransfer(e)).ToList();
        this.Total = selected.Sum(e => (long)e.TotalQuantity);
        this.started = now;
        this.TransferPlan = transfer;
    }

    internal InventoryTransferPlan? TransferPlan { get; }
    internal OrganizationExecStatus Status { get; private set; } = OrganizationExecStatus.Running;
    internal string Step { get; private set; } = "正在准备分仓";
    internal AutomationTaskLog Log { get; } = new();
    internal int CompletedMoves { get; private set; }
    internal int StackedSaves { get; private set; }
    internal long Completed { get; private set; }
    internal long Total { get; }
    internal int Skipped { get; private set; }
    internal int Sorted { get; private set; }

    internal IReadOnlyList<string> Remaining { get; private set; } = [];

    internal void Stop() => this.stop = true;

    internal void Tick(DateTime now, CancellationToken shutdownToken)
    {
        if (this.Status != OrganizationExecStatus.Running)
        {
            return;
        }

        // 等待原生界面卸载期间 Framework 仍在更新，不能继续搬运或切换窗口。
        if (shutdownToken.IsCancellationRequested)
        {
            this.Abort("插件卸载，已停止分仓");
            return;
        }

        if (!this.game.Check(out var error))
        {
            this.Abort(error);
            return;
        }

        if (now < this.nextCheck)
        {
            return;
        }

        if (this.pending is { } move)
        {
            this.Verify(move, now);
            return;
        }

        if (this.sortSent != default)
        {
            this.WaitSort(now);
            return;
        }

        if (this.ending == OrganizationExecStatus.Idle)
        {
            if (this.stop)
            {
                this.End(OrganizationExecStatus.Stopped, this.TransferPlan == null ? "已停止整理" : "已停止转存", now);
            }
            else if ((now - this.started).TotalMinutes >= 45)
            {
                this.End(OrganizationExecStatus.Aborted, "整理超时", now);
            }
            else if (this.entered == default)
            {
                this.Schedule(now);
            }
        }

        if ((now - this.entered).TotalSeconds > 45)
        {
            var timeout = $"{this.Step}超时，已停止整理。";
            if (this.operation == Operation.Restore || this.game.Pending)
            {
                this.Abort(timeout);
            }
            else
            {
                this.End(OrganizationExecStatus.Aborted, timeout, now);
            }

            return;
        }

        if (this.game.Pending)
        {
            this.Step = "等待上一项库存操作完成";
            return;
        }

        if (this.operation == Operation.Restore)
        {
            if (this.game.Restore(now, out var restoring, out error))
            {
                this.Finish(this.ending, this.reason);
            }
            else if (error.Length > 0)
            {
                this.Abort($"{this.reason}。{error}");
            }
            else
            {
                this.Step = restoring;
            }

            return;
        }

        if (!this.game.Ensure(this.key, now, out var step, out error))
        {
            if (error.Length != 0)
            {
                this.Abort(error);
            }
            else
            {
                this.Step = step;
            }

            return;
        }

        this.lastWindow = this.key;
        if (this.operation is Operation.Withdraw or Operation.Deposit or Operation.Direct)
        {
            this.Transfer(this.route!, now);
            return;
        }

        this.Step = $"等待{this.game.Name(this.key)}库存加载";
        if (!this.game.Read(this.key, out var live))
        {
            this.nextCheck = now.AddMilliseconds(100);
            return;
        }

        if (this.operation == Operation.Inspect && !this.CheckTransferTarget(this.key, live, now))
        {
            return;
        }

        this.known[this.key] = live;
        if (this.operation == Operation.Sort)
        {
            this.StartSort(now);
        }
        else
        {
            if (!this.game.Capture(this.key))
            {
                this.End(OrganizationExecStatus.Aborted, "目标库存未能完整读取", now);
                return;
            }

            this.entered = default;
        }
    }

    private bool SameWindow(string target) => this.lastWindow == target
        || (IsAnySaddleBagKey(this.lastWindow) && IsAnySaddleBagKey(target));

    private void Schedule(DateTime now)
    {
        var active = this.routes.Where(r => !r.Done).ToList();
        if (active.Count > 0)
        {
            // 等待前一轮释放预演所需的格子，连同在途物品存入后再开始下一轮。
            var order = active.Min(r => r.Item.ExecutionOrder);
            active.RemoveAll(r => r.Item.ExecutionOrder != order);
        }

        var deposits = active.Where(r => r.Transit.Count != 0).OrderByDescending(r => this.SameWindow(r.Target)).ToList();
        if (deposits.Count == 0)
        {
            this.draining = false;
        }

        // 先用玩家已勾选的物品释放空格，再检查跨仓目的地。一次尽量把同一窗口的物品取完。
        var direct = active.Where(r => !r.ViaBag && r.Remaining.Count != 0)
            .OrderByDescending(r => r.Source == Bag).ThenByDescending(r => this.SameWindow(r.Target)).FirstOrDefault();
        var inspect = active.Where(r => r.ViaBag && r.Remaining.Count != 0 && !this.known.ContainsKey(r.Target))
            .OrderByDescending(r => this.SameWindow(r.Target)).FirstOrDefault();
        var source = active.Where(r => r.ViaBag && r.Remaining.Count != 0)
            .OrderByDescending(r => this.SameWindow(r.Source)).FirstOrDefault();

        this.entered = now;
        if (deposits.Count > 0 && (this.draining || source == null || !this.SameWindow(source.Source)
            || this.SameWindow(deposits[0].Target)
            || (source.Item.IsUnique && deposits.Any(d => d.Item.ItemId == source.Item.ItemId))))
        {
            this.draining = true;
            this.Visit(deposits[0], Operation.Deposit, deposits[0].Target);
        }
        else if (direct != null)
        {
            this.Visit(direct, Operation.Direct, direct.Target);
        }
        else if (inspect != null)
        {
            this.Visit(inspect, Operation.Inspect, inspect.Target);
        }
        else if (source != null)
        {
            this.Visit(source, Operation.Withdraw, source.Source);
        }
        else if (this.autoSort && this.changed.Count != 0)
        {
            this.Visit(null, Operation.Sort, this.changed.OrderByDescending(this.SameWindow).First());
        }
        else if (this.TransferPlan != null && this.Completed != this.Total)
        {
            this.End(OrganizationExecStatus.Aborted, this.Completed == 0 ? "转存失败" : "部分物品未转存", now);
        }
        else
        {
            this.End(OrganizationExecStatus.Completed, this.TransferPlan == null ? "整理完成" : "转存完成", now);
        }
    }

    private void Visit(OrganizationTransfer? route, Operation operation, string key)
    {
        this.route = route;
        this.operation = operation;
        this.key = key;
    }

    // 快捷转存只允许一个已确认的目标。首次打开比对预览，后续比对上次已核验的移动结果。
    private bool CheckTransferTarget(string target, OrganizationSlot[] slots, DateTime now)
    {
        if (this.TransferPlan is not { } plan || (plan.Target.StorageKey == target
            && (this.known.TryGetValue(target, out var last) ? last.SequenceEqual(slots) : plan.MatchesLiveTarget(slots))))
        {
            return true;
        }

        this.game.Capture(target);
        this.End(OrganizationExecStatus.Aborted, "目标库存已变化，请重新预览", now);
        return false;
    }

    private void Transfer(OrganizationTransfer task, DateTime now)
    {
        var withdraw = this.operation == Operation.Withdraw;
        var deposit = this.operation == Operation.Deposit;
        var from = deposit ? Bag : task.Source;
        var to = withdraw ? Bag : task.Target;

        if (!this.game.Read(from, out var src) || !this.game.Read(to, out var dst))
        {
            this.Step = "等待来源与目标库存加载";
            this.nextCheck = now.AddMilliseconds(100);
            return;
        }

        this.entered = default;
        if (!withdraw && !this.CheckTransferTarget(to, dst, now))
        {
            return;
        }

        if (from != Bag)
        {
            this.known[from] = src;
        }

        if (to != Bag)
        {
            this.known[to] = dst;
        }
        // 首次打开每个转存来源时，核对该仓库内所有将执行的格子。其他勾选行已变化时也不发出首条移动。
        if (!deposit && this.TransferPlan != null && this.checkedTransferSources.Add(from)
            && this.routes.Any(r => r.Source == from && !r.MatchesSlots(src, false)))
        {
            this.game.Capture(from);
            this.End(OrganizationExecStatus.Aborted, $"{task.Item.SourceName}的物品已变化，请重新预览", now);
            return;
        }

        if (!task.MatchesSlots(src, deposit) || (withdraw && !task.MatchesSlots(dst, true)))
        {
            this.game.Capture(from);
            this.game.Capture(to);
            this.End(OrganizationExecStatus.Aborted, $"{task.Label} 的位置或数量已变化，请重新核对", now);
            return;
        }

        if (withdraw && !this.game.CanWithdrawTo(task.Target, IsAnySaddleBagKey(from), out var reason))
        {
            this.Abort(reason);
            return;
        }

        if (withdraw && task.Item.IsUnique && !this.game.CanCarryUnique(task.Item.ItemId, out var conflict))
        {
            if (this.routes.Any(r => r.Item.ItemId == task.Item.ItemId && r.Transit.Count != 0))
            {
                this.draining = true;
            }
            else
            {
                this.Skip(task, now, $"{conflict}，无法经背包中转，请检查背包和装备后重试");
            }

            return;
        }

        if (task.Item.IsUnique && (withdraw ? this.known[task.Target] : dst).Any(s => s.ItemId == task.Item.ItemId))
        {
            this.Fallback(task, OrganizationBlockers.Unique, now);
            return;
        }

        if (task.Item.IsUnique && !this.game.CanReceiveUnique(task.Target, task.Item.ItemId, out var equipment))
        {
            this.Fallback(task, equipment, now);
            return;
        }

        var decision = task.Plan(src, dst, withdraw, deposit, this.routes);
        if (decision.Kind != StackTransferDecisionKind.Move)
        {
            if (!withdraw)
            {
                this.Fallback(task, OrganizationBlockers.Full, now);
            }
            else if (this.routes.Any(r => r.Transit.Count != 0))
            {
                this.draining = true;
            }
            else
            {
                this.Skip(task, now, $"背包中转空间不足，请至少留出 {BagReserve + 1} 格空位");
            }

            return;
        }

        if (!deposit && !task.HasRoom(this.known[task.Target], this.routes, decision.Source.Quantity, out var issue))
        {
            if (withdraw && this.routes.Any(r => r.Transit.Count != 0))
            {
                this.draining = true;
            }
            else
            {
                this.Fallback(task, issue, now);
            }

            return;
        }

        if (!this.game.Move(task.Item, decision.Source, decision.Destination, out var code))
        {
            this.End(OrganizationExecStatus.Aborted, $"{task.Label} 无法安全移动，请重新检查库存", now);
            return;
        }

        this.pending = new(task, from, to, decision.Source, decision.Destination, now, code, src, dst);
        this.Step = $"{(withdraw ? "取出" : "存入")}{task.Label} ×{this.pending.Quantity} → {this.game.Name(to)}";
        this.nextCheck = now.AddMilliseconds(300);
    }

    private void Verify(OrganizationMove move, DateTime now)
    {
        if (!this.game.Pending && this.game.Read(move.From, out var src) && this.game.Read(move.To, out var dst))
        {
            if (move.Verified(src, dst))
            {
                this.pending = null;
                move.Commit();
                if (!move.Withdraw)
                {
                    this.Completed += move.Quantity;
                    this.CompletedMoves++;
                    if (move.Destination.Quantity > 0 && move.Quantity == move.Source.Quantity)
                    {
                        this.StackedSaves++;
                    }
                }

                this.Record(move.From, src);
                this.Record(move.To, dst);
                this.Log.AppendLog(this.Step);
                if (!(this.game.Capture(move.From) & this.game.Capture(move.To)))
                {
                    this.End(OrganizationExecStatus.Aborted, "搬运后库存未完整更新，请重新扫描", now);
                }

                return;
            }

            if (move.TryIdentifyMerge(src, dst, out var prior))
            {
                this.pending = null;
                this.transitNotes.Add($"{move.Route.Label} ×{move.Quantity}（背包第 {prior.Page} 页第 {prior.Slot + 1} 格，原有 {prior.Quantity} 件）");
                this.game.Capture(move.From);
                this.game.Capture(Bag);
                this.End(OrganizationExecStatus.Aborted, "中转物品已叠入背包原有物品，已停止整理", now);
                return;
            }

            if ((now - move.SentAt).TotalSeconds >= 4 && move.BeforeSource.SequenceEqual(src)
                && move.BeforeDestination.SequenceEqual(dst))
            {
                this.pending = null;
                // 两端均未改变且游戏已处理完指令时，鞍囊之间允许在同一窗口内改用背包中转。
                if (!this.stop && IsAnySaddleBagKey(move.From) && IsAnySaddleBagKey(move.To))
                {
                    move.Route.UseSaddleTransit = true;
                    move.Route.Blockers.Add(this.game.Name(move.To), "游戏未接受鞍囊之间的直接搬运");
                    this.Log.AppendLog($"{move.Route.Label} 未能直接移入鞍囊，改用背包中转");
                    return;
                }

                this.Skip(move.Route, now, "游戏未接受此次移动，请核对库存后重试");
                return;
            }
        }

        if ((now - move.SentAt).TotalSeconds >= 4)
        {
            this.Abort($"{move.Route.Label} 的搬运结果无法确认，请核对库存。");
        }

        this.nextCheck = now.AddMilliseconds(100);
    }

    private void Record(string key, OrganizationSlot[] slots)
    {
        if (key != Bag)
        {
            this.known[key] = slots;
            this.changed.Add(key);
        }
    }

    private void Fallback(OrganizationTransfer task, string reason, DateTime now)
    {
        task.Blockers.Add(this.game.Name(task.Target), reason);
        while (task.AdvanceTarget())
        {
            if (!this.game.Extend(task.Target, out var unavailable))
            {
                task.Blockers.Add(this.game.Name(task.Target), unavailable);
                continue;
            }

            this.Log.AppendLog($"{task.Label} 顺延到{this.game.Name(task.Target)}");
            return;
        }

        this.Skip(task, now);
    }

    private void Skip(OrganizationTransfer task, DateTime now, string? reason = null)
    {
        // 候选仓库耗尽时原因已全部记录。中转受阻或游戏拒绝移动时，还需补上当前目标。
        if (reason != null)
        {
            task.Blockers.Add(this.game.Name(task.Target), reason);
        }

        var details = task.Blockers.ToString();
        this.Skipped++;
        this.Log.RecordSkipped($"{task.Label}（{task.Item.SourceName}）{details}");
        task.Skipped = true;
        if (task.Transit.Count > 0)
        {
            this.End(OrganizationExecStatus.Aborted, details, now);
        }
    }

    private void StartSort(DateTime now)
    {
        this.changed.Remove(this.key);
        this.Step = $"正在排序{this.game.Name(this.key)}";
        if (this.game.Sort(this.key))
        {
            this.sortSent = now;
            this.nextCheck = now.AddMilliseconds(800);
        }
        else
        {
            this.SortFailed();
        }
    }

    private void WaitSort(DateTime now)
    {
        if (!this.game.Pending && this.game.SortFinished(this.key) && this.game.Capture(this.key))
        {
            this.Sorted++;
            this.Log.AppendLog($"{this.game.Name(this.key)}已排序");
            this.sortSent = this.entered = default;
        }
        else if ((now - this.sortSent).TotalSeconds >= 4.5)
        {
            this.SortFailed();
        }
        else
        {
            this.nextCheck = now.AddMilliseconds(100);
        }
    }

    private void SortFailed()
    {
        if (!this.game.Pending)
        {
            this.game.Capture(this.key);
        }

        this.sortFailures++;
        this.Log.AppendLog($"{this.game.Name(this.key)}排序未完成");
        this.sortSent = this.entered = default;
    }

    private void End(OrganizationExecStatus status, string reason, DateTime now)
    {
        this.ending = status;
        this.reason = reason;
        this.entered = now;
        this.operation = Operation.Restore;
    }

    internal void Abort(string reason)
    {
        if (this.pending is { } move && (move.Withdraw || move.Deposit))
        {
            var bag = move.Withdraw ? move.Destination : move.Source;
            if (move.Deposit)
            {
                move.Route.Transit.Remove((bag.Page, bag.Slot));
            }

            this.transitNotes.Add($"{move.Route.Label} ×{move.Quantity} 的移动待确认，请检查背包第 {bag.Page} 页第 {bag.Slot + 1} 格（移动前 {bag.Quantity} 件）");
        }

        this.Finish(OrganizationExecStatus.Aborted, reason);
    }

    private void Finish(OrganizationExecStatus status, string reason)
    {
        this.Status = status;
        this.Step = $"{reason.TrimEnd('。')}，已存入 {this.Completed} 件，跳过 {this.Skipped} 项。";
        // 安全检查中断时保留当前物品的顺延记录。已完成或已跳过的条目不再计入。
        if (status == OrganizationExecStatus.Aborted && this.route is { Skipped: false, HasBlockers: true } task
            && (!task.Done || this.pending != null))
        {
            this.Step += $"{task.Label} 转存至【{this.game.Name(task.Target)}】时中断。此前{task.Blockers}。";
        }

        if (this.pending is { Withdraw: false, Deposit: false } move)
        {
            this.Step += $"{move.Route.Label} ×{move.Quantity} 的搬运结果待确认，请核对"
                + $"{this.game.Name(move.From)}第 {move.Source.Page} 页第 {move.Source.Slot + 1} 格"
                + $"和{this.game.Name(move.To)}第 {move.Destination.Page} 页第 {move.Destination.Slot + 1} 格。";
        }

        if (this.sortFailures > 0)
        {
            this.Step += $"有 {this.sortFailures} 个仓库未确认排序。";
        }

        this.Remaining = this.routes.SelectMany(r => r.Transit.Select(t =>
            $"{r.Label} ×{t.Value}（背包第 {t.Key.Page} 页第 {t.Key.Slot + 1} 格）")).Concat(this.transitNotes).ToArray();
        this.Log.AppendLog(this.Step);
        foreach (var detail in this.Remaining)
        {
            this.Log.AppendLog(detail);
        }

        this.known.Clear();
        this.pending = null;
    }
}
