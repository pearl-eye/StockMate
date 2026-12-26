using System;
using System.Collections.Generic;

namespace StockMate.Achievements;

/// <summary>
/// 道具奖励成就在当前角色下的状态分类。
/// </summary>
public enum AchievementRewardState
{
    /// <summary>尚未达成该成就（默认不展示，仅在达成后进入检索）。</summary>
    NotCompleted = 0,

    /// <summary>已达成且奖励尚未在成就界面领取（覆盖全部 192 个道具奖励成就）。</summary>
    Unclaimed = 1,

    /// <summary>可入收藏柜道具：已领取但尚未放入收藏柜，且在当前已知持有位置中找到了该道具。</summary>
    ClaimedPendingStore = 2,

    /// <summary>已领取但未入收藏柜（或未解锁使用），且当前已知持有位置中均未找到（疑似已丢弃；可回购项附失物管理人指引）。</summary>
    ClaimedMissing = 3,

    /// <summary>可入收藏柜道具：已领取，但当前角色既无实时收藏柜数据也无本地缓存，无法确认是否已经入柜。</summary>
    ClaimedCabinetUnknown = 4,

    /// <summary>非收藏柜消耗品（如坐骑、宠物、鸟甲、幻卡）：已领取且当前持有中，但尚未右键解锁使用。</summary>
    ClaimedUnused = 5,

    /// <summary>可入收藏柜道具：已放入收藏柜。</summary>
    InArmoire = 6,

    /// <summary>非收藏柜道具：已解锁使用，或已领取且无需再处理。</summary>
    CompletedResolved = 7,
}

/// <summary>
/// 成就表里记录奖励领取位索引的字段来源（国服数据表中 192 个道具奖励成就互斥分布在 Unknown1 与 Unknown2 两列）。
/// </summary>
public enum AchievementRewardBitmapSource
{
    Unknown = 0,
    Unknown1 = 1,
    Unknown2 = 2,
}

/// <summary>
/// 对应 UIState.IsItemActionUnlocked 的道具解锁状态（用于判定坐骑、宠物、鸟甲、九宫幻卡等非入柜消耗品）。
/// </summary>
public enum ItemUnlockStatus
{
    /// <summary>未知或状态尚未加载。</summary>
    Unknown = 0,

    /// <summary>已解锁 / 已登记（UIState 返回 1）。</summary>
    Unlocked = 1,

    /// <summary>尚未解锁，可以使用解锁（UIState 返回 2）。</summary>
    NotUnlocked = 2,

    /// <summary>该道具不具备解锁类动作（如装备、庭具，UIState 返回 4）。</summary>
    NotApplicable = 4,
}

/// <summary>
/// 道具奖励成就目录条目（来自本地游戏表，覆盖全部 192 个真正的成就界面道具奖励）。
/// </summary>
public sealed record AchievementRewardEntry(
    uint AchievementId,
    string AchievementName,
    string Description,
    uint KindId,
    string KindName,
    uint CategoryId,
    string CategoryName,
    string CategoryPath,
    uint Points,
    int RewardIndex,
    AchievementRewardBitmapSource RewardBitmapSource,
    uint ItemId,
    string ItemName,
    uint ItemIconId,
    string ItemUiCategoryName,
    uint CabinetRowId,
    string CabinetSubCategoryName,
    string? RepurchaseShopName,
    uint RepurchasePrice)
{
    /// <summary>奖励道具是否可放入收藏柜（爱藏品柜）。</summary>
    public bool CanStoreInArmoire => this.CabinetRowId != 0;

    /// <summary>是否可在主城失物管理人的「再次购买成就报酬」商店回购。</summary>
    public bool CanRepurchase => !string.IsNullOrEmpty(this.RepurchaseShopName);
}

/// <summary>
/// 单个道具奖励成就的实时状态（静态目录 + 当前角色运行态 / 本地缓存）。
/// </summary>
public sealed class AchievementRewardStatus
{
    public required AchievementRewardEntry Entry { get; init; }

    public AchievementRewardState State { get; init; }

    /// <summary>成就是否已达成。</summary>
    public bool Completed { get; init; }

