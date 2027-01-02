using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Linq;
using System.Threading;
using StockMate.Inventory;
using StockMate.Knowledge;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.Automation;

internal readonly record struct StackMergePolicy(ItemMetadata Metadata, UsageExpansionBand? Band, bool Protected)
{
    internal bool Allows(uint id, uint stackSize, LowerQualityExpansionScope scope, out string reason)
    {
        if (id <= 19 || stackSize <= 1 || stackSize > int.MaxValue || this.Metadata.ItemId != id
            || this.Metadata.StackSize != stackSize || this.Metadata.IsAlwaysCollectable
            || this.Metadata.IsIndisposable || this.Metadata.IsUnique)
        {
            reason = "物品信息不完整或该物品不允许降低品质。";
            return false;
        }

        return StackMergePlanner.IsEligibleForLowerQuality(this.Band.GetValueOrDefault(), scope,
            this.Protected, this.Band.HasValue, out reason);
    }
}

// 仓库键沿用分仓标识：空串为背包，鞍囊为两个保留键，雇员为匿名键。页码从 1、格位从 0 开始。
internal readonly record struct MergeStack(string Storage, int Page, int Slot, bool Hq, int Quantity,
    bool Collectable, bool Included)
{
    internal InventoryScope Scope => this.Storage.Length == 0 ? InventoryScope.PlayerBag : ResolveScope(this.Storage);
    internal int Allowed => this.Included && this.Hq ? this.Quantity : 0;
}

internal sealed class StackMergeLine
{
    internal StackMergeLine(StackMergeItemRequest request, StackMergePolicy policy, StackMergeMode mode,
        IReadOnlyList<MergeStack> stacks, InventoryLiveContext context)
    {
        this.Stacks = stacks;
        this.Policy = policy;
        var hq = stacks.Where(s => s.Hq).ToArray();
        var planned = hq.Where(s => s.Included).ToArray();
        this.TotalHq = hq.Sum(s => s.Quantity);
        this.FullHq = hq.Where(s => !s.Collectable && s.Quantity == request.StackSize).Sum(s => s.Quantity);
        this.CollectableHq = hq.Where(s => s.Collectable).Sum(s => s.Quantity);
        this.PlannedQuantity = planned.Sum(s => s.Allowed);
        this.NqQuantity = stacks.Where(s => !s.Hq && !s.Collectable).Sum(s => s.Quantity);
        this.Sources = Array.AsReadOnly(planned.Select(s =>
        {
            var label = s.Scope == InventoryScope.Retainer ? $"雇员「{context.LiveRetainers![s.Storage].Name}」" : InventoryKeys.GetScopeTitle(s.Scope);
            return $"{label} 第 {s.Page} 页第 {s.Slot + 1} 格：{s.Quantity} 件";
        }).ToArray());
        var retrieve = mode == StackMergeMode.RetrieveToBagOnly;
        this.Destination = retrieve ? "背包（仅取回）" : request.Target.DisplayName;
        this.Target = StackMergePlan.Key(request.Target.Scope, request.Target.RetainerKey);
        // 仅取回时，目标仓库已有的 NQ 只在仓库内合并，不与背包中的 NQ 共用余量。
        this.SavedSlots = stacks.Where(s => s.Included)
            .GroupBy(s => retrieve && !s.Hq && s.Storage == this.Target && this.Target.Length != 0)
            .Sum(g => g.Count() - StackFragmentationAnalyzer.CalcMinSlots(g.Sum(s => s.Quantity), request.StackSize));
        this.Request = request with { EstimatedSaveableSlots = this.SavedSlots };
    }

    internal StackMergeItemRequest Request { get; }
    internal StackMergePolicy Policy { get; }
    internal UsageExpansionBand Band => this.Policy.Band!.Value;
    internal uint IconId => this.Policy.Metadata.IconId;
    internal IReadOnlyList<MergeStack> Stacks { get; }
    internal IReadOnlyList<string> Sources { get; }
    internal string Destination { get; }
    internal string Target { get; }
    internal int SavedSlots { get; }
    internal int NqQuantity { get; }
    internal int TotalHq { get; }
    internal int PlannedQuantity { get; }
    internal int PlannedStacks => this.Sources.Count;
    internal int FullHq { get; }
    internal int CollectableHq { get; }
    internal int ExcludedBagHq => this.TotalHq - this.PlannedQuantity - this.FullHq - this.CollectableHq;
}

