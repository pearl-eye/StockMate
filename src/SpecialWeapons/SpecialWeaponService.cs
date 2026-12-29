using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Achievements;
using StockMate.Inventory;
using ExcelAchievement = Lumina.Excel.Sheets.Achievement;

namespace StockMate.SpecialWeapons;

public readonly record struct SpecialWeaponJobDisplay(uint JobId, string Name, string Abbreviation, uint IconId);

/// <summary>
/// 特殊武器分类与收录检索运行时服务：
/// 复用共享的 CharacterItemOwnershipReader（全容器 + 雇员 + 收藏柜 + 投影台）与
/// CharacterAchievementReader（角色成就完成位图），零外部插件依赖。
/// </summary>
public sealed class SpecialWeaponService
{
    private const double EvaluationIntervalSeconds = 0.75d;
    private const uint ClassJobIconBase = 62100u;

    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly CharacterItemOwnershipReader ownershipReader;
    private readonly CharacterAchievementReader achievementReader;
    private readonly Dictionary<uint, SpecialWeaponJobDisplay> jobDisplayCache = [];
    private readonly Dictionary<uint, string> achievementNameCache = [];

    private ExcelSheet<ClassJob>? classJobSheet;
    private ExcelSheet<ExcelAchievement>? achievementSheet;
    private string? lastCharacterKey;
    private DateTime lastEvaluationUtc = DateTime.MinValue;
    private long lastSnapshotRevision = -1;
    private long lastOwnershipVersion = -1;
    private int lastAchievementSignature;
    private bool lastAchievementLoaded;
    private bool lastAchievementLive;
    private bool lastLinearProgress = true;
    private bool forceNextEvaluation;
    private SpecialWeaponReport cachedReport = SpecialWeaponReport.Empty;

    public SpecialWeaponService(
        SpecialWeaponCatalog catalog,
        IDataManager dataManager,
        IPluginLog log,
        InventoryScanService inventory,
        CharacterItemOwnershipReader ownershipReader,
        CharacterAchievementReader achievementReader)
    {
        this.Catalog = catalog;
        this.dataManager = dataManager;
        this.log = log;
        this.inventory = inventory;
        this.ownershipReader = ownershipReader;
        this.achievementReader = achievementReader;
        this.log.Information(
            $"[StockMate] 特殊武器内置目录已加载：{catalog.Data.Series.Count} 个系列，{catalog.TotalKnownItemCount} 个唯一物品 ID。");
    }

    public SpecialWeaponCatalog Catalog { get; }

    public bool IsAchievementDataLoaded => this.achievementReader.IsLoaded;

    public bool IsAchievementRequestPending => this.achievementReader.IsRequestPending;

    public bool IsSpecialWeapon(uint itemId) => this.Catalog.IsSpecialWeapon(itemId);

    public bool TryClassify(uint itemId, out SpecialWeaponClassification classification)
        => this.Catalog.TryClassify(itemId, out classification);

    public void EnsureAchievementDataRequested()
    {
        this.HandleCharacterChangeIfNeeded();
        this.achievementReader.EnsureRequested();
    }

    public bool RequestAchievementData()
    {
        this.HandleCharacterChangeIfNeeded();
        return this.achievementReader.RequestManual();
    }

    public bool OpenAchievementUi() => this.achievementReader.OpenAchievementUi();

    public bool OpenAchievementById(uint achievementId) => this.achievementReader.OpenAchievementById(achievementId);

    public void Invalidate()
    {
        this.forceNextEvaluation = true;
        this.lastEvaluationUtc = DateTime.MinValue;
        this.lastSnapshotRevision = -1;
        this.lastOwnershipVersion = -1;
    }

