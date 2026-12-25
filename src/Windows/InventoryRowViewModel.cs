using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal enum InventorySortField
{
    RetainerOrPageOrder = 0,
    ItemName = 1,
    Importance = 2,
    Quantity = 3,
    NpcSellPrice = 4,
    MaxUsageLevel = 5,
    UsageRecipeCount = 6,
    SaveableSlots = 7,
}

internal enum RecipeFeatureFilter
{
    All = 0,
    NormalOnly = 1,
    HasMasterBook = 2,
    HasExpert = 3,
    HasMasterOrExpert = 4,
    QuestOnly = 5,
    NoRecipeUsage = 6,
}

internal enum ManualMarkFilter
{
    All = 0,
    ExcludeProtected = 1,
    ProtectedOnly = 2,
    ManualVerdictOnly = 3,
    ForceLowOnly = 4,
    ForceHighOnly = 5,
    HasNoteOnly = 6,
    UnmarkedOnly = 7,
}

internal enum StackStatusFilter
{
    All = 0,
    CanMergeAny = 1,
    CrossLocation = 2,
    SameLocation = 3,
    MixedQuality = 4,
}

internal enum QualityFilter
{
    All = 0,
    NormalOnly = 1,
    HqOnly = 2,
}

internal enum VerdictFilter
{
    All = 0,
    LowDifficulty = 1,
    HighDifficulty = 2,
    PendingReview = 3,
}

internal enum DisposalActionKind
{
    SellToNpcForGil = 0,
    Discard = 1,
}

internal sealed record InventorySlotRef(
    InventoryScope Scope,
    string? RetainerKey,
    string? RetainerName,
    int Page,
    int Slot,
    uint ItemId,
    bool IsHq,
    int Quantity);

internal sealed class InventoryRowViewModel
{
    public required string SelectionKey { get; init; }

    public required InventoryScope Scope { get; init; }

    public string? RetainerKey { get; init; }

    public string RetainerName { get; set; } = string.Empty;

    public int RetainerOrder { get; set; } = int.MaxValue;

    public required uint ItemId { get; init; }

    public string ItemName { get; set; } = string.Empty;

    public uint IconId { get; set; }

    public required bool IsHq { get; init; }

    public int TotalQuantity { get; set; }

    public uint NpcSellPrice { get; set; }

    public bool CanSellToNpc => this.NpcSellPrice > 0;

    public bool IsIndisposable { get; set; }

    public long EstimatedNpcGil => (long)this.TotalQuantity * this.NpcSellPrice;

    public int FirstPage { get; set; } = int.MaxValue;

    public DateTime LastScannedAtUtc { get; set; }

    public bool IsFreshThisSession { get; set; }

    public Dictionary<int, int> QuantityByPage { get; } = [];

    public List<InventorySlotRef> Slots { get; } = [];

    public bool IsMaterialInScope { get; set; }

    public bool IsCraftable { get; set; }

    public bool IsUnobtainable { get; set; }

    public bool IsSpecialWeapon { get; set; }

    public bool IsAutoProtectedBySpecialWeapon { get; set; }

    public string? SpecialWeaponClassificationText { get; set; }

    public bool IsProtected { get; set; }

    public ManualVerdictOverride ManualVerdict { get; set; } = ManualVerdictOverride.None;

    public string ManualNote { get; set; } = string.Empty;

    public bool HasAnyManualMark =>
        this.IsProtected
        || this.ManualVerdict != ManualVerdictOverride.None
        || !string.IsNullOrWhiteSpace(this.ManualNote);

    public bool ResolvedViaSubRecipe { get; set; }

    public string? ExclusionReason { get; set; }

    public IReadOnlyList<AcquisitionEvidence> Evidences { get; set; } = [];

    public VerdictResult Verdict { get; set; } = new(RuleVerdict.PendingReview, null, [], [], []);

    public string CompactVerdictLabel { get; set; } = "待确认";

    public string SourceSummary { get; set; } = string.Empty;

    public MaterialUsageSummary Usage { get; set; } = MaterialUsageSummary.Empty;

    public string UsageTooltip { get; set; } = string.Empty;

    public StackMergeGroup? MergeGroup { get; set; }

    public StackMergeGroup? MixedQualityGroup { get; set; }

