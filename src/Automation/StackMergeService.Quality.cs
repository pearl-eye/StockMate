using System;
using System.Linq;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private long promptRevision;

    internal void OnLowerPromptChanged() => System.Threading.Interlocked.Increment(ref this.promptRevision);

    private sealed record ActiveLowerQualityContext(MergeItemState Item, OrganizationSlot[] Before,
        LiveSlotSpec Slot, uint DialogId, string Description, long PromptRevision = 0, nint PromptAddress = 0,
        bool ConfirmAttempted = false);

    private unsafe bool TryLaunchLowerPlayerBagQuality(MergeItemState item, DateTime now, bool isDirectState)
    {
        if (!this.CanDispatch(item, out var reason)) return this.AbortLower(reason);
        var guard = item.Guard!;
        if (!guard.HasHqAt("")) return false;
        var stock = this.CheckOpenStock(beforeLower: true);
        if (stock.Status == MergeCheck.Invalid) return this.AbortLower(stock.WindowError ?? StockChanged);
        if (stock.Status == MergeCheck.Waiting || stock.Bag is not { } bag) return this.WaitForScope(now, "降质来源");
        var target = guard.Candidates("", true, bag).OrderBy(s => s.Quantity).ThenBy(s => s.Page).ThenBy(s => s.Slot).FirstOrDefault();
        if (target.Quantity == 0) return this.AbortLower(StockChanged);

        if (target.Quantity >= item.Request.StackSize || guard.Lowered + target.Quantity > guard.Line.PlannedQuantity
            || this.activeLowerQuality != null || this.HasDialog() || !this.CanDispatch(item, out reason))
            return this.AbortLower(reason.Length == 0 ? "无法核实整组 HQ 或当前确认窗口。" : reason);

        var desc = $"{item.Request.ItemName} HQ {target.Quantity} 件（背包第 {target.Page} 页第 {target.Slot + 1} 格）";
        this.activeLowerQuality = new(item, bag, target, 0, desc);
        this.EnterState(isDirectState ? ExecState.DirectWaitLowerQuality : ExecState.RetainerWaitLowerQuality, now);
        if (!RetainerAddonHelper.TryLowerPlayerBagItemQuality(this.gameGui, item.Request.ItemId, target, out var dialogId))
            return this.AbortLower($"无法向游戏发送降质指令：{desc}。");

        if (this.activeLowerQuality == null) return true;
        var address = dialogId != 0 && RetainerAddonHelper.TryGetReadyAddon(this.gameGui,
            RetainerAddonHelper.SelectYesnoAddon, out var opened) ? (nint)opened : 0;
        this.activeLowerQuality = this.activeLowerQuality with
        {
            DialogId = dialogId, PromptRevision = this.promptRevision, PromptAddress = address,
        };
        this.navigation.LastActionAtUtc = now;
        this.CurrentStepDescription = $"正在降低品质：{desc}";
        return true;
    }

    private void TickWaitLowerQuality(DateTime now, bool isDirectState)
    {
        var ctx = this.activeLowerQuality!;
        var guard = ctx.Item.Guard!;
        var (stock, bag, _, windowError) = this.CheckOpenStock();
        if (stock == MergeCheck.Invalid) this.revokedReason ??= windowError ?? StockChanged;
        var receipt = bag == null ? MergeCheck.Waiting : guard.VerifyLower(ctx.Before, bag, ctx.Slot);
        if (receipt == MergeCheck.Verified)
        {
            this.RecordLower(ctx, bag!, now, isDirectState);
            return;
        }
        if (receipt == MergeCheck.Invalid)
        {
            this.AbortLower("降质前后的物品或数量不符。");
            return;
        }
        if (this.stopping || ctx.ConfirmAttempted) return;
        if (!this.HasDialog())
        {
            // 已记录的弹窗一旦消失，只等结果；即使同一编号再次出现，也不能替玩家确认。
            if (ctx.DialogId != 0) this.activeLowerQuality = ctx with { DialogId = 0 };
            return;
        }
        if (stock == MergeCheck.Invalid)
        {
            this.AbortLower(this.revokedReason!);
            return;
        }
        if (this.revokedReason != null)
        {
            // 未能读取背包或已有部分增量时，只在原期限内核实本笔结果。
            if (bag != null && ctx.Before.SequenceEqual(bag)) this.AbortLower(this.revokedReason);
            return;
        }
        if (ctx.DialogId != 0 && this.Policy(ctx.Item.Request.ItemId) != guard.Line.Policy)
        {
            this.AbortLower("降质资格或保护条件已变化，请取消游戏内的确认窗口。");
            return;
        }
        // 目标格先清空可能是异步合堆。允许按原时限核实本笔，禁止再确认或继续使用这份授权。
        if (bag != null && !ctx.Before.SequenceEqual(bag)) this.revokedReason ??= StockChanged;
        if (this.revokedReason == null) this.TryConfirmLower(ctx, stock == MergeCheck.Verified && bag != null, now);
    }

    private void RecordLower(ActiveLowerQualityContext ctx, OrganizationSlot[] bag, DateTime now, bool isDirectState)
    {
        this.LoweredStacksCount++;
        this.LoweredQuantity += ctx.Slot.Quantity;
        if (bag.Any(s => s.Position == (ctx.Slot.Page, ctx.Slot.Slot) && s.ItemId == 0))
        {
            this.ActualSlotsSaved++;
            this.freedBagSlotThisPass |= !isDirectState;
        }
        this.AppendLog($"已核实降质：{ctx.Description}");
        this.activeLowerQuality = null;
        if ((ctx.Item.Guard!.Inspection ?? this.revokedReason) is { } reason)
        {
            this.AbortLower(reason);
            return;
        }
        this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
        this.EnterState(isDirectState ? ExecState.DirectExecuteMove : ExecState.RetainerExecuteMove, now);
    }

    private unsafe void TryConfirmLower(ActiveLowerQualityContext ctx, bool stockVerified, DateTime now)
    {
        if (!RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesno)) return;
        if (ctx.DialogId == 0 || ctx.PromptAddress == 0 || (nint)yesno != ctx.PromptAddress
            || ctx.PromptRevision != this.promptRevision
            || !RetainerAddonHelper.IsOwnedLowerQualityPrompt(yesno, ctx.DialogId, ctx.Slot))
        {
            this.AbortLower("无法核实降质弹窗归属，请取消游戏内的确认窗口。");
            return;
        }
        if (!stockVerified || !this.navigation.CanFireAction(now)) return;
        if (!this.CanDispatch(ctx.Item, out var reason))
        {
            this.AbortLower(reason);
            return;
        }
        this.activeLowerQuality = ctx with { ConfirmAttempted = true };
        if (!RetainerAddonHelper.ConfirmSelectYesno(yesno, () => this.CanConfirm(ctx)))
        {
            this.AbortLower(this.revokedReason ?? "降质确认条件已变化或游戏未接受确认。");
            return;
        }
        this.navigation.LastActionAtUtc = now;
    }

    // 游戏复选框可能触发其他回调。发送“确定”前重新取得窗口并复核，禁止沿用旧指针的判断。
    private unsafe bool CanConfirm(ActiveLowerQualityContext ctx)
    {
        if (!this.CanDispatch(ctx.Item, out _) || this.activeLowerQuality is not { ConfirmAttempted: true } pending
            || pending.Item != ctx.Item || pending.Slot != ctx.Slot || this.MoveExpired(DateTime.UtcNow)
            || this.CheckOpenStock() is not { Status: MergeCheck.Verified, Bag: { } bag }
            || !ctx.Before.SequenceEqual(bag)) return false;
        return ctx.PromptRevision == this.promptRevision
            && RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var current)
            && (nint)current == ctx.PromptAddress
            && RetainerAddonHelper.IsOwnedLowerQualityPrompt(current, ctx.DialogId, ctx.Slot)
            && !this.stopping && !this.Unloading;
    }
}
