using System;
using System.Collections.Generic;

namespace StockMate.SpecialWeapons;

/// <summary>特殊武器一级展示分组。</summary>
public enum SpecialWeaponSeriesGroup
{
    Ultimate = 0,
    CombatRelic = 1,
    CrafterGathererRelic = 2,
    DeepDungeonAndPrimal = 3,
    OtherRare = 4,
}

/// <summary>特殊武器目录中某个物品 ID 所扮演的角色。</summary>
public enum SpecialWeaponItemRole
{
    MainWeapon = 0,
    PaladinShield = 1,
    Replica = 2,
    AlternateVariant = 3,
    UltimateTotem = 4,
}

/// <summary>单格特殊武器的收录判定方式（按确定性由高到低）。</summary>
public enum SpecialWeaponCollectMethod
{
    NotCollected = 0,
    OwnedDirectly = 1,
    OwnedReplica = 2,
    AchievementUnlocked = 3,
    InferredFromLaterStage = 4,
}

/// <summary>单个物品的特殊武器分类归属信息。</summary>
public sealed record SpecialWeaponClassification(
    uint ItemId,
    int SeriesKind,
    string SeriesCode,
    string SeriesName,
    SpecialWeaponSeriesGroup Group,
    int StageIndex,
    string StageName,
    string StageFullName,
    uint JobId,
    SpecialWeaponItemRole Role,
    uint PrimaryWeaponItemId)
{
    public bool IsReplica => this.Role == SpecialWeaponItemRole.Replica;

    public bool IsTotem => this.Role == SpecialWeaponItemRole.UltimateTotem;

    public bool IsShield => this.Role == SpecialWeaponItemRole.PaladinShield;

    /// <summary>用于库存页「重要度 / 结论」列的紧凑标签。</summary>
    public string FormatShortTag()
    {
        if (this.Role == SpecialWeaponItemRole.UltimateTotem)
        {
            return $"特殊武器 · {this.StageName}低保";
        }

        var hasDistinctStage = !string.IsNullOrWhiteSpace(this.StageName)
            && !string.Equals(this.StageName, this.SeriesName, StringComparison.Ordinal);

        var body = hasDistinctStage
            ? $"特殊武器 · {this.SeriesName}（{this.StageName}）"
            : $"特殊武器 · {this.SeriesName}";

        return this.Role == SpecialWeaponItemRole.Replica ? $"{body} · 复刻品" : body;
    }

    /// <summary>用于悬停详情与说明面板的完整分类名称。</summary>
    public string FormatFullClassification()
    {
        if (this.Role == SpecialWeaponItemRole.UltimateTotem)
        {
            return $"{this.SeriesName} · {this.StageFullName}（{this.StageName}）兑换图腾";
        }

        var stagePart = string.Equals(this.StageFullName, this.StageName, StringComparison.Ordinal)
            ? this.StageName
            : $"{this.StageFullName}（{this.StageName}）";

        var baseText = string.Equals(this.StageName, this.SeriesName, StringComparison.Ordinal)
            ? this.SeriesName
            : $"{this.SeriesName} · {stagePart}";

        return this.Role switch
        {
            SpecialWeaponItemRole.PaladinShield => $"{baseText}（骑士副手盾牌）",
            SpecialWeaponItemRole.Replica => $"{baseText}（复刻品）",
            SpecialWeaponItemRole.AlternateVariant => $"{baseText}（其他款式）",
            _ => baseText,
        };
    }

    public static string GetGroupDisplayName(SpecialWeaponSeriesGroup group) => group switch
    {
        SpecialWeaponSeriesGroup.Ultimate => "绝境战",
        SpecialWeaponSeriesGroup.CombatRelic => "战斗职业成长武器",
        SpecialWeaponSeriesGroup.CrafterGathererRelic => "生产与采集职业工具",
        SpecialWeaponSeriesGroup.DeepDungeonAndPrimal => "深层迷宫与蛮神武器",
        SpecialWeaponSeriesGroup.OtherRare => "其他稀有武器",
        _ => "其他",
    };
}