/// <summary>预览与执行共用一份只读清单；库存对象和选择列表只在创建过程中使用。</summary>
internal sealed class StackMergePlan
{
    private StackMergePlan(OrganizationSession session, long revision, StackMergeMode mode,
        LowerQualityExpansionScope scope, List<StackMergeItemRequest> requests, Dictionary<uint, StackMergeLine> lines)
    {
        this.Session = session;
        this.Revision = revision;
        this.Mode = mode;
        this.Scope = scope;
        this.Requests = requests.AsReadOnly();
        this.Lines = lines.ToFrozenDictionary();
        this.Storages = lines.Values.SelectMany(line => line.Stacks.Select(s => s.Storage).Append(line.Target))
            .Append("").ToFrozenSet(StringComparer.Ordinal);
    }

    internal OrganizationSession Session { get; }
    internal long Revision { get; }
    internal StackMergeMode Mode { get; }
    internal LowerQualityExpansionScope Scope { get; }
    internal IReadOnlyList<StackMergeItemRequest> Requests { get; }
    internal IReadOnlyDictionary<uint, StackMergeLine> Lines { get; }
    internal IReadOnlySet<string> Storages { get; }

    internal static string Key(InventoryScope scope, string? retainerKey) =>
        TryGetKeyForScope(scope, out var key) ? key : scope == InventoryScope.Retainer ? retainerKey ?? string.Empty : string.Empty;

    internal static bool TryCreate(OrganizationSession owner, long revision, StackMergeMode mode,
        LowerQualityExpansionScope scope, IReadOnlyList<StackMergeItemRequest> selection,
        CharacterInventorySnapshot? snapshot, InventoryLiveContext context, Func<uint, StackMergePolicy> policy,
        Func<string, bool> verifiedRetainer, Func<InventoryScope, bool> verifiedLocal,
        out StackMergePlan? plan, out string reason)
    {
        plan = null;
        reason = "角色、登录状态或合并选择已变化，请重新核对清单。";
        if (snapshot == null || context.SessionStartedAtUtc is not { } login || login == default
            || !owner.Matches(new(snapshot.CharacterKey, login)) || !Enum.IsDefined(mode)) return false;

        var lines = new Dictionary<uint, StackMergeLine>();
        var frozen = new List<StackMergeItemRequest>();
        var pages = new Dictionary<string, StoragePages>();
        foreach (var original in selection)
        {
            var request = original with { KnownLocations = Array.AsReadOnly(original.KnownLocations.ToArray()) };
            if (!request.LowerQualityToNq)
            {
                frozen.Add(request);
                continue;
            }

            var fact = policy(request.ItemId);
            if (!fact.Allows(request.ItemId, request.StackSize, scope, out reason)) return false;
            if (!TryGetStacks(request, snapshot, context, pages, verifiedRetainer, verifiedLocal, out var stacks, out reason))
                return false;
            var line = new StackMergeLine(request, fact, mode, stacks, context);
            if (line.PlannedQuantity == 0 || request.IsHq || !lines.TryAdd(request.ItemId, line))
            {
                reason = $"{request.ItemName} 没有可降质的零散 HQ，或清单存在重复，请重新勾选。";
                return false;
            }
            frozen.Add(line.Request);
        }

        if (lines.Count == 0 || frozen.Any(r => !r.LowerQualityToNq && lines.ContainsKey(r.ItemId)))
        {
            reason = "降质清单为空或与同品质合并重复，请重新勾选。";
            return false;
        }
        plan = new(owner, revision, mode, scope, frozen, lines);
        reason = string.Empty;
        return true;
    }

