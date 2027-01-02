using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private StackMergeMove? pendingMove;
    // 初始背包阶段和后续雇员访问阶段共用同一窗口身份。进入下一轮导航时释放。
    private sealed record OpenWarehouse(string Key, ulong RetainerId, uint WindowId);
    private OpenWarehouse? openWarehouse;

    private bool SameWindow(OpenWarehouse warehouse) => warehouse.WindowId != 0
        && this.inventory.ActiveRetainerId == warehouse.RetainerId
        && this.navigation.TryGetWarehouseAddonId(warehouse.RetainerId, out var id) && id == warehouse.WindowId;

    private string WarehouseKey(InventoryScope scope) => scope == InventoryScope.Retainer
        ? this.currentRoundVisits[this.currentVisitIndex].Retainer.RetainerKey : StackMergePlan.Key(scope, null);

    private bool WarehouseReady(string key, OpenWarehouse? observed = null)
    {
        if (key.Length == 0) return true;
        if (OrganizationStorageKeys.IsAnySaddleBagKey(key))
        {
            var premium = OrganizationStorageKeys.IsPremiumSaddleBagKey(key);
            return RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui)
                && RetainerAddonHelper.IsSaddleBagAgentActive()
                && (!premium || this.inventory.GetLiveContext().PremiumSaddleBagAvailable is true)
                && RetainerAddonHelper.TryGetSaddleBagSorterProgress(premium, out var index, out _) && index == -1;
        }
        if ((observed ?? this.openWarehouse) is not { } current || key != current.Key) return false;
        var context = this.inventory.GetLiveContext();
        return this.SameWindow(current) && context.RetainerListComplete
            && InventoryValidityEvaluator.EvaluateAvailability(InventoryScope.Retainer, key, context)
                == InventoryContainerAvailability.Available
            && InventoryKeys.AnonymizeId(current.RetainerId) == key && !RetainerAddonHelper.IsActiveRetainerSorting();
    }

    // 雇员列表的占用数在移动后可能滞后。本轮每次确认移动后改用已核验的真实占用数。
    private readonly Dictionary<string, int> verifiedOccupancy = [];

    private bool CheckOccupancy(string key, OrganizationSlot[] slots, bool acceptingDeposit = false)
    {
        if (key.Length == 0 || OrganizationStorageKeys.IsAnySaddleBagKey(key)) return true;
        var count = slots.Count(s => s.ItemId != 0);
        if (this.verifiedOccupancy.TryGetValue(key, out var previous)) return count == previous;
        if (!this.liveRetainerMap.TryGetValue(key, out var retainer)) return false;
        var expected = retainer.ExpectedItemCount;
        return count == expected || (acceptingDeposit && count > expected);
    }

    // 同一任务可包含其他物品的同品质合并，只按已核验移动改变雇员占用，不改变任何降质授权。
    private void TrackOtherMove(ActiveSlotMove<MergeItemState, MoveEffectKind> move, bool emptied)
    {
        if (this.plan == null || !this.useBellFlow || this.currentVisitIndex >= this.currentRoundVisits.Count) return;
        var target = this.currentRoundVisits[this.currentVisitIndex].Retainer;
        var key = target.RetainerKey;
        var count = this.verifiedOccupancy.GetValueOrDefault(key, target.ExpectedItemCount);
        var freed = emptied && RetainerAddonHelper.TryMapInventoryType(InventoryScope.Retainer, move.SrcPage, out var src)
            && src == move.SrcContainer;
        if (freed) count--;
        if (move.BeforeDstQty == 0 && RetainerAddonHelper.TryMapInventoryType(InventoryScope.Retainer, move.DstPage, out var dst)
            && dst == move.DstContainer) count++;
        this.verifiedOccupancy[key] = count;
        if (freed && this.items.Any(i => i.TargetRetainerFull && i.Guard?.Line.Target == key))
            this.pendingCapacity = (key, move.SrcPage, move.SrcSlot);
    }

    // 单格回执只能证明这笔移动完成。调度下一步前，必须在同一窗口核实原格和整仓占用。
    private (string Key, int Page, int Slot)? pendingCapacity;

    private bool WaitForCapacity(DateTime now, OrganizationSlot[]? slots)
    {
        if (this.pendingCapacity is not { } freed) return false;
        if (slots != null && this.openWarehouse?.Key == freed.Key)
        {
            var stillEmpty = slots.Any(s => s.Position == (freed.Page, freed.Slot) && s.ItemId == 0);
            if (stillEmpty && this.CheckOccupancy(freed.Key, slots))
            {
                this.RecheckCapacity(freed.Key);
                this.pendingCapacity = null;
                return false;
            }
            if (slots.All(s => s.ItemId != 0))
            {
                // 已核对整仓及授权物品。其他待存物品仍可并入已有堆叠。
                this.verifiedOccupancy[freed.Key] = slots.Length;
                this.pendingCapacity = null;
                return false;
            }
        }
        if ((now - this.stateEnteredAtUtc).TotalSeconds >= RetainerRefreshTimeoutSeconds)
            return this.AbortLower("雇员仓库容量未核实，请检查刚腾出的格位。");
        this.CurrentStepDescription = "正在核对雇员仓库的空格和可用容量……";
        return true;
    }

    private void RecheckCapacity(string key, StackMergeGuard? only = null)
    {
        foreach (var item in this.items)
            if (item.TargetRetainerFull && item.Guard?.Line.Target == key && (only == null || item.Guard == only))
                item.TargetRetainerFull = false;
    }

    // 读取整仓后核对该仓内所有已授权物品，其他物品的变化也不能被当前条目遮住。
    private bool MatchesApprovedStock(string key, OrganizationSlot[] slots) =>
        this.items.All(i => i.Guard == null || i.Guard.Matches(key, slots));

    private bool RequiresSaddleWindow => this.useSaddleBagFlow && this.state is
        (ExecState.DirectExecuteMove or ExecState.DirectWaitMoveVerified or ExecState.DirectWaitLowerQuality);

    private string? WindowFailure()
    {
        if (this.RequiresSaddleWindow && !RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
            return "陆行鸟鞍囊已关闭。";
        if (this.openWarehouse is not { } warehouse) return null;
        if (this.inventory.ActiveRetainerId != warehouse.RetainerId || !RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)
            || (this.navigation.TryGetWarehouseAddonId(warehouse.RetainerId, out var id) && id != 0 && id != warehouse.WindowId))
            return "雇员或仓库窗口已变化。";
        var context = this.inventory.GetLiveContext();
        if (!context.RetainerListComplete || InventoryValidityEvaluator.EvaluateAvailability(
                InventoryScope.Retainer, warehouse.Key, context) != InventoryContainerAvailability.Available)
            return "无法核实当前雇员的归属或可用状态。";
        return null;
    }

    // 导航、离仓及复选框回调期间也可能出现可读窗口。只观察清单涉及的仓库，不主动打开。
    private OpenWarehouse? ObserveWarehouse(out bool unknownOwner)
    {
        unknownOwner = false;
        if (this.openWarehouse != null) return this.openWarehouse;
        if (!RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui)) return null;
        var active = this.inventory.ActiveRetainerId;
        if (active == 0)
        {
            unknownOwner = true;
            return null;
        }
        var key = InventoryKeys.AnonymizeId(active);
        if (!this.plan!.Storages.Contains(key)) return null;
        var ready = this.navigation.TryGetWarehouseAddonId(active, out var id) && id != 0;
        var current = new OpenWarehouse(key, active, ready ? id : 0);
        if (ready && this.state is (ExecState.DirectExecuteMove or ExecState.DirectWaitMoveVerified or ExecState.DirectWaitLowerQuality))
            this.openWarehouse = current;
        return current;
    }

    private IEnumerable<string> OpenSources(OpenWarehouse? current)
    {
        yield return "";
        if (current != null && this.plan!.Storages.Contains(current.Key)) yield return current.Key;
        if (RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui))
        {
            if (this.plan!.Storages.Contains(OrganizationStorageKeys.SaddleBagKey)) yield return OrganizationStorageKeys.SaddleBagKey;
            if (this.plan.Storages.Contains(OrganizationStorageKeys.PremiumSaddleBagKey)) yield return OrganizationStorageKeys.PremiumSaddleBagKey;
        }
    }

    private readonly record struct StockObservation(MergeCheck Status, OrganizationSlot[]? Bag,
        OrganizationSlot[]? Retainer, string? WindowError);

    // 在途操作的两端由回执逐格验证，其余容器逐一匹配全清单。缺页不能掩盖其他容器的变化。
    private StockObservation CheckOpenStock(bool beforeLower = false)
    {
        OrganizationSlot[]? bag = null, retainer = null;
        var current = this.ObserveWarehouse(out var unknownOwner);
        var windowError = this.WindowFailure();
        var result = unknownOwner ? MergeCheck.Waiting : MergeCheck.Verified;
        foreach (var key in this.OpenSources(current))
        {
            if (this.pendingMove is { } move && (key == move.From || key == move.To)) continue;
            if (!this.ReadWarehouse(key, out var slots, current))
            {
                if (result != MergeCheck.Invalid) result = MergeCheck.Waiting;
                continue;
            }
            if (key.Length == 0)
            {
                bag = slots;
                if (this.activeLowerQuality != null) continue;
            }
            if (key == current?.Key) retainer = slots;
            if (!this.MatchesApprovedStock(key, slots)) result = MergeCheck.Invalid;
            else if (result == MergeCheck.Verified && (beforeLower || this.activeLowerQuality != null)
                && !this.CheckOccupancy(key, slots)) result = MergeCheck.Waiting;
        }
        return new(windowError == null ? result : MergeCheck.Invalid, bag, retainer, windowError);
    }

    private bool ReadWarehouse(string key, out OrganizationSlot[] slots, OpenWarehouse? observed = null)
    {
        slots = [];
        var scope = key.Length == 0 ? InventoryScope.PlayerBag : OrganizationStorageKeys.ResolveScope(key);
        return this.WarehouseReady(key, observed) && !RetainerAddonHelper.HasPendingInventoryOperations()
            && RetainerAddonHelper.TryReadCompleteScope(scope, out slots) && this.WarehouseReady(key, observed)
            && !RetainerAddonHelper.HasPendingInventoryOperations();
    }

    // 逐端读取；不可读的一端不能掩盖另一端已确认的异常。
    private OrganizationSlot[]? ReadAvailable(string key) => this.ReadWarehouse(key, out var slots) ? slots : null;

    // 返回 true 表示当前帧已处理（含等待和中止），调用方不得继续调度下一条操作。
    private bool GuardedMove(MergeItemState item, InventoryScope fromScope, InventoryScope toScope,
        string fromLabel, string toLabel, MoveEffectKind kind, bool hq, int limit, int reserve,
        DateTime now, bool direct, out bool needSpace)
    {
        needSpace = false;
        var guard = item.Guard!;
        var from = this.WarehouseKey(fromScope);
        var to = this.WarehouseKey(toScope);
        var src = this.ReadAvailable(from);
        var dst = from == to ? src : this.ReadAvailable(to);
        if ((src != null && !this.MatchesApprovedStock(from, src))
            || (from != to && dst != null && !this.MatchesApprovedStock(to, dst)))
            return this.AbortLower($"{fromLabel}或{toLabel}的格位、品质或数量已变化。");
        if (src == null || dst == null) return this.WaitForScope(now, $"{fromLabel}、{toLabel}");
        var receiptOnly = from == guard.Line.Target && !guard.HasHqAt(from);
        if (!this.CheckOccupancy(from, src, receiptOnly) || !this.CheckOccupancy(to, dst, receiptOnly || from != to))
            return this.WaitForScope(now, $"{fromLabel}、{toLabel}");

        var decision = guard.Plan(from, to, hq, src, dst, limit, reserve);
        if (decision.Kind != StackTransferDecisionKind.Move)
        {
            needSpace = decision.Kind == StackTransferDecisionKind.NeedMoreSpace;
            if (!needSpace && kind == MoveEffectKind.DepositFromBag && limit > 0)
                return this.AbortLower($"{item.DisplayLabel} 的待存入数量与背包格位不符。");
            return false;
        }

        var source = decision.Source;
        var destination = decision.Destination;
        if (!this.CanDispatch(item, out var reason)) return this.AbortLower(reason);
        var quantity = Math.Min(source.Quantity, (int)item.Request.StackSize - destination.Quantity);
        var description = $"{item.Request.ItemName} {(hq ? "HQ" : "NQ")} {quantity} 件（{fromLabel}第 {source.Page} 页第 {source.Slot + 1} 格 → {toLabel}第 {destination.Page} 页第 {destination.Slot + 1} 格）";
        this.pendingMove = new(from, to, hq, src, dst, source, destination);
        this.activeMove = new(item, hq, kind, (InventoryType)source.ContainerKey, source.Slot, source.Page,
            (InventoryType)destination.ContainerKey, destination.Slot, destination.Page, source.Quantity, destination.Quantity, description);
        this.CurrentStepDescription = $"正在移动：{description}";
        this.navigation.LastActionAtUtc = now;
        this.EnterState(direct ? ExecState.DirectWaitMoveVerified : ExecState.RetainerWaitMoveVerified, now);
        // 发送前登记在途记录。原生调用重入并请求停止时，仍能核验这一笔移动。
        if (this.HasDialog() || !this.WarehouseReady(from) || !this.WarehouseReady(to) || this.stopping || !this.ValidRuntime()
            || !SlotTransferExecutor.TryLaunchChecked(item.Request.ItemId, hq, source, destination, out _))
        {
            this.pendingMove = null;
            this.activeMove = null;
            return this.AbortLower($"{item.DisplayLabel} 移动前的格位或窗口已变化。");
        }
        return true;
    }

    private bool VerifyGuardedMove(StackMergeGuard guard, out bool emptied, out int actual)
    {
        emptied = false;
        actual = 0;
        var move = this.pendingMove!;
        var src = this.ReadAvailable(move.From);
        var dst = move.From == move.To ? src : this.ReadAvailable(move.To);
        var check = guard.VerifyMove(move, src, dst, out var detail);
        if (check != MergeCheck.Verified || src == null || dst == null)
        {
            if (check == MergeCheck.Invalid) this.AbortLower(detail);
            return false;
        }
        this.verifiedOccupancy[move.From] = src.Count(s => s.ItemId != 0);
        this.verifiedOccupancy[move.To] = dst.Count(s => s.ItemId != 0);
        actual = move.Quantity(guard.Line.Request.StackSize);
        emptied = move.Source.Quantity == actual;
        // 只有核验后的整格释放，或同款 NQ 新增可用余量，才解除该目标的满仓标记。
        if (this.openWarehouse?.Key == move.From && (emptied || !move.Hq))
            this.RecheckCapacity(move.From, emptied ? null : guard);
        this.pendingMove = null;
        return true;
    }

    private bool WaitForScope(DateTime now, string label)
    {
        this.CurrentStepDescription = $"正在等待{label}库存完整加载……";
        if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
            this.AbortLower($"{label}加载超时。");
        return true;
    }

    private bool MoveExpired(DateTime now) => (now - this.stateEnteredAtUtc).TotalSeconds >= MoveVerifyTimeoutSeconds;

    private bool AbortLower(string reason)
    {
        this.Finish(this.stopping ? StackMergeStatus.Stopped : StackMergeStatus.Aborted,
            $"已停止合并：{reason}请刷新库存或重新扫描雇员仓库，核对清单后重新确认。", printChat: true);
        return true;
    }
}