    /// <summary>
    /// 返回全 25 个特殊武器系列的收录报告（按 0.75 秒 + 共享持有快照版本 + 成就位图签名 + 线性开关节流缓存）。
    /// </summary>
    public SpecialWeaponReport GetReport(bool enableLinearProgress)
    {
        this.HandleCharacterChangeIfNeeded();

        if (!this.Catalog.IsReady)
        {
            return SpecialWeaponReport.Empty;
        }

        var now = DateTime.UtcNow;
        var snapRev = this.inventory.SnapshotRevision;
        if (!this.forceNextEvaluation
            && this.cachedReport.CatalogReady
            && snapRev == this.lastSnapshotRevision
            && enableLinearProgress == this.lastLinearProgress
            && (now - this.lastEvaluationUtc).TotalSeconds < EvaluationIntervalSeconds)
        {
            return this.cachedReport;
        }

        var forceRefresh = this.forceNextEvaluation;
        this.forceNextEvaluation = false;
        this.achievementReader.TrySyncLiveToSnapshot(now, force: forceRefresh);
        var achLoaded = this.achievementReader.IsLoaded;
        var achLive = this.achievementReader.IsLiveLoaded;
        var achSig = this.achievementReader.ComputeStateSignature();

        var ownership = this.ownershipReader.Capture(
            now,
            filterItemIds: this.Catalog.Data.AllKnownItemIds,
            includeArmoireInLocations: true,
            includeDresserInLocations: true,
            forceRefresh: forceRefresh);

        if (!forceRefresh
            && this.cachedReport.CatalogReady
            && ownership.Version == this.lastOwnershipVersion
            && achSig == this.lastAchievementSignature
            && achLoaded == this.lastAchievementLoaded
            && achLive == this.lastAchievementLive
            && enableLinearProgress == this.lastLinearProgress)
        {
            this.lastEvaluationUtc = now;
            this.lastSnapshotRevision = this.inventory.SnapshotRevision;
            return this.cachedReport;
        }

        this.cachedReport = SpecialWeaponEvaluator.Evaluate(
            this.Catalog.Data,
            ownership.GetLocations,
            ownership.GetQuantity,
            this.achievementReader.IsComplete,
            achLoaded,
            ownership.CabinetDataLive,
            ownership.CabinetCachedAtUtc,
            ownership.GlamourDresserDataLive,
            ownership.GlamourDresserCachedAtUtc,
            ownership.CachedRetainerCount,
            enableLinearProgress,
            achievementDataLive: achLive,
            achievementCachedAtUtc: this.achievementReader.CachedAtUtc);

        this.lastEvaluationUtc = now;
        this.lastSnapshotRevision = this.inventory.SnapshotRevision;
        this.lastOwnershipVersion = ownership.Version;
        this.lastAchievementSignature = achSig;
        this.lastAchievementLoaded = achLoaded;
        this.lastAchievementLive = achLive;
        this.lastLinearProgress = enableLinearProgress;
        return this.cachedReport;
    }

    /// <summary>
    /// 供库存页悬停详情查询某把特殊武器当前在全仓库/投影台/收藏柜/兵装库的存放位置。
    /// 直接复用共享 <see cref="CharacterItemOwnershipReader"/> 缓存，避免独立维护过期副本。
    /// </summary>
    public IReadOnlyList<string> GetOwnershipLocations(uint itemId)
    {
        if (itemId == 0 || !this.Catalog.IsSpecialWeapon(itemId))
        {
            return [];
        }

        this.HandleCharacterChangeIfNeeded();
        var ownership = this.ownershipReader.Capture(
            DateTime.UtcNow,
            filterItemIds: this.Catalog.Data.AllKnownItemIds,
            includeArmoireInLocations: true,
            includeDresserInLocations: true);

        return ownership.GetLocations(itemId);
    }

    public SpecialWeaponJobDisplay GetJobDisplay(uint jobId)
    {
        if (this.jobDisplayCache.TryGetValue(jobId, out var cached))
        {
            return cached;
        }

        var name = "未知职业";
        var abbr = name;
        var iconId = jobId > 0 ? ClassJobIconBase + jobId : 0u;

        this.classJobSheet ??= this.dataManager.GetExcelSheet<ClassJob>();
        if (this.classJobSheet is not null && this.classJobSheet.TryGetRow(jobId, out var row))
        {
            var rawName = row.Name.ToString().Trim();
            if (rawName.Length > 0)
            {
                name = rawName;
            }

            var rawAbbr = row.Abbreviation.ToString().Trim();
            abbr = rawAbbr.Length > 0 ? rawAbbr : name;
        }

        var display = new SpecialWeaponJobDisplay(jobId, name, abbr, iconId);
        this.jobDisplayCache[jobId] = display;
        return display;
    }

    public string GetAchievementName(uint achievementId)
    {
        if (achievementId == 0)
        {
            return string.Empty;
        }

        if (this.achievementNameCache.TryGetValue(achievementId, out var cached))
        {
            return cached;
        }

        this.achievementSheet ??= this.dataManager.GetExcelSheet<ExcelAchievement>();
        var name = this.achievementSheet is not null && this.achievementSheet.TryGetRow(achievementId, out var row)
            ? row.Name.ToString().Trim()
            : string.Empty;
        if (name.Length == 0)
        {
            name = "未知成就";
        }

        this.achievementNameCache[achievementId] = name;
        return name;
    }

    private void HandleCharacterChangeIfNeeded()
    {
        var currentKey = this.inventory.IsLoggedIn ? this.inventory.ActiveCharacterKey : null;
        if (string.Equals(currentKey, this.lastCharacterKey, StringComparison.Ordinal))
        {
            return;
        }

        this.lastCharacterKey = currentKey;
        this.achievementReader.SyncCharacterState();
        this.forceNextEvaluation = false;
        this.lastEvaluationUtc = DateTime.MinValue;
        this.lastSnapshotRevision = -1;
        this.lastOwnershipVersion = -1;
        this.lastAchievementSignature = 0;
        this.cachedReport = SpecialWeaponReport.Empty;
    }
}
