using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Rules;

namespace StockMate.Knowledge;

/// <summary>
/// 同一物品的证据、来源及商店价格一次汇总，供统计、筛选与规则判定共用。
/// </summary>
internal sealed class ItemSources
{
    private static readonly IReadOnlyList<AcquisitionSourceType>[] SingleSources =
        Array.ConvertAll(Enum.GetValues<AcquisitionSourceType>(), static type => Array.AsReadOnly(new[] { type }));

    public ItemSources(List<AcquisitionEvidence> evidences)
    {
        this.Evidences = evidences;
        if (evidences is [var only])
        {
            this.DistinctSources = SingleSources[(int)only.SourceType];
            if (only.SourceType == AcquisitionSourceType.NpcGilPurchase && only.NpcBuyUnitPrice > 0)
            {
                this.LowestNpcBuyPrice = only.NpcBuyUnitPrice;
                this.LowestNpcBuyPriceHasGate = !string.IsNullOrEmpty(only.GateNote);
            }

            return;
        }

        var distinct = new List<AcquisitionSourceType>(evidences.Count);
        foreach (var evidence in evidences)
        {
            if (!distinct.Contains(evidence.SourceType))
            {
                distinct.Add(evidence.SourceType);
            }

            if (evidence.SourceType != AcquisitionSourceType.NpcGilPurchase
                || evidence.NpcBuyUnitPrice is not uint price || price == 0)
            {
                continue;
            }

            var gated = !string.IsNullOrEmpty(evidence.GateNote);
            if (this.LowestNpcBuyPrice is null || price < this.LowestNpcBuyPrice)
            {
                this.LowestNpcBuyPrice = price;
                this.LowestNpcBuyPriceHasGate = gated;
            }
            else if (price == this.LowestNpcBuyPrice && !gated)
            {
                this.LowestNpcBuyPriceHasGate = false;
            }
        }

        this.DistinctSources = distinct;
    }

    public IReadOnlyList<AcquisitionEvidence> Evidences { get; }
    public IReadOnlyList<AcquisitionSourceType> DistinctSources { get; }
    public uint? LowestNpcBuyPrice { get; }
    public bool LowestNpcBuyPriceHasGate { get; }
}

internal sealed class RawItemEvidenceCollector
{
    private List<(string Label, bool HasGate, uint Price)>? gilShops;
    private List<(string Label, bool HasGate)>? specialCurrencies;
    private List<(string Label, EvidenceOrigin Origin)>? anytimeGatherings;
    private List<(string Label, EvidenceOrigin Origin)>? timedGatherings;
    private List<(string Label, EvidenceOrigin Origin)>? monsterDrops;
    private List<(string Label, EvidenceOrigin Origin)>? submarineAirships;
    private List<(string Label, EvidenceOrigin Origin)>? retainerVentures;
    private List<(string Label, EvidenceOrigin Origin)>? dungeonDrops;
    private List<(string Label, EvidenceOrigin Origin)>? desynthReductions;
    private List<(string Label, EvidenceOrigin Origin)>? gardenings;

    public bool HasMonsterDrop => this.monsterDrops is { Count: > 0 };

    public void AddGilShop(string label, bool hasGate, uint price) =>
        AddUnique(this.gilShops ??= new(1), (label, hasGate, price));

    public void AddSpecialCurrency(string label, bool hasGate) => AddUnique(this.specialCurrencies ??= new(1), (label, hasGate));

    public void AddAnyTimeGathering(string label, EvidenceOrigin origin = EvidenceOrigin.GameTable) =>
        AddUnique(this.anytimeGatherings ??= new(1), (label, origin));

    public void AddTimedGathering(string label, EvidenceOrigin origin = EvidenceOrigin.GameTable) =>
        AddUnique(this.timedGatherings ??= new(1), (label, origin));

    public void AddMonsterDrop(string label, EvidenceOrigin origin) => AddUnique(this.monsterDrops ??= new(1), (label, origin));

    public void AddSubmarineAirship(string label, EvidenceOrigin origin) => AddUnique(this.submarineAirships ??= new(1), (label, origin));

    public void AddRetainerVenture(string label, EvidenceOrigin origin) => AddUnique(this.retainerVentures ??= new(1), (label, origin));

    public void AddDungeonDrop(string label, EvidenceOrigin origin) => AddUnique(this.dungeonDrops ??= new(1), (label, origin));

    public void AddDesynthOrReduction(string label, EvidenceOrigin origin) => AddUnique(this.desynthReductions ??= new(1), (label, origin));

