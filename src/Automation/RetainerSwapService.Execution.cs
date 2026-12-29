using System;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class RetainerSwapService
{
    private void BeginVisit(DateTime now)
    {
        this.pendingAtVisitStart = this.current.PendingSource.Count;
        this.movesAtVisitStart = this.CompletedMoves;
        var target = this.current.Target;
        this.navigation.BeginOpen(target.RetainerId, target.Name, target.SortOrder, target.IsAvailable,
            openWarehouse: true, "正在选择雇员", now);
        this.EnterState(ExecState.NavigatingToRetainer, now, $"正在切换雇员：{target.Name}");
    }

    private void TickNavigatingToRetainer(DateTime now)
    {
        var outcome = this.navigation.TickOpen(now, out var step, out var error);
        this.CurrentStepDescription = step;
        if (outcome == NavOpenOutcome.Ready)
        {
            this.EnterOpenWarehouse(now);
        }
        else if (outcome is NavOpenOutcome.Failed or NavOpenOutcome.Unavailable)
        {
            this.Finish(RetainerSwapStatus.Aborted, error);
        }
    }

    private void EnterOpenWarehouse(DateTime now)
    {
        this.retainerInventoryReadySinceUtc = now;
        this.EnterState(ExecState.RetainerExecuteStep, now, $"正在核对雇员仓库：{this.current.Target.Name}");
    }

    private bool IsCurrentInventoryReady() => this.navigation.IsWarehouseReady(this.current.Target.RetainerId);

    private void TickExecuteStep(DateTime now)
    {
        if (!this.IsCurrentInventoryReady() || (now - this.navigation.LastActionAtUtc).TotalSeconds < MoveCooldownSeconds
            || RetainerAddonHelper.HasPendingInventoryOperations())
        {
            return;
        }

        this.current.KnownEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out var allRetainerPagesLoaded);
        if (!allRetainerPagesLoaded
            && ((now - this.retainerInventoryReadySinceUtc).TotalSeconds < RetainerLoadGraceSeconds
                || RetainerAddonHelper.GetAvailableSlotCount(InventoryScope.Retainer) != RetainerSwapPlanner.RetainerTotalSlots
                || (this.current.InitialItems is null && this.current.Target.ExpectedItemCount > 0
                    && this.current.KnownEmpty == RetainerSwapPlanner.RetainerTotalSlots)))
        {
            return;
        }

        var bagEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out var allBagPagesLoaded);
        if (!allBagPagesLoaded)
        {
            return;
        }

        if (!this.preflightComplete && !this.ScanBeforeMoving(now, bagEmpty))
        {
            return;
        }

        var other = this.Other;
        var decision = RetainerSwapPlanner.DecideNextActionAtRetainer(
            this.current.BagTransit.Keys.ToList(), other.BagTransit.Keys.ToList(), this.current.PendingSource.Keys.ToList(),
            FindFirstEmptySlot(InventoryScope.Retainer), FindFirstEmptySlot(InventoryScope.PlayerBag),
            bagEmpty, other.PendingSource.Count, other.KnownEmpty, otherInitialized: true);
        switch (decision.Kind)
        {
            case SwapStepActionKind.DepositFromBag:
            case SwapStepActionKind.PullToBag:
                this.BeginMove(decision, now);
                break;
            case SwapStepActionKind.Complete:
                this.EndVisit(now, complete: true);
                break;
            case SwapStepActionKind.SwitchToOtherRetainer:
                if (this.CompletedMoves != this.movesAtVisitStart || this.current.PendingSource.Count != this.pendingAtVisitStart)
                {
                    this.noProgressVisits = 0;
                }
                else if (++this.noProgressVisits >= 2)
                {
                    this.Finish(RetainerSwapStatus.Aborted, "两名雇员的仓库都无法继续转存物品，对换已停止。");
                    return;
                }

                this.EndVisit(now, complete: false);
                break;
            case SwapStepActionKind.Stuck:
                this.Finish(RetainerSwapStatus.Aborted, decision.Reason);
                break;
        }
    }

    private bool ScanBeforeMoving(DateTime now, int bagEmpty)
    {
        // 两名雇员的仓库都实时读取完成后才开始搬运，避免旧缓存漏掉两个仓库同时持有的唯一物品。
        this.current.InitialItems = RetainerAddonHelper.ReadAllLiveNonEmptySlots(InventoryScope.Retainer, this.inventory.GetItemMetadata);
        if (this.current.InitialItems.Count + this.current.KnownEmpty != RetainerSwapPlanner.RetainerTotalSlots)
        {
            return false;
        }

        this.current.OtherHeldUniqueIds = RetainerAddonHelper.ReadActiveRetainerExternalUniqueItemIds(this.inventory.GetItemMetadata);

        if (this.Other.InitialItems is null)
        {
            this.EndVisit(now, complete: false);
            return false;
        }

        // 两次扫描之间没有移动，玩家持有快照不包含本次中转物品。
        foreach (var (itemId, location) in RetainerAddonHelper.ReadPlayerHeldUniqueItemLocations(this.inventory.GetItemMetadata))
        {
            this.initialPlayerHeldUniques.TryAdd(itemId, location);
        }

        var a = this.sideA;
        var b = this.sideB;
        var live = RetainerSwapPlanner.BuildPreview(
            a.Target.RetainerKey, a.Target.Name, a.OriginalComment, a.InitialItems!,
            b.Target.RetainerKey, b.Target.Name, b.OriginalComment, b.InitialItems!,
            this.initialPlayerHeldUniques, bagEmpty, this.swapComments,
            a.OtherHeldUniqueIds, b.OtherHeldUniqueIds);
        this.RecordConflicts(live.Conflicts);
        this.TotalPlannedMoves = live.TotalPlannedMoves;

        if (!live.CanExecute)
        {
            this.Finish(RetainerSwapStatus.Aborted, $"核对仓库后无法继续对换。{live.BlockedReason}");
            return false;
        }

        foreach (var side in new[] { a, b })
        {
            foreach (var item in side.InitialItems!)
            {
                if (!live.SkippedUniqueItemIds.Contains(item.ItemId))
                {
                    side.PendingSource.Add(new(item.ContainerKey, item.Page, item.Slot), item);
                }
            }
        }

        this.preflightComplete = true;
        this.pendingAtVisitStart = this.current.PendingSource.Count;
        this.AppendLog($"仓库核对完成，{a.Target.Name} 有 {live.MovableSlotsA} 格物品可移动，{b.Target.Name} 有 {live.MovableSlotsB} 格物品可移动。");
        if (live.IsCommentOnlySwap)
        {
            this.EndVisit(now, complete: true);
            return false;
        }

        var firstSide = RetainerSwapPlanner.ChooseInitialSide(live.MovableSlotsA, live.TotalSlotsA, live.MovableSlotsB, live.TotalSlotsB);
        var first = firstSide == SwapSide.RetainerA ? a : b;
        if (this.current != first)
        {
            this.EndVisit(now, complete: false);
            return false;
        }

        return true;
    }

    private static SwapSlotRef? FindFirstEmptySlot(InventoryScope scope)
    {
        return RetainerAddonHelper.TryFindFirstEmptySlot(scope, out var slot)
            ? new SwapSlotRef((int)slot.InventoryType, slot.Page, slot.Slot)
            : null;
    }

    private void BeginMove(SwapStepDecision decision, DateTime now)
    {
        var pull = decision.Kind == SwapStepActionKind.PullToBag;
        var expected = pull ? this.current.PendingSource[decision.Source] : this.current.BagTransit[decision.Source];
        var srcRead = TryReadSlot(decision.Source, out var src);
        var dstRead = TryReadSlot(decision.Destination, out var dst);
        var srcMatches = srcRead && src.Matches(expected);
        var dstEmpty = dstRead && dst.IsEmpty;
        var inFinalized = !pull && this.current.FinalizedSlots.Contains(decision.Destination);
        if (!srcMatches || !dstEmpty || inFinalized)
        {
            this.log.Debug($"[StockMate] 整仓对换移动前核验失败：pull={pull}，"
                + $"源第 {decision.Source.Page} 页第 {decision.Source.Slot + 1} 格，srcRead={srcRead}，srcMatches={srcMatches}，"
                + $"预期物品={expected.ItemId}×{expected.Quantity}（HQ={expected.IsHq}），实际物品={src.ItemId}×{src.Quantity}（HQ={src.IsHq}）；"
                + $"目标第 {decision.Destination.Page} 页第 {decision.Destination.Slot + 1} 格，dstRead={dstRead}，dstEmpty={dstEmpty}，"
                + $"目标物品={dst.ItemId}×{dst.Quantity}，inFinalized={inFinalized}。");
            this.Finish(RetainerSwapStatus.Aborted, "取出或存入位置的物品已发生变化，仓库对换已停止。");
            return;
        }

        var retainer = this.current.Target.Name;
        var direction = pull ? $"{retainer} → 玩家背包" : $"玩家背包 → {retainer}";
        var description = $"{direction}：{expected.ItemName}×{expected.Quantity}（第 {decision.Source.Page} 页 → 第 {decision.Destination.Page} 页）";
        if (!RetainerAddonHelper.TryMoveLiveSlot(
                (InventoryType)decision.Source.ContainerKey, decision.Source.Slot,
                (InventoryType)decision.Destination.ContainerKey, decision.Destination.Slot, out var returnCode))
        {
            this.Finish(RetainerSwapStatus.Aborted, $"无法移动物品：{description}。");
            return;
        }

        var pendingNow = RetainerAddonHelper.HasPendingInventoryOperations();
        this.log.Debug($"[StockMate] 整仓对换发起移动：{description}，rc={returnCode}，pending={pendingNow}。");
        if (returnCode != 0 && !pendingNow)
        {
            this.log.Debug($"[StockMate] 整仓对换移动返回非零结果码 {returnCode}，暂未检测到待处理操作，将继续核验槽位。");
        }

        this.activeMove = new(decision, expected, description, returnCode) { PendingObserved = pendingNow };
        this.navigation.LastActionAtUtc = now;
        this.EnterState(ExecState.RetainerWaitMoveVerified, now, $"正在确认移动结果：{description}");
    }

    private readonly record struct LiveSlotContents(uint ItemId, bool IsHq, int Quantity)
    {
        public bool IsEmpty => this.ItemId == 0 || this.Quantity == 0;

        public bool Matches(SwapItemSnapshot item)
        {
            return this.ItemId == item.ItemId && this.IsHq == item.IsHq && this.Quantity == item.Quantity;
        }
    }

    private static bool TryReadSlot(SwapSlotRef slot, out LiveSlotContents contents)
    {
        var read = RetainerAddonHelper.TryReadLiveSlot((InventoryType)slot.ContainerKey, slot.Slot,
            out var itemId, out var isHq, out var quantity, out _);
        contents = new(itemId, isHq, quantity);
        return read;
    }

    private void TickVerifyMove(DateTime now)
    {
        var move = this.activeMove!;
        var elapsed = now - this.stateEnteredAtUtc;
        var hasPending = RetainerAddonHelper.HasPendingInventoryOperations();
        if (hasPending)
        {
            move.PendingObserved = true;
            if (elapsed.TotalSeconds < MoveVerifyTimeoutSeconds)
            {
                return;
            }

            this.log.Debug($"[StockMate] 整仓对换核验超时，库存操作仍在等待处理：{move.Description}，rc={move.ReturnCode}。");
        }
        else if (!move.PendingObserved && elapsed.TotalSeconds < NoPendingSettleSeconds)
        {
            return;
        }

        var src = default(LiveSlotContents);
        var dst = default(LiveSlotContents);
        var read = !hasPending && this.IsCurrentInventoryReady() && TryReadSlot(move.Step.Source, out src)
            && TryReadSlot(move.Step.Destination, out dst);
        if (read && src.IsEmpty && dst.Matches(move.Item))
        {
            if (move.IsPull)
            {
                this.current.PendingSource.Remove(move.Step.Source);
                this.Other.BagTransit.Add(move.Step.Destination, move.Item);
            }
            else
            {
                this.current.BagTransit.Remove(move.Step.Source);
                this.current.FinalizedSlots.Add(move.Step.Destination);
            }

            this.CompletedMoves++;
            this.current.EverMutated = true;
            this.current.KnownEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out _);
            this.log.Debug($"[StockMate] 整仓对换核验完成：{move.Description}（{elapsed.TotalMilliseconds:F0}ms，rc={move.ReturnCode}，pendingSeen={move.PendingObserved}）。");
            this.AppendLog($"已移动：{move.Description}");
        }
        else if (elapsed.TotalSeconds < MoveVerifyTimeoutSeconds)
        {
            return;
        }
        else if (move.IsPull && read && src.Matches(move.Item) && dst.IsEmpty)
        {
            this.current.PendingSource.Remove(move.Step.Source);
            this.RecordSkipped($"{move.Description}，取出超时，物品仍在原雇员仓库。");
        }
        else
        {
            var unchanged = read && src.Matches(move.Item) && dst.IsEmpty;
            this.RecordSkipped($"{move.Description}，{(unchanged ? "存入超时，物品仍在玩家背包。" : "请核对背包和仓库中的物品。")}");
            if (unchanged)
            {
                this.activeMove = null;
            }

            this.Finish(this.stopRequested ? RetainerSwapStatus.Stopped : RetainerSwapStatus.Aborted,
                unchanged ? "雇员仓库对换已停止。" : "无法确认移动结果，已停止对换雇员仓库。");
            return;
        }

        this.activeMove = null;
        if (this.stopRequested)
        {
            this.Finish(RetainerSwapStatus.Stopped, "已手动停止对换雇员仓库。");
        }
        else
        {
            this.EnterState(ExecState.RetainerExecuteStep, now, $"正在对换雇员仓库：{this.current.Target.Name}");
        }
    }

    private void EndVisit(DateTime now, bool complete)
    {
        this.completeAfterClose = complete;
        var isFinalVisitForCurrent = this.preflightComplete
            && this.current.PendingSource.Count == 0
            && this.current.BagTransit.Count == 0
            && this.Other.PendingSource.Count == 0;
        if (this.autoSortRetainers && isFinalVisitForCurrent && !this.current.SortedAfterFinalMutation
            && this.current.EverMutated && this.current.KnownEmpty < RetainerSwapPlanner.RetainerTotalSlots)
        {
            this.EnterState(ExecState.RetainerSorting, now, $"正在自动整理雇员仓库：{this.current.Target.Name}");
            return;
        }

        this.EnterRefresh(now);
    }

    private void TickSorting(DateTime now)
    {
        if (!this.IsCurrentInventoryReady())
        {
            return;
        }

        if (!this.sortCommandSent)
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds < RetainerMutationSettleSeconds
                || RetainerAddonHelper.HasPendingInventoryOperations()
                || RetainerAddonHelper.IsActiveRetainerSorting())
            {
                return;
            }

            var sent = RetainerAddonHelper.TryExecuteNativeRetainerSort(this.gameGui, this.dataManager, out this.sortCommandSummary);
            this.current.SortedAfterFinalMutation = true;
            if (!sent)
            {
                var message = $"无法开始自动整理，已跳过 {this.current.Target.Name} 的仓库。";
                this.log.Debug($"[StockMate] {message} {this.sortCommandSummary}");
                this.AppendLog(message);
                this.EnterRefresh(now);
                return;
            }

            this.sortCommandSent = true;
            this.sortSentAtUtc = now;
            this.navigation.LastActionAtUtc = now;
            this.SortedRetainerCount++;
            var started = $"已开始整理雇员 {this.current.Target.Name} 的仓库。";
            RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var startIdx, out var startPct);
            this.log.Debug($"[StockMate] {started} {this.sortCommandSummary}，sortIdx={startIdx}，pct={startPct}。");
            this.AppendLog(started);
            return;
        }

        var busy = RetainerAddonHelper.IsActiveRetainerSorting() || RetainerAddonHelper.HasPendingInventoryOperations();
        this.sortBusyObserved |= busy;
        var elapsed = now - this.sortSentAtUtc;
        if ((!busy && elapsed.TotalSeconds >= RetainerSortSettleSeconds)
            || elapsed.TotalSeconds >= RetainerSortWaitTimeoutSeconds)
        {
            RetainerAddonHelper.TryGetActiveRetainerSorterProgress(out var sortIdx, out var sortPct);
            this.log.Debug($"[StockMate] 对换整理等待结束：{this.current.Target.Name}，{this.sortCommandSummary}，elapsedMs={elapsed.TotalMilliseconds:F0}，busy={busy}，busySeen={this.sortBusyObserved}，sortIdx={sortIdx}，pct={sortPct}。");
            this.EnterRefresh(now);
        }
    }

    private void EnterRefresh(DateTime now)
    {
        this.EnterState(ExecState.RetainerSettleAndRefresh, now, $"正在更新雇员库存：{this.current.Target.Name}");
    }

    private void TickRefresh(DateTime now)
    {
        var ready = this.IsCurrentInventoryReady() && !RetainerAddonHelper.HasPendingInventoryOperations();
        if (!AutomationGuards.CanCloseAfterMutation(
                this.inventory, this.current.Target.RetainerId, this.current.Target.Name,
                now - this.stateEnteredAtUtc, this.taskLog, this.log, ready))
        {
            return;
        }

        if (ready)
        {
            this.current.KnownEmpty = RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out _);
        }

        this.navigation.BeginClose(this.current.Target.Name, now);
        this.EnterState(ExecState.ClosingRetainer, now, $"正在退出雇员仓库：{this.current.Target.Name}");
    }

    private void TickClosing(DateTime now)
    {
        var closed = this.navigation.TickClose(now, out var step);
        this.CurrentStepDescription = step;
        if (!closed)
        {
            return;
        }

        this.CompletedVisits++;
        if (this.completeAfterClose)
        {
            this.Complete();
        }
        else
        {
            this.current = this.Other;
            this.BeginVisit(now);
        }
    }
}
