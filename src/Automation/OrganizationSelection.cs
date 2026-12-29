using System;
using System.Collections.Generic;
using StockMate.Inventory;

namespace StockMate.Automation;

/// <summary>同一登录会话内按来源、物品和品质保留取消勾选记录。预览中暂时没有的物品仍可能在库。</summary>
internal sealed class OrganizationSelection
{
    private readonly record struct Source(InventoryScope Scope, string? RetainerKey)
    {
        internal static Source From(InventoryScope scope, string? key) =>
            new(scope, scope == InventoryScope.Retainer ? key : null);

        internal bool IsReady(OrganizationPlanningContext context, IReadOnlySet<string> available) =>
            this.Scope switch
            {
                InventoryScope.PlayerBag => context.PlayerBagReady,
                InventoryScope.Retainer => this.RetainerKey != null && available.Contains(this.RetainerKey),
                _ => OrganizationStorageKeys.TryGetKeyForScope(this.Scope, out var key) && available.Contains(key),
            };
    }

    private readonly record struct Item(Source Source, uint Id, bool Hq)
    {
        internal static Item From(OrganizationMoveEntry move) =>
            new(Source.From(move.SourceScope, move.SourceRetainerKey), move.ItemId, move.IsHq);
    }

    private readonly HashSet<Item> excluded = [];
    private readonly HashSet<Item> missing = [];
    private readonly Dictionary<Source, int> pages = [];
    private string? characterKey;
    private DateTime session;

    internal long Revision { get; private set; }
    internal bool HasExclusions => this.excluded.Count != 0;

    internal bool IsCurrent(string? character, DateTime session) =>
        character != null && this.characterKey == character && this.session == session;

    internal bool UpdateSession(string character, DateTime session)
    {
        if (this.IsCurrent(character, session))
        {
            return false;
        }

        this.characterKey = character;
        this.session = session;
        this.Reset();
        return true;
    }

    internal void Reset()
    {
        if (this.HasExclusions)
        {
            this.excluded.Clear();
            this.Revision++;
        }
    }

    internal bool IsExcluded(OrganizationMoveEntry move) => this.excluded.Contains(Item.From(move));

    internal bool SetSelected(OrganizationMoveEntry move, bool selected)
    {
        var item = Item.From(move);
        if (selected ? this.excluded.Remove(item) : this.excluded.Add(item))
        {
            this.Revision++;
            return true;
        }

        return false;
    }

    // 仅在库存或仓库状态改变时核对。所选来源、规则、目标和搜索条件都不能证明物品消失。
    internal void Reconcile(CharacterInventorySnapshot snapshot, OrganizationPlanningContext context,
        IReadOnlySet<string> available)
    {
        if (!this.HasExclusions || snapshot.CharacterKey != this.characterKey)
        {
            return;
        }

        foreach (var item in this.excluded)
        {
            if (item.Source.IsReady(context, available))
            {
                this.missing.Add(item);
                this.pages.TryAdd(item.Source, 0);
            }
        }

        foreach (var page in snapshot.Containers)
        {
            if (this.missing.Count == 0)
            {
                break;
            }

            var source = Source.From(page.Scope, page.RetainerKey);
            if (!this.pages.TryGetValue(source, out var mask)
                || page.Page < 1 || page.Page > InventoryValidityEvaluator.GetExpectedPageCount(page.Scope)
                || !InventoryValidityEvaluator.IsPageFresh(page, this.session))
            {
                continue;
            }

            // 每一页必须在本次登录中确认过，重复页不能代替缺失的页。
            this.pages[source] = mask | (1 << (page.Page - 1));
            foreach (var stack in page.Items)
            {
                if (stack.Quantity > 0 && !stack.IsCollectable)
                {
                    this.missing.Remove(new Item(source, stack.ItemId, stack.IsHq));
                }
            }
        }

        foreach (var item in this.missing)
        {
            var full = (1 << InventoryValidityEvaluator.GetExpectedPageCount(item.Source.Scope)) - 1;
            if (this.pages[item.Source] == full)
            {
                this.excluded.Remove(item);
                this.Revision++;
            }
        }

        this.missing.Clear();
        this.pages.Clear();
    }

    // null 表示当前计划没有被排除的行，可以直接沿用完整计划。
    internal IReadOnlySet<string>? SelectedKeys(IReadOnlyList<OrganizationMoveEntry> moves)
    {
        if (!this.HasExclusions)
        {
            return null;
        }

        var firstExcluded = 0;
        while (firstExcluded < moves.Count && !this.IsExcluded(moves[firstExcluded]))
        {
            firstExcluded++;
        }

        if (firstExcluded == moves.Count)
        {
            return null;
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < moves.Count; i++)
        {
            if (i < firstExcluded || !this.IsExcluded(moves[i]))
            {
                selected.Add(moves[i].SelectionKey);
            }
        }

        return selected;
    }
}