    /// <summary>成就奖励是否判定为已领取。</summary>
    public bool RewardClaimed { get; init; }

    /// <summary>奖励领取位图中的原始位值（用于诊断校验）。</summary>
    public bool RawRewardBit { get; init; }

    /// <summary>道具是否已在收藏柜中。</summary>
    public bool InArmoire { get; init; }

    /// <summary>非入柜道具的解锁状态（坐骑/宠物/鸟甲/幻卡等）。</summary>
    public ItemUnlockStatus UnlockStatus { get; init; }

    /// <summary>是否当前在投影台（幻化柜）中发现该道具。</summary>
    public bool HeldInGlamourDresser { get; init; }

    /// <summary>当前找到的持有位置文案（背包 / 陆行鸟包 / 雇员仓库 / 雇员装备栏 / 兵装库 / 已装备 / 投影台）。</summary>
    public IReadOnlyList<string> HeldLocations { get; init; } = [];
}

/// <summary>成就大类筛选项。</summary>
public sealed record AchievementKindOption(uint KindId, string Name);

/// <summary>奖励位图极性自检统计结果（基于已入柜 / 已持有 / 已解锁样本）。</summary>
public sealed record RewardBitmapDiagnostic(
    int Unknown1Bit1Samples,
    int Unknown1Bit0Samples,
    int Unknown2Bit1Samples,
    int Unknown2Bit0Samples)
{
    public int TotalSamples =>
        this.Unknown1Bit1Samples + this.Unknown1Bit0Samples + this.Unknown2Bit1Samples + this.Unknown2Bit0Samples;

    public bool HasPolarityAnomaly =>
        (this.Unknown1Bit0Samples > 0 && this.Unknown1Bit1Samples == 0)
        || (this.Unknown2Bit0Samples > 0 && this.Unknown2Bit1Samples == 0);
}

/// <summary>
/// 一次评估得到的成就与收藏柜检索报告，供侧边栏徽标与页面筛选使用。
/// </summary>
public sealed class AchievementArmoireReport
{
    public static readonly AchievementArmoireReport Empty = new(
        catalogReady: false,
        achievementDataLoaded: false,
        cabinetDataLive: false,
        cabinetCachedAtUtc: default,
        glamourDresserDataLive: false,
        glamourDresserCachedAtUtc: default,
        entries: [],
        kindOptions: []);

    public AchievementArmoireReport(
        bool catalogReady,
        bool achievementDataLoaded,
        bool cabinetDataLive,
        DateTime cabinetCachedAtUtc,
        bool glamourDresserDataLive,
        DateTime glamourDresserCachedAtUtc,
        IReadOnlyList<AchievementRewardStatus> entries,
        IReadOnlyList<AchievementKindOption> kindOptions,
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
        this.Entries = entries;
        this.KindOptions = kindOptions;

        var shopSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in entries)
        {
            if (!string.IsNullOrEmpty(item.Entry.RepurchaseShopName))
            {
                shopSet.Add(item.Entry.RepurchaseShopName);
            }

            if (item.Entry.CanStoreInArmoire)
            {
                this.ArmoireCatalogCount++;
            }
            else
            {
                this.NonArmoireCatalogCount++;
            }

            if (item.Completed)
            {
                this.CompletedCount++;
                if (item.Entry.CanStoreInArmoire)
                {
                    this.CompletedArmoireCount++;
                }
                else
                {
                    this.CompletedNonArmoireCount++;
                }
            }

            switch (item.State)
            {
                case AchievementRewardState.Unclaimed:
                    this.UnclaimedCount++;
                    if (item.Entry.CanStoreInArmoire)
                    {
                        this.UnclaimedArmoireCount++;
                    }
                    else
                    {
                        this.UnclaimedNonArmoireCount++;
                    }

                    break;
                case AchievementRewardState.ClaimedPendingStore:
                    this.ClaimedPendingStoreCount++;
                    break;
                case AchievementRewardState.ClaimedUnused:
                    this.ClaimedUnusedCount++;
                    break;
                case AchievementRewardState.ClaimedMissing:
                    this.ClaimedMissingCount++;
                    if (item.Entry.CanRepurchase)
                    {
                        this.RepurchasableMissingCount++;
                        this.MissingRepurchaseGil += item.Entry.RepurchasePrice;
                    }

                    break;
                case AchievementRewardState.ClaimedCabinetUnknown:
                    this.ClaimedCabinetUnknownCount++;
                    break;
                case AchievementRewardState.InArmoire:
                    this.InArmoireCount++;
                    break;
                case AchievementRewardState.CompletedResolved:
                    this.CompletedResolvedCount++;
                    break;
                case AchievementRewardState.NotCompleted:
                    this.NotCompletedCount++;
                    break;
            }
        }

