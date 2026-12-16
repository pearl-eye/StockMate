using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;

namespace StockMate.Automation;

/// <summary>
/// 半自动分散堆叠合并模式。
/// </summary>
public enum StackMergeMode
{
    /// <summary>
    /// 完整自动合并：原地合并碎格 → 从源雇员取回零散堆叠 → 自动汇入目标雇员（背包满时自动分批中转）。
    /// </summary>
    FullConsolidate = 0,

    /// <summary>
    /// 半自动分步：原地合并碎格，并将跨雇员的零散堆叠安全取回合并到玩家背包（可选停留在主存雇员仓库界面由玩家核对）。
    /// </summary>
    RetrieveToBagOnly = 1,
}

public enum StackMergeStatus
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,
    Aborted = 4,
}

/// <summary>
/// 合并目标位置描述（某个雇员、背包、陆行鸟包或高级陆行鸟包）。
/// </summary>
public sealed record StackMergeTarget(
    InventoryScope Scope,
    string LocationKey,
    string? RetainerKey,
    string DisplayName);

/// <summary>
/// 单条待合并物品请求（仅限同物品同品质，纯非破坏性移动，绝不丢弃、绝不卖店、绝不降质）。
/// </summary>
public sealed record StackMergeItemRequest(
    uint ItemId,
    string ItemName,
    bool IsHq,
    uint StackSize,
    StackMergeTarget Target,
    IReadOnlyList<StackLocationSlice> KnownLocations,
    int EstimatedSaveableSlots,
    bool IncludePlayerBagPartials = true);

/// <summary>
/// 纯数据实时槽位表示，解耦 FFXIVClientStructs 以便纯 C# 单测覆盖。
/// </summary>
public readonly record struct LiveSlotSpec(
    int ContainerKey,
    int Page,
    int Slot,
    int Quantity);

public enum StackTransferDecisionKind
{
    Done = 0,
    Move = 1,
    NeedMoreSpace = 2,
}

public readonly record struct StackTransferDecision(
    StackTransferDecisionKind Kind,
    LiveSlotSpec Source,
    LiveSlotSpec Destination)
{
    public static StackTransferDecision Done => new(StackTransferDecisionKind.Done, default, default);

    public static StackTransferDecision NeedMoreSpace => new(StackTransferDecisionKind.NeedMoreSpace, default, default);

    public static StackTransferDecision Move(LiveSlotSpec source, LiveSlotSpec destination)
        => new(StackTransferDecisionKind.Move, source, destination);
}

/// <summary>
/// 纯 C# 堆叠合并决策器：计算下一步最优 MoveItemSlot 目标，确保零破坏、不碰无关满组、尊重空位余量。
/// </summary>
public static class StackMergePlanner
{
    /// <summary>
    /// 计算同一容器范围（如背包 4 页、单个雇员 7 页、陆行鸟包 2 页）内的下一步原地合并操作。
    /// 始终将最小未满堆叠并入最大未满堆叠，直至最多仅剩 1 个未满堆叠。
    /// </summary>
    public static (LiveSlotSpec Source, LiveSlotSpec Destination)? PlanNextIntraScopeMerge(
        IReadOnlyList<LiveSlotSpec> slots,
        uint stackSize)
    {
        if (stackSize <= 1u || slots.Count < 2)
        {
            return null;
        }

        var partials = slots
            .Where(s => s.Quantity > 0 && s.Quantity < stackSize)
            .ToList();
        if (partials.Count < 2)
        {
            return null;
        }

        var dst = partials
            .OrderByDescending(static s => s.Quantity)
            .ThenBy(static s => s.Page)
            .ThenBy(static s => s.Slot)
            .First();

        var src = partials
            .Where(s => s.ContainerKey != dst.ContainerKey || s.Slot != dst.Slot)
            .OrderBy(static s => s.Quantity)
            .ThenByDescending(static s => s.Page)
            .ThenByDescending(static s => s.Slot)
            .FirstOrDefault();

        if (src.Quantity <= 0)
        {
            return null;
        }

        return (src, dst);
    }