/// <summary>特殊武器某系列的单个阶段定义。</summary>
public sealed class SpecialWeaponStageDefinition
{
    public required int StageIndex { get; init; }

    public required string Name { get; init; }

    public required string FullName { get; init; }

    public required uint TotemItemId { get; init; }

    public uint ClearAchievementId { get; internal set; }

    public required uint ShieldItemId { get; init; }

    /// <summary>与所属系列 JobIds 等长；0 表示该职业在此阶段没有对应武器。</summary>
    public required IReadOnlyList<uint> ItemIds { get; init; }
}

/// <summary>特殊武器单个系列定义。</summary>
public sealed class SpecialWeaponSeriesDefinition
{
    public required int Kind { get; init; }

    public required string Code { get; init; }

    public required string Name { get; init; }

    public required SpecialWeaponSeriesGroup Group { get; init; }

    public required bool IsLinearProgression { get; init; }

    public required string JobOrder { get; init; }

    public required IReadOnlyList<uint> JobIds { get; init; }

    public required IReadOnlyList<SpecialWeaponStageDefinition> Stages { get; init; }

    public bool IsMultiStage => this.Stages.Count > 1;
}

/// <summary>已加载的完整特殊武器目录数据。</summary>
public sealed class SpecialWeaponCatalogData
{
    public required IReadOnlyList<SpecialWeaponSeriesDefinition> Series { get; init; }

    public required IReadOnlyDictionary<uint, SpecialWeaponClassification> ByItemId { get; init; }

    public required IReadOnlyDictionary<uint, IReadOnlyList<uint>> ReplicaGroups { get; init; }

    public required IReadOnlyDictionary<uint, IReadOnlyList<uint>> AdditionalItemGroups { get; init; }

    /// <summary>目录中的原始关联，包含多个职业共用的成就。</summary>
    public required IReadOnlyDictionary<uint, IReadOnlyList<uint>> ItemAchievements { get; init; }

    public IReadOnlySet<uint> AmbiguousAchievementIds { get; init; } = new HashSet<uint>();

    public IReadOnlyDictionary<uint, IReadOnlyList<uint>> ItemProofAchievements { get; init; }
        = new Dictionary<uint, IReadOnlyList<uint>>();

    public required IReadOnlySet<uint> AllKnownItemIds { get; init; }
}

/// <summary>矩阵中单个「职业 × 阶段」格子的实时收录评估结果。</summary>
public sealed class SpecialWeaponSlotStatus
{
    public required uint ItemId { get; init; }

    public required uint ShieldItemId { get; init; }

    public required uint JobId { get; init; }

    public required int StageIndex { get; init; }

    public bool IsAvailable => this.ItemId != 0;

    public required SpecialWeaponCollectMethod Method { get; init; }

    public bool IsCollected => this.Method != SpecialWeaponCollectMethod.NotCollected;

    public bool HasMainDirectly { get; init; }

    public bool HasShieldDirectly { get; init; }

    public IReadOnlyList<string> HeldLocations { get; init; } = [];

    public IReadOnlyList<string> ShieldLocations { get; init; } = [];

    public IReadOnlyList<string> ReplicaLocations { get; init; } = [];

    public uint MatchedAchievementId { get; init; }

    public IReadOnlyList<uint> RelatedAchievementIds { get; init; } = [];

    public string? InferredByStageName { get; init; }
}

/// <summary>单个阶段的汇总统计（含绝本低保图腾计数与存放位置）。</summary>
public sealed class SpecialWeaponStageProgress
{
    public required SpecialWeaponStageDefinition Stage { get; init; }

    public uint ClearAchievementId => this.Stage.ClearAchievementId;

    public bool IsStageClearedByAchievement { get; init; }

    public required int CollectedCount { get; init; }

    public required int TotalAvailableCount { get; init; }

    public required int TotemQuantity { get; init; }

    public IReadOnlyList<string> TotemLocations { get; init; } = [];
}