        var shopOptions = new List<string>(shopSet);
        shopOptions.Sort(StringComparer.CurrentCulture);
        this.RepurchaseShopOptions = shopOptions;
    }

    public bool CatalogReady { get; }

    public bool AchievementDataLoaded { get; }

    /// <summary>角色成就数据当前是否处于游戏实时加载状态。</summary>
    public bool AchievementDataLive { get; }

    /// <summary>角色成就本地持久化快照的同步时间（UTC）；default 表示尚未同步过。</summary>
    public DateTime AchievementCachedAtUtc { get; }

    /// <summary>收藏柜数据当前是否处于游戏实时加载状态。</summary>
    public bool CabinetDataLive { get; }

    /// <summary>收藏柜本地持久化快照的同步时间（UTC）；default 表示从未同步过。</summary>
    public DateTime CabinetCachedAtUtc { get; }

    /// <summary>是否拥有可用的收藏柜数据（实时或本地缓存）。</summary>
    public bool HasCabinetData => this.CabinetDataLive || this.CabinetCachedAtUtc != default;

    /// <summary>兼容旧名称：是否有可用收藏柜数据。</summary>
    public bool CabinetDataLoaded => this.HasCabinetData;

    /// <summary>投影台数据当前是否处于游戏实时加载状态。</summary>
    public bool GlamourDresserDataLive { get; }

    /// <summary>投影台本地持久化快照的同步时间（UTC）；default 表示从未同步过。</summary>
    public DateTime GlamourDresserCachedAtUtc { get; }

    /// <summary>是否拥有可用的投影台数据（实时或本地缓存）。</summary>
    public bool HasGlamourDresserData => this.GlamourDresserDataLive || this.GlamourDresserCachedAtUtc != default;

    public IReadOnlyList<AchievementRewardStatus> Entries { get; }

    public IReadOnlyList<AchievementKindOption> KindOptions { get; }

    /// <summary>目录中涉及的失物管理人回购商店名称列表（升序去重，如「再次购买成就报酬1/2/3」）。</summary>
    public IReadOnlyList<string> RepurchaseShopOptions { get; }

    public int TotalCount => this.Entries.Count;

    public int ArmoireCatalogCount { get; }

    public int NonArmoireCatalogCount { get; }

    public int CompletedCount { get; }

    public int CompletedArmoireCount { get; }

    public int CompletedNonArmoireCount { get; }

    public int UnclaimedCount { get; }

    public int UnclaimedArmoireCount { get; }

    public int UnclaimedNonArmoireCount { get; }

    public int ClaimedPendingStoreCount { get; }

    public int ClaimedUnusedCount { get; }

    public int ClaimedMissingCount { get; }

    public int RepurchasableMissingCount { get; }

    public long MissingRepurchaseGil { get; }

    public int ClaimedCabinetUnknownCount { get; }

    public int InArmoireCount { get; }

    public int CompletedResolvedCount { get; }

    public int NotCompletedCount { get; }

    /// <summary>已达成且仍需要处理的条目总数（未领取 / 待入收藏柜 / 未使用 / 疑似丢弃 / 待确认收藏柜）。</summary>
    public int ActionableCount => this.UnclaimedCount
        + this.ClaimedPendingStoreCount
        + this.ClaimedUnusedCount
        + this.ClaimedMissingCount
        + this.ClaimedCabinetUnknownCount;
}
