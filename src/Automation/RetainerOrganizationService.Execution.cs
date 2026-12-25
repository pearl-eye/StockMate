using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class RetainerOrganizationService
{
    private void StartCurrentVisit(DateTime now)
    {
        this.mutatedInCurrentVisit = false;
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.retainerTaskIndex = 0;

        var label = visit.Kind switch
        {
            VisitKind.SourceRetrieve => "取出错位材料",
            VisitKind.SortOnly => "自动整理仓库",
            _ => "归位存入材料",
        };
        var target = visit.Retainer;
        this.navigation.BeginOpen(target.RetainerId, target.Name, target.SortOrder, target.IsAvailable,
            openWarehouse: true, $"正在打开雇员（{label}）", now);
        this.EnterState(ExecState.NavigatingToRetainer, now);
    }

    private void TickNavigatingToRetainer(DateTime now)
    {
        var outcome = this.navigation.TickOpen(now, out var step, out var error);
        this.CurrentStepDescription = step;
        if (outcome == NavOpenOutcome.Ready)
        {
            this.EnterState(ExecState.RetainerExecuteMove, now);
        }
        else if (outcome is NavOpenOutcome.Failed or NavOpenOutcome.Unavailable)
        {
            this.Finish(OrganizationExecStatus.Aborted, error, printChat: true);
        }
    }

    private unsafe void TickRetainerExecuteMove(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        var retainer = visit.Retainer;

        if (!this.navigation.IsWarehouseReady(retainer.RetainerId))
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
            {
                this.Finish(OrganizationExecStatus.Aborted, $"雇员“{retainer.Name}”仓库窗口未就绪，已中止分仓整理。", printChat: true);
            }

            return;
        }

        if (RetainerAddonHelper.HasPendingInventoryOperations())
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
            {
                this.Finish(OrganizationExecStatus.Aborted, "库存操作长时间未完成，已中止分仓整理。", printChat: true);
            }

            return;
        }

        if (now < this.nextMoveReadyAtUtc)
        {
            return;
        }

        if (visit.Kind == VisitKind.SortOnly)
        {
            this.EndRetainerVisit(now, retainer, allowSort: true);
            return;
        }

        while (this.retainerTaskIndex < this.tasks.Count)
        {
            var task = this.tasks[this.retainerTaskIndex];
            if (task.TimedOutInCurrentStep)
            {
                task.TimedOutInCurrentStep = false;
                if (visit.Kind == VisitKind.SourceRetrieve)
                {
                    task.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
                else
                {
                    task.PendingDepositQuantity = 0;
                }

                this.retainerTaskIndex++;
                continue;
            }

            if (task.AllTargetsFull)
            {
                this.retainerTaskIndex++;
                continue;
            }

            if (visit.Kind == VisitKind.SourceRetrieve)
            {
                if (task.RemainingSourceRetainers.Contains(retainer.RetainerKey))
                {
                    var launched = this.TryLaunchTransfer(
                        task,
                        InventoryScope.Retainer,
                        retainer.Name,
                        InventoryScope.PlayerBag,
                        "背包",
                        MoveKind.RetrieveToBag,
                        maxTransferQuantity: int.MaxValue,
                        emptySlotReserve: BagEmptySlotReserve,
                        excludedDstSlots: task.ProtectedPlayerBagSlots,
                        excludedSrcSlots: null,
                        now,
                        out var needSpace);
                    if (launched)
                    {
                        return;
                    }

                    if (needSpace)
                    {
                        this.hitBagSpaceReserve = true;
                        this.AppendLog($"背包空位已达安全余量（保留 {BagEmptySlotReserve} 格），暂缓从“{retainer.Name}”取出，先切去目标雇员存入腾出空间。");
                        this.EndRetainerVisit(now, retainer, allowSort: false);
                        return;
                    }

                    task.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
            }
            else if (visit.Kind == VisitKind.TargetDeposit)
            {
                if (string.Equals(task.ActiveTargetKey, retainer.RetainerKey, StringComparison.Ordinal)
                    && task.PendingDepositQuantity > 0)
                {
                    var launched = this.TryLaunchTransfer(
                        task,
                        InventoryScope.PlayerBag,
                        "背包",
                        InventoryScope.Retainer,
                        retainer.Name,
                        MoveKind.DepositToTarget,
                        maxTransferQuantity: task.PendingDepositQuantity,
                        emptySlotReserve: 0,
                        excludedDstSlots: null,
                        excludedSrcSlots: task.ProtectedPlayerBagSlots,
                        now,
                        out var needSpace);
                    if (launched)
                    {
                        return;
                    }

                    if (needSpace)
                    {
                        // 目标雇员满仓：若同规则下还有下一名可用雇员，自动无缝顺延！
                        if (task.ActiveTargetIndex + 1 < task.CandidateTargetKeys.Count)
                        {
                            task.ActiveTargetIndex++;
                            var nextKey = task.ActiveTargetKey!;
                            var nextName = this.liveRetainerMap.TryGetValue(nextKey, out var nextRet) ? nextRet.Name : nextKey;
                            this.AppendLog($"雇员“{retainer.Name}”已满，规则【{task.MatchedRuleName}】中的 {task.DisplayLabel} 自动顺延至下一名雇员“{nextName}”。");
                        }
                        else
                        {
                            task.AllTargetsFull = true;
                            this.RecordSkipped(
                                task.DisplayLabel,
                                $"规则【{task.MatchedRuleName}】下所有雇员均已满仓，剩余 {task.PendingDepositQuantity} 个已安全保留在背包");
                        }
                    }
                    else
                    {
                        task.PendingDepositQuantity = 0;
                    }
                }
            }

            this.retainerTaskIndex++;
        }

        this.EndRetainerVisit(now, retainer, allowSort: !this.hitBagSpaceReserve && !this.HasFutureWorkForRetainer(retainer.RetainerKey));
    }

    private bool HasFutureWorkForRetainer(string retainerKey)
    {
        return this.tasks.Any(task => !task.AllTargetsFull
            && (task.RemainingSourceRetainers.Contains(retainerKey)
                || ((task.PendingDepositQuantity > 0 || task.RemainingSourceRetainers.Count > 0)
                    && task.CandidateTargetKeys.IndexOf(retainerKey) >= task.ActiveTargetIndex)));
    }

    private void EndRetainerVisit(DateTime now, AutoScanRetainerTarget retainer, bool allowSort)
    {
        var key = retainer.RetainerKey;
        if (this.autoSortRetainers && this.mutatedInCurrentVisit)
        {
            this.retainersAwaitingSort.Add(key);
        }

        if (allowSort && this.retainersAwaitingSort.Remove(key) && !this.sortedRetainerKeys.Contains(key)
            && RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out _) < RetainerSwapPlanner.RetainerTotalSlots)
        {
            this.EnterState(ExecState.RetainerSorting, now);
            return;
        }

        this.EnterState(ExecState.RetainerSettleAndRefresh, now);
    }

    private unsafe void TickRetainerSorting(DateTime now)
    {
        var retainer = this.currentRoundVisits[this.currentVisitIndex].Retainer;
        this.CurrentStepDescription = $"正在自动整理雇员仓库：{retainer.Name}";
        if (this.sortSentAtUtc == default)
        {
            var elapsed = (now - this.stateEnteredAtUtc).TotalSeconds;
            if (elapsed < RetainerMutationSettleSeconds)
            {
                return;
            }

            if (elapsed < RetainerSortWaitTimeoutSeconds
                && this.navigation.IsWarehouseReady(retainer.RetainerId)
                && !RetainerAddonHelper.HasPendingInventoryOperations()
                && !RetainerAddonHelper.IsActiveRetainerSorting())
            {
                if (RetainerAddonHelper.TryExecuteNativeRetainerSort(this.gameGui, this.dataManager, out this.sortCommandSummary))
                {
                    this.sortSentAtUtc = now;
                    this.navigation.LastActionAtUtc = now;
                    this.sortedRetainerKeys.Add(retainer.RetainerKey);
                    var started = $"已触发游戏自带整理：{retainer.Name}。";
                    this.AppendLog(started);
                    RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var startIdx, out var startPct);
                    this.log.Debug($"[StockMate] {started} {this.sortCommandSummary}，sortIdx={startIdx}，pct={startPct}。");
                    return;
                }
            }
            else if (elapsed < RetainerSortWaitTimeoutSeconds)
            {
                return;
            }

            var message = $"未能触发自动整理：{retainer.Name}，已跳过并继续。";
            this.AppendLog(message);
            this.log.Debug($"[StockMate] {message} {this.sortCommandSummary}");
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
            return;
        }

        var sinceSent = (now - this.sortSentAtUtc).TotalSeconds;
        if (sinceSent >= RetainerSortWaitTimeoutSeconds
            || (sinceSent >= RetainerSortSettleSeconds && !RetainerAddonHelper.IsActiveRetainerSorting()
                && !RetainerAddonHelper.HasPendingInventoryOperations()))
        {
            RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var sortIdx, out var sortPct);
            this.log.Debug($"[StockMate] 分仓整理等待结束：{retainer.Name}，{this.sortCommandSummary}，elapsedMs={sinceSent * 1000:F0}，sortIdx={sortIdx}，pct={sortPct}。");
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
        }
    }

    private void TickRetainerWaitMoveVerified(DateTime now)
    {
        if (this.activeMove is null)
        {
            this.EnterState(ExecState.RetainerExecuteMove, now);
            return;
        }

        if (this.TryVerifyActiveMove(now, out var timedOut))
        {
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteMove, now);
            return;
        }

        if (timedOut)
        {
            if (RetainerAddonHelper.HasPendingInventoryOperations())
            {
                this.Finish(OrganizationExecStatus.Aborted, "库存操作超时，移动结果尚未核实，已中止分仓整理。", printChat: true);
                return;
            }

            this.activeMove.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(this.activeMove.Item.DisplayLabel, $"移动超时未生效（{this.activeMove.Description}），已安全跳过");
            this.activeMove = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteMove, now);
        }
    }

    private void TickRetainerSettleAndRefresh(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.CurrentStepDescription = $"正在刷新雇员仓库缓存：{visit.Retainer.Name}";

        if (!AutomationGuards.CanCloseAfterMutation(
                this.inventory, visit.Retainer.RetainerId, visit.Retainer.Name,
                now - this.stateEnteredAtUtc, this.taskLog, this.log, !RetainerAddonHelper.HasPendingInventoryOperations()))
        {
            return;
        }

        this.CompletedVisits++;
        this.navigation.BeginClose(visit.Retainer.Name, now);
        this.EnterState(ExecState.ClosingRetainer, now);
    }

    private void TickClosingRetainer(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        var closed = this.navigation.TickClose(now, out var step);
        this.CurrentStepDescription = step;
        if (!closed)
        {
            return;
        }

        if (visit.Kind != VisitKind.SortOnly && !this.isDepositPhase && this.hitBagSpaceReserve)
        {
            this.BeginNextRound(now);
            return;
        }

        this.currentVisitIndex++;
        if (this.currentVisitIndex < this.currentRoundVisits.Count)
        {
            this.StartCurrentVisit(now);
            return;
        }

        if (visit.Kind != VisitKind.SortOnly && this.isDepositPhase && this.hitBagSpaceReserve && this.HasPendingSourceRetainers() && this.depositedMovesThisRound > 0)
        {
            this.hitBagSpaceReserve = false;
            this.AppendLog($"已完成一批目标归位（{this.depositedMovesThisRound} 次存入），自动继续拉取剩余错位材料……");
        }

        this.BeginNextRound(now);
    }

    private unsafe bool TryLaunchTransfer(
        OrgItemTask task,
        InventoryScope srcScope,
        string srcLabel,
        InventoryScope dstScope,
        string dstLabel,
        MoveKind kind,
        int maxTransferQuantity,
        int emptySlotReserve,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedDstSlots,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSrcSlots,
        DateTime now,
        out bool needMoreSpace)
    {
        if (!SlotTransferExecutor.TryLaunch(
                task, kind, task.ItemId, task.IsHq, task.StackSize, task.DisplayLabel,
                srcScope, srcLabel, dstScope, dstLabel, false, maxTransferQuantity,
                emptySlotReserve, excludedDstSlots, excludedSrcSlots, out var move, out needMoreSpace)
            || move is null)
        {
            return false;
        }

        this.activeMove = move;
        this.CurrentStepDescription = $"正在搬运：{move.Description}";
        this.navigation.LastActionAtUtc = now;
        this.EnterState(ExecState.RetainerWaitMoveVerified, now);
        return true;
    }

    private bool TryVerifyActiveMove(DateTime now, out bool timedOut)
    {
        timedOut = false;
        var move = this.activeMove;
        if (move is null)
        {
            return true;
        }

        if (!SlotTransferExecutor.TryVerifyActiveMove(
                move, move.Item.ItemId, now - this.stateEnteredAtUtc, waitForPending: true,
                out timedOut, out var srcEmptied, out var actualMoved))
        {
            return false;
        }

        this.CompletedMoves++;
        this.mutatedInCurrentVisit = true;
        if (srcEmptied && move.BeforeDstQty > 0)
        {
            this.StackedSaves++;
        }

        if (move.Kind == MoveKind.RetrieveToBag)
        {
            move.Item.PendingDepositQuantity += actualMoved;
        }
        else if (move.Kind == MoveKind.DepositToTarget)
        {
            move.Item.PendingDepositQuantity = Math.Max(0, move.Item.PendingDepositQuantity - actualMoved);
            this.depositedMovesThisRound++;
        }

        this.AppendLog($"已归位：{move.Description}（实移 {actualMoved}）");
        this.activeMove = null;
        return true;
    }
}
