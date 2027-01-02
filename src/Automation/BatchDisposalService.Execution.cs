using System;
using System.Linq;
using StockMate.Inventory;

namespace StockMate.Automation;

public sealed partial class BatchDisposalService
{
    private void TickDirectDiscardSlot(DateTime now)
    {
        if (this.currentSlotIndex >= this.directSlots.Count) this.CompleteDirectTask();
        else if (now >= this.nextSlotReadyAtUtc) this.BeginSlot(this.directSlots[this.currentSlotIndex], now);
    }

    private void BeginGroupNavigation(DateTime now)
    {
        this.ResetTalk();
        if (this.currentGroupIndex >= this.retainerGroups.Count)
        {
            this.CompleteRetainerTask();
            return;
        }

        var group = this.retainerGroups[this.currentGroupIndex];
        if (this.currentGroupIndex == 0 && this.inventory.ActiveRetainerId == group.RetainerId
            && RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui))
        {
            if (!this.SameSource(out var initial))
            {
                this.Interrupt("无法核实已打开的雇员仓库。");
                return;
            }
            this.boundSource = initial;
        }
        this.navigation.BeginOpen(group.RetainerId, group.Name, group.SortOrder, available: true,
            openWarehouse: true, $"正在切换雇员 ({this.currentGroupIndex + 1}/{this.retainerGroups.Count})", now);
        if (this.navigation.IsClosingUnrelated)
        {
            DisposalWindow? previous = null;
            if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui))
            {
                if (!RetainerAddonHelper.TryGetDisposalWindow(this.gameGui, InventoryScope.Retainer, this.sourceRevision, out var window))
                {
                    this.Interrupt("无法核实当前雇员仓库，请自行返回雇员列表。");
                    return;
                }
                previous = window;
            }
            this.CaptureReturn(this.inventory.ActiveRetainerId, previous);
        }
        this.EnterState(ExecState.NavigatingToRetainer, now);
    }

    private void TickNavigatingToRetainer(DateTime now)
    {
        var returning = this.navigation.IsClosingUnrelated;
        var outcome = this.navigation.TickOpen(now, out var step, out var error);
        if (returning && !this.navigation.IsClosingUnrelated) this.ResetTalk();
        if (!this.IsRunning)
        {
            return; // 弹窗检查已中止任务，保留中止原因。
        }

        this.CurrentStepDescription = step;
        if (outcome == NavOpenOutcome.Unavailable)
        {
            var group = this.retainerGroups[this.currentGroupIndex];
            foreach (var skippedSlot in group.Slots)
            {
                this.SkippedSlots++;
                this.RecordSkipped(
                    $"{group.Name} · {skippedSlot.ItemName}[{(skippedSlot.IsHq ? "HQ" : "NQ")}]",
                    "当前无法选择该雇员");
            }

            this.currentGroupIndex++;
            this.currentSlotIndex = 0;
            this.BeginGroupNavigation(now);
        }
        else if (outcome == NavOpenOutcome.Failed)
        {
            this.Interrupt(error);
        }
        else if (outcome == NavOpenOutcome.Ready)
        {
            if (!this.SameSource(out var window))
            {
                this.Interrupt("无法确认当前雇员及仓库窗口。");
                return;
            }
            this.boundSource = window;
            this.nextSlotReadyAtUtc = now.AddSeconds(AutomationTimings.ActionThrottleSeconds);
            this.EnterState(ExecState.RetainerExecuteSlot, now);
        }
    }

    private void TickRetainerExecuteSlot(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        if (this.currentSlotIndex >= group.Slots.Count)
        {
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
            return;
        }
        if (now >= this.nextSlotReadyAtUtc) this.BeginSlot(group.Slots[this.currentSlotIndex], now);
    }

    private void BeginSlot(PlannedSlot slot, DateTime now)
    {
        this.CurrentStepDescription = $"准备{this.ActionDisplayName} ({this.ProcessedSlots + 1}/{this.TotalPlannedSlots})：{Describe(slot)}";
        if (!this.ReadyToSend(slot, out var source, out var contents, out var money)) return;
        var retainer = slot.Scope == InventoryScope.Retainer ? this.retainerGroups[this.currentGroupIndex].RetainerId : 0;
        var request = new Request(this.taskNumber, ++this.operationNumber, this.authorization!, slot, retainer,
            source, this.promptRevision, contents, money);
        this.operation = request;
        this.navigation.LastActionAtUtc = now;
        if (this.activeAction == BatchDisposalAction.Discard)
        {
            if (!this.RegisterDispatch(request, now)) return;
            if (!RetainerAddonHelper.TryDiscardLiveSlot(Expected(slot), source.Id))
                this.Interrupt("未能发出丢弃请求。");
            return;
        }

        this.EnterState(ExecState.RetainerSelectSellMenu, now);
        this.CurrentStepDescription = $"正在核对npc商店售卖菜单：{Describe(slot)}";
        this.menuOpenCount = 0;
        this.openingMenu = true;
        try
        {
            if (!RetainerAddonHelper.TryOpenItemContextMenu(slot.InventoryType, slot.Slot, source.Id))
            {
                this.Interrupt("无法打开物品右键菜单。");
                return;
            }
        }
        finally
        {
            this.openingMenu = false;
        }
        if (!this.IsRunning) return;
        // 必须在本次调用内取得菜单身份。迟到的同名菜单不能证明是此次打开的菜单。
        if (this.menuOpenCount != 1 || this.revoked != null
            || !RetainerAddonHelper.TryGetDisposalMenu(this.gameGui, this.menuRevision, out var opened))
        {
            this.Interrupt(this.revoked ?? "无法确认本次右键菜单，请自行核对游戏窗口。");
            return;
        }
        this.operation = request with { Menu = opened };
    }

    private bool RegisterDispatch(Request request, DateTime now)
    {
        this.CheckProtection();
        if (!this.IsRunning || this.stopping || this.Unloading || this.revoked != null || request.Issued
            || !ReferenceEquals(request, this.operation) || !this.RequestMatches(request)
            || !this.clientState.IsLoggedIn || !this.playerState.IsLoaded || this.isAutoScanRunning()
            || !this.CanUseSourceUi(this.activeScope) || AutomationGuards.IsZoningOrInCombat(this.condition) || this.BlockedByWindow(out _)
            || RetainerAddonHelper.HasPendingInventoryOperations())
            return this.Interrupt(this.revoked ?? "发送前的窗口、物品或任务状态已变化。");
        var retainer = request.Slot.Scope == InventoryScope.Retainer;
        this.operation = request with { Issued = true };
        this.EnterState(retainer ? ExecState.RetainerWaitSlotCleared : ExecState.DirectWaitSlotCleared, now);
        this.CurrentStepDescription = $"已请求{this.ActionDisplayName}，正在核实游戏结果：{Describe(request.Slot)}";
        this.AppendLog(this.CurrentStepDescription);
        this.navigation.LastActionAtUtc = now;
        return true;
    }

    private bool RequestMatches(Request request) => request.Task == this.taskNumber && request.Sequence == this.operationNumber
        && ReferenceEquals(request.Ticket, this.authorization) && this.SameSession(request.Ticket)
        && request.Ticket.Action == this.activeAction && ReferenceEquals(request.Slot, this.CurrentSlot)
        && (request.Retainer == 0 || request.Retainer == this.inventory.ActiveRetainerId)
        && this.SameSource(out var current) && request.Source == current;

    private void TickRetainerSelectSellMenu(DateTime now)
    {
        var request = this.operation!;
        if ((now - this.stateEnteredAtUtc).TotalSeconds >= ContextMenuTimeoutSeconds)
        {
            this.Interrupt("右键菜单核验超时，请自行核对游戏窗口。");
            return;
        }
        if (request.Menu is not { } menu || !this.RequestMatches(request) || request.PromptRevision != this.promptRevision
            || !RetainerAddonHelper.TryGetDisposalMenu(this.gameGui, this.menuRevision, out var actual) || menu != actual)
        {
            this.Interrupt("售卖菜单或仓库已关闭或被替换，请自行核对游戏窗口。");
            return;
        }
        if (!RetainerAddonHelper.ValidSaleMenu(this.gameGui, menu, Expected(request.Slot), request.Source.Id))
        {
            this.Interrupt("售卖菜单目标或操作已变化，请自行核对游戏窗口。");
            return;
        }
        if (!this.ReadyToSend(request.Slot, out _, out _, out _)) return;
        var selected = RetainerAddonHelper.TrySelectNpcSellInContextMenu(this.gameGui, menu, Expected(request.Slot),
            request.Source.Id, this.menuLabel, () => this.CanSell(request, menu));
        if (!selected && this.IsRunning)
        {
            if (this.operation is { Issued: true }) this.revoked ??= "游戏未明确接受售卖请求。";
            else this.Interrupt(this.revoked ?? "无法核实可用的npc商店售卖菜单项，请自行核对游戏窗口。");
        }
    }

    private bool CanSell(Request request, DisposalWindow menu)
    {
        var now = this.clock.GetUtcNow().UtcDateTime;
        return this.menuRevision == menu.Revision && (now - this.stateEnteredAtUtc).TotalSeconds < ContextMenuTimeoutSeconds
            && this.ReadyToSend(request.Slot, out _, out _, out _)
            && this.menuRevision == menu.Revision && this.RegisterDispatch(request, now);
    }

    private void TickWaitSlotCleared(DateTime now)
    {
        var request = this.operation!;
        if (!request.Issued || !this.RequestMatches(request) || request.Conflict)
        {
            this.Interrupt("来源窗口、物品或移除记录与本次请求不符。");
            return;
        }
        if ((now - this.stateEnteredAtUtc).TotalSeconds >= SlotVerifyTimeoutSeconds)
        {
            this.Interrupt(this.revoked + "等待处置结果超时。");
            return;
        }
        var stockVerified = this.ObserveStock(request);
        if (this.operation is not { Issued: true, Conflict: false } observed) return;
        if (this.activeAction == BatchDisposalAction.SellToNpcForGil && !this.ObservePayment(observed)) return;
        // 历史证据只用于否决回退，成功仍要求当帧完整核实。
        if (!stockVerified || this.operation is not { Removed: true, Conflict: false } final
            || RetainerAddonHelper.HasDisposalPrompt(this.gameGui)) return;
        if (!this.RequestMatches(final) || !ReferenceEquals(this.operation, final) || this.Unloading)
        {
            this.Interrupt("处置结果核验期间任务或来源已变化。");
            return;
        }
        this.RecordSuccess(final, now);
    }

    private bool ObserveStock(Request request)
    {
        DisposalCell[] contents;
        bool loaded;
        try
        {
            loaded = RetainerAddonHelper.TryReadDisposalStock(request.Slot.Scope, out contents);
        }
        catch (Exception ex)
        {
            // 库存读取异常会撤销后续授权，但本次仍需独立检查可读的金币变化。
            this.revoked ??= "库存读取发生异常，仅核实已发请求。";
            this.log.Error(ex, "[StockMate] 核实处置库存失败。");
            return false;
        }
        var result = DisposalReceipt.Compare(request.Before, contents, Expected(request.Slot));
        if (result == DisposalResult.Conflict || request.ObservedEmpty && result == DisposalResult.Waiting)
            return this.Interrupt("原格或其他格位前后变化不一致，无法核实本次处置。");
        if (result != DisposalResult.Removed || this.operation is not { } current) return false;
        if (!current.ObservedEmpty) this.operation = current with { ObservedEmpty = true };
        return loaded;
    }

    private bool ObservePayment(Request request)
    {
        if (!RetainerAddonHelper.TryReadSaleBalance(out var money)) return false;
        if (request.ObservedPayment is { } paid && money != paid)
            return this.Interrupt("已观察到的到账金额或收款方发生变化，请核实金币余额。");
        if (money == request.Money) return false;
        if (!DisposalReceipt.ExactPayment(request.Money, money, request.Slot.ExpectedQuantity, request.Slot.NpcSellPrice))
            return this.Interrupt("金币变化与本次预计回收金额不符。");
        if (this.operation is not { } current) return false;
        if (current.ObservedPayment == null) this.operation = current with { ObservedPayment = money };
        return true;
    }

    private void RecordSuccess(Request request, DateTime now)
    {
        var slot = request.Slot;
        this.operation = null;
        this.CompletedSlots++;
        this.CompletedQuantity += slot.ExpectedQuantity;
        if (this.activeAction == BatchDisposalAction.SellToNpcForGil)
            this.EstimatedGilGained += (long)slot.ExpectedQuantity * slot.NpcSellPrice;
        this.AppendLog($"已核实{this.ActionDisplayName}：{Describe(slot)}。");
        this.currentSlotIndex++;
        if (this.revoked != null)
        {
            this.Interrupt(this.revoked, slot);
            return;
        }
        this.nextSlotReadyAtUtc = now.AddSeconds(SlotCooldownSeconds);
        this.EnterState(slot.Scope == InventoryScope.Retainer ? ExecState.RetainerExecuteSlot : ExecState.DirectDiscardSlot, now);
    }

    private void TickRetainerSettleAndRefresh(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"正在更新雇员库存：{group.Name}";

        if (!AutomationGuards.CanCloseAfterMutation(
                this.inventory, group.RetainerId, group.Name,
                now - this.stateEnteredAtUtc, this.taskLog, this.log))
        {
            return;
        }

        this.CaptureReturn(group.RetainerId, this.boundSource);
        this.navigation.BeginClose(group.Name, now);
        this.EnterState(ExecState.ClosingRetainer, now);
    }

    private void TickClosingRetainer(DateTime now)
    {
        var closed = this.navigation.TickClose(now, out var step);
        if (!this.IsRunning)
        {
            return;
        }

        this.CurrentStepDescription = step;
        if (closed)
        {
            this.currentGroupIndex++;
            this.currentSlotIndex = 0;
            this.BeginGroupNavigation(now);
        }
    }

}
