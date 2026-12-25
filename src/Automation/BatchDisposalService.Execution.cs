using System;
using System.Globalization;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;

namespace StockMate.Automation;

public sealed partial class BatchDisposalService
{
    private void TickDirectDiscardSlot(DateTime now)
    {
        if (this.currentSlotIndex >= this.directSlots.Count)
        {
            this.CompleteDirectTask();
            return;
        }

        if (now < this.nextSlotReadyAtUtc)
        {
            return;
        }

        var slotTask = this.directSlots[this.currentSlotIndex];
        this.CurrentStepDescription =
            $"正在丢弃 ({this.ProcessedSlots + 1}/{this.TotalPlannedSlots})：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]";

        if (this.isItemProtected(slotTask.ItemId))
        {
            this.SkipCurrentDirectSlot("已加入个人永久保护名单，自动跳过");
            return;
        }

        if (!RetainerAddonHelper.TryReadLiveSlot(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var isLoaded)
            || !isLoaded)
        {
            this.SkipCurrentDirectSlot("容器未就绪，已跳过防止误操作");
            return;
        }

        if (liveQty <= 0 || liveItemId != slotTask.ItemId || liveIsHq != slotTask.IsHq)
        {
            this.SkipCurrentDirectSlot("槽位物品已变动或已为空，已跳过防止误操作");
            return;
        }

        this.beforeSlotQuantity = liveQty;
        this.confirmYesSent = false;
        this.activeSlotCleared = false;
        if (!RetainerAddonHelper.TryDiscardLiveSlot(slotTask.InventoryType, slotTask.Slot))
        {
            this.SkipCurrentDirectSlot("调用丢弃接口失败");
            return;
        }

        this.navigation.LastActionAtUtc = now;
        this.EnterState(ExecState.DirectWaitSlotCleared, now);
    }

