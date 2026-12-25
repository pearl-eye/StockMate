using System.Collections.Generic;
using StockMate.Rules;
using StockMate.SpecialWeapons;

namespace StockMate.Knowledge;

/// <summary>
/// 单个基础物品的材料归属信息与全部已识别的获取来源证据。
/// </summary>
public sealed class ItemKnowledgeProfile
{
    public uint ItemId { get; init; }

    public bool IsRecipeIngredient { get; init; }

    public bool IsMaterialInScope { get; init; }

    public bool IsCraftable { get; init; }

    public string? ExclusionReason { get; init; }

    public IReadOnlyList<AcquisitionEvidence> Evidences { get; init; } = [];

    public uint? LowestNpcBuyPrice { get; init; }

    public bool LowestNpcBuyPriceHasGate { get; init; }

    public IReadOnlyList<AcquisitionSourceType> DistinctSources { get; init; } = [];

    public bool IsUnobtainable { get; init; }

    public string? PrimaryGreyHintTag { get; init; }

    public IReadOnlyList<string> SupplementalNotes { get; init; } = [];

    public MaterialUsageSummary Usage { get; init; } = MaterialUsageSummary.Empty;

    public SpecialWeaponClassification? SpecialWeapon { get; init; }

    public bool IsSpecialWeapon => this.SpecialWeapon is not null;
}
