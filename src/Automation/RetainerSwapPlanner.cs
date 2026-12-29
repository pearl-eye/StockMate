using System;
using System.Collections.Generic;
using System.Linq;

namespace StockMate.Automation;

public enum RetainerSwapStatus
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,
    Aborted = 4,
}

public enum SwapSide
{
    RetainerA = 0,
    RetainerB = 1,
}

public readonly record struct SwapSlotRef(int ContainerKey, int Page, int Slot);

public readonly record struct SwapItemSnapshot(
    int ContainerKey, int Page, int Slot, uint ItemId, string ItemName, bool IsHq, int Quantity, bool IsUnique);

public enum SwapConflictKind
{
    PlayerAlsoHoldsUnique = 1,
    BothRetainersHoldSameUnique = 2,
}

public sealed record SwapConflictEntry(
    SwapSide Side, string RetainerName, uint ItemId, string ItemName, int Page, int Slot, SwapConflictKind Kind, string Reason);

/// <summary>整仓对换的容量、中转成本和唯一物品冲突预览。</summary>
public sealed class RetainerSwapPlanPreview
{
    public string RetainerKeyA { get; init; } = string.Empty;
    public string RetainerNameA { get; init; } = string.Empty;
    public string CommentA { get; init; } = string.Empty;
    public int TotalSlotsA { get; init; }
    public int MovableSlotsA { get; init; }
    public int SkippedSlotsA { get; init; }
    public int FinalSlotsA { get; init; }
    public string RetainerKeyB { get; init; } = string.Empty;
    public string RetainerNameB { get; init; } = string.Empty;
    public string CommentB { get; init; } = string.Empty;
    public int TotalSlotsB { get; init; }
    public int MovableSlotsB { get; init; }
    public int SkippedSlotsB { get; init; }
    public int FinalSlotsB { get; init; }
    public int PlayerBagEmptySlots { get; init; }
    public int UsableBagTransitSlots { get; init; }
    public int EstimatedRoundTrips { get; init; }
    public int TotalPlannedMoves { get; init; }
    public IReadOnlyList<SwapConflictEntry> Conflicts { get; init; } = [];
    public IReadOnlySet<uint> SkippedUniqueItemIds { get; init; } = new HashSet<uint>();
    public bool CanExecute { get; init; }
    public string BlockedReason { get; init; } = string.Empty;
    public bool IsCommentOnlySwap => this.TotalPlannedMoves == 0;
}

public enum SwapStepActionKind
{
    SwitchToOtherRetainer = 0,
    DepositFromBag = 1,
    PullToBag = 2,
    Complete = 3,
    Stuck = 4,
}

public readonly record struct SwapStepDecision(
    SwapStepActionKind Kind, SwapSlotRef Source, SwapSlotRef Destination, string Reason = "");

/// <summary>根据槽位快照生成整仓对换预览，并决定每一步中转操作。</summary>
public static class RetainerSwapPlanner
{
    public const int RetainerTotalSlots = 175;
    public const int BagEmptySlotReserve = 1;

