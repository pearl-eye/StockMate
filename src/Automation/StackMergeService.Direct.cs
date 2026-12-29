using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private SaddleBagWindowGate? saddleBagGate;
    private uint startZone;
    private bool pendingSaddleBagPhase;
    private bool retriedBellAfterSaddleBag;
    private bool startedBellInteract;
    private bool closingActiveRetainer;
    private bool includePremium;

    private void ResetWindowSwitch()
    {
        if (this.startedBellInteract && this.bellInteract?.IsPending == true)
        {
            this.bellInteract.Stop();
        }

        this.startedBellInteract = false;
        this.pendingSaddleBagPhase = false;
        this.retriedBellAfterSaddleBag = false;
        this.closingActiveRetainer = false;
        this.includePremium = false;
        this.useBellFlow = false;
        this.useSaddleBagFlow = false;
        this.saddleBagGate = null;
        this.startZone = 0;
    }

    private bool IsBellSessionPresent() =>
        this.navigation.IsBellInterfaceAvailable()
        || this.bellInteract?.IsBellEngaged == true
        || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon)
        || this.condition[ConditionFlag.OccupiedSummoningBell];

    private void BeginBellFromSaddleBag(DateTime now)
    {
        this.useSaddleBagFlow = false;
        if (this.bellInteract == null || !this.isAutoBellEnabled() || this.bellInteract.IsPending)
        {
            this.CompleteTask("自动打开传唤铃失败。物品留在背包中，请手动存入指定的雇员仓库。");
            return;
        }

        if (!this.bellInteract.TryStartAutoOpen(out var reason, allowWhenAutomationRunning: true))
        {
            this.CompleteTask($"自动打开传唤铃失败。{reason}物品留在背包中，请手动存入指定的雇员仓库。");
            return;
        }

        this.startedBellInteract = true;
        this.CurrentStepDescription = "正在重新打开传唤铃，准备将物品存入雇员仓库……";
        this.EnterState(ExecState.OpeningBellFromSaddleBag, now);
    }

    private void TickOpeningBellFromSaddleBag(DateTime now)
    {
        if ((now - this.stateEnteredAtUtc).TotalSeconds >= 15)
        {
            this.CompleteTask("自动打开传唤铃超时。物品留在背包中，请手动存入指定的雇员仓库。");
            return;
        }

        if (this.bellInteract?.IsPending == true)
        {
            return;
        }

        this.startedBellInteract = false;
        if (!this.navigation.IsBellInterfaceAvailable())
        {
            if (this.bellInteract?.Phase == BellPhase.Engaged || this.condition[ConditionFlag.OccupiedSummoningBell])
            {
                return;
            }

            this.CompleteTask("重新打开传唤铃失败。物品留在背包中，请手动存入指定的雇员仓库。");
            return;
        }

        this.useBellFlow = true;
        this.inventory.SuspendPassiveRetainerScan = true;
        this.bellLostSinceUtc = default;
        this.liveRetainerMap = this.inventory.GetRetainerTargetsForAutoScan()
            .ToDictionary(static t => t.RetainerKey, StringComparer.Ordinal);
        this.TotalPlannedVisits = this.CompletedVisits + this.BuildTargetRetainerVisits().Count;
        this.BeginNextRetainerRound(now);
    }

    private void BeginSaddleBagPhase(DateTime now)
    {
        this.pendingSaddleBagPhase = false;
        this.directItemIndex = 0;
        this.useBellFlow = false;
        this.useSaddleBagFlow = true;
        this.inventory.SuspendPassiveRetainerScan = false;
        if (this.IsBellSessionPresent())
        {
            this.CurrentStepDescription = "正在退出雇员界面，准备打开陆行鸟鞍囊……";
            this.EnterState(ExecState.ClosingBellForSaddleBag, now);
            return;
        }

        this.BeginSaddleBagGate(SaddleBagTarget.OpenSaddleBag, now);
    }

    private void BeginSaddleBagGate(SaddleBagTarget target, DateTime now)
    {
        this.saddleBagGate = new SaddleBagWindowGate(target, this.startContentId, this.startZone, Environment.TickCount64);
        this.CurrentStepDescription = this.saddleBagGate.StatusDescription;
        this.EnterState(this.saddleBagGate.IsOpenTarget ? ExecState.OpeningSaddleBag : ExecState.ClosingSaddleBagForBell, now);
    }

    private unsafe void TickWindowSwitch(DateTime now)
    {
        if (this.clientState.TerritoryType != this.startZone || this.playerState.ContentId != this.startContentId)
        {
            this.Finish(StackMergeStatus.Aborted, "角色或场景已切换，物品合并已停止。", printChat: true);
            return;
        }

        if (this.state == ExecState.OpeningBellFromSaddleBag)
        {
            this.TickOpeningBellFromSaddleBag(now);
            return;
        }

        var blocked = RetainerAddonHelper.HasPendingInventoryOperations()
            || !this.navigation.CanFireAction(now)
            || RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.SelectYesnoAddon, out _);
        if (this.state == ExecState.ClosingBellForSaddleBag)
        {
            if ((now - this.stateEnteredAtUtc).TotalSeconds >= 15)
            {
                this.Finish(StackMergeStatus.Aborted, "退出雇员界面超时，请关闭雇员界面后重试。", printChat: true);
            }
            else if (!this.IsBellSessionPresent())
            {
                this.BeginSaddleBagGate(SaddleBagTarget.OpenSaddleBag, now);
            }
            else if (!blocked)
            {
                if (RetainerAddonHelper.TryGetReadyAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon, out _))
                {
                    RetainerAddonHelper.TryCloseAddon(this.gameGui, RetainerAddonHelper.RetainerListAddon);
                    this.navigation.LastActionAtUtc = now;
                }
                else if (this.closingActiveRetainer
                    || this.navigation.IsBellInterfaceAvailable()
                    || RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.TalkAddon))
                {
                    if (!this.closingActiveRetainer)
                    {
                        this.navigation.BeginClose("当前雇员", now);
                        this.closingActiveRetainer = true;
                    }

                    this.navigation.TickClose(now, out var step);
                    this.CurrentStepDescription = step;
                }
            }

            return;
        }

        var gate = this.saddleBagGate!;
        var visible = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);
        var active = RetainerAddonHelper.IsSaddleBagAgentActive();
        var bellOpen = this.IsBellSessionPresent();
        var loaded = gate.IsOpenTarget && !bellOpen && visible && active && !blocked
            && RetainerAddonHelper.AreSaddleBagContainersLoaded(this.includePremium);
        var action = gate.Step(Environment.TickCount64, this.playerState.ContentId, this.clientState.TerritoryType,
            bellOpen, visible, active, loaded, blocked, out var error);
        if (error.Length > 0)
        {
            this.Finish(StackMergeStatus.Aborted, error, printChat: true);
            return;
        }

        switch (action)
        {
            case SaddleBagGateAction.ShowSaddleBag:
            case SaddleBagGateAction.HideSaddleBag:
                if (!(gate.IsOpenTarget ? RetainerAddonHelper.TryShowSaddleBag() : RetainerAddonHelper.TryHideSaddleBag()))
                {
                    this.Finish(StackMergeStatus.Aborted, gate.IsOpenTarget ? "无法打开陆行鸟鞍囊，请稍后重试。" : "无法关闭陆行鸟鞍囊，请手动关闭后重试。", printChat: true);
                }

                this.navigation.LastActionAtUtc = now;
                break;
            case SaddleBagGateAction.Ready:
                this.saddleBagGate = null;
                if (gate.IsOpenTarget)
                {
                    this.CurrentStepDescription = "正在整理背包与陆行鸟鞍囊……";
                    this.EnterState(ExecState.DirectExecuteMove, now);
                }
                else
                {
                    this.BeginBellFromSaddleBag(now);
                }

                break;
        }
    }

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
        if (now < this.nextMoveReadyAtUtc || RetainerAddonHelper.HasPendingInventoryOperations())
        {
            return;
        }

        if (this.useSaddleBagFlow && !RetainerAddonHelper.AreSaddleBagContainersLoaded(this.includePremium))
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
                    var scopeTitle = saddleScope == InventoryScope.SaddleBag ? "陆行鸟鞍囊" : "高级陆行鸟鞍囊";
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
                            this.RecordSkipped(item.DisplayLabel, $"背包需要保留 {BagEmptySlotReserve} 格空位，待降低品质的物品仍在{scopeTitle}中");
                        }
                    }

                    if (this.TryLaunchIntraScopeMerge(item, saddleScope, scopeTitle, excludedSlots: null, now, isDirectState: true))
                    {
                        return;
                    }

                    // 若目标就是当前陆行鸟包，且模式允许完整合并，则把背包暂存与勾选碎格移入该陆行鸟包（含合并后形成的满组）。
                    if (item.Request.Target.Scope == saddleScope
                        && this.activeMode == StackMergeMode.FullConsolidate
                        && item.PendingDepositQuantity > 0)
                    {
                        var bagToSaddle = this.TryLaunchCrossScopeTransfer(
                            item,
                            InventoryScope.PlayerBag,
                            "背包",
                            saddleScope,
                            scopeTitle,
                            MoveEffectKind.DepositFromBag,
                            partialSrcOnly: false,
                            maxTransferQuantity: item.PendingDepositQuantity,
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
                            this.RecordSkipped(item.DisplayLabel, $"{scopeTitle}空间不足，剩余物品留在背包中");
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
                            this.RecordSkipped(item.DisplayLabel, $"背包需要保留 {BagEmptySlotReserve} 格空位，剩余物品仍在{scopeTitle}中");
                        }
                    }
                }
            }

            this.directItemIndex++;
        }

        // 本地直接操作已完成
        if (!this.useBellFlow)
        {
            if (this.useSaddleBagFlow && this.activeMode == StackMergeMode.FullConsolidate
                && !this.retriedBellAfterSaddleBag && this.bellInteract is { IsPending: false } && this.isAutoBellEnabled()
                && this.items.Any(static i => i.RetrievedFromSaddleBag && i.PendingDepositQuantity > 0))
            {
                this.retriedBellAfterSaddleBag = true;
                this.BeginSaddleBagGate(SaddleBagTarget.CloseSaddleBag, now);
                return;
            }

            var extraHint = this.useSaddleBagFlow
                && this.items.Any(static i => i.Request.Target.Scope == InventoryScope.Retainer && i.PendingDepositQuantity > 0)
                ? "背包中还有待存入的物品，请打开传唤铃，核对后存入指定的雇员仓库。"
                : string.Empty;
            if (this.HasPendingSourceRetainers())
            {
                extraHint += "请腾出背包空间后继续从雇员仓库取回物品。";
            }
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
            this.RecordSkipped(this.activeMove.Item.DisplayLabel, $"移动超时（{this.activeMove.Description}），已跳过");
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

        // 仅降质背包中未受保护且未满组的 HQ 槽位（满组 HQ 降质不节省格位，保持不动）。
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

        var desc = $"降低 {item.Request.ItemName} 的品质（高品质变为普通品质，背包第 {target.Page} 页，共 {target.Quantity} 个）";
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
                this.AppendLog($"已完成操作：{ctx.Description}");
                this.activeLowerQuality = null;
                this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
                this.EnterState(resumeState, now);
                return;
            }
        }

        if ((now - this.stateEnteredAtUtc).TotalSeconds >= MoveVerifyTimeoutSeconds)
        {
            ctx.Item.TimedOutInCurrentStep = true;
            this.RecordSkipped(ctx.Item.DisplayLabel, $"降低品质超时，物品仍在背包中（{ctx.Description}）");
            this.activeLowerQuality = null;
            this.nextMoveReadyAtUtc = now.AddSeconds(MoveCooldownSeconds);
            this.EnterState(resumeState, now);
        }
    }
}
