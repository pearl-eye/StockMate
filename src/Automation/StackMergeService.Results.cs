using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private const string StockChanged = "清单中的来源格位、品质或数量已变化。";
    private string? revokedReason;
    private bool freedSlotInRound;
    private OrganizationSession? resultOwner;
    private bool OwnsResult => this.resultOwner is not { } owner || owner.Matches(new(
        this.inventory.IsCurrentCharacterReady ? this.inventory.ActiveCharacterKey : null, this.inventory.SessionStartedAtUtc));

    private bool GuardUpdate(DateTime now)
    {
        if (this.Unloading) return this.AbortLower("插件正在卸载。");
        if (!this.ValidRuntime())
        {
            if (this.startContentId != this.playerState.ContentId) this.resultOwner = default(OrganizationSession);
            return this.AbortLower("角色、登录状态或场景已变化。");
        }
        this.CheckPendingProtection();
        if ((this.activeLowerQuality != null || this.pendingMove != null) && this.MoveExpired(now))
        {
            var timeout = this.pendingMove == null ? "降质未生效或结果核验超时。" : "移动结果核验超时。";
            return this.AbortLower(this.revokedReason + timeout);
        }
        if (this.stopping && this.activeMove == null && this.activeLowerQuality == null)
        {
            this.Finish(StackMergeStatus.Stopped, "已手动停止合并。", printChat: true);
            return true;
        }
        // 已发降质或背包内移动仍可独立核实；跨仓回执必须保留原窗口身份。
        if (this.activeLowerQuality != null) return false;
        var stock = this.CheckOpenStock();
        if (stock.WindowError != null && this.pendingMove is not { From: "", To: "" })
            return this.AbortLower(stock.WindowError);
        if (stock.Status == MergeCheck.Invalid) this.revokedReason ??= stock.WindowError ?? StockChanged;
        if (this.activeMove != null) return false;
        if (this.revokedReason != null) return this.AbortLower(this.revokedReason);
        if (this.WaitForCapacity(now, stock.Retainer)) return true;
        if (this.state is ExecState.DirectExecuteMove or ExecState.RetainerExecuteMove)
        {
            if (this.HasDialog()) return this.AbortLower("存在其他确认窗口。");
            if ((now - this.stateEnteredAtUtc).TotalSeconds >= StepTimeoutSeconds)
                return this.AbortLower("等待超时：库存未完整加载或上一次操作尚未结束。");
        }
        if (stock.Status == MergeCheck.Waiting || this.openWarehouse is { } open && !this.WarehouseReady(open.Key))
            return this.WaitForScope(now, "背包或清单来源");
        return false;
    }

    private void ReportFullRetainer(MergeItemState item, string name) => this.RecordSkipped(item.DisplayLabel,
        $"雇员“{name}”的仓库已满，剩余 {item.PendingDepositQuantity} 个物品留在背包中");

    private void FinishGuarded(ref StackMergeStatus status, ref string summary)
    {
        var details = new List<string>();
        var kinds = 0;
        var unretrieved = false;
        var needsInspection = this.activeLowerQuality != null || this.pendingMove != null;
        if (this.activeLowerQuality is { } lower)
            details.Add($"降质结果未确认：{lower.Description}。若游戏仍显示弹窗，请取消。");
        if (this.pendingMove != null && this.activeMove is { } move && move.Item.Guard?.RedirectedSource == null)
            details.Add($"移动结果未确认：{move.Description}，请检查来源和背包中转物品。");
        foreach (var item in this.items)
        {
            if (item.Guard is not { } guard) continue;
            if (guard.Lowered == guard.Line.PlannedQuantity) kinds++;
            unretrieved |= guard.HasUnretrievedNq;
            var deposit = this.activeMode == StackMergeMode.FullConsolidate && item.PendingDepositQuantity > 0;
            if (deposit && item.TargetRetainerFull)
            {
                if (this.pendingCapacity?.Key == guard.Line.Target)
                    details.Add($"{item.DisplayLabel}：雇员“{item.Request.Target.DisplayName}”的仓库容量未核实，背包待存 {item.PendingDepositQuantity} 件。");
                else this.ReportFullRetainer(item, item.Request.Target.DisplayName);
            }
            var interrupted = status != StackMergeStatus.Completed || guard.Lowered != guard.Line.PlannedQuantity;
            needsInspection |= deposit || guard.Inspection != null || (interrupted && item.RetrievedQuantity > item.DepositedQuantity);
            details.AddRange(guard.Remaining(deposit || interrupted && item.RetrievedQuantity > 0));
        }
        if (this.stopping) status = StackMergeStatus.Stopped;
        if (status == StackMergeStatus.Completed && (this.ConfirmedHqQuantity != this.LoweredQuantity || needsInspection || unretrieved))
        {
            status = StackMergeStatus.Aborted;
            var reason = this.taskLog.SkippedDetails.LastOrDefault() ?? (this.hitBagSpaceReserve || this.saddleNeedsSpace ? "背包空位不足。" : "部分物品仍需手动存入。");
            summary = $"合并未全部完成：{reason} 请重新核对清单。";
        }
        var remaining = this.ConfirmedHqQuantity - this.LoweredQuantity;
        summary += $" 确认降质 HQ {this.ConfirmedHqQuantity} 件，已核实 {this.LoweredQuantity} 件（完成 {kinds} 种，降质 {this.LoweredStacksCount} 组），剩余未核实 {remaining} 件。";
        if (needsInspection) summary += " 请检查背包中转物品，详见批量任务状态。";
        this.RemainingDetails = details.AsReadOnly();
        foreach (var row in details) this.log.Information($"[StockMate] {row}");
    }

    public void Stop()
    {
        if (!this.IsRunning) return;
        if (this.plan != null)
        {
            this.stopping = true;
            if (this.activeMove != null || this.activeLowerQuality != null)
            {
                this.CurrentStepDescription = "已请求停止，正在核对最后一次操作……";
                return;
            }
        }
        this.Finish(StackMergeStatus.Stopped,
            $"已手动停止合并物品，已移动 {this.CompletedMoves} 次，节省 {this.ActualSlotsSaved} 格。", printChat: true);
    }

    public void Dispose()
    {
        this.disposed = true;
        this.preview?.Cancel();
        this.preview = null;
        this.framework.Update -= this.OnFrameworkUpdate;
        if (this.plan != null) this.AbortLower("插件正在卸载。");
        this.ResetWindowSwitch();
        this.inventory.SuspendPassiveRetainerScan = false;
    }
}
