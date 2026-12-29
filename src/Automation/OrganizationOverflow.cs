using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Rules;
using static StockMate.Automation.RetainerOrganizationPlanner;

namespace StockMate.Automation;

/// <summary>只在真实分配完成后试算。每个来源格只能交给一个仓库，所有来源共用该仓库的预留记录。</summary>
internal sealed class OrganizationOverflow(PlayerState player, IReadOnlyDictionary<string, StorageSimState> storage)
{
    private readonly Dictionary<StorageSimState, Warehouse> warehouses = [];
    private readonly Dictionary<(string Rule, uint Item, bool Hq), long> additionalRoom = [];

    internal Dictionary<string, int> ByRule { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, int> AdditionalByRule { get; } = new(StringComparer.Ordinal);

    internal int Count(StorageSimState storage) => this.warehouses.GetValueOrDefault(storage)?.Cleared ?? 0;

    internal void Summarize()
    {
        foreach (var warehouse in this.warehouses.Values)
        {
            warehouse.Summarize(this.ByRule);
        }
    }

    internal Shortage Estimate(SourceGroup group, RetainerOrganizationRule rule)
    {
        var result = new Shortage();
        var blockers = result.Blockers;
        var fact = group.Fact;
        var stackSize = fact.IsUnique ? 1u : Math.Max(1u, fact.StackSize);
        var slots = new int[group.Slots.Count];
        var remaining = 0;
        for (var i = 0; i < slots.Length; i++)
        {
            var quantity = group.Slots[i].Quantity;
            if (quantity > stackSize)
            {
                blockers.Add(group.Source?.Target.Name ?? "玩家背包", "物品数量超过堆叠上限，请刷新库存");
                continue;
            }

            slots[i] = quantity;
            remaining += quantity;
        }

        var hasCapacityTarget = false;
        foreach (var key in rule.AssignedRetainerKeys.Distinct(StringComparer.Ordinal))
        {
            if (!storage.TryGetValue(key, out var target))
            {
                blockers.Add(OrganizationStorageKeys.GetDisplayName(key, "未找到的雇员"), "仓库不可用，请检查分仓规则");
                continue;
            }

            var name = target.Target.Name;
            var issue = !target.Target.CanExecute ? target.Target.UnavailableReason
                : target.HasUniqueConflict(fact) ? OrganizationBlockers.Unique
                : player.CheckRoute(group, target);
            if (issue.Length > 0)
            {
                blockers.Add(name, issue);
                continue;
            }

            if (remaining == 0)
            {
                continue;
            }

            if (!this.warehouses.TryGetValue(target, out var warehouse))
            {
                this.warehouses[target] = warehouse = new Warehouse(target);
            }

            if (fact.IsUnique && warehouse.HasReservedUnique(fact.ItemId))
            {
                blockers.Add(name, "已为另一件同款珍稀物品预留位置，请改存其他仓库");
                continue;
            }

            var received = warehouse.Reserve(group, slots, stackSize, out var stack);
            if (received > 0 || stack.Cleared > 0)
            {
                result.Targets.Add((name, stack, received));
            }
            else
            {
                blockers.Add(name, "没有足够的格子可腾出");
            }

            if (received > 0)
            {
                stack.RuleId = rule.RuleId;
                stack.Sources++;
                remaining -= received;
                if (fact.IsUnique && remaining > 0)
                {
                    blockers.Add(name, "同款珍稀物品只能存入一件");
                }
            }

            hasCapacityTarget |= received == 0 || !fact.IsUnique;
        }

        if (remaining > 0 && hasCapacityTarget)
        {
            var key = (rule.RuleId, fact.ItemId, group.IsHq);
            var room = this.additionalRoom.GetValueOrDefault(key);
            var added = StackFragmentationAnalyzer.CalcMinSlots((int)Math.Max(0, remaining - room), stackSize);
            this.additionalRoom[key] = room + added * (long)stackSize - remaining;
            this.AdditionalByRule[rule.RuleId] = this.AdditionalByRule.GetValueOrDefault(rule.RuleId) + added;
            result.Additional = $"还有 {remaining} 件无法放入当前仓库，请为本规则添加目标仓库"
                + (fact.IsUnique ? "，每个仓库只能接收一件同款珍稀物品" : string.Empty);
        }

        return result;
    }

    // 多个来源可共用一个预留堆叠。等仓库完成统计后，各条提示才读取同款合计的腾格数。
    internal sealed class Shortage
    {
        internal OrganizationBlockers Blockers { get; } = new();
        internal List<(string Name, Reservation Stack, int Received)> Targets { get; } = [];
        internal string? Additional { get; set; }
        internal OrganizationMoveEffect Effect => this.Targets.Count > 0 || this.Additional != null
            ? OrganizationMoveEffect.TargetPoolFull : OrganizationMoveEffect.Blocked;

        internal string Format()
        {
            var reasons = this.Blockers.ToString();
            if (this.Effect == OrganizationMoveEffect.Blocked)
            {
                return reasons;
            }

            var parts = new List<string>(this.Targets.Count + 2);
            if (reasons.Length > 0)
            {
                parts.Add(reasons);
            }

            foreach (var (name, stack, received) in this.Targets)
            {
                var shared = stack.Sources > 1 ? "同款合计需" : "请";
                parts.Add(received == 0
                    ? $"【{name}】同款已计划腾出 {stack.Cleared} 格，仍放不下剩余整组物品"
                    : $"【{name}】空间不足，{shared}腾出 {stack.Cleared} 格，可接收本项 {received} 件");
            }

            if (this.Additional != null)
            {
                parts.Add(this.Additional);
            }

            return string.Join("。", parts);
        }
    }

    // 真实合并优先填满数量最大的堆叠。已接收物品的原格和实际新增的格子都不能腾空。
    internal sealed class StackSpace
    {
        private List<long>? original;
        private long received;

        internal long Room { get; private set; }

        internal void AddOriginal(long room)
        {
            (this.original ??= []).Add(room);
            this.Room += room;
        }

        internal void Receive(int quantity, long newSpace)
        {
            this.Room += newSpace - quantity;
            this.received += quantity;
        }

        internal Reservation Snapshot(ref int available)
        {
            if (this.original == null)
            {
                return new Reservation(this.Room, []);
            }

            var spaces = this.original.ToArray();
            Array.Sort(spaces);
            var pending = this.received;
            var used = 0;
            while (pending > 0 && used < spaces.Length)
            {
                pending -= spaces[used++];
            }

            available -= used;
            var fixedRoom = this.Room;
            for (var i = used; i < spaces.Length; i++)
            {
                fixedRoom -= spaces[i];
            }

            return new Reservation(fixedRoom, spaces[used..]);
        }
    }

    private sealed class Warehouse
    {
        private readonly Dictionary<(uint Item, bool Hq), Reservation> stacks = [];
        private HashSet<uint>? unique;
        private int available;

        internal Warehouse(StorageSimState target)
        {
            this.available = Math.Min(target.CurrentUsedSlots - target.OutboundSlots,
                target.Target.MaxSlots - target.InboundNewSlots);
            foreach (var (key, space) in target.Stacks)
            {
                this.stacks[key] = space.Snapshot(ref this.available);
            }

            this.available = Math.Max(0, this.available);
        }

        internal int Cleared { get; private set; }
        internal bool HasReservedUnique(uint itemId) => this.unique?.Contains(itemId) == true;

        internal int Reserve(SourceGroup group, int[] slots, uint stackSize, out Reservation stack)
        {
            var key = (group.Fact.ItemId, group.IsHq);
            if (!this.stacks.TryGetValue(key, out var existing))
            {
                this.stacks[key] = existing = new Reservation(0, []);
            }

            stack = existing;
            var received = 0;
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i] == 0 || !stack.TryReserve(slots[i], stackSize, ref this.available))
                {
                    continue;
                }

                received += slots[i];
                slots[i] = 0;
                if (group.Fact.IsUnique)
                {
                    (this.unique ??= []).Add(group.Fact.ItemId);
                    break;
                }
            }

