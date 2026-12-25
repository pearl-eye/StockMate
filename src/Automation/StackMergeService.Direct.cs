using System;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private sealed class ActiveLowerQualityContext
    {
        public required MergeItemState Item { get; init; }

        public required InventoryType BagContainer { get; init; }

        public required int BagSlot { get; init; }

        public required int BagPage { get; init; }

        public required int BeforeQuantity { get; init; }

        public required int BeforeTotalBagNqQuantity { get; init; }

        public required string Description { get; init; }

        public bool YesnoConfirmed { get; set; }
    }

    private void TickDirectExecuteMove(DateTime now)
    {
        if (now < this.nextMoveReadyAtUtc)
        {
            return;
        }

        while (this.directItemIndex < this.items.Count)
        {
            var item = this.items[this.directItemIndex];
            if (item.TimedOutInCurrentStep)
            {
                item.TimedOutInCurrentStep = false;
                this.directItemIndex++;
                continue;
            }

            // 0) 若允许降质合并，先把背包中未满的 HQ 槽位原地降质为 NQ（绝不触碰满组 HQ）
            if (item.Request.LowerQualityToNq
                && this.TryLaunchLowerPlayerBagQuality(item, now, isDirectState: true))
            {
                return;
            }

            // 1) 始终优先原地整理玩家背包中未受保护的同物品碎格
            if (this.TryLaunchIntraScopeMerge(item, InventoryScope.PlayerBag, "背包", item.ProtectedPlayerBagSlots, now, isDirectState: true))
            {
                return;
            }

            // 2) 若当前在陆行鸟鞍囊模式（未打开传唤铃且陆行鸟包窗口已打开），执行陆行鸟包原地整理与取回/存入
            if (this.useSaddleBagFlow)
            {
                foreach (var saddleScope in new[] { InventoryScope.SaddleBag, InventoryScope.PremiumSaddleBag })
                {
                    var scopeTitle = saddleScope == InventoryScope.SaddleBag ? "陆行鸟包" : "高级陆行鸟包";
                    var involved = item.Request.Target.Scope == saddleScope
                        || item.Request.KnownLocations.Any(l => l.Scope == saddleScope);
                    if (!involved)
                    {
                        continue;
                    }

                    // 若为降质合并项，先将陆行鸟包中的未满 HQ 取回背包以便降质为 NQ
                    if (item.Request.LowerQualityToNq)
                    {
                        var saddleHqToBag = this.TryLaunchCrossScopeTransfer(
                            item,
                            saddleScope,
                            scopeTitle,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: true,
                            out var hqNeedSpace,
                            moveIsHqOverride: true);
                        if (saddleHqToBag)
                        {
                            return;
                        }

                        if (hqNeedSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"背包空位不足（已保留 {BagEmptySlotReserve} 格安全余量），未能从{scopeTitle}取出待降质 HQ");
                        }
                    }

                    if (this.TryLaunchIntraScopeMerge(item, saddleScope, scopeTitle, excludedSlots: null, now, isDirectState: true))
                    {
                        return;
                    }

                    // 若目标就是当前陆行鸟包，且模式允许完整合并，则把背包零散件移入该陆行鸟包
                    if (item.Request.Target.Scope == saddleScope && this.activeMode == StackMergeMode.FullConsolidate)
                    {
                        var bagToSaddle = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.PlayerBag,
                            "背包",
                            saddleScope,
                            scopeTitle,
                            MoveEffectKind.DepositFromBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: 0,
                            excludedDstSlots: null,
                            excludedSrcSlots: item.ProtectedPlayerBagSlots,
                            now,
                            isDirectState: true,
                            out var needSpace);
                        if (bagToSaddle)
                        {
                            return;
                        }

                        if (needSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"{scopeTitle}空间不足，背包中的零散件已安全保留");
                        }
                    }
                    else if (item.Request.Target.Scope != saddleScope)
                    {
                        // 目标不是该陆行鸟包：把陆行鸟包中的零散件安全取到背包（方便合并或去传唤铃存入雇员）
                        var saddleToBag = this.TryLaunchCrossScopeTransfer(
                            item,
                            saddleScope,
                            scopeTitle,
                            InventoryScope.PlayerBag,
                            "背包",
                            MoveEffectKind.RetrieveToBag,
                            partialSrcOnly: true,
                            maxTransferQuantity: int.MaxValue,
                            emptySlotReserve: BagEmptySlotReserve,
                            excludedDstSlots: item.ProtectedPlayerBagSlots,
                            excludedSrcSlots: null,
                            now,
                            isDirectState: true,
                            out var needSpace);
                        if (saddleToBag)
                        {
                            return;
                        }

                        if (needSpace)
                        {
                            this.RecordSkipped(item.DisplayLabel, $"背包空位不足（已保留 {BagEmptySlotReserve} 格安全余量），未能从{scopeTitle}继续取出");
                        }
                    }
                }
            }

            this.directItemIndex++;
        }

        // 本地直接操作已完成
        if (!this.useBellFlow)
        {
            var extraHint = this.useSaddleBagFlow
                && this.items.Any(static i => i.Request.Target.Scope == InventoryScope.Retainer)
                ? "（已将陆行鸟包零散件整理至背包，前往传唤铃即可继续一键汇入目标雇员）"
                : string.Empty;
            this.CompleteTask(extraHint);
            return;
        }

        this.BeginNextRetainerRound(now);
    }

    private void TickDirectWaitMoveVerified(DateTime now)
    {
        if (this.activeMove is null)
        {
            this.EnterState(ExecState.DirectExecuteMove, now);
            return;
        }

        if (this.TryVerifyActiveMove(now, out var timedOut))
        {
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.DirectExecuteMove, now);
            return;
        }

        if (timedOut)
        {
            this.activeMove.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(this.activeMove.Item.DisplayLabel, $"本地移动超时未生效（{this.activeMove.Description}），已跳过");
            this.activeMove = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(ExecState.DirectExecuteMove, now);
        }
    }

    private unsafe bool TryLaunchLowerPlayerBagQuality(
        MergeItemState item,
        DateTime now,
        bool isDirectState)
    {
        if (!item.Request.LowerQualityToNq || this.isItemProtected(item.Request.ItemId))
        {
            return false;
        }

        // 仅降质背包中未受保护且未满组的 HQ 槽位（满组 999 HQ 降质不省格，始终保持不动）。
        var hqSlots = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, item.Request.ItemId, isHq: true)
            .Where(s => s.Quantity > 0
                && s.Quantity < item.Request.StackSize
                && !item.ProtectedPlayerBagSlots.Contains(((int)s.InventoryType, s.Slot)))
            .OrderBy(static s => s.Quantity)
            .ThenByDescending(static s => s.Page)
            .ThenByDescending(static s => s.Slot)
            .ToList();

        if (hqSlots.Count == 0)
        {
            return false;
        }

        var target = hqSlots[0];
        var beforeTotalNq = RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, item.Request.ItemId, isHq: false)
            .Sum(static s => s.Quantity);

        if (!RetainerAddonHelper.TryLowerPlayerBagItemQuality(this.gameGui, target.InventoryType, target.Slot))
        {
            return false;
        }

        var desc = $"降低品质 {item.Request.ItemName}[HQ→NQ]（背包页{target.Page}×{target.Quantity}）";
        this.CurrentStepDescription = $"正在{desc}";
        this.activeLowerQuality = new ActiveLowerQualityContext
        {
            Item = item,
            BagContainer = target.InventoryType,
            BagSlot = target.Slot,
            BagPage = target.Page,
            BeforeQuantity = target.Quantity,
            BeforeTotalBagNqQuantity = beforeTotalNq,
            Description = desc,
        };
        this.navigation.LastActionAtUtc = now;
        this.EnterState(isDirectState ? ExecState.DirectWaitLowerQuality : ExecState.RetainerWaitLowerQuality, now);
        return true;
    }

    private unsafe void TickWaitLowerQuality(DateTime now, bool isDirectState)
    {
        var resumeState = isDirectState ? ExecState.DirectExecuteMove : ExecState.RetainerExecuteMove;
        var ctx = this.activeLowerQuality;
        if (ctx is null)
        {
            this.EnterState(resumeState, now);
            return;
        }

        // 仅当 SelectYesno 严格为“降低品质”确认窗时自动确认一次。
        if (!ctx.YesnoConfirmed
            && RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out var yesno)
            && RetainerAddonHelper.IsLowerQualityYesnoPrompt(yesno)
            && this.navigation.CanFireAction(now))
        {
            if (RetainerAddonHelper.ConfirmSelectYesno(yesno))
            {
                ctx.YesnoConfirmed = true;
                this.navigation.LastActionAtUtc = now;
            }

            return;
        }

        if (RetainerAddonHelper.TryReadLiveSlotDetailed(
                ctx.BagContainer,
                ctx.BagSlot,
                out var curItemId,
                out var curIsHq,
                out var curQty,
                out _,
                out _))
        {
            var loweredInPlace = curItemId == ctx.Item.Request.ItemId && !curIsHq && curQty > 0;
            var emptiedIntoNq = (curItemId == 0 || curQty == 0)
                && RetainerAddonHelper.FindLiveItemSlots(InventoryScope.PlayerBag, ctx.Item.Request.ItemId, isHq: false)
                    .Sum(static s => s.Quantity) > ctx.BeforeTotalBagNqQuantity;

            if (loweredInPlace || emptiedIntoNq)
            {
                this.LoweredStacksCount++;
                this.freedBagSlotThisPass |= !isDirectState && emptiedIntoNq;
                this.AppendLog($"已降质：{ctx.Description}");
                this.activeLowerQuality = null;
                this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
                this.EnterState(resumeState, now);
                return;
            }
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= MoveVerifyTimeoutSeconds)
        {
            ctx.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(ctx.Item.DisplayLabel, $"降低品质超时未生效（{ctx.Description}），物品安全保留在背包");
            this.activeLowerQuality = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(resumeState, now);
        }
    }
}