    public void AddGardening(string label, EvidenceOrigin origin) => AddUnique(this.gardenings ??= new(1), (label, origin));

    public List<AcquisitionEvidence> BuildEvidences()
    {
        var list = new List<AcquisitionEvidence>(2);

        if (this.gilShops is [var shop])
        {
            AppendShop(list, AcquisitionSourceType.NpcGilPurchase, shop.Label, shop.HasGate, shop.Price > 0 ? shop.Price : null);
        }
        else if (this.gilShops is not null)
        {
            foreach (var group in this.gilShops.GroupBy(static shop => shop.Price).OrderBy(static group => group.Key))
            {
                AppendGroupedWithGate(list, AcquisitionSourceType.NpcGilPurchase,
                    group.Select(static shop => (shop.Label, shop.HasGate)).ToList(),
                    group.Key > 0 ? group.Key : null);
            }
        }

        AppendGroupedByOrigin(list, AcquisitionSourceType.AnyTimeGathering, this.anytimeGatherings);
        AppendGroupedByOrigin(list, AcquisitionSourceType.TimedGathering, this.timedGatherings);
        AppendGroupedWithGate(list, AcquisitionSourceType.SpecialCurrencyExchange, this.specialCurrencies);
        AppendGroupedByOrigin(list, AcquisitionSourceType.MonsterDrop, this.monsterDrops);
        AppendGroupedByOrigin(list, AcquisitionSourceType.SubmarineAirship, this.submarineAirships);
        AppendGroupedByOrigin(list, AcquisitionSourceType.RetainerVenture, this.retainerVentures);
        AppendGroupedByOrigin(list, AcquisitionSourceType.DungeonDrop, this.dungeonDrops);
        AppendGroupedByOrigin(list, AcquisitionSourceType.DesynthOrReduction, this.desynthReductions);
        AppendGroupedByOrigin(list, AcquisitionSourceType.Gardening, this.gardenings);

        return list;
    }

    private static void AppendGroupedWithGate(
        List<AcquisitionEvidence> output,
        AcquisitionSourceType type,
        List<(string Label, bool HasGate)>? entries,
        uint? unitPrice = null)
    {
        if (entries is null)
        {
            return;
        }

        if (entries is [var only])
        {
            AppendShop(output, type, only.Label, only.HasGate, unitPrice);
            return;
        }

        // 优先展示无前置门槛的商店，避免被带任务门槛的同价商店挤出前几条。
        var preview = new List<string>(3);
        void AppendLabels(bool hasGate)
        {
            foreach (var entry in entries)
            {
                if (entry.HasGate == hasGate)
                {
                    preview.Add(entry.Label);
                    if (preview.Count == 3)
                    {
                        break;
                    }
                }
            }
        }

        AppendLabels(false);
        var allGated = preview.Count == 0;
        if (preview.Count < 3)
        {
            AppendLabels(true);
        }

        var detail = entries.Count > 3
            ? $"{string.Join("；", preview)} 等（共 {entries.Count} 处）"
            : string.Join("；", preview);
        AppendShop(output, type, detail, allGated, unitPrice);
    }

    private static void AppendShop(List<AcquisitionEvidence> output, AcquisitionSourceType type,
        string detail, bool allGated, uint? unitPrice)
    {
        var gateNote = allGated ? "需要完成任务、达成成就或达到指定军衔" : null;
        output.Add(new AcquisitionEvidence(type, EvidenceOrigin.GameTable, detail, gateNote, unitPrice));
    }

    private static void AppendGroupedByOrigin(
        List<AcquisitionEvidence> output,
        AcquisitionSourceType type,
        List<(string Label, EvidenceOrigin Origin)>? entries)
    {
        if (entries is null)
        {
            return;
        }

        if (entries is [var only])
        {
            output.Add(new AcquisitionEvidence(type, only.Origin, only.Label));
            return;
        }

        foreach (var group in entries.GroupBy(static e => e.Origin))
        {
            var labels = group.Select(static e => e.Label).ToList();
            var detail = labels.Count > 3
                ? $"{string.Join("；", labels.Take(3))} 等（共 {labels.Count} 处）"
                : string.Join("；", labels);
            output.Add(new AcquisitionEvidence(type, group.Key, detail));
        }
    }

    private static void AddUnique<T>(List<T> list, T value)
    {
        if (!list.Contains(value))
        {
            list.Add(value);
        }
    }
}