    public int SaveableSlots => this.MergeGroup?.SaveableSlots ?? 0;

    public bool HasMixedQualitySplit => this.MixedQualityGroup is not null;

    public string FormatCompactVerdictLabel() => this.CompactVerdictLabel;

    public string DisplayName => this.ItemName.Length > 0 ? this.ItemName : $"物品 ID：{this.ItemId}";

    public string QualityLabel => this.IsHq ? "HQ" : "NQ";

    /// <summary>
    /// 重要度排序键：数值越大表示越值得保留（永久保护 > 高难度按难度分 > 待人工确认 > 低难度可精简）。
    /// </summary>
    public (int TierRank, double Score) ImportanceSortKey => this.IsProtected
        ? (3, this.Verdict.DifficultyScore ?? double.MaxValue)
        : this.Verdict.Verdict switch
        {
            RuleVerdict.LowDifficulty => (0, 0d),
            RuleVerdict.PendingReview => (1, 0d),
            RuleVerdict.HighDifficulty => (2, this.ManualVerdict == ManualVerdictOverride.ForceHighDifficulty && !this.Verdict.DifficultyScore.HasValue
                ? double.MaxValue
                : (this.Verdict.DifficultyScore ?? 0d)),
            _ => (1, 0d),
        };

    public string FormatPageSummary()
    {
        return string.Join(
            "、",
            this.QuantityByPage
                .OrderBy(static pair => pair.Key)
                .Select(static pair => $"第 {pair.Key} 页 × {pair.Value} 件"));
    }

    public string FormatLocation()
    {
        var pages = this.FormatPageSummary();
        return this.Scope == InventoryScope.Retainer
            ? $"{this.RetainerName} · {pages}"
            : pages;
    }

    public string FormatNpcPriceLabel()
    {
        return this.CanSellToNpc
            ? $"{this.NpcSellPrice.ToString("N0", CultureInfo.InvariantCulture)} Gil"
            : "无法售卖";
    }

    public static string BuildSelectionKey(InventoryScope scope, string? retainerKey, uint itemId, bool isHq)
    {
        return $"{(int)scope}|{retainerKey ?? string.Empty}|{itemId}|{(isHq ? 1 : 0)}";
    }

    public static readonly UsageExpansionBand[] AllExpansionBands =
    [
        UsageExpansionBand.Arr2x,
        UsageExpansionBand.Hw3x,
        UsageExpansionBand.Sb4x,
        UsageExpansionBand.Shb5x,
        UsageExpansionBand.Ew6x,
        UsageExpansionBand.Dt7x,
    ];

    public static bool MatchesExpansionFilter(
        MaterialUsageSummary usage,
        IReadOnlyCollection<UsageExpansionBand> selectedExpansions)
    {
        if (selectedExpansions.Count == 0)
        {
            return true;
        }

        return usage.HasUsage && selectedExpansions.Contains(usage.MaxExpansionBand);
    }

    public static bool MatchesUsageLevelRange(MaterialUsageSummary usage, int? minLevel, int? maxLevel)
    {
        if (!minLevel.HasValue && !maxLevel.HasValue)
        {
            return true;
        }

        if (!usage.HasUsage || usage.DirectMaxLevel <= 0)
        {
            return false;
        }

        if (minLevel.HasValue && usage.DirectMaxLevel < minLevel.Value)
        {
            return false;
        }

        if (maxLevel.HasValue && usage.DirectMaxLevel > maxLevel.Value)
        {
            return false;
        }

        return true;
    }

    public static bool MatchesRecipeFeatureFilter(MaterialUsageSummary usage, RecipeFeatureFilter filter) => filter switch
    {
        RecipeFeatureFilter.All => true,
        RecipeFeatureFilter.NormalOnly => usage.HasUsage && !usage.HasMasterOrExpertUsage && !usage.IsQuestOnlyUsage,
        RecipeFeatureFilter.HasMasterBook => usage.MasterBookUsageCount > 0,
        RecipeFeatureFilter.HasExpert => usage.ExpertUsageCount > 0,
        RecipeFeatureFilter.HasMasterOrExpert => usage.HasMasterOrExpertUsage,
        RecipeFeatureFilter.QuestOnly => usage.IsQuestOnlyUsage,
        RecipeFeatureFilter.NoRecipeUsage => !usage.HasUsage,
        _ => true,
    };

