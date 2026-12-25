using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;

namespace StockMate.Automation;

internal sealed record ActiveSlotMove<TItem, TKind>(
    TItem Item,
    bool MoveIsHq,
    TKind Kind,
    InventoryType SrcContainer,
    int SrcSlot,
    int SrcPage,
    InventoryType DstContainer,
    int DstSlot,
    int DstPage,
    int BeforeSrcQty,
    int BeforeDstQty,
    string Description);

internal static class SlotTransferExecutor
{
    internal static bool TryLaunch<TItem, TKind>(
        TItem item, TKind kind, uint itemId, bool moveIsHq, uint stackSize, string label,
        InventoryScope srcScope, string srcLabel, InventoryScope dstScope, string dstLabel,
        bool partialSrcOnly, int maxTransferQuantity, int emptySlotReserve,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedDstSlots,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSrcSlots,
        out ActiveSlotMove<TItem, TKind>? move, out bool needMoreSpace)
    {
        move = null;
        needMoreSpace = false;

        var srcSpecs = RetainerAddonHelper.FindLiveItemSlots(srcScope, itemId, moveIsHq)
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();
        if (srcSpecs.Count == 0)
        {
            return false;
        }

        var dstSpecs = RetainerAddonHelper.FindLiveItemSlots(dstScope, itemId, moveIsHq)
            .Select(static s => new LiveSlotSpec((int)s.InventoryType, s.Page, s.Slot, s.Quantity))
            .ToList();

        var emptyCount = RetainerAddonHelper.CountEmptySlotsInScope(dstScope, out _);
        LiveSlotSpec? firstEmptySpec = RetainerAddonHelper.TryFindFirstEmptySlot(dstScope, out var emptySlot)
            ? new LiveSlotSpec((int)emptySlot.InventoryType, emptySlot.Page, emptySlot.Slot, 0)
            : null;

        var decision = StackMergePlanner.PlanNextTransferStep(
            srcSpecs,
            dstSpecs,
            firstEmptySpec,
            stackSize,
            partialSrcOnly,
            maxTransferQuantity,
            emptySlotReserve,
            emptyCount,
            excludedDstSlots,
            excludedSrcSlots);

        if (decision.Kind == StackTransferDecisionKind.NeedMoreSpace)
        {
            needMoreSpace = true;
            return false;
        }

        if (decision.Kind != StackTransferDecisionKind.Move)
        {
            return false;
        }

        var src = decision.Source;
        var dst = decision.Destination;
        var srcInv = (InventoryType)src.ContainerKey;
        var dstInv = (InventoryType)dst.ContainerKey;
        if (!RetainerAddonHelper.TryMoveLiveSlot(srcInv, src.Slot, dstInv, dst.Slot))
        {
            return false;
        }

        var dstDetail = dst.Quantity > 0 ? $"页{dst.Page}×{dst.Quantity}" : $"页{dst.Page}空格";
        var desc = $"{srcLabel} → {dstLabel}：{label}（页{src.Page}×{src.Quantity} → {dstDetail}）";
        move = new ActiveSlotMove<TItem, TKind>(item, moveIsHq, kind,
            srcInv, src.Slot, src.Page, dstInv, dst.Slot, dst.Page, src.Quantity, dst.Quantity, desc);
        return true;
    }

    internal static bool TryVerifyActiveMove<TItem, TKind>(
        ActiveSlotMove<TItem, TKind> move, uint itemId, TimeSpan elapsed, bool waitForPending,
        out bool timedOut, out bool srcEmptied, out int actualMoved)
    {
        timedOut = elapsed.TotalSeconds >= AutomationTimings.MoveVerifyTimeoutSeconds;
        srcEmptied = false;
        actualMoved = 0;
        if ((waitForPending && RetainerAddonHelper.HasPendingInventoryOperations())
            || !RetainerAddonHelper.TryReadLiveSlotDetailed(
                move.SrcContainer,
                move.SrcSlot,
                out var srcItemId,
                out var srcIsHq,
                out var srcQty,
                out _,
                out _)
            || !RetainerAddonHelper.TryReadLiveSlotDetailed(
                move.DstContainer,
                move.DstSlot,
                out var dstItemId,
                out var dstIsHq,
                out var dstQty,
                out _,
                out _))
        {
            return false;
        }

        var isHq = move.MoveIsHq;

        srcEmptied = srcItemId == 0 || srcQty == 0;
        var srcReduced = srcEmptied
            || (srcItemId == itemId && srcIsHq == isHq && srcQty < move.BeforeSrcQty);
        var dstIncreased = dstItemId == itemId && dstIsHq == isHq && dstQty > move.BeforeDstQty;

        if (!srcReduced || !dstIncreased)
        {
            return false;
        }

        timedOut = false;
        actualMoved = srcEmptied ? move.BeforeSrcQty : move.BeforeSrcQty - srcQty;
        return true;
    }
}