    private static bool TryGetStacks(StackMergeItemRequest request, CharacterInventorySnapshot snapshot,
        InventoryLiveContext context, Dictionary<string, StoragePages> cache, Func<string, bool> verifiedRetainer,
        Func<InventoryScope, bool> verifiedLocal, out IReadOnlyList<MergeStack> stacks, out string reason)
    {
        var list = new List<MergeStack>();
        stacks = list.AsReadOnly();
        var places = request.KnownLocations.Select(l => (l.Scope, l.RetainerKey))
            .Append((request.Target.Scope, request.Target.RetainerKey)).Append((InventoryScope.PlayerBag, (string?)null));
        foreach (var (scope, retainer) in places.Distinct())
        {
            var key = Key(scope, retainer);
            var status = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, scope, retainer, context);
            reason = scope == InventoryScope.Retainer
                ? $"雇员「{status.DisplayName}」的库存尚未核实，请重新扫描雇员仓库。"
                : $"{status.DisplayName}库存尚未核实，请刷新背包及鞍囊库存。";
            if (!status.IsScannedThisSession || !Enum.IsDefined(scope)
                || (scope == InventoryScope.Retainer ? !context.RetainerListComplete || IsAnySaddleBagKey(key)
                    || !verifiedRetainer(key) : !verifiedLocal(scope) || !string.IsNullOrEmpty(retainer))) return false;
            if (!cache.TryGetValue(key, out var pages))
                cache[key] = pages = new StoragePages(snapshot, key, context.SessionStartedAtUtc!.Value);
            if (!pages.IsCurrent) return false;
            if (scope == InventoryScope.Retainer && context.LiveRetainers![key].ExpectedItemCount != pages.Slots.Count)
                return false;
            foreach (var (pos, item) in pages.Slots.OrderBy(p => p.Key))
            {
                if (item.ItemId != request.ItemId) continue;
                if (item.Quantity > request.StackSize) return false;
                var include = !item.IsCollectable && item.Quantity < request.StackSize
                    && (scope != InventoryScope.PlayerBag || request.IncludePlayerBagPartials);
                list.Add(new(key, pos.Page, pos.Slot, item.IsHq, item.Quantity, item.IsCollectable, include));
            }
        }
        if (!MatchesAnalysis(request, list))
        {
            reason = $"{request.ItemName} 的库存分布已变化，请刷新后重新核对。";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private static bool MatchesAnalysis(StackMergeItemRequest request, List<MergeStack> stacks)
    {
        var groups = stacks.Where(s => !s.Collectable).GroupBy(s => (s.Storage, s.Hq))
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Quantity: g.Sum(s => s.Quantity)));
        return request.KnownLocations.All(l => l.QualitySuffix is { } hq
            && groups.Remove((Key(l.Scope, l.RetainerKey), hq), out var totals)
            && totals == (l.SlotCount, l.TotalQuantity)) && groups.Count == 0;
    }

    internal bool Matches(StackMergePlan other) => this.Session.Matches(other.Session)
        && this.Revision == other.Revision && this.Mode == other.Mode && this.Scope == other.Scope
        && this.Requests.Count == other.Requests.Count && this.Lines.Count == other.Lines.Count
        && this.Requests.Zip(other.Requests).All(pair =>
            pair.First == pair.Second with { KnownLocations = pair.First.KnownLocations }
            && pair.First.KnownLocations.SequenceEqual(pair.Second.KnownLocations))
        && this.Lines.All(pair => other.Lines.TryGetValue(pair.Key, out var current)
            && pair.Value.Policy == current.Policy && pair.Value.Sources.SequenceEqual(current.Sources)
            && pair.Value.Stacks.SequenceEqual(current.Stacks));
}

internal sealed class StackMergeConfirmation(StackMergePlan plan, uint territory = 0)
{
    private int closed;
    internal StackMergePlan Plan { get; } = plan;
    internal uint Territory { get; } = territory;
    internal bool IsOpen => Volatile.Read(ref this.closed) == 0;
    internal void Cancel() => Interlocked.Exchange(ref this.closed, 1);
    internal bool TryConsume(StackMergePlan current) => Interlocked.Exchange(ref this.closed, 1) == 0 && this.Plan.Matches(current);
}