    public static RetainerSwapPlanPreview BuildPreview(
        string keyA, string nameA, string commentA, IReadOnlyList<SwapItemSnapshot> itemsA,
        string keyB, string nameB, string commentB, IReadOnlyList<SwapItemSnapshot> itemsB,
        IReadOnlyDictionary<uint, string> playerHeldUniqueLocations, int playerBagEmptySlots, bool swapComments,
        IReadOnlySet<uint>? retainerAOtherHeldUniqueIds = null,
        IReadOnlySet<uint>? retainerBOtherHeldUniqueIds = null)
    {
        var sharedUniqueIds = itemsA.Where(static item => item.IsUnique).Select(static item => item.ItemId).ToHashSet();
        sharedUniqueIds.IntersectWith(itemsB.Where(static item => item.IsUnique).Select(static item => item.ItemId));

        var conflicts = new List<SwapConflictEntry>();
        var skippedIds = new HashSet<uint>();
        var skippedA = RecordConflicts(itemsA, SwapSide.RetainerA, nameA, nameB,
            playerHeldUniqueLocations, sharedUniqueIds, retainerBOtherHeldUniqueIds, conflicts, skippedIds);
        var skippedB = RecordConflicts(itemsB, SwapSide.RetainerB, nameB, nameA,
            playerHeldUniqueLocations, sharedUniqueIds, retainerAOtherHeldUniqueIds, conflicts, skippedIds);
        var movableA = itemsA.Count - skippedA;
        var movableB = itemsB.Count - skippedB;
        var finalA = skippedA + movableB;
        var finalB = skippedB + movableA;
        var bagUsable = Math.Max(0, playerBagEmptySlots - BagEmptySlotReserve);
        var bothFull = RetainerTotalSlots - itemsA.Count == 0 && RetainerTotalSlots - itemsB.Count == 0;
        var batchCap = Math.Max(1, bagUsable - (bothFull ? 1 : 0));
        var blocked = string.Empty;

        if (finalA > RetainerTotalSlots || finalB > RetainerTotalSlots)
        {
            var (name, slots) = finalA > RetainerTotalSlots ? (nameA, finalA) : (nameB, finalB);
            blocked = $"对换后，雇员“{name}”的物品需要占用 {slots} 格，仓库最多可用 {RetainerTotalSlots} 格。";
        }
        else if (movableA + movableB > 0 && bagUsable < (bothFull ? 2 : 1))
        {
            blocked = bothFull
                ? "两名雇员的仓库都已满，请在背包中至少留出 3 格空位，其中 1 格需要保留。"
                : "请在背包中至少留出 2 格空位，其中 1 格需要保留。";
        }
        else if (movableA + movableB == 0 && !swapComments)
        {
            blocked = "两名雇员都没有可对换的物品。仅交换备注时，请勾选“对换备注”。";
        }

        return new RetainerSwapPlanPreview
        {
            RetainerKeyA = keyA,
            RetainerNameA = nameA,
            CommentA = commentA,
            TotalSlotsA = itemsA.Count,
            MovableSlotsA = movableA,
            SkippedSlotsA = skippedA,
            FinalSlotsA = finalA,
            RetainerKeyB = keyB,
            RetainerNameB = nameB,
            CommentB = commentB,
            TotalSlotsB = itemsB.Count,
            MovableSlotsB = movableB,
            SkippedSlotsB = skippedB,
            FinalSlotsB = finalB,
            PlayerBagEmptySlots = playerBagEmptySlots,
            UsableBagTransitSlots = bagUsable,
            EstimatedRoundTrips = (int)Math.Ceiling((double)Math.Max(movableA, movableB) / batchCap),
            TotalPlannedMoves = 2 * (movableA + movableB),
            Conflicts = conflicts.AsReadOnly(),
            SkippedUniqueItemIds = skippedIds,
            CanExecute = blocked.Length == 0,
            BlockedReason = blocked,
        };
    }

    public static SwapSide ChooseInitialSide(int movableA, int totalA, int movableB, int totalB)
    {
        return movableA > 0 && (movableB == 0 || totalA >= totalB) ? SwapSide.RetainerA : SwapSide.RetainerB;
    }

