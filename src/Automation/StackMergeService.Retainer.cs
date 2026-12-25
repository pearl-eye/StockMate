using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private enum RetainerVisitKind
    {
        SourceRetrieve = 1,
        TargetDeposit = 2,
        TargetHandoffOpen = 3,
    }

    private enum MoveEffectKind
    {
        IntraMerge = 0,
        RetrieveToBag = 1,
        DepositFromBag = 2,
    }

    private sealed class MergeItemState
    {
        public required StackMergeItemRequest Request { get; init; }

        public required HashSet<string> RemainingSourceRetainers { get; init; }

        public HashSet<(int ContainerKey, int Slot)> ProtectedPlayerBagSlots { get; } = [];

        public int PendingDepositQuantity { get; set; }
        public bool RetrievedFromSaddleBag { get; set; }

        public int RetrievedQuantity { get; set; }

        public int DepositedQuantity { get; set; }

        public bool TargetIntraMerged { get; set; }

        public bool TargetHqLowered { get; set; }

        public bool TargetRetainerFull { get; set; }

        public bool TimedOutInCurrentStep { get; set; }

        public string DisplayLabel => this.Request.LowerQualityToNq
            ? $"{this.Request.ItemName}[降质→NQ]"
            : $"{this.Request.ItemName}[{(this.Request.IsHq ? "HQ" : "NQ")}]";
    }

    private sealed record RetainerVisit(
        RetainerVisitKind Kind,
        AutoScanRetainerTarget Retainer);

    private List<AutoScanRetainerTarget> OrderTargetsPreferActive(List<AutoScanRetainerTarget> targets)
    {
        var activeId = this.inventory.ActiveRetainerId;
        return targets
            .OrderBy(t => activeId != 0 && t.RetainerId == activeId ? 0 : 1)
            .ThenBy(static t => t.SortOrder)
            .ToList();
    }

    private List<RetainerVisit> BuildSourceRetainerVisits()
    {
        var keys = this.items
            .SelectMany(static i => i.RemainingSourceRetainers)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var targets = new List<AutoScanRetainerTarget>();
        foreach (var key in keys)
        {
            if (this.liveRetainerMap.TryGetValue(key, out var target) && target.IsAvailable)
            {
                targets.Add(target);
            }
        }

        return this.OrderTargetsPreferActive(targets)
            .Select(static t => new RetainerVisit(RetainerVisitKind.SourceRetrieve, t))
            .ToList();
    }

    private List<RetainerVisit> BuildTargetRetainerVisits()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in this.items)
        {
            if (item.Request.Target.Scope != InventoryScope.Retainer
                || string.IsNullOrEmpty(item.Request.Target.RetainerKey))
            {
                continue;
            }

            var needsDeposit = item.PendingDepositQuantity > 0 && !item.TargetRetainerFull;
            var needsIntra = !item.TargetIntraMerged;
            var needsTargetHqLower = item.Request.LowerQualityToNq && !item.TargetHqLowered;
            if (needsDeposit || needsIntra || needsTargetHqLower)
            {
                keys.Add(item.Request.Target.RetainerKey);
            }
        }

        var targets = new List<AutoScanRetainerTarget>();
        foreach (var key in keys)
        {
            if (this.liveRetainerMap.TryGetValue(key, out var target) && target.IsAvailable)
            {
                targets.Add(target);
            }
        }

        return this.OrderTargetsPreferActive(targets)
            .Select(static t => new RetainerVisit(RetainerVisitKind.TargetDeposit, t))
            .ToList();
    }

    private void StartCurrentRetainerVisit(DateTime now)
    {
        var visit = this.currentRoundVisits[this.currentVisitIndex];
        this.retainerItemIndex = 0;
        this.deferredTargetHq.Clear();
        this.retryingTargetHq = false;
        this.freedBagSlotThisPass = false;

        var phaseLabel = visit.Kind switch
        {
            RetainerVisitKind.SourceRetrieve => "取回零散堆叠",
            RetainerVisitKind.TargetHandoffOpen => "打开主存雇员交接",
            _ => "汇入目标雇员",
        };
        var target = visit.Retainer;
        this.navigation.BeginOpen(target.RetainerId, target.Name, target.SortOrder, target.IsAvailable,
            openWarehouse: true, $"正在打开雇员（{phaseLabel}）", now);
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
            this.Finish(StackMergeStatus.Aborted, error, printChat: true);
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
                this.Finish(StackMergeStatus.Aborted, $"雇员“{retainer.Name}”仓库窗口未就绪，已中止合并。", printChat: true);
            }

            return;
        }

        if (now < this.nextMoveReadyAtUtc)
        {
            return;
        }

        // 半自动交接模式：目标雇员仓库已打开，顺便处理其待降质 HQ 与内部碎格后把控制权交还给玩家！
        if (visit.Kind == RetainerVisitKind.TargetHandoffOpen)
        {
            while (this.retainerItemIndex < this.items.Count)
            {
                var item = this.items[this.retainerItemIndex];
                if (item.TimedOutInCurrentStep)
                {
                    item.TimedOutInCurrentStep = false;
                    item.TargetHqLowered = true;
                    item.TargetIntraMerged = true;
                    this.retainerItemIndex++;
                    continue;
                }

                if (item.Request.LowerQualityToNq
                    && this.TryLaunchLowerPlayerBagQuality(item, now, isDirectState: false))
                {
                    return;
                }

                if (item.Request.Target.Scope == InventoryScope.Retainer
                    && string.Equals(item.Request.Target.RetainerKey, retainer.RetainerKey, StringComparison.Ordinal))
                {
                    if (item.Request.LowerQualityToNq && !item.TargetHqLowered)
                    {
                        var pulledHq = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.Retainer,
                            retainer.Name,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: false,
                            out var hqNeedSpace,
                            moveIsHqOverride: true);
                        if (pulledHq)
                        {
                            return;
                        }

                        if (hqNeedSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"背包空位不足（已保留 {BagEmptySlotReserve} 格），未能从“{retainer.Name}”取出待降质 HQ");
                        }

                        item.TargetHqLowered = true;
                    }

                    if (item.Request.LowerQualityToNq
                        && this.TryLaunchIntraScopeMerge(item, InventoryScope.PlayerBag, "背包", item.ProtectedPlayerBagSlots, now, isDirectState: false))
                    {
                        return;
                    }

                    if (!item.TargetIntraMerged)
                    {
                        if (this.TryLaunchIntraScopeMerge(item, InventoryScope.Retainer, retainer.Name, excludedSlots: null, now, isDirectState: false))
                        {
                            return;
                        }

                        item.TargetIntraMerged = true;
                    }
                }

                this.retainerItemIndex++;
            }

            this.inventory.TryRefreshActiveRetainerAfterMutation(retainer.RetainerId);
            this.inventory.RequestImmediateRefresh();
            this.inventory.FlushSaveNow();
            this.CompletedVisits++;

            var pendingBagItems = this.items
                .Where(i => i.Request.Target.Scope == InventoryScope.Retainer
                    && string.Equals(i.Request.Target.RetainerKey, retainer.RetainerKey, StringComparison.Ordinal)
                    && (i.RetrievedQuantity > 0 || i.PendingDepositQuantity > 0))
                .Count();

            var lowerNote = this.LoweredStacksCount > 0 ? $"（已降质 {this.LoweredStacksCount} 组）" : string.Empty;
            var summary = $"半自动取回完成{lowerNote}：已执行 {this.CompletedMoves} 次移动（已省 {this.ActualSlotsSaved} 格），已为你打开主存雇员“{retainer.Name}”的仓库（待核对放入约 {pendingBagItems} 种材料）。";
            this.Finish(StackMergeStatus.Completed, summary, printChat: true);
            return;
        }

        while (this.retainerItemIndex < this.items.Count)
        {
            var item = this.items[this.retainerItemIndex];
            if (this.retryingTargetHq && !this.deferredTargetHq.Contains(item))
            {
                this.retainerItemIndex++;
                continue;
            }

            if (item.TimedOutInCurrentStep)
            {
                item.TimedOutInCurrentStep = false;
                if (visit.Kind == RetainerVisitKind.SourceRetrieve)
                {
                    item.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
                else
                {
                    this.deferredTargetHq.Remove(item);
                    item.TargetHqLowered = true;
                    item.TargetIntraMerged = true;
                }

                this.retainerItemIndex++;
                continue;
            }

            // 若当前条目为降质合并项且背包已有未满 HQ，立刻先在背包完成降质与原地合并（尽早释放背包格位）
            if (item.Request.LowerQualityToNq)
            {
                if (this.TryLaunchLowerPlayerBagQuality(item, now, isDirectState: false))
                {
                    return;
                }

                if (this.TryLaunchIntraScopeMerge(item, InventoryScope.PlayerBag, "背包", item.ProtectedPlayerBagSlots, now, isDirectState: false))
                {
                    return;
                }
            }

            var isThisRetainerTarget = item.Request.Target.Scope == InventoryScope.Retainer
                && string.Equals(item.Request.Target.RetainerKey, retainer.RetainerKey, StringComparison.Ordinal);

            if (visit.Kind == RetainerVisitKind.SourceRetrieve)
            {
                // 若当前源雇员同时是某条目的目标雇员，先顺便把该条目在本雇员内的碎格原地合并
                if (isThisRetainerTarget && !item.TargetIntraMerged)
                {
                    if (this.TryLaunchIntraScopeMerge(item, InventoryScope.Retainer, retainer.Name, excludedSlots: null, now, isDirectState: false))
                    {
                        return;
                    }

                    item.TargetIntraMerged = true;
                }

                if (item.RemainingSourceRetainers.Contains(retainer.RetainerKey))
                {
                    // 降质合并项：先从源雇员取出未满 HQ 到背包（下一帧立刻降为 NQ），再取出未满 NQ
                    if (item.Request.LowerQualityToNq)
                    {
                        var launchedHq = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.Retainer,
                            retainer.Name,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: false,
                            out var hqNeedSpace,
                            moveIsHqOverride: true);
                        if (launchedHq)
                        {
                            return;
                        }

                        if (hqNeedSpace)
                        {
                            this.hitBagSpaceReserve = true;
                            this.AppendLog($"背包空位已达安全余量（保留 {BagEmptySlotReserve} 格），暂缓从“{retainer.Name}”继续取回待降质 HQ，先切去汇入目标雇员释放空位。");
                            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
                            return;
                        }
                    }

                    var launched = this.TryLaunchCrossScopeTransfer(
                        item,
                        InventoryScope.Retainer,
                        retainer.Name,
                        InventoryScope.PlayerBag,
                        "背包",
                        MoveEffectKind.RetrieveToBag,
                        partialSrcOnly: true,
                        maxTransferQuantity: int.MaxValue,
                        emptySlotReserve: BagEmptySlotReserve,
                        excludedDstSlots: item.ProtectedPlayerBagSlots,
                        excludedSrcSlots: null,
                        now,
                        isDirectState: false,
                        out var needSpace);
                    if (launched)
                    {
                        return;
                    }

                    if (needSpace)
                    {
                        this.hitBagSpaceReserve = true;
                        this.AppendLog($"背包空位已达安全余量（保留 {BagEmptySlotReserve} 格），暂缓从“{retainer.Name}”继续取回，先切去汇入目标雇员释放空位。");
                        this.EnterState(ExecState.RetainerSettleAndRefresh, now);
                        return;
                    }

                    item.RemainingSourceRetainers.Remove(retainer.RetainerKey);
                }
            }
            else if (visit.Kind == RetainerVisitKind.TargetDeposit)
            {
                if (isThisRetainerTarget)
                {
                    // 0) 降质合并项：目标雇员自身若持有未满 HQ，先取到背包并降质为 NQ（后续同次访问直接存回 NQ 堆叠！）
                    if (item.Request.LowerQualityToNq && !item.TargetHqLowered)
                    {
                        var pulledTargetHq = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.Retainer,
                            retainer.Name,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: false,
                            out var targetHqNeedSpace,
                            moveIsHqOverride: true);
                        if (pulledTargetHq)
                        {
                            return;
                        }

                        if (targetHqNeedSpace)
                        {
                            // 先继续本项和后续条目的 NQ 存入；同一项存入后也会重新核对 HQ。
                            this.deferredTargetHq.Add(item);
                        }
                        else
                        {
                            item.TargetHqLowered = true;
                        }
                    }

                    // 1) 先把目标雇员自己内部的碎格合并，尽可能腾出空位
                    if (!item.TargetIntraMerged)
                    {
                        if (this.TryLaunchIntraScopeMerge(item, InventoryScope.Retainer, retainer.Name, excludedSlots: null, now, isDirectState: false))
                        {
                            return;
                        }

                        item.TargetIntraMerged = true;
                    }

                    // 2) FullConsolidate 模式下，把背包暂存的对应数量汇入目标雇员
                    if (this.activeMode == StackMergeMode.FullConsolidate
                        && item.PendingDepositQuantity > 0
                        && !item.TargetRetainerFull)
                    {
                        var launched = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.PlayerBag,
                            "背包",
                            InventoryScope.Retainer,
                            retainer.Name,
                            MoveEffectKind.DepositFromBag,
                            partialSrcOnly: false,
                            maxTransferQuantity: item.PendingDepositQuantity,
                            emptySlotReserve: 0,
                            excludedDstSlots: null,
                            excludedSrcSlots: item.ProtectedPlayerBagSlots,
                            now,
                            isDirectState: false,
                            out var needSpace);
                        if (launched)
                        {
                            return;
                        }

                        if (needSpace)
                        {
                            item.TargetRetainerFull = true;
                            this.RecordSkipped(
                                item.DisplayLabel,
                                $"目标雇员“{retainer.Name}”仓库已满，剩余 {item.PendingDepositQuantity} 个已安全保留在玩家背包中");
                        }
                        else
                        {
                            item.PendingDepositQuantity = 0;
                        }
                    }
                }
            }

            if (item.TargetHqLowered)
            {
                this.deferredTargetHq.Remove(item);
            }

            this.retainerItemIndex++;
        }

        if (visit.Kind == RetainerVisitKind.TargetDeposit && this.deferredTargetHq.Count > 0)
        {
            // 每次重试必须有新核验的背包空格释放，并且实时空位仍超过保留量。
            if (this.freedBagSlotThisPass && this.GetLivePlayerBagEmptySlots() > BagEmptySlotReserve)
            {
                this.freedBagSlotThisPass = false;
                this.retryingTargetHq = true;
                this.retainerItemIndex = 0;
                return;
            }

            foreach (var deferred in this.deferredTargetHq)
            {
                deferred.TargetHqLowered = true;
                this.RecordSkipped(deferred.DisplayLabel,
                    $"背包空位不足（已保留 {BagEmptySlotReserve} 格），未能从目标雇员“{retainer.Name}”取出待降质 HQ");
            }

            this.deferredTargetHq.Clear();
        }

        // 本雇员所有操作完成，静置刷新缓存
        this.EnterState(ExecState.RetainerSettleAndRefresh, now);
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
                now - this.stateEnteredAtUtc, this.taskLog, this.log))
        {
            return;
        }

        this.CompletedVisits++;
        this.navigation.BeginClose(visit.Retainer.Name, now);
        this.EnterState(ExecState.ClosingRetainer, now);
    }

    private void TickClosingRetainer(DateTime now)
    {
        var closed = this.navigation.TickClose(now, out var step);
        this.CurrentStepDescription = step;
        if (!closed)
        {
            return;
        }

        // 若本轮在源雇员取回阶段触发了背包空位余量保护，提前结束取回轮次进入目标雇员汇入轮次！
        if (!this.isDepositPhase && this.hitBagSpaceReserve)
        {
            this.BeginNextRetainerRound(now);
            return;
        }

        this.currentVisitIndex++;
        if (this.currentVisitIndex < this.currentRoundVisits.Count)
        {
            this.StartCurrentRetainerVisit(now);
            return;
        }

        // 本轮（源雇员轮或目标雇员轮）全部访问完毕
        if (this.isDepositPhase && this.hitBagSpaceReserve && this.HasPendingSourceRetainers())
        {
            if (this.depositedMovesThisRound > 0)
            {
                // 已成功向目标雇员释放背包空间，自动开启下一批分批中转！
                this.hitBagSpaceReserve = false;
                this.AppendLog($"已完成一批目标汇入（{this.depositedMovesThisRound} 次存入），自动继续取回剩余零散堆叠……");
                this.BeginNextRetainerRound(now);
                return;
            }
        }

        this.BeginNextRetainerRound(now);
    }

    private unsafe bool TryLaunchIntraScopeMerge(
        MergeItemState item,
        InventoryScope scope,
        string scopeLabel,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSlots,
        DateTime now,
        bool isDirectState)
    {
        var effectiveQuality = item.Request.LowerQualityToNq ? false : item.Request.IsHq;
        var liveSlots = RetainerAddonHelper.FindLiveItemSlots(scope, item.Request.ItemId, effectiveQuality)
            .Where(s => excludedSlots is null || !excludedSlots.Contains(((int)s.InventoryType, s.Slot)))
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();

        var step = StackMergePlanner.PlanNextIntraScopeMerge(liveSlots, item.Request.StackSize);
        if (!step.HasValue)
        {
            return false;
        }

        var (src, dst) = step.Value;
        var srcInv = (InventoryType)src.ContainerKey;
        var dstInv = (InventoryType)dst.ContainerKey;
        if (!RetainerAddonHelper.TryMoveLiveSlot(srcInv, src.Slot, dstInv, dst.Slot))
        {
            return false;
        }

        var desc = $"{scopeLabel}内合并 {item.DisplayLabel}（页{src.Page}×{src.Quantity} → 页{dst.Page}×{dst.Quantity}）";
        this.CurrentStepDescription = $"正在{desc}";
        this.activeMove = new ActiveSlotMove<MergeItemState, MoveEffectKind>(
            item,
            effectiveQuality,
            MoveEffectKind.IntraMerge,
            srcInv,
            src.Slot,
            src.Page,
            dstInv,
            dst.Slot,
            dst.Page,
            src.Quantity,
            dst.Quantity,
            desc);
        this.navigation.LastActionAtUtc = now;
        this.EnterState(isDirectState ? ExecState.DirectWaitMoveVerified : ExecState.RetainerWaitMoveVerified, now);
        return true;
    }

    private unsafe bool TryLaunchCrossScopeTransfer(
        MergeItemState item,
        InventoryScope srcScope,
        string srcLabel,
        InventoryScope dstScope,
        string dstLabel,
        MoveEffectKind effectKind,
        bool partialSrcOnly,
        int maxTransferQuantity,
        int emptySlotReserve,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedDstSlots,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSrcSlots,
        DateTime now,
        bool isDirectState,
        out bool needMoreSpace,
        bool? moveIsHqOverride = null)
    {
        var moveIsHq = moveIsHqOverride ?? (!item.Request.LowerQualityToNq && item.Request.IsHq);
        var label = $"{item.Request.ItemName}[{(moveIsHq ? "HQ" : "NQ")}]";
        if (!SlotTransferExecutor.TryLaunch(
                item, effectKind, item.Request.ItemId, moveIsHq, item.Request.StackSize, label,
                srcScope, srcLabel, dstScope, dstLabel, partialSrcOnly, maxTransferQuantity,
                emptySlotReserve, excludedDstSlots, excludedSrcSlots, out var move, out needMoreSpace)
            || move is null)
        {
            return false;
        }

        this.activeMove = move;
        this.CurrentStepDescription = $"正在移动：{move.Description}";
        this.navigation.LastActionAtUtc = now;
        this.EnterState(isDirectState ? ExecState.DirectWaitMoveVerified : ExecState.RetainerWaitMoveVerified, now);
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
                move, move.Item.Request.ItemId, now - this.stateEnteredAtUtc, waitForPending: false,
                out timedOut, out var srcEmptied, out var actualMoved))
        {
            return false;
        }

        this.CompletedMoves++;

        // 数学上精确统计净省格数：每当一个源槽位完全清空并汇入非空目标槽位，总占用格数净减 1。
        if (srcEmptied && move.BeforeDstQty > 0)
        {
            this.ActualSlotsSaved++;
        }

        if (move.Kind == MoveEffectKind.IntraMerge && srcEmptied && move.BeforeDstQty > 0
            && RetainerAddonHelper.TryMapInventoryType(InventoryScope.PlayerBag, move.SrcPage, out var bagPage)
            && move.SrcContainer == bagPage)
        {
            this.freedBagSlotThisPass = true;
        }
        else if (move.Kind == MoveEffectKind.RetrieveToBag)
        {
            move.Item.RetrievedQuantity += actualMoved;
            if (move.Item.Request.Target.Scope == InventoryScope.Retainer)
            {
                move.Item.PendingDepositQuantity += actualMoved;
                move.Item.RetrievedFromSaddleBag |= this.useSaddleBagFlow && actualMoved > 0;
            }

            this.retrievedMovesThisRound++;
        }
        else if (move.Kind == MoveEffectKind.DepositFromBag)
        {
            move.Item.DepositedQuantity += actualMoved;
            move.Item.PendingDepositQuantity = Math.Max(0, move.Item.PendingDepositQuantity - actualMoved);
            this.depositedMovesThisRound++;
            this.freedBagSlotThisPass |= srcEmptied;
        }

        this.AppendLog($"已合并：{move.Description}（实移 {actualMoved}）");
        this.activeMove = null;
        return true;
    }
}
