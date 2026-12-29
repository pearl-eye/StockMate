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
            this.SkipCurrentDirectSlot("物品已开启永久保护");
            return;
        }

        if (!RetainerAddonHelper.TryReadLiveSlotDetailed(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var liveIsCollectable,
                out var isLoaded)
            || !isLoaded)
        {
            this.SkipCurrentDirectSlot("物品列表尚未加载完成");
            return;
        }

        if (liveQty <= 0
            || liveItemId != slotTask.ItemId
            || liveIsHq != slotTask.IsHq
            || liveQty != slotTask.ExpectedQuantity
            || liveIsCollectable != slotTask.ExpectedIsCollectable)
        {
            this.SkipCurrentDirectSlot("原位置的物品已改变或移走");
            return;
        }

        this.beforeSlotQuantity = liveQty;
        this.confirmYesSent = false;
        this.activeSlotCleared = false;
        if (!RetainerAddonHelper.TryDiscardLiveSlot(slotTask.InventoryType, slotTask.Slot))
        {
            this.SkipCurrentDirectSlot("丢弃物品失败");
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
            this.AppendLog($"已丢弃：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}（第 {slotTask.Page} 页）。");
            this.currentSlotIndex++;
            this.nextSlotReadyAtUtc = now.AddSeconds(SlotCooldownSeconds);
            this.EnterState(ExecState.DirectDiscardSlot, now);
            return;
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= SlotVerifyTimeoutSeconds)
        {
            this.SkipCurrentDirectSlot("等待丢弃结果超时");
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
                    "当前无法选择该雇员");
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
            this.Finish(BatchDisposalStatus.Aborted, "已切换雇员，任务已停止。", printChat: true);
            return;
        }

        if (!this.navigation.TryGetWarehouseAddonId(group.RetainerId, out var warehouseAddonId))
        {
            this.Finish(BatchDisposalStatus.Aborted, "雇员仓库窗口已关闭，批量处理已停止。", printChat: true);
            return;
        }

        var slotTask = group.Slots[this.currentSlotIndex];
        this.CurrentStepDescription =
            $"{group.Name} · {(this.activeAction == BatchDisposalAction.SellToNpcForGil ? "npc商店售卖" : "丢弃")} ({this.ProcessedSlots + 1}/{this.TotalPlannedSlots})：{slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}]";

        if (this.isItemProtected(slotTask.ItemId))
        {
            this.SkipCurrentRetainerSlot("物品已开启永久保护");
            return;
        }

        // 实时核验目标槽位：ItemId、品质、数量及收藏品标志完全匹配且非空才允许操作。
        if (!RetainerAddonHelper.TryReadLiveSlotDetailed(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var liveIsCollectable,
                out var isLoaded)
            || !isLoaded)
        {
            this.SkipCurrentRetainerSlot("雇员仓库尚未加载完成");
            return;
        }

        if (liveQty <= 0
            || liveItemId != slotTask.ItemId
            || liveIsHq != slotTask.IsHq
            || liveQty != slotTask.ExpectedQuantity
            || liveIsCollectable != slotTask.ExpectedIsCollectable)
        {
            this.SkipCurrentRetainerSlot("原位置的物品已改变或移走");
            return;
        }

        this.beforeSlotQuantity = liveQty;
        this.activeWarehouseAddonId = warehouseAddonId;
        this.confirmYesSent = false;
        this.activeSlotCleared = false;

        if (this.activeAction == BatchDisposalAction.Discard)
        {
            if (!RetainerAddonHelper.TryDiscardLiveSlot(slotTask.InventoryType, slotTask.Slot))
            {
                this.SkipCurrentRetainerSlot("丢弃物品失败");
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
            this.SkipCurrentRetainerSlot("等待右键菜单超时");
            return;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon, out var contextMenu))
        {
            return;
        }

        if (!RetainerAddonHelper.TrySelectNpcSellInContextMenu(
                contextMenu,
                slotTask.InventoryType,
                slotTask.Slot,
                this.activeWarehouseAddonId,
                out var matchedText,
                out var diagnostic))
        {
            RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.ContextMenuAddon);
            this.SkipCurrentRetainerSlot(string.IsNullOrEmpty(diagnostic) ? "无法通过右键菜单进行npc商店售卖" : diagnostic);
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
                    $"npc商店售卖成功：{group.Name} · {slotTask.ItemName}[{(slotTask.IsHq ? "HQ" : "NQ")}] ×{this.beforeSlotQuantity}（约 {gained.ToString("N0", CultureInfo.InvariantCulture)} 金币）。");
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
            this.SkipCurrentRetainerSlot("等待操作结果超时，请核对库存");
        }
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
                    $"让雇员返回时出现其他确认窗口（{prompt}），任务已停止。",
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
                $"出现市场交易确认窗口（{prompt}），任务已停止。",
                printChat: true);
            return false;
        }

        var matchesIntent = this.activeAction == BatchDisposalAction.SellToNpcForGil
            ? prompt.Contains("出售", StringComparison.Ordinal)
                || prompt.Contains("金币", StringComparison.Ordinal)
                || prompt.Contains("卖", StringComparison.Ordinal)
            : prompt.Contains("丢弃", StringComparison.Ordinal)
                || prompt.Contains("扔", StringComparison.Ordinal);

        if (!matchesIntent)
        {
            this.Finish(
                BatchDisposalStatus.Aborted,
                $"确认窗口与当前操作不符（{prompt}），任务已停止。",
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
        if (!RetainerAddonHelper.TryReadLiveSlotDetailed(
                slotTask.InventoryType,
                slotTask.Slot,
                out var liveItemId,
                out var liveIsHq,
                out var liveQty,
                out var liveIsCollectable,
                out var isLoaded)
            || !isLoaded)
        {
            return false;
        }

        return liveQty <= 0
            || liveItemId != slotTask.ItemId
            || liveIsHq != slotTask.IsHq
            || liveIsCollectable != slotTask.ExpectedIsCollectable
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
