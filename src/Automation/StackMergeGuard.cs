using System;
using System.Collections.Generic;
using System.Linq;

namespace StockMate.Automation;

internal enum MergeCheck { Waiting, Invalid, Verified }

internal sealed record StackMergeMove(string From, string To, bool Hq, OrganizationSlot[] BeforeSource,
    OrganizationSlot[] BeforeDestination, LiveSlotSpec Source, LiveSlotSpec Destination)
{
    internal int Quantity(uint size) => (int)Math.Min(this.Source.Quantity, (long)size - this.Destination.Quantity);
}

/// <summary>每种物品一份。只有完整核验后的移动和降质才能改变预期位置；不从实时库存补充授权。</summary>
internal sealed class StackMergeGuard
{
    private readonly Dictionary<(string Storage, int Page, int Slot), MergeStack> expected;
    private readonly Dictionary<(int Page, int Slot), string> origins = [];
    private readonly Dictionary<(int Page, int Slot), string> transit = [];

    internal IEnumerable<string> TransitSources => this.transit.Values.Distinct();

    internal StackMergeGuard(StackMergeLine line)
    {
        this.Line = line;
        this.expected = line.Stacks.ToDictionary(s => (s.Storage, s.Page, s.Slot));
        foreach (var (stack, source) in line.Stacks.Where(s => s.Allowed > 0).Zip(line.Sources))
            if (stack.Storage.Length == 0) this.origins[(stack.Page, stack.Slot)] = source;
    }

    internal StackMergeLine Line { get; }
    internal int Lowered { get; private set; }
    internal string? Inspection { get; private set; }
    internal MergeStack? RedirectedSource { get; private set; }
    private uint Id => this.Line.Request.ItemId;
    private uint Size => this.Line.Request.StackSize;

    internal static bool MatchesPrompt(uint issuedId, LiveSlotSpec slot, uint addonId, uint blockingId,
        int dialogType, int inventory, int index, string text) =>
        issuedId != 0 && addonId == issuedId && blockingId == issuedId && dialogType == 2
        && inventory == slot.ContainerKey && index == slot.Slot
        && text.Contains("品质", StringComparison.Ordinal) && text.Contains("降低", StringComparison.Ordinal)
        && !text.Contains("丢弃", StringComparison.Ordinal) && !text.Contains("出售", StringComparison.Ordinal)
        && !text.Contains("分解", StringComparison.Ordinal) && !text.Contains("市场", StringComparison.Ordinal)
        && !text.Contains("回购", StringComparison.Ordinal) && !text.Contains("售卖", StringComparison.Ordinal)
        && !text.Contains("扔", StringComparison.Ordinal);

    internal bool HasHqAt(string key) => this.expected.Values.Any(s => s.Storage == key && s.Allowed > 0);

    internal bool HasUnretrievedNq => this.expected.Values.Any(s => !s.Hq && s.Included
        && s.Storage.Length > 0 && s.Storage != this.Line.Target);

    internal bool Matches(string storage, OrganizationSlot[] actual)
    {
        var count = 0;
        foreach (var slot in actual)
        {
            if (slot.ItemId != this.Id) continue;
            if (!this.expected.TryGetValue((storage, slot.Spec.Page, slot.Spec.Slot), out var saved)
                || saved.Quantity != slot.Spec.Quantity || saved.Hq != slot.Hq || saved.Collectable != slot.Collectable)
                return false;
            count++;
        }
        return count == this.expected.Values.Count(s => s.Storage == storage);
    }

    internal LiveSlotSpec[] Candidates(string storage, bool hq, OrganizationSlot[] live) =>
        live.Where(s => s.ItemId == this.Id && s.Hq == hq && !s.Collectable && this.Included(storage, s.Spec, hq))
            .Select(s => s.Spec).ToArray();

    private bool Included(string key, LiveSlotSpec spec, bool hq) =>
        this.expected.TryGetValue((key, spec.Page, spec.Slot), out var entry) && entry.Included
        && !entry.Collectable && entry.Hq == hq && entry.Quantity == spec.Quantity;

