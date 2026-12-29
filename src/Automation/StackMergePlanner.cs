using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;

namespace StockMate.Automation;

/// <summary>
/// 允许「降低品质后合并」的版本范围策略。
/// </summary>
public enum LowerQualityExpansionScope
{
    /// <summary>老版本材料（2.x ~ 6.x，排除当前 7.x 与无配方用途信息项）。</summary>
    LegacyUpTo6x = 0,

    /// <summary>早期版本材料（2.x ~ 5.x，排除 6.x / 7.x 与无配方用途信息项）。</summary>
    EarlyUpTo5x = 1,

    /// <summary>全部版本（含 7.x，慎用）。</summary>
    AllExpansions = 2,
}

/// <summary>
/// 分散堆叠合并模式。
/// </summary>
public enum StackMergeMode
{
    /// <summary>
    /// 完整自动合并：原地合并碎格，从源容器（雇员或陆行鸟鞍囊）取回零散堆叠并自动汇入目标容器（背包空位不足时分批中转）。
    /// </summary>
    FullConsolidate = 0,

    /// <summary>
    /// 仅取回至背包：原地合并碎格，并将雇员或陆行鸟鞍囊中的零散堆叠取回合并到玩家背包（可选停留在主存雇员仓库界面供核对）。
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
/// 单条待合并物品请求。默认仅执行同品质纯非破坏性移动；
/// 仅当用户显式开启降质合并开关并通过二次确认弹窗时，LowerQualityToNq 才置为 true（将未满 HQ 降为 NQ 后合并）。
/// </summary>
public sealed record StackMergeItemRequest(
    uint ItemId,
    string ItemName,
    bool IsHq,
    uint StackSize,
    StackMergeTarget Target,
    IReadOnlyList<StackLocationSlice> KnownLocations,
    int EstimatedSaveableSlots,
    bool IncludePlayerBagPartials = true,
    bool LowerQualityToNq = false);

/// <summary>
/// 纯数据实时槽位表示，脱离 FFXIVClientStructs 以便纯 C# 单元测试覆盖。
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
        if (stackSize == 0u || (partialSrcOnly && stackSize <= 1u) || maxTransferQuantity <= 0 || srcSlots.Count == 0)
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
    /// 判断指定物品在当前版本范围与白名单保护下是否允许参与「降低品质后合并」。
    /// 永久保护白名单始终硬拦截；非 AllExpansions 模式下若知识索引未就绪或缺少版本信息也按保守策略排除。
    /// </summary>
    public static bool IsEligibleForLowerQuality(
        UsageExpansionBand maxExpansionBand,
        LowerQualityExpansionScope scope,
        bool isProtected,
        bool knowledgeReady,
        out string blockedReason)
    {
        if (isProtected)
        {
            blockedReason = "物品已开启永久保护，无法降低品质。";
            return false;
        }

        if (!knowledgeReady && scope != LowerQualityExpansionScope.AllExpansions)
        {
            blockedReason = "正在加载材料的版本信息，请稍后再按版本选择要降低品质的材料。";
            return false;
        }

        switch (scope)
        {
            case LowerQualityExpansionScope.LegacyUpTo6x:
                if (maxExpansionBand == UsageExpansionBand.Dt7x)
                {
                    blockedReason = "7.x 版本的材料默认保留高品质。";
                    return false;
                }

                if (maxExpansionBand == UsageExpansionBand.None)
                {
                    blockedReason = "无法确定材料所属的版本。选择“全部版本”后可降低品质。";
                    return false;
                }

                blockedReason = string.Empty;
                return true;

            case LowerQualityExpansionScope.EarlyUpTo5x:
                if (maxExpansionBand is UsageExpansionBand.Ew6x or UsageExpansionBand.Dt7x)
                {
                    blockedReason = "当前只对 2.x 至 5.x 版本的材料降低品质，已跳过 6.x 和 7.x 版本的材料。";
                    return false;
                }

                if (maxExpansionBand == UsageExpansionBand.None)
                {
                    blockedReason = "无法确定材料所属的版本。选择“全部版本”后可降低品质。";
                    return false;
                }

                blockedReason = string.Empty;
                return true;

            case LowerQualityExpansionScope.AllExpansions:
                blockedReason = string.Empty;
                return true;

            default:
                blockedReason = "请选择要降低品质的材料版本。";
                return false;
        }
    }

    public static string GetLowerQualityScopeLabel(LowerQualityExpansionScope scope) => scope switch
    {
        LowerQualityExpansionScope.LegacyUpTo6x => "2.x 至 6.x 版本",
        LowerQualityExpansionScope.EarlyUpTo5x => "2.x 至 5.x 版本",
        LowerQualityExpansionScope.AllExpansions => "全部版本（包括 7.x，请谨慎选择）",
        _ => "2.x 至 6.x 版本",
    };

    /// <summary>
    /// 统计给定条目涉及的源雇员集合、目标雇员集合（去重）以及是否涉及陆行鸟鞍囊。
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
