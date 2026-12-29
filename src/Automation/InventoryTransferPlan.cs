using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;

namespace StockMate.Automation;

/// <summary>点击预览时冻结一行的来源。只保留本次勾选的格子，不持有可变库存页。</summary>
internal sealed record InventoryTransferSelection(
    InventoryScope Scope,
    string? RetainerKey,
    string SourceName,
    OrganizationItemFact Item,
    bool IsHq,
    bool IsProtected,
    int Quantity,
    IReadOnlyList<(int Page, int Slot, int Quantity)> Slots)
{
    internal string SourceKey => OrganizationStorageKeys.TryGetKeyForScope(this.Scope, out var key)
        ? key : this.RetainerKey ?? OrganizationTransfer.Bag;
}

internal sealed record InventoryTransferLine(
    InventoryTransferSelection Source,
    OrganizationMoveEntry? Move,
    int MergedQuantity,
    string Reason)
{
    internal int SkippedQuantity => this.Source.Quantity - (this.Move?.TotalQuantity ?? 0);

    internal bool Matches(InventoryTransferLine other) =>
        this.Source.Scope == other.Source.Scope && this.Source.SourceKey == other.Source.SourceKey
        && this.Source.Item.ItemId == other.Source.Item.ItemId && this.Source.IsHq == other.Source.IsHq
        && this.Source.Item.StackSize == other.Source.Item.StackSize && this.Source.Item.IsUnique == other.Source.Item.IsUnique
        && this.Source.IsProtected == other.Source.IsProtected && this.Source.Quantity == other.Source.Quantity
        && this.Source.Slots.SequenceEqual(other.Source.Slots)
        && this.MergedQuantity == other.MergedQuantity && this.Reason == other.Reason
        && this.Move?.EstimatedNewTargetSlots == other.Move?.EstimatedNewTargetSlots
        && (this.Move is null || this.Move.SourceSlots.SequenceEqual(other.Move!.SourceSlots));
}

internal readonly record struct InventoryTransferStack(int Page, int Slot, uint ItemId, bool IsHq, bool Collectable, int Quantity);

/// <summary>每次确认只对当前展示的计划有效。主动刷新或重新选择目标时替换预览。</summary>
internal sealed class InventoryTransferConfirmation(InventoryTransferPlan preview)
{
    private bool consumed;

    internal InventoryTransferPlan Preview { get; } = preview;

    internal bool TryConfirm(InventoryTransferPlan current, bool busy, out string reason)
    {
        reason = this.consumed ? "本次转存已确认。"
            : busy ? "请等待当前自动任务结束。"
            : !this.Preview.Matches(current) ? "库存或勾选已变化，请核对新预览后确认。"
            : current.Moves.Count == 0 ? "没有可以转存的物品。"
            : string.Empty;
        if (reason.Length != 0)
        {
            return false;
        }

        this.consumed = true;
        return true;
    }
}

internal sealed class InventoryTransferPlan(
    string characterKey,
    DateTime session,
    OrganizationStorageTarget target,
    IReadOnlyList<InventoryTransferStack> contents,
    IReadOnlyList<InventoryTransferLine> lines)
{
    internal string CharacterKey { get; } = characterKey;
    internal DateTime Session { get; } = session;
    internal OrganizationStorageTarget Target { get; } = target;
    internal IReadOnlyList<InventoryTransferStack> Contents { get; } = contents;
    internal IReadOnlyList<InventoryTransferLine> Lines { get; } = lines;
    internal IReadOnlyList<OrganizationMoveEntry> Moves { get; } = lines.Select(l => l.Move).OfType<OrganizationMoveEntry>().ToArray();
    internal int AddedSlots { get; } = lines.Sum(l => l.Move?.EstimatedNewTargetSlots ?? 0);
    internal int MergedQuantity { get; } = lines.Sum(l => l.MergedQuantity);
    internal int Quantity { get; } = lines.Sum(l => l.Move?.TotalQuantity ?? 0);
    internal int SkippedQuantity { get; } = lines.Sum(l => l.SkippedQuantity);

    // 重新读取时间和无关仓库的变更无需再次确认。比较实际格子、容量和本次将执行的范围。
    internal bool Matches(InventoryTransferPlan other) =>
        this.CharacterKey == other.CharacterKey && this.Session == other.Session
        && this.Target.StorageKey == other.Target.StorageKey && this.Target.Scope == other.Target.Scope
        && this.Target.CanExecute == other.Target.CanExecute && this.Target.MaxSlots == other.Target.MaxSlots
        && this.Target.Name == other.Target.Name && this.Target.Comment == other.Target.Comment
        && this.Contents.SequenceEqual(other.Contents)
        && this.Lines.Count == other.Lines.Count && this.Lines.Zip(other.Lines).All(pair => pair.First.Matches(pair.Second));

    // 游戏实际打开目标时可能比缓存更新。在第一件物品离开来源前，再核对一次目标。
    internal bool MatchesLiveTarget(OrganizationSlot[] slots) =>
        slots.Length == this.Target.MaxSlots && this.Contents.SequenceEqual(
            slots.Where(s => s.ItemId != 0).Select(s => new InventoryTransferStack(
                s.Spec.Page, s.Spec.Slot, s.ItemId, s.Hq, s.Collectable, s.Spec.Quantity)));
}
