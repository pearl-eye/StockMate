using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

internal readonly record struct OrganizationSlot(LiveSlotSpec Spec, uint ItemId, bool Hq, bool Collectable)
{
    internal (int Page, int Slot) Position => (this.Spec.Page, this.Spec.Slot);
    internal bool Matches(OrganizationMoveEntry item) =>
        this.ItemId == item.ItemId && this.Hq == item.IsHq && !this.Collectable;
}

internal readonly record struct OrganizationAccess(bool Bell, bool Saddle, bool Premium)
{
    internal static OrganizationAccess For(IEnumerable<string> keys)
    {
        var access = new OrganizationAccess();
        foreach (var key in keys)
        {
            access = access.With(key);
        }

        return access;
    }

    internal OrganizationAccess With(string key) => key.Length == 0 ? this : new(
        this.Bell || !IsAnySaddleBagKey(key),
        this.Saddle || IsAnySaddleBagKey(key),
        this.Premium || IsPremiumSaddleBagKey(key));
}

/// <summary>一行预览的剩余来源与中转格独立记账。背包中同款自留堆永不作为中转目的地或来源。</summary>
internal sealed class OrganizationTransfer
{
    internal const string Bag = "";
    internal const int BagReserve = 1;

    private readonly string[] candidates;
    private int targetIndex;
    private OrganizationBlockers? blockers;

    internal OrganizationTransfer(OrganizationMoveEntry item)
    {
        this.Item = item;
        this.Source = item.SourceRetainerKey ?? Bag;
        this.candidates = item.RuleCandidateRetainerKeys
            .SkipWhile(k => k != item.TargetRetainerKey)
            .Where(k => !string.IsNullOrEmpty(k) && k != this.Source)
            .Distinct(StringComparer.Ordinal).ToArray();
        this.Remaining = item.SourceSlots.ToDictionary(s => (s.Page, s.Slot), s => s.Quantity);
    }

    internal OrganizationMoveEntry Item { get; }
    internal string Label => this.Item.DisplayName + (this.Item.IsHq ? " HQ" : string.Empty);
    internal string Source { get; }
    internal string Target => this.candidates[this.targetIndex];
    internal bool UseSaddleTransit { get; set; }
    internal bool ViaBag => this.Source != Bag
        && (this.UseSaddleTransit || !IsAnySaddleBagKey(this.Source) || !IsAnySaddleBagKey(this.Target));
    internal Dictionary<(int Page, int Slot), int> Remaining { get; }
    internal Dictionary<(int Page, int Slot), int> Transit { get; } = [];
    private HashSet<(int ContainerKey, int Slot)> ProtectedPlayerBagSlots { get; } = [];
    internal bool Skipped { get; set; }
    internal bool Done => this.Skipped || (this.Remaining.Count == 0 && this.Transit.Count == 0);
    internal bool HasBlockers => this.blockers != null;
    internal OrganizationBlockers Blockers => this.blockers ??= new();

    internal bool AdvanceTarget()
    {
        if (this.targetIndex + 1 >= this.candidates.Length)
        {
            return false;
        }

        this.targetIndex++;
        return true;
    }

    internal static bool Validate(IReadOnlyList<OrganizationMoveEntry> entries, out string reason)
    {
        var seen = new HashSet<(string, int, int)>();
        foreach (var item in entries)
        {
            var src = item.SourceRetainerKey ?? Bag;
            var dst = item.TargetRetainerKey;
            if (!item.CanExecute || string.IsNullOrEmpty(dst) || src == dst
                || !item.RuleCandidateRetainerKeys.Contains(dst)
                || (src == Bag ? InventoryScope.PlayerBag : ResolveScope(src)) != item.SourceScope
                || ResolveScope(dst) != item.TargetScope || item.ItemId == 0 || item.StackSize == 0
                || item.SourceSlots.Count == 0 || item.SourceSlots.Sum(s => (long)s.Quantity) != item.TotalQuantity
                || item.SourceSlots.Any(s => s.Page < 1 || s.Slot < 0 || s.Quantity <= 0 || s.Quantity > item.StackSize
                    || !seen.Add((src, s.Page, s.Slot))))
            {
                reason = $"{item.DisplayName} 的来源或目标无效，请重新预览。";
                return false;
            }
        }

        reason = entries.Count == 0 ? "请勾选需要搬运的物品。" : string.Empty;
        return entries.Count > 0;
    }

    internal bool MatchesSlots(OrganizationSlot[] slots, bool transit)
    {
        var expected = transit ? this.Transit : this.Remaining;
        return slots.Count(s => s.Matches(this.Item) && expected.TryGetValue(s.Position, out var n)
            && s.Spec.Quantity == n) == expected.Count;
    }