    internal StackTransferDecision Plan(string from, string to, bool hq, OrganizationSlot[] src,
        OrganizationSlot[] dst, int limit, int reserve)
    {
        var sources = this.Candidates(from, hq, src);
        if (from == to)
        {
            var intra = StackMergePlanner.PlanNextIntraScopeMerge(sources, this.Size);
            return intra is { } pair ? StackTransferDecision.Move(pair.Source, pair.Destination) : StackTransferDecision.Done;
        }
        // HQ 取回一律指定空格，始终保留背包余量，不主动叠入现有物品。
        var empty = dst.Where(s => s.ItemId == 0).Select(s => s.Spec).ToArray();
        return StackMergePlanner.PlanNextTransferStep(sources, hq ? [] : this.Candidates(to, false, dst),
            empty.Length == 0 ? null : empty[0], this.Size, hq, limit, reserve, empty.Length);
    }

    internal MergeCheck VerifyMove(StackMergeMove move, OrganizationSlot[]? src, OrganizationSlot[]? dst, out string detail)
    {
        detail = "移动前后的物品格位或数量不符。";
        var same = move.From == move.To;
        var amount = move.Quantity(this.Size);
        if (amount <= 0 || !this.Matches(move.From, move.BeforeSource) || !this.Matches(move.To, move.BeforeDestination)
            || !this.Included(move.From, move.Source, move.Hq) || move.Hq && amount != move.Source.Quantity
            || move.Destination.Quantity > 0 && !this.Included(move.To, move.Destination, move.Hq))
            return MergeCheck.Invalid;

        var end = move.Destination;
        var removed = src == null ? MergeCheck.Waiting
            : this.CheckDelta(move.BeforeSource, src, move.Source, -amount, move.Hq, same ? end : null);
        if (removed == MergeCheck.Invalid) return removed;
        if (dst == null) return MergeCheck.Waiting;
        var added = same ? removed : this.CheckDelta(move.BeforeDestination, dst, end, amount, move.Hq, null);
        if (added == MergeCheck.Invalid && move.Hq && move.To.Length == 0 && removed == MergeCheck.Verified)
        {
            // 游戏把整组自动叠入另一个格子：只接受唯一、完全由已授权 HQ 组成的未满组。
            var prior = this.SingleMergeTarget(move.BeforeDestination, dst, amount);
            if (prior == null) return MergeCheck.Invalid;
            end = prior.Value;
            if (!this.Included(move.To, end, true) || end.Quantity + amount >= this.Size)
            {
                var origin = this.expected[(move.From, move.Source.Page, move.Source.Slot)];
                this.RedirectedSource = origin;
                detail = $"来源：{this.Source(origin)}。背包第 {end.Page} 页第 {end.Slot + 1} 格原有 HQ {end.Quantity} 件，取回 {amount} 件后共 {end.Quantity + amount} 件，无法整组降质。";
                this.Inspection = detail;
                return MergeCheck.Invalid;
            }
            added = MergeCheck.Verified;
        }
        if (added == MergeCheck.Invalid) return added;
        if (removed != MergeCheck.Verified || added != MergeCheck.Verified) return MergeCheck.Waiting;
        this.Commit(move, end, amount);
        return MergeCheck.Verified;
    }

    private LiveSlotSpec? SingleMergeTarget(OrganizationSlot[] before, OrganizationSlot[] after, int amount)
    {
        if (before.Length != after.Length) return null;
        for (var i = 0; i < before.Length; i++)
        {
            var slot = before[i];
            if (slot == after[i]) continue;
            return slot.ItemId == this.Id && slot.Hq && !slot.Collectable
                && this.CheckDelta(before, after, slot.Spec, amount, true, null) == MergeCheck.Verified ? slot.Spec : null;
        }
        return null;
    }

    private MergeCheck CheckDelta(OrganizationSlot[] before, OrganizationSlot[] after, LiveSlotSpec changed,
        int delta, bool hq, LiveSlotSpec? intraDestination)
    {
        if (before.Length != after.Length) return MergeCheck.Invalid;
        var verified = 0;
        for (var i = 0; i < before.Length; i++)
        {
            var prior = before[i];
            var current = after[i];
            if (prior == current) continue;
            var add = prior.Spec == changed ? delta : prior.Spec == intraDestination ? -delta : 0;
            var qty = prior.Spec.Quantity + add;
            if (add == 0 || qty < 0 || qty > this.Size
                || current != new OrganizationSlot(prior.Spec with { Quantity = qty }, qty == 0 ? 0u : this.Id, qty > 0 && hq, false))
                return MergeCheck.Invalid;
            verified++;
        }
        return verified == (intraDestination == null ? 1 : 2) ? MergeCheck.Verified : MergeCheck.Waiting;
    }