/// <summary>单个系列的完整收录矩阵评估结果。</summary>
public sealed class SpecialWeaponSeriesProgress
{
    public required SpecialWeaponSeriesDefinition Series { get; init; }

    public required IReadOnlyList<SpecialWeaponStageProgress> StageProgress { get; init; }

    /// <summary>按 [jobIndex][stageIndex] 索引的收录格子矩阵。</summary>
    public required SpecialWeaponSlotStatus[][] SlotsByJobAndStage { get; init; }

    public required int[] CollectedCountByJob { get; init; }

    public required int[] AvailableCountByJob { get; init; }

    public required int CollectedCount { get; init; }

    public required int DirectOwnedCount { get; init; }

    public required int TotalAvailableCount { get; init; }
}

/// <summary>全 25 个特殊武器系列的收录总报告。</summary>
public sealed class SpecialWeaponReport
{
    public static readonly SpecialWeaponReport Empty = new(
        catalogReady: false,
        achievementDataLoaded: false,
        cabinetDataLive: false,
        cabinetCachedAtUtc: default,
        glamourDresserDataLive: false,
        glamourDresserCachedAtUtc: default,
        cachedRetainerCount: 0,
        linearProgressEnabled: true,
        seriesProgress: [],
        totalCollectedSlots: 0,
        totalDirectOwnedSlots: 0,
        totalAvailableSlots: 0);

    public SpecialWeaponReport(
        bool catalogReady,
        bool achievementDataLoaded,
        bool cabinetDataLive,
        DateTime cabinetCachedAtUtc,
        bool glamourDresserDataLive,
        DateTime glamourDresserCachedAtUtc,
        int cachedRetainerCount,
        bool linearProgressEnabled,
        IReadOnlyList<SpecialWeaponSeriesProgress> seriesProgress,
        int totalCollectedSlots,
        int totalDirectOwnedSlots,
        int totalAvailableSlots,
        bool achievementDataLive = false,
        DateTime achievementCachedAtUtc = default)
    {
        this.CatalogReady = catalogReady;
        this.AchievementDataLoaded = achievementDataLoaded;
        this.AchievementDataLive = achievementDataLive || (achievementDataLoaded && achievementCachedAtUtc == default);
        this.AchievementCachedAtUtc = achievementCachedAtUtc;
        this.CabinetDataLive = cabinetDataLive;
        this.CabinetCachedAtUtc = cabinetCachedAtUtc;
        this.GlamourDresserDataLive = glamourDresserDataLive;
        this.GlamourDresserCachedAtUtc = glamourDresserCachedAtUtc;
        this.CachedRetainerCount = cachedRetainerCount;
        this.LinearProgressEnabled = linearProgressEnabled;
        this.SeriesProgress = seriesProgress;
        this.TotalCollectedSlots = totalCollectedSlots;
        this.TotalDirectOwnedSlots = totalDirectOwnedSlots;
        this.TotalAvailableSlots = totalAvailableSlots;
    }

    public bool CatalogReady { get; }

    public bool AchievementDataLoaded { get; }

    public bool AchievementDataLive { get; }

    public DateTime AchievementCachedAtUtc { get; }

    public bool CabinetDataLive { get; }

    public DateTime CabinetCachedAtUtc { get; }

    public bool HasCabinetData => this.CabinetDataLive || this.CabinetCachedAtUtc != default;

    public bool GlamourDresserDataLive { get; }

    public DateTime GlamourDresserCachedAtUtc { get; }

    public bool HasGlamourDresserData => this.GlamourDresserDataLive || this.GlamourDresserCachedAtUtc != default;

    public int CachedRetainerCount { get; }

    public bool LinearProgressEnabled { get; }

    public IReadOnlyList<SpecialWeaponSeriesProgress> SeriesProgress { get; }

    public int TotalCollectedSlots { get; }

    public int TotalDirectOwnedSlots { get; }

    public int TotalAvailableSlots { get; }
}