            return received;
        }

        internal void Summarize(Dictionary<string, int> byRule)
        {
            foreach (var stack in this.stacks.Values)
            {
                if (stack.RuleId is not { } ruleId)
                {
                    continue;
                }

                stack.KeepPartialStacks(ref this.available);
                this.Cleared += stack.Cleared;
                byRule[ruleId] = byRule.GetValueOrDefault(ruleId) + stack.Cleared;
            }
        }
    }

    internal sealed class Reservation(long room, long[] partials)
    {
        private uint stackSize;
        internal string? RuleId { get; set; }
        internal int Sources { get; set; }
        internal int Cleared { get; private set; }

        internal bool TryReserve(int quantity, uint stackSize, ref int available)
        {
            // 先确认整组物品能否放入。保留原有半满格的决定延后，防止抢占其他物品必需的格子。
            if (quantity > room)
            {
                if (available == 0)
                {
                    return false;
                }

                available--;
                this.Cleared++;
                room += stackSize;
            }

            this.stackSize = stackSize;
            room -= quantity;
            return true;
        }

        internal void KeepPartialStacks(ref int available)
        {
            // 从余量最大的原格开始尝试。保留 n 个原格替代 1 个腾空格，需要额外占用 n-1 格。
            var extra = 0;
            for (var i = partials.Length - 1; i >= 0 && this.Cleared > 0; i--)
            {
                room += partials[i];
                if (room >= this.stackSize)
                {
                    this.Cleared--;
                    room -= this.stackSize;
                    available -= extra;
                    extra = 0;
                }
                else if (++extra > available)
                {
                    break;
                }
            }
        }
    }
}