    private unsafe void TickDirectWaitSlotCleared(DateTime now)
    {
        var slotTask = this.directSlots[this.currentSlotIndex];

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo))
        {
            if (!this.HandleSafeConfirmYesno(yesNo, slotTask, now))
            {
                return;
            }
        }

        if (this.IsLiveSlotConsumed(slotTask))
        {
            this.CompletedSlots++;
            this.AppendLog($"已丢弃：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}（页 {slotTask.Page}）。");
            this.currentSlotIndex++;
            this.nextSlotReadyAtUtc = now.AddSeconds(SlotCooldownSeconds);
            this.EnterState(ExecState.DirectDiscardSlot, now);
            return;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= SlotVerifyTimeoutSeconds)
        {
            this.SkipCurrentDirectSlot("丢弃在限定时间内未生效，已跳过");
        }
    }

    private void BeginGroupNavigation(DateTime now)
    {
        if (this.currentGroupIndex >= this.retainerGroups.Count)
        {
            this.CompleteRetainerTask();
            return;
        }

        var group = this.retainerGroups[this.currentGroupIndex];
        this.navigation.BeginOpen(group.RetainerId, group.Name, group.SortOrder, available: true,
            openWarehouse: true, $"正在切换雇员 ({this.currentGroupIndex + 1}/{this.retainerGroups.Count})", now);
        this.EnterState(ExecState.NavigatingToRetainer, now);
    }

    private void TickNavigatingToRetainer(DateTime now)
    {
        var outcome = this.navigation.TickOpen(now, out var step, out var error);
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
                    "雇员在传唤铃列表中不可用");
            }

            this.currentGroupIndex++;
            this.currentSlotIndex = 0;
            this.BeginGroupNavigation(now);
        }
        else if (outcome == NavOpenOutcome.Failed)
        {
            this.Finish(BatchDisposalStatus.Aborted, error, printChat: true);
        }
        else if (outcome == NavOpenOutcome.Ready)
        {
            this.nextSlotReadyAtUtc = now.AddSeconds(0.25d);
            this.EnterState(ExecState.RetainerExecuteSlot, now);
        }
    }

    private unsafe void TickRetainerExecuteSlot(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        if (this.currentSlotIndex >= group.Slots.Count)
        {
            this.EnterState(ExecState.RetainerSettleAndRefresh, now);
            return;
        }

        if (now < this.nextSlotReadyAtUtc)
        {
            return;
        }

        if (this.inventory.ActiveRetainerId != group.RetainerId)
        {
            this.Finish(BatchDisposalStatus.Aborted, "检测到当前打开的雇员已变更，已自动中止批量操作。", printChat: true);
            return;
        }

        if (!this.navigation.TryGetWarehouseAddonId(group.RetainerId, out var warehouseAddonId))
        {
            this.BeginGroupNavigation(now);
            return;
        }

        var slotTask = group.Slots[this.currentSlotIndex];
        this.CurrentStepDescription =
            $"{group.Name} · {(this.activeAction == BatchDisposalAction.SellToNpcForGil ? "卖店换金币" : "丢弃")} ({this.ProcessedSlots + 1}/{this.TotalPlannedSlots})：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]";

        if (this.isItemProtected(slotTask.ItemId))
        {
            this.SkipCurrentRetainerSlot("已加入个人永久保护名单，自动跳过");
            return;
        }

        // 实时核验目标槽位：只有 ItemId 与 NQ/HQ 完全匹配且非空才允许操作。
        if (!RetainerAddonHelper.TryReadLiveSlot(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var isLoaded)
            || !isLoaded)
        {
            this.SkipCurrentRetainerSlot("雇员仓库页未就绪，已跳过");
            return;
        }

        if (liveQty <= 0 || liveItemId != slotTask.ItemId || liveIsHq != slotTask.IsHq)
        {
            this.SkipCurrentRetainerSlot("槽位物品已变动或已为空，已跳过防止误操作");
            return;
        }

        this.beforeSlotQuantity = liveQty;
        this.confirmYesSent = false;
        this.activeSlotCleared = false;

        if (this.activeAction == BatchDisposalAction.Discard)
        {
            if (!RetainerAddonHelper.TryDiscardLiveSlot(slotTask.InventoryType, slotTask.Slot))
            {
                this.SkipCurrentRetainerSlot("调用丢弃接口失败");
                return;
            }

            this.navigation.LastActionAtUtc = now;
            this.EnterState(ExecState.RetainerWaitSlotCleared, now);
        }
        else
        {
            // 若残留旧右键菜单先关闭，再为当前槽位打开原生右键菜单。
            if (RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.ContextMenuAddon))
            {
                if (this.navigation.CanFireAction(now))
                {
                    RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
                    this.navigation.LastActionAtUtc = now;
                }

                return;
            }

            if (!RetainerAddonHelper.TryOpenItemContextMenu(slotTask.InventoryType, slotTask.Slot, warehouseAddonId))
            {
                this.SkipCurrentRetainerSlot("打开物品右键菜单失败");
                return;
            }

            this.navigation.LastActionAtUtc = now;
            this.EnterState(ExecState.RetainerSelectSellMenu, now);
        }
    }

    private unsafe void TickRetainerSelectSellMenu(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        var slotTask = group.Slots[this.currentSlotIndex];

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= ContextMenuTimeoutSeconds)
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot("等待右键菜单超时，已跳过");
            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon, out var contextMenu))
        {
            return;
        }

        if (!RetainerAddonHelper.TrySelectNpcSellInContextMenu(contextMenu, out var matchedText, out var diagnostic))
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot(diagnostic);
            return;
        }

        this.log.Debug($"[StockMate] 触发雇员卖店菜单项“{matchedText}”：{slotTask.ItemName}");
        this.navigation.LastActionAtUtc = now;
        this.EnterState(ExecState.RetainerWaitSlotCleared, now);
    }

    private unsafe void TickRetainerWaitSlotCleared(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        var slotTask = group.Slots[this.currentSlotIndex];

        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo))
        {
            if (!this.HandleSafeConfirmYesno(yesNo, slotTask, now))
            {
                return;
            }
        }

        if (!this.activeSlotCleared && this.IsLiveSlotConsumed(slotTask))
        {
            this.activeSlotCleared = true;
        }

        if (this.activeSlotCleared && !RetainerAddonHelper.IsShopTransactionPending())
        {
            this.CompletedSlots++;
            if (this.activeAction == BatchDisposalAction.SellToNpcForGil)
            {
                var gained = (long)this.beforeSlotQuantity * slotTask.NpcSellPrice;
                this.EstimatedGilGained += gained;
                this.AppendLog(
                    $"已卖店换金币：{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}（约 {gained.ToString("N0", CultureInfo.InvariantCulture)} Gil）。");
            }
            else
            {
                this.AppendLog(
                    $"已丢弃：{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}。");
            }

            this.currentSlotIndex++;
            this.nextSlotReadyAtUtc = now.AddSeconds(SlotCooldownSeconds);
            this.EnterState(ExecState.RetainerExecuteSlot, now);
            return;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= SlotVerifyTimeoutSeconds)
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot("操作超时未生效（可能受商店/物品限制），已跳过");
        }
    }

    private void TickRetainerSettleAndRefresh(DateTime now)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        this.CurrentStepDescription = $"正在刷新雇员仓库缓存：{group.Name}";

        if (!AutomationGuards.CanCloseAfterMutation(
                this.inventory, group.RetainerId, group.Name,
                now - this.stateEnteredAtUtc, this.taskLog, this.log))
        {
            return;
        }

        this.navigation.BeginClose(group.Name, now);
        this.EnterState(ExecState.ClosingRetainer, now);
    }

    private void TickClosingRetainer(DateTime now)
    {
        var closed = this.navigation.TickClose(now, out var step, this.HandleBuybackPopup);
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

    private unsafe bool HandleBuybackPopup(DateTime now)
    {
        if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesNo))
        {
            var prompt = RetainerAddonHelper.ReadSelectYesnoPrompt(yesNo);
            var isBuybackExitPrompt = !prompt.Contains("市场", StringComparison.Ordinal)
                && (prompt.Contains("回购", StringComparison.Ordinal)
                    || prompt.Contains("买回", StringComparison.Ordinal)
                    || (prompt.Contains("返回", StringComparison.Ordinal)
                        && (prompt.Contains("出售", StringComparison.Ordinal)
                            || prompt.Contains("售卖", StringComparison.Ordinal)
                            || prompt.Contains("雇员", StringComparison.Ordinal))));

            if (!isBuybackExitPrompt)
            {
                this.Finish(
                    BatchDisposalStatus.Aborted,
                    $"安全拦截：退出雇员时出现未预期的确认弹窗（{prompt}），已自动中止。",
                    printChat: true);
                return true;
            }

            if (this.navigation.CanFireAction(now))
            {
                this.log.Debug($"[StockMate] 自动确认雇员返回不可回购提示：{prompt}");
                RetainerAddonHelper.ConfirmSelectYesno(yesNo);
                this.navigation.LastActionAtUtc = now;
            }

            return true;
        }

        return false;
    }

    private unsafe bool HandleSafeConfirmYesno(
        FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase* yesNo,
        PlannedSlot slotTask,
        DateTime now)
    {
        if (this.confirmYesSent && (now - this.navigation.LastActionAtUtc).TotalSeconds < 0.8d)
        {
            return true;
        }

        var prompt = RetainerAddonHelper.ReadSelectYesnoPrompt(yesNo);

        // 绝不确认任何提及“市场”的弹窗。
        if (prompt.Contains("市场", StringComparison.Ordinal))
        {
            this.Finish(
                BatchDisposalStatus.Aborted,
                $"安全拦截：确认弹窗包含“市场”字样（{prompt}），已中止任务。",
                printChat: true);
            return false;
        }

        var matchesIntent = this.activeAction == BatchDisposalAction.SellToNpcForGil
            ? prompt.Contains("出售", StringComparison.Ordinal)
                || prompt.Contains("金币", StringComparison.Ordinal)
                || prompt.Contains("卖", StringComparison.Ordinal)
                || (!string.IsNullOrEmpty(slotTask.ItemName) && prompt.Contains(slotTask.ItemName, StringComparison.Ordinal))
            : prompt.Contains("丢弃", StringComparison.Ordinal)
                || prompt.Contains("扔", StringComparison.Ordinal)
                || (!string.IsNullOrEmpty(slotTask.ItemName) && prompt.Contains(slotTask.ItemName, StringComparison.Ordinal));

        if (!matchesIntent)
        {
            this.Finish(
                BatchDisposalStatus.Aborted,
                $"安全拦截：出现与当前动作不匹配的确认弹窗（{prompt}），已中止任务。",
                printChat: true);
            return false;
        }

        if (RetainerAddonHelper.ConfirmSelectYesno(yesNo))
        {
            this.confirmYesSent = true;
            this.navigation.LastActionAtUtc = now;
        }

        return true;
    }

    private bool IsLiveSlotConsumed(PlannedSlot slotTask)
    {
        if (!RetainerAddonHelper.TryReadLiveSlot(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out _))
        {
            return false;
        }

        return liveQty <= 0
            || liveItemId != slotTask.ItemId
            || liveIsHq != slotTask.IsHq
            || liveQty < this.beforeSlotQuantity;
    }

    private void SkipCurrentDirectSlot(string reason)
    {
        var slotTask = this.directSlots[this.currentSlotIndex];
        this.SkippedSlots++;
        this.RecordSkipped($"{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]", reason);
        this.currentSlotIndex++;
        this.nextSlotReadyAtUtc = DateTime.UtcNow.AddSeconds(0.15d);
        this.EnterState(ExecState.DirectDiscardSlot, DateTime.UtcNow);
    }

    private void SkipCurrentRetainerSlot(string reason)
    {
        var group = this.retainerGroups[this.currentGroupIndex];
        var slotTask = group.Slots[this.currentSlotIndex];
        this.SkippedSlots++;
        this.RecordSkipped($"{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]", reason);
        this.currentSlotIndex++;
        this.nextSlotReadyAtUtc = DateTime.UtcNow.AddSeconds(0.18d);
        this.EnterState(ExecState.RetainerExecuteSlot, DateTime.UtcNow);
    }
}