    public static SwapStepDecision DecideNextActionAtRetainer(
        IReadOnlyList<SwapSlotRef> myDepositBagSlots,
        IReadOnlyList<SwapSlotRef> myPullBagSlots,
        IReadOnlyList<SwapSlotRef> myPendingSourceSlots,
        SwapSlotRef? firstRetainerEmptySlot,
        SwapSlotRef? firstBagEmptySlot,
        int liveBagEmptyCount,
        int otherPendingSourceCount,
        int otherKnownEmptySlots,
        bool otherInitialized)
    {
        var bagUsableEmpty = Math.Max(0, liveBagEmptyCount - BagEmptySlotReserve);
        if (myDepositBagSlots.Count > 0)
        {
            if (firstRetainerEmptySlot.HasValue)
            {
                return new(SwapStepActionKind.DepositFromBag, myDepositBagSlots[0], firstRetainerEmptySlot.Value);
            }

            if (myPendingSourceSlots.Count > 0 && bagUsableEmpty >= 1 && firstBagEmptySlot.HasValue)
            {
                return new(SwapStepActionKind.PullToBag, myPendingSourceSlots[0], firstBagEmptySlot.Value);
            }

            return new(SwapStepActionKind.Stuck, default, default,
                "雇员仓库已满，对换已停止。剩余物品留在背包中。");
        }

        if (myPendingSourceSlots.Count > 0 && firstBagEmptySlot.HasValue)
        {
            var canPull = otherInitialized && otherPendingSourceCount == 0
                ? bagUsableEmpty >= 1
                : bagUsableEmpty >= 2 || (bagUsableEmpty == 1 && myPullBagSlots.Count < otherKnownEmptySlots);
            if (canPull)
            {
                return new(SwapStepActionKind.PullToBag, myPendingSourceSlots[0], firstBagEmptySlot.Value);
            }
        }

        if (myPendingSourceSlots.Count == 0 && myPullBagSlots.Count == 0 && otherInitialized && otherPendingSourceCount == 0)
        {
            return new(SwapStepActionKind.Complete, default, default);
        }

        if (myPullBagSlots.Count > 0 || !otherInitialized || otherPendingSourceCount > 0)
        {
            return new(SwapStepActionKind.SwitchToOtherRetainer, default, default);
        }

        if (myPendingSourceSlots.Count > 0)
        {
            return new(SwapStepActionKind.Stuck, default, default, "背包空位不足，对换已停止。请腾出背包空间后重试。");
        }

        return new(SwapStepActionKind.Complete, default, default);
    }

    private static int RecordConflicts(
        IReadOnlyList<SwapItemSnapshot> items, SwapSide side, string name, string otherName,
        IReadOnlyDictionary<uint, string> playerHeldUniqueLocations, HashSet<uint> sharedUniqueIds,
        IReadOnlySet<uint>? otherRetainerExternalUniqueIds,
        List<SwapConflictEntry> conflicts, HashSet<uint> skippedIds)
    {
        var skippedSlots = 0;
        foreach (var item in items)
        {
            if (!item.IsUnique)
            {
                continue;
            }

            var playerHolds = playerHeldUniqueLocations.TryGetValue(item.ItemId, out var location);
            var bothHold = sharedUniqueIds.Contains(item.ItemId);
            var otherExternalHolds = !bothHold
                && otherRetainerExternalUniqueIds is not null
                && otherRetainerExternalUniqueIds.Contains(item.ItemId);
            if (playerHolds)
            {
                conflicts.Add(new(side, name, item.ItemId, item.ItemName, item.Page, item.Slot,
                    SwapConflictKind.PlayerAlsoHoldsUnique, $"你在{location}中已有这件物品，每人只能持有一件。"));
            }

            if (bothHold)
            {
                conflicts.Add(new(side, name, item.ItemId, item.ItemName, item.Page, item.Slot,
                    SwapConflictKind.BothRetainersHoldSameUnique, $"雇员“{otherName}”已有这件物品，每名雇员只能持有一件。"));
            }
            else if (otherExternalHolds)
            {
                conflicts.Add(new(side, name, item.ItemId, item.ItemName, item.Page, item.Slot,
                    SwapConflictKind.BothRetainersHoldSameUnique, $"雇员“{otherName}”的装备栏或市场出售栏中已有这件物品，每名雇员只能持有一件。"));
            }

            if (playerHolds || bothHold || otherExternalHolds)
            {
                skippedSlots++;
                skippedIds.Add(item.ItemId);
            }
        }

        return skippedSlots;
    }
}