    private void Commit(StackMergeMove move, LiveSlotSpec end, int amount)
    {
        var src = move.Source;
        var key = (move.From, src.Page, src.Slot);
        var prior = this.expected[key];
        if (src.Quantity == amount) this.expected.Remove(key);
        else this.expected[key] = prior with { Quantity = src.Quantity - amount };
        this.expected[(move.To, end.Page, end.Slot)] = new(move.To, end.Page, end.Slot, move.Hq,
            end.Quantity + amount, false, true);
        if (move.Hq)
        {
            var pos = (end.Page, end.Slot);
            this.transit[pos] = move.From;
            var source = this.Source(prior);
            this.origins[pos] = this.origins.TryGetValue(pos, out var held) ? $"{held}；{source}" : source;
        }
    }

    private string Source(MergeStack stack) => this.Line.Stacks.Where(s => s.Allowed > 0).Zip(this.Line.Sources)
        .First(pair => pair.First == stack).Second;

    internal MergeCheck VerifyLower(OrganizationSlot[] before, OrganizationSlot[] after, LiveSlotSpec target)
    {
        if (before.Length != after.Length || !this.Matches("", before) || !this.Included("", target, true)
            || target.Quantity >= this.Size || this.Lowered + target.Quantity > this.Line.PlannedQuantity)
            return MergeCheck.Invalid;
        var removed = false;
        var gain = 0L;
        var changes = new List<MergeStack>();
        for (var i = 0; i < before.Length; i++)
        {
            var prior = before[i];
            var current = after[i];
            if (prior == current) continue;
            var spec = current.Spec;
            var original = prior.Spec == target;
            if (spec with { Quantity = prior.Spec.Quantity } != prior.Spec || current.Hq || current.Collectable
                || spec.Quantity > this.Size || spec.Quantity < 0
                || (spec.Quantity == 0 ? current.ItemId != 0 : current.ItemId != this.Id)) return MergeCheck.Invalid;
            if (original) removed = true;
            else if (prior.ItemId != this.Id || prior.Hq || prior.Collectable || spec.Quantity <= prior.Spec.Quantity)
                return MergeCheck.Invalid;
            var included = original || this.Included("", prior.Spec, false);
            gain += spec.Quantity - (original ? 0 : prior.Spec.Quantity);
            changes.Add(new("", spec.Page, spec.Slot, false, spec.Quantity, false, included));
        }
        if (gain > target.Quantity) return MergeCheck.Invalid;
        if (!removed || gain != target.Quantity) return MergeCheck.Waiting;
        foreach (var entry in changes)
        {
            var key = ("", entry.Page, entry.Slot);
            if (entry.Quantity == 0) this.expected.Remove(key);
            else this.expected[key] = entry;
        }
        if (changes.Any(s => !s.Included))
        {
            var origin = this.origins[(target.Page, target.Slot)];
            var slots = changes.Where(s => !s.Included).Select(s => $"第 {s.Page} 页第 {s.Slot + 1} 格，现有 NQ {s.Quantity} 件");
            this.Inspection = $"来源：{origin}。降质后并入背包自留堆（{string.Join("；", slots)}），请手动核对。";
        }
        this.transit.Remove((target.Page, target.Slot));
        this.origins.Remove((target.Page, target.Slot));
        this.Lowered += target.Quantity;
        return MergeCheck.Verified;
    }

    internal IEnumerable<string> Remaining(bool pendingDeposit)
    {
        var label = this.Line.Request.ItemName;
        if (this.Inspection != null) yield return $"{label}：{this.Inspection}";
        foreach (var stack in this.expected.Values.Where(s => s.Included))
        {
            if (stack.Storage.Length == 0 && (stack.Hq || pendingDeposit))
            {
                var source = stack.Hq && this.origins.TryGetValue((stack.Page, stack.Slot), out var origin)
                    ? $"（来源：{origin}）" : string.Empty;
                yield return $"{label} {(stack.Hq ? "HQ" : "NQ")}：背包第 {stack.Page} 页第 {stack.Slot + 1} 格 {stack.Quantity} 件{source}，请核对。";
            }
            else if (stack.Hq && stack != this.RedirectedSource) yield return $"{label} HQ 待核对：{this.Source(stack)}";
            else if (!stack.Hq && stack.Storage != this.Line.Target && stack.Storage.Length > 0)
            {
                var location = this.Line.Request.KnownLocations.First(l => StackMergePlan.Key(l.Scope, l.RetainerKey) == stack.Storage);
                yield return $"{label} NQ 未取回：{location.BaseLocationName}第 {stack.Page} 页第 {stack.Slot + 1} 格 {stack.Quantity} 件。";
            }
        }
    }
}