    internal StackTransferDecision Plan(OrganizationSlot[] from, OrganizationSlot[] to, bool withdraw,
        bool deposit, IReadOnlyList<OrganizationTransfer> routes)
    {
        var allowed = deposit ? this.Transit : this.Remaining;
        var sources = from.Where(s => allowed.ContainsKey(s.Position) && s.Matches(this.Item))
            .Select(s => s.Spec).ToArray();
        var empty = to.Where(s => s.ItemId == 0).Select(s => s.Spec).ToArray();
        var matches = to.Where(s => s.Matches(this.Item)).ToArray();

        // 保护原有背包物品和其他条目的中转物品。目标中尚待取出的来源格也不能被叠加。
        var protectedSlots = withdraw ? this.ProtectedPlayerBagSlots : [];
        protectedSlots.Clear();
        foreach (var slot in matches)
        {
            if (withdraw ? !this.Transit.ContainsKey(slot.Position)
                : routes.Any(r => !r.Done && r.Source == this.Target && r.Remaining.ContainsKey(slot.Position)))
            {
                protectedSlots.Add((slot.Spec.ContainerKey, slot.Spec.Slot));
            }
        }

        return StackMergePlanner.PlanNextTransferStep(sources, matches.Select(s => s.Spec).ToArray(),
            empty.Length == 0 ? null : empty[0], this.Item.StackSize, false, int.MaxValue,
            withdraw ? BagReserve : 0, empty.Length, excludedDstSlots: protectedSlots);
    }

    // 在离开目标窗口前取得真实快照。已取出的同品质物品优先占用部分堆叠，其余按整格预留。
    internal bool HasRoom(OrganizationSlot[] destination, IReadOnlyList<OrganizationTransfer> routes, int extra,
        out string reason)
    {
        var incoming = routes.Where(r => r.Target == this.Target && (r.Transit.Count > 0 || r == this))
            .GroupBy(r => (r.Item.ItemId, r.Item.IsHq));
        long free = destination.Count(s => s.ItemId == 0);
        HashSet<uint>? incomingUniqueIds = null;
        foreach (var group in incoming)
        {
            var item = group.First().Item;
            var quantity = group.Sum(r => r.Transit.Values.Sum(n => (long)n) + (r == this ? extra : 0));
            if (item.IsUnique)
            {
                incomingUniqueIds ??= [];
                if (quantity > 1 || !incomingUniqueIds.Add(item.ItemId) || destination.Any(s => s.ItemId == item.ItemId))
                {
                    reason = "仓库或待存入的物品中已有同款珍稀物品";
                    return false;
                }
            }

            var available = destination.Where(s => s.Matches(item)
                && !routes.Any(r => !r.Done && r.Source == this.Target && r.Remaining.ContainsKey(s.Position)))
                .Sum(s => Math.Max(0L, (long)item.StackSize - s.Spec.Quantity));
            free -= (Math.Max(0L, quantity - available) + item.StackSize - 1) / item.StackSize;
        }

        reason = free < 0 ? OrganizationBlockers.Full : string.Empty;
        return free >= 0;
    }
}

internal sealed record OrganizationMove(
    OrganizationTransfer Route, string From, string To, LiveSlotSpec Source, LiveSlotSpec Destination,
    DateTime SentAt, int ReturnCode, OrganizationSlot[] BeforeSource, OrganizationSlot[] BeforeDestination)
{
    internal bool Withdraw => this.To == OrganizationTransfer.Bag;
    internal bool Deposit => this.From == OrganizationTransfer.Bag && this.Route.Source != OrganizationTransfer.Bag;
    internal int Quantity => (int)Math.Min(this.Source.Quantity, (long)this.Route.Item.StackSize - this.Destination.Quantity);

    // 对比整个容器，拒绝交换、手工移位、数量不守恒和未指定格子的自动合并。
    internal bool Verified(OrganizationSlot[] from, OrganizationSlot[] to) =>
        this.IsExpected(this.BeforeSource, from, this.Source, -this.Quantity)
        && this.IsExpected(this.BeforeDestination, to, this.Destination, this.Quantity);

    // 若游戏把取出的物品叠入了自留堆，只记录已确认的增量，不再从该格发起整堆移动。
    internal bool TryIdentifyMerge(OrganizationSlot[] from, OrganizationSlot[] to, out LiveSlotSpec prior)
    {
        prior = default;
        if (!this.Withdraw || to.Length != this.BeforeDestination.Length
            || !this.IsExpected(this.BeforeSource, from, this.Source, -this.Quantity))
        {
            return false;
        }

        for (var i = 0; i < to.Length; i++)
        {
            var before = this.BeforeDestination[i];
            if (before == to[i])
            {
                continue;
            }

            prior = before.Spec;
            return before.Matches(this.Route.Item) && !this.Route.Transit.ContainsKey(before.Position)
                && this.IsExpected(this.BeforeDestination, to, prior, this.Quantity);
        }

        return false;
    }

    internal void Commit()
    {
        var remaining = this.Deposit ? this.Route.Transit : this.Route.Remaining;
        var position = (this.Source.Page, this.Source.Slot);
        if (this.Source.Quantity == this.Quantity)
        {
            remaining.Remove(position);
        }
        else
        {
            remaining[position] = this.Source.Quantity - this.Quantity;
        }

        if (this.Withdraw)
        {
            this.Route.Transit[(this.Destination.Page, this.Destination.Slot)] = this.Destination.Quantity + this.Quantity;
        }
    }

    private bool IsExpected(OrganizationSlot[] before, OrganizationSlot[] after, LiveSlotSpec slot, int delta)
    {
        if (before.Length != after.Length)
        {
            return false;
        }

        var found = false;
        for (var i = 0; i < before.Length; i++)
        {
            var expected = before[i];
            if (expected.Spec == slot)
            {
                found = true;
                var qty = slot.Quantity + delta;
                expected = new OrganizationSlot(slot with { Quantity = qty },
                    qty == 0 ? 0u : this.Route.Item.ItemId, qty > 0 && this.Route.Item.IsHq, false);
            }

            if (after[i] != expected)
            {
                return false;
            }
        }

        return found;
    }
}