    /// <summary>
    /// 计算跨容器范围搬运的下一步操作（如 源雇员→背包 取回，或 背包→目标雇员 汇入）。
    /// </summary>
    /// <param name="srcSlots">源容器范围内匹配同物品同品质的所有非收藏品槽位。</param>
    /// <param name="dstExistingSlots">目标容器范围内匹配同物品同品质的所有非收藏品槽位。</param>
    /// <param name="firstEmptyDstSlot">目标容器范围内第一个空格（若已满则为 null）。</param>
    /// <param name="stackSize">该物品的最大堆叠上限。</param>
    /// <param name="partialSrcOnly">为 true 时仅搬运未满组（&lt; stackSize），避免无意义搬运已满组。</param>
    /// <param name="maxTransferQuantity">本次允许搬运的最大总数量（用于防止把背包原本携带的无关满组误存入雇员）。</param>
    /// <param name="emptySlotReserve">目标容器须保留的最少空位数（例如往背包取回时保留 1 格余量，存入雇员时为 0）。</param>
    /// <param name="currentDstEmptyCount">目标容器当前总空位数。</param>
    /// <param name="excludedDstSlots">目标容器中不允许合并叠加的受保护槽位（例如用户选择不并入背包原有碎格时跳过这些槽位）。</param>
    public static StackTransferDecision PlanNextTransferStep(
        IReadOnlyList<LiveSlotSpec> srcSlots,
        IReadOnlyList<LiveSlotSpec> dstExistingSlots,
        LiveSlotSpec? firstEmptyDstSlot,
        uint stackSize,
        bool partialSrcOnly,
        int maxTransferQuantity,
        int emptySlotReserve,
        int currentDstEmptyCount,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedDstSlots = null,
        IReadOnlySet<(int ContainerKey, int Slot)>? excludedSrcSlots = null)
    {
        if (stackSize <= 1u || maxTransferQuantity <= 0 || srcSlots.Count == 0)
        {
            return StackTransferDecision.Done;
        }

        LiveSlotSpec? chosenSrc = null;
        if (partialSrcOnly)
        {
            var srcCandidates = srcSlots
                .Where(s => s.Quantity > 0
                    && s.Quantity < stackSize
                    && (excludedSrcSlots is null || !excludedSrcSlots.Contains((s.ContainerKey, s.Slot))))
                .OrderBy(static s => s.Quantity)
                .ThenByDescending(static s => s.Page)
                .ThenByDescending(static s => s.Slot);
            foreach (var candidate in srcCandidates)
            {
                chosenSrc = candidate;
                break;
            }
        }
        else
        {
            var srcCandidates = srcSlots
                .Where(s => s.Quantity > 0
                    && s.Quantity <= maxTransferQuantity
                    && (excludedSrcSlots is null || !excludedSrcSlots.Contains((s.ContainerKey, s.Slot))))
                .OrderBy(s => s.Quantity >= stackSize ? 1 : 0)
                .ThenBy(static s => s.Quantity)
                .ThenByDescending(static s => s.Page)
                .ThenByDescending(static s => s.Slot);
            foreach (var candidate in srcCandidates)
            {
                chosenSrc = candidate;
                break;
            }
        }

        if (!chosenSrc.HasValue)
        {
            return StackTransferDecision.Done;
        }

        var src = chosenSrc.Value;

        // 优先叠加到目标容器中已有的未满堆叠（无需消耗任何新空格，且优先填满最大未满组）。
        var dstPartials = dstExistingSlots
            .Where(d => d.Quantity > 0
                && d.Quantity < stackSize
                && (d.ContainerKey != src.ContainerKey || d.Slot != src.Slot)
                && (excludedDstSlots is null || !excludedDstSlots.Contains((d.ContainerKey, d.Slot))))
            .OrderByDescending(static d => d.Quantity)
            .ThenBy(static d => d.Page)
            .ThenBy(static d => d.Slot);

        foreach (var dstPartial in dstPartials)
        {
            return StackTransferDecision.Move(src, dstPartial);
        }

        // 无可用未满堆叠时，只有在目标容器空位严格大于安全余量时才使用新空格。
        if (firstEmptyDstSlot.HasValue && currentDstEmptyCount > Math.Max(0, emptySlotReserve))
        {
            var emptyDst = firstEmptyDstSlot.Value;
            if (emptyDst.ContainerKey != src.ContainerKey || emptyDst.Slot != src.Slot)
            {
                return StackTransferDecision.Move(src, emptyDst);
            }
        }

        return StackTransferDecision.NeedMoreSpace;
    }

    /// <summary>
    /// 按给定条目估算本次操作涉及的源雇员与目标雇员集合（去重且保序）。
    /// </summary>
    public static (HashSet<string> SourceRetainerKeys, HashSet<string> TargetRetainerKeys, bool HasSaddleBagSlices) AnalyzeInvolvedRetainers(
        IReadOnlyList<StackMergeItemRequest> requests)
    {
        var sourceRetainers = new HashSet<string>(StringComparer.Ordinal);
        var targetRetainers = new HashSet<string>(StringComparer.Ordinal);
        var hasSaddleBag = false;

        foreach (var req in requests)
        {
            if (req.Target.Scope == InventoryScope.Retainer && !string.IsNullOrEmpty(req.Target.RetainerKey))
            {
                targetRetainers.Add(req.Target.RetainerKey);
            }

            foreach (var loc in req.KnownLocations)
            {
                if (loc.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag)
                {
                    hasSaddleBag = true;
                    continue;
                }

                if (loc.Scope != InventoryScope.Retainer || string.IsNullOrEmpty(loc.RetainerKey))
                {
                    continue;
                }

                var isTarget = req.Target.Scope == InventoryScope.Retainer
                    && string.Equals(req.Target.RetainerKey, loc.RetainerKey, StringComparison.Ordinal);
                if (isTarget)
                {
                    targetRetainers.Add(loc.RetainerKey);
                }
                else if (loc.PartialSlotCount > 0 || loc.SlotCount > 0)
                {
                    sourceRetainers.Add(loc.RetainerKey);
                }
            }
        }

        return (sourceRetainers, targetRetainers, hasSaddleBag);
    }
}