    public static string FormatSelectedExpansionsLabel(IReadOnlyCollection<UsageExpansionBand> selectedExpansions)
    {
        if (selectedExpansions.Count == 0 || selectedExpansions.Count == AllExpansionBands.Length)
        {
            return "全部版本";
        }

        return string.Join(
            ";",
            AllExpansionBands
                .Where(selectedExpansions.Contains)
                .Select(MaterialUsageSummary.GetExpansionShortLabel));
    }

    public static string GetRecipeFeatureFilterLabel(RecipeFeatureFilter filter) => filter switch
    {
        RecipeFeatureFilter.All => "全部特征",
        RecipeFeatureFilter.NormalOnly => "仅常规配方",
        RecipeFeatureFilter.HasMasterBook => "含秘籍配方",
        RecipeFeatureFilter.HasExpert => "含高难配方",
        RecipeFeatureFilter.HasMasterOrExpert => "含秘籍或高难配方",
        RecipeFeatureFilter.QuestOnly => "仅任务配方",
        RecipeFeatureFilter.NoRecipeUsage => "暂无制作用途",
        _ => "全部特征",
    };

    public static int? ParseOptionalLevel(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public static bool MatchesManualMarkFilter(
        bool isProtected,
        ManualVerdictOverride manualVerdict,
        string manualNote,
        ManualMarkFilter filter) => filter switch
    {
        ManualMarkFilter.All => true,
        ManualMarkFilter.ExcludeProtected => !isProtected,
        ManualMarkFilter.ProtectedOnly => isProtected,
        ManualMarkFilter.ManualVerdictOnly => manualVerdict != ManualVerdictOverride.None,
        ManualMarkFilter.ForceLowOnly => manualVerdict == ManualVerdictOverride.ForceLowDifficulty,
        ManualMarkFilter.ForceHighOnly => manualVerdict == ManualVerdictOverride.ForceHighDifficulty,
        ManualMarkFilter.HasNoteOnly => !string.IsNullOrWhiteSpace(manualNote),
        ManualMarkFilter.UnmarkedOnly => !isProtected && manualVerdict == ManualVerdictOverride.None && string.IsNullOrWhiteSpace(manualNote),
        _ => true,
    };

    public static string GetManualMarkFilterLabel(ManualMarkFilter filter) => filter switch
    {
        ManualMarkFilter.All => "全部标记",
        ManualMarkFilter.ExcludeProtected => "隐藏永久保护物品",
        ManualMarkFilter.ProtectedOnly => "仅看永久保护物品",
        ManualMarkFilter.ManualVerdictOnly => "仅看手动设置的建议",
        ManualMarkFilter.ForceLowOnly => "手动标记为可精简",
        ManualMarkFilter.ForceHighOnly => "手动标记为建议保留",
        ManualMarkFilter.HasNoteOnly => "仅看有备注的物品",
        ManualMarkFilter.UnmarkedOnly => "仅看未标记的物品",
        _ => "全部标记",
    };

    public static bool MatchesStackStatusFilter(
        StackMergeGroup? mergeGroup,
        StackMergeGroup? mixedGroup,
        StackStatusFilter filter) => filter switch
    {
        StackStatusFilter.All => true,
        StackStatusFilter.CanMergeAny => mergeGroup is { SaveableSlots: > 0 },
        StackStatusFilter.CrossLocation => mergeGroup is { IssueKind: StackAuditIssueKind.CrossLocationFragmented },
        StackStatusFilter.SameLocation => mergeGroup is { IssueKind: StackAuditIssueKind.SameLocationFragmented },
        StackStatusFilter.MixedQuality => mixedGroup is not null,
        _ => true,
    };

    public static string GetStackStatusFilterLabel(StackStatusFilter filter) => filter switch
    {
        StackStatusFilter.All => "全部物品",
        StackStatusFilter.CanMergeAny => "合并后可节省空间",
        StackStatusFilter.CrossLocation => "分散在多个存放位置",
        StackStatusFilter.SameLocation => "在同一位置分成多组",
        StackStatusFilter.MixedQuality => "同时存有 NQ 和 HQ",
        _ => "全部物品",
    };
}
