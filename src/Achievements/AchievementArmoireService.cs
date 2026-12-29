using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.Exd;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using StockMate.Inventory;
using CsAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using CsUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using ExcelAchievement = Lumina.Excel.Sheets.Achievement;
using ExcelCabinet = Lumina.Excel.Sheets.Cabinet;
using ExcelItem = Lumina.Excel.Sheets.Item;

namespace StockMate.Achievements;

/// <summary>
/// 成就奖励与收藏柜检索服务：
/// 从本地游戏表动态构建道具奖励成就目录与回购商店信息，结合角色容器持有状态、成就完成与领取状态以及消耗品解锁状态生成分类报告，
/// 并支持请求角色成就数据及打开或定位游戏内成就界面；不会自动领取奖励或移动任何物品。
/// </summary>
public sealed class AchievementArmoireService
{
    /// <summary>
    /// 成就奖励领取位图在 Client::Game::UI::Achievement 结构内的偏移（0x214 起 26 字节，
    /// 服务端下发 AchievementsPacket 时写入前 26 字节，覆盖奖励索引 0~207）。
    /// </summary>
    private const int RewardBitmapOffset = 0x214;

    /// <summary>奖励领取位图字节长度（26 字节 = 208 位，当前国服版本有效索引为 0~197）。</summary>
    private const int RewardBitmapByteLength = 26;

    private const int RewardBitmapCapacityBits = RewardBitmapByteLength * 8;

    private const string RepurchaseShopNamePrefix = "再次购买成就报酬";
    private const double EvaluationIntervalSeconds = 0.75d;
    private const double ActionUnlockFallbackIntervalSeconds = 5.0d;

    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;
    private readonly CharacterItemOwnershipReader ownershipReader;
    private readonly CharacterAchievementReader achievementReader;

    private CatalogData? catalog;
    private bool catalogBuildFailed;
    private string? lastCharacterKey;
    private DateTime lastEvaluationUtc = DateTime.MinValue;
    private DateTime lastFullActionCheckUtc = DateTime.MinValue;
    private long lastEvaluatedSnapshotRevision = -1;
    private long lastEvaluatedOwnershipVersion = -1;
    private int lastEvaluatedAchievementSignature;
    private bool forceNextEvaluation;
    private AchievementArmoireReport cachedReport = AchievementArmoireReport.Empty;
    private bool bitmapDiagnosticLogged;

    public AchievementArmoireService(
        IDataManager dataManager,
        IPluginLog log,
        InventoryScanService inventory,
        CharacterItemOwnershipReader ownershipReader,
        CharacterAchievementReader achievementReader)
    {
        this.dataManager = dataManager;
        this.log = log;
        this.inventory = inventory;
        this.ownershipReader = ownershipReader;
        this.achievementReader = achievementReader;
    }

    /// <summary>是否拥有可用的当前角色成就数据（游戏实时已加载或存在本地持久化缓存）。</summary>
    public bool IsAchievementDataLoaded => this.achievementReader.IsLoaded;

    /// <summary>是否正在等待服务端返回角色成就数据。</summary>
    public bool IsAchievementRequestPending => this.achievementReader.IsRequestPending;

    /// <summary>
    /// 返回当前角色成就与收藏柜检索报告（0.75 秒节流 + 库存快照修订号 + 角色切换检测，可在绘制循环中安全调用）。
    /// </summary>
    public AchievementArmoireReport GetReport()
    {
        this.HandleCharacterChangeIfNeeded();

        var now = DateTime.UtcNow;
        var snapshotRevision = this.inventory.SnapshotRevision;
        if (!this.forceNextEvaluation
            && this.cachedReport.CatalogReady
            && snapshotRevision == this.lastEvaluatedSnapshotRevision
            && (now - this.lastEvaluationUtc).TotalSeconds < EvaluationIntervalSeconds)
        {
            return this.cachedReport;
        }

        this.EnsureCatalog();
        if (this.catalog is null)
        {
            return AchievementArmoireReport.Empty;
        }

        var forceRefresh = this.forceNextEvaluation;
        this.forceNextEvaluation = false;
        this.achievementReader.TrySyncLiveToSnapshot(now, force: forceRefresh);
        var achievementLoaded = this.achievementReader.IsLoaded;
        var achievementSig = this.achievementReader.ComputeStateSignature();
        var ownership = this.ownershipReader.Capture(
            now,
            filterItemIds: achievementLoaded ? this.catalog.ItemIds : [],
            includeArmoireInLocations: false,
            includeDresserInLocations: true,
            forceRefresh: forceRefresh);

        var actionUnlockRecheckDue = (now - this.lastFullActionCheckUtc).TotalSeconds >= ActionUnlockFallbackIntervalSeconds;
        if (!forceRefresh
            && !actionUnlockRecheckDue
            && this.cachedReport.CatalogReady
            && ownership.Version == this.lastEvaluatedOwnershipVersion
            && achievementSig == this.lastEvaluatedAchievementSignature)
        {
            this.lastEvaluationUtc = now;
            this.lastEvaluatedSnapshotRevision = this.inventory.SnapshotRevision;
            return this.cachedReport;
        }

        this.lastEvaluationUtc = now;
        this.lastFullActionCheckUtc = now;
        this.cachedReport = this.Evaluate(this.catalog, ownership, now);
        this.lastEvaluatedSnapshotRevision = this.inventory.SnapshotRevision;
        this.lastEvaluatedOwnershipVersion = ownership.Version;
        this.lastEvaluatedAchievementSignature = achievementSig;
        return this.cachedReport;
    }

    /// <summary>强制下一次 GetReport 重新评估（用于手动刷新按钮）。</summary>
    public void Invalidate()
    {
        this.forceNextEvaluation = true;
        this.lastEvaluationUtc = DateTime.MinValue;
        this.lastFullActionCheckUtc = DateTime.MinValue;
        this.lastEvaluatedSnapshotRevision = -1;
        this.lastEvaluatedOwnershipVersion = -1;
    }

    /// <summary>按节流策略自动请求角色成就数据（最多重试 3 次，实时已加载时同步本地缓存）。</summary>
    public void EnsureAchievementDataRequested()
    {
        this.HandleCharacterChangeIfNeeded();
        this.achievementReader.EnsureRequested();
    }

    /// <summary>手动请求角色成就数据（由玩家点击按钮触发）。</summary>
    public bool RequestAchievementData()
    {
        this.HandleCharacterChangeIfNeeded();
        return this.achievementReader.RequestManual();
    }

    /// <summary>打开游戏内成就界面（角色 → 成就）。</summary>
    public bool OpenAchievementUi() => this.achievementReader.OpenAchievementUi();

    /// <summary>一键打开游戏内成就界面并直接定位到指定成就（便于直接点击领取奖励）。</summary>
    public bool OpenAchievementById(uint achievementId) => this.achievementReader.OpenAchievementById(achievementId);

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
        this.lastFullActionCheckUtc = DateTime.MinValue;
        this.lastEvaluatedSnapshotRevision = -1;
        this.lastEvaluatedOwnershipVersion = -1;
        this.lastEvaluatedAchievementSignature = 0;
        this.bitmapDiagnosticLogged = false;
        this.cachedReport = AchievementArmoireReport.Empty;
    }

    private void EnsureCatalog()
    {
        if (this.catalog is not null || this.catalogBuildFailed)
        {
            return;
        }

        try
        {
            this.catalog = this.BuildCatalog();
            if (this.catalog is null)
            {
                this.catalogBuildFailed = true;
            }
        }
        catch (Exception ex)
        {
            this.catalogBuildFailed = true;
            this.log.Error(ex, "[StockMate] 构建成就奖励目录失败。");
        }
    }

    private CatalogData? BuildCatalog()
    {
        var achSheet = this.dataManager.GetExcelSheet<ExcelAchievement>();
        var cabinetSheet = this.dataManager.GetExcelSheet<ExcelCabinet>();
        var categorySheet = this.dataManager.GetExcelSheet<AchievementCategory>();
        var kindSheet = this.dataManager.GetExcelSheet<AchievementKind>();
        var cabinetSubCategorySheet = this.dataManager.GetExcelSheet<CabinetSubCategory>();
        var itemSheet = this.dataManager.GetExcelSheet<ExcelItem>();
        var itemUiCategorySheet = this.dataManager.GetExcelSheet<ItemUICategory>();
        var gilShopSheet = this.dataManager.GetExcelSheet<GilShop>();
        var gilShopItemSheet = this.dataManager.GetSubrowExcelSheet<GilShopItem>();

        if (achSheet is null || cabinetSheet is null || itemSheet is null)
        {
            this.log.Warning("[StockMate] 成就奖励模块缺少必要游戏数据表（Achievement / Cabinet / Item），无法构建目录。");
            return null;
        }

        // 可放入收藏柜的道具：Cabinet 表每一行对应一件可入柜道具。
        var cabinetRowByItem = new Dictionary<uint, ExcelCabinet>();
        foreach (var row in cabinetSheet)
        {
            var itemId = row.Item.RowId;
            if (itemId != 0)
            {
                cabinetRowByItem.TryAdd(itemId, row);
            }
        }

        var repurchaseByKey = BuildRepurchaseMap(gilShopSheet, gilShopItemSheet, itemSheet);

        var built = new List<(uint RowId, int KindOrder, int CategoryOrder, int AchievementOrder, AchievementRewardEntry Entry)>();
        var usedRewardIndices = new Dictionary<int, uint>();
        var sortedKinds = new List<(int KindOrder, uint KindId, string KindName)>();

        foreach (var ach in achSheet)
        {
            if (ach.RowId == 0)
            {
                continue;
            }

            var itemId = ach.Item.RowId;
            if (itemId == 0 || !itemSheet.TryGetRow(itemId, out var itemRow))
            {
                continue;
            }

            var achievementName = ach.Name.ToString().Trim();
            if (achievementName.Length == 0)
            {
                achievementName = $"成就 #{ach.RowId}";
            }

            // 成就表中 Unknown1 / Unknown2 互斥保存该成就奖励在领取位图中的索引（255 表示未使用）。
            var (rewardIndex, rewardSource) = AchievementArmoireEvaluator.ResolveRewardBitIndex(
                ach.Unknown1,
                ach.Unknown2,
                RewardBitmapCapacityBits);
            if (rewardIndex < 0)
            {
                this.log.Warning($"[StockMate] 成就 {ach.RowId}「{achievementName}」缺少有效的奖励领取索引（Unknown1={ach.Unknown1}, Unknown2={ach.Unknown2}）。");
            }
            else if (usedRewardIndices.TryGetValue(rewardIndex, out var existingAchievementId))
            {
                this.log.Warning($"[StockMate] 成就 {ach.RowId} 的奖励领取索引 {rewardIndex} 与成就 {existingAchievementId} 重复。");
            }
            else
            {
                usedRewardIndices[rewardIndex] = ach.RowId;
            }

            var kindId = 0u;
            var kindName = string.Empty;
            var kindOrder = int.MaxValue;
            var categoryId = ach.AchievementCategory.RowId;
            var categoryName = string.Empty;
            var categoryOrder = int.MaxValue;
            if (categorySheet is not null && categorySheet.TryGetRow(categoryId, out var categoryRow))
            {
                categoryName = categoryRow.Name.ToString().Trim();
                categoryOrder = categoryRow.Order;
                kindId = categoryRow.AchievementKind.RowId;
                if (kindSheet is not null && kindSheet.TryGetRow(kindId, out var kindRow))
                {
                    kindName = kindRow.Name.ToString().Trim();
                    kindOrder = kindRow.Order;
                }
            }

            var categoryPath = kindName.Length > 0 && categoryName.Length > 0
                ? $"{kindName} · {categoryName}"
                : categoryName.Length > 0 ? categoryName : kindName;

            var itemUiCategoryName = string.Empty;
            if (itemUiCategorySheet is not null
                && itemUiCategorySheet.TryGetRow(itemRow.ItemUICategory.RowId, out var uiCatRow))
            {
                itemUiCategoryName = uiCatRow.Name.ToString().Trim();
            }

            var cabinetRowId = 0u;
            var cabinetSubCategoryName = string.Empty;
            if (cabinetRowByItem.TryGetValue(itemId, out var cabinetRow))
            {
                cabinetRowId = cabinetRow.RowId;
                if (cabinetSubCategorySheet is not null
                    && cabinetSubCategorySheet.TryGetRow(cabinetRow.SubCategory.RowId, out var subCategoryRow))
                {
                    cabinetSubCategoryName = subCategoryRow.Name.ToString().Trim();
                }
            }

            string? repurchaseShopName = null;
            var repurchasePrice = 0u;
            if (repurchaseByKey.TryGetValue((ach.RowId, itemId), out var exactOffer)
                || repurchaseByKey.TryGetValue((0u, itemId), out exactOffer))
            {
                repurchaseShopName = exactOffer.ShopName;
                repurchasePrice = exactOffer.Price > 0 ? exactOffer.Price : itemRow.PriceMid;
            }

            var entry = new AchievementRewardEntry(
                ach.RowId,
                achievementName,
                ach.Description.ToString().Trim(),
                kindId,
                kindName,
                categoryId,
                categoryName,
                categoryPath,
                ach.Points,
                rewardIndex,
                rewardSource,
                itemId,
                itemRow.Name.ToString().Trim(),
                itemRow.Icon,
                itemUiCategoryName,
                cabinetRowId,
                cabinetSubCategoryName,
                repurchaseShopName,
                repurchasePrice);

            built.Add((ach.RowId, kindOrder, categoryOrder, ach.Order, entry));
            sortedKinds.Add((kindOrder, kindId, kindName.Length > 0 ? kindName : "未分类"));
        }

        built.Sort(static (a, b) =>
        {
            var cmp = a.KindOrder.CompareTo(b.KindOrder);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.CategoryOrder.CompareTo(b.CategoryOrder);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.AchievementOrder.CompareTo(b.AchievementOrder);
            return cmp != 0 ? cmp : a.RowId.CompareTo(b.RowId);
        });

        var entries = new List<AchievementRewardEntry>(built.Count);
        var seenKinds = new HashSet<uint>();
        var kindOptions = new List<AchievementKindOption>();
        var itemIds = new HashSet<uint>();
        var armoireCount = 0;
        var repurchasableCount = 0;
        foreach (var item in built)
        {
            entries.Add(item.Entry);
            itemIds.Add(item.Entry.ItemId);
            if (item.Entry.CanStoreInArmoire)
            {
                armoireCount++;
            }

            if (item.Entry.CanRepurchase)
            {
                repurchasableCount++;
            }
        }

        sortedKinds.Sort(static (a, b) => a.KindOrder.CompareTo(b.KindOrder));
        foreach (var kind in sortedKinds)
        {
            if (seenKinds.Add(kind.KindId))
            {
                kindOptions.Add(new AchievementKindOption(kind.KindId, kind.KindName));
            }
        }

        this.log.Information(
            $"[StockMate] 成就奖励目录已就绪：共 {entries.Count} 个道具奖励成就（可入收藏柜 {armoireCount} 个，其他道具 {entries.Count - armoireCount} 个，失物管理人可回购 {repurchasableCount} 个）。");
        return new CatalogData(entries, kindOptions, itemIds);
    }

    private static Dictionary<(uint AchievementId, uint ItemId), RepurchaseOffer> BuildRepurchaseMap(
        ExcelSheet<GilShop>? gilShopSheet,
        SubrowExcelSheet<GilShopItem>? gilShopItemSheet,
        ExcelSheet<ExcelItem> itemSheet)
    {
        var map = new Dictionary<(uint AchievementId, uint ItemId), RepurchaseOffer>();
        if (gilShopSheet is null || gilShopItemSheet is null)
        {
            return map;
        }

        // 优先收集失物管理人「再次购买成就报酬 1/2/3」及按 AchievementRequired 限定的回购商店条目。
        foreach (var shopSubrows in gilShopItemSheet)
        {
            var shopId = shopSubrows.RowId;
            if (shopId == 0 || !gilShopSheet.TryGetRow(shopId, out var shop))
            {
                continue;
            }

            var shopName = shop.Name.ToString().Trim();
            if (shopName.Length == 0)
            {
                continue;
            }

            var isAchievementRepurchaseShop = shopName.StartsWith(RepurchaseShopNamePrefix, StringComparison.Ordinal);

            foreach (var row in shopSubrows)
            {
                var itemId = row.Item.RowId;
                var requiredAchId = row.AchievementRequired.RowId;
                if (itemId == 0 || (!isAchievementRepurchaseShop && requiredAchId == 0))
                {
                    continue;
                }

                var price = row.Item.ValueNullable?.PriceMid ?? 0u;
                if (price == 0 && itemSheet.TryGetRow(itemId, out var itemRow))
                {
                    price = itemRow.PriceMid;
                }

                var offer = new RepurchaseOffer(shopName, price, isAchievementRepurchaseShop);
                var exactKey = (requiredAchId, itemId);
                if (!map.TryGetValue(exactKey, out var existing) || (offer.IsAchievementRepurchaseShop && !existing.IsAchievementRepurchaseShop))
                {
                    map[exactKey] = offer;
                }

                if (isAchievementRepurchaseShop)
                {
                    var fallbackKey = (0u, itemId);
                    if (!map.ContainsKey(fallbackKey))
                    {
                        map[fallbackKey] = offer;
                    }
                }
            }
        }

        return map;
    }

    private unsafe AchievementArmoireReport Evaluate(CatalogData data, CharacterItemOwnershipSnapshot ownership, DateTime nowUtc)
    {
        var achievementLoaded = this.achievementReader.IsLoaded;
        var hasRewardBitmap = this.achievementReader.TryGetRewardBitmap(out var rewardBitmap, out var achievementLive);
        var rewardBitmapSpan = hasRewardBitmap
            ? new ReadOnlySpan<byte>(rewardBitmap, 0, Math.Min(rewardBitmap.Length, RewardBitmapByteLength))
            : ReadOnlySpan<byte>.Empty;

        var uiState = CsUIState.Instance();
        var snapshot = this.inventory.CurrentSnapshot;
        var cachedUnlockedSet = snapshot is not null && snapshot.UnlockedActionsScannedAtUtc != default
            ? new HashSet<uint>(snapshot.UnlockedAchievementItemIds)
            : null;
        var mergedUnlockedIds = cachedUnlockedSet is not null
            ? new HashSet<uint>(cachedUnlockedSet)
            : new HashSet<uint>();
        var observedLiveUnlock = false;

        var hasCabinetData = ownership.HasCabinetData;

        var statuses = new List<AchievementRewardStatus>(data.Entries.Count);
        foreach (var entry in data.Entries)
        {
            var completed = achievementLoaded && this.achievementReader.IsComplete(entry.AchievementId);
            var rawBit = completed && hasRewardBitmap && AchievementArmoireEvaluator.ReadRewardBitmapBit(rewardBitmapSpan, entry.RewardIndex);
            var claimed = rawBit;

            var inArmoire = entry.CanStoreInArmoire
                && hasCabinetData
                && ownership.IsInArmoireByCabinetRow(entry.CabinetRowId);

            var unlockStatus = ItemUnlockStatus.NotApplicable;
            if (completed && !entry.CanStoreInArmoire)
            {
                if (uiState != null)
                {
                    var itemExdPtr = ExdModule.GetItemRowById(entry.ItemId);
                    if (itemExdPtr != null)
                    {
                        unlockStatus = AchievementArmoireEvaluator.MapActionUnlockResult(
                            uiState->IsItemActionUnlocked(itemExdPtr));
                        if (unlockStatus == ItemUnlockStatus.Unlocked)
                        {
                            mergedUnlockedIds.Add(entry.ItemId);
                            observedLiveUnlock = true;
                        }
                        else if (unlockStatus is ItemUnlockStatus.NotUnlocked or ItemUnlockStatus.NotApplicable)
                        {
                            mergedUnlockedIds.Remove(entry.ItemId);
                            observedLiveUnlock = true;
                        }
                    }
                    else
                    {
                        unlockStatus = ItemUnlockStatus.Unknown;
                    }
                }
                else
                {
                    unlockStatus = ItemUnlockStatus.Unknown;
                }

                if (unlockStatus == ItemUnlockStatus.Unknown
                    && cachedUnlockedSet is not null
                    && cachedUnlockedSet.Contains(entry.ItemId))
                {
                    unlockStatus = ItemUnlockStatus.Unlocked;
                }
            }

            var heldLocations = completed ? ownership.GetLocations(entry.ItemId) : [];
            var heldInDresser = completed && ownership.IsInGlamourDresser(entry.ItemId);

            var state = AchievementArmoireEvaluator.DetermineState(
                completed: completed,
                claimed: claimed,
                canStoreInArmoire: entry.CanStoreInArmoire,
                hasCabinetData: hasCabinetData,
                inArmoire: inArmoire,
                heldAnywhere: heldLocations.Count > 0,
                canRepurchase: entry.CanRepurchase,
                unlockStatus: unlockStatus);

            statuses.Add(new AchievementRewardStatus
            {
                Entry = entry,
                State = state,
                Completed = completed,
                RewardClaimed = claimed,
                RawRewardBit = rawBit,
                InArmoire = inArmoire,
                UnlockStatus = unlockStatus,
                HeldInGlamourDresser = heldInDresser,
                HeldLocations = heldLocations,
            });
        }

        if (snapshot is not null && this.inventory.IsCurrentCharacterReady && observedLiveUnlock)
        {
            var sortedUnlockedIds = mergedUnlockedIds.ToList();
            sortedUnlockedIds.Sort();
            if (snapshot.UnlockedActionsScannedAtUtc == default
                || snapshot.UnlockedActionsScannedAtUtc < this.inventory.SessionStartedAtUtc
                || !snapshot.UnlockedAchievementItemIds.SequenceEqual(sortedUnlockedIds))
            {
                var effectiveNow = nowUtc >= this.inventory.SessionStartedAtUtc ? nowUtc : this.inventory.SessionStartedAtUtc;
                snapshot.UnlockedAchievementItemIds = sortedUnlockedIds;
                snapshot.UnlockedActionsScannedAtUtc = effectiveNow;
                snapshot.UpdatedAtUtc = effectiveNow;
                this.inventory.MarkSnapshotModified(effectiveNow);
            }
        }

        if (achievementLive && !this.bitmapDiagnosticLogged)
        {
            var diag = AchievementArmoireEvaluator.BuildBitmapDiagnostic(statuses);
            if (diag.TotalSamples > 0)
            {
                this.bitmapDiagnosticLogged = true;
                this.log.Information(
                    $"[StockMate] 成就奖励位图校验（已确认领取样本 {diag.TotalSamples}）：Unknown1[bit1={diag.Unknown1Bit1Samples}, bit0={diag.Unknown1Bit0Samples}]，Unknown2[bit1={diag.Unknown2Bit1Samples}, bit0={diag.Unknown2Bit0Samples}]。");
                if (diag.HasPolarityAnomaly)
                {
                    this.log.Warning(
                        "[StockMate] 检测到成就奖励位图极性与已持有/入柜/解锁样本存在反向偏差，请联系反馈以核对 Unknown1/Unknown2 位极性。");
                }
            }
        }

        return new AchievementArmoireReport(
            catalogReady: true,
            achievementDataLoaded: achievementLoaded,
            cabinetDataLive: ownership.CabinetDataLive,
            cabinetCachedAtUtc: ownership.CabinetCachedAtUtc,
            glamourDresserDataLive: ownership.GlamourDresserDataLive,
            glamourDresserCachedAtUtc: ownership.GlamourDresserCachedAtUtc,
            entries: statuses,
            kindOptions: data.KindOptions,
            achievementDataLive: achievementLive,
            achievementCachedAtUtc: this.achievementReader.CachedAtUtc);
    }

    private sealed record RepurchaseOffer(string ShopName, uint Price, bool IsAchievementRepurchaseShop);

    private sealed record CatalogData(
        List<AchievementRewardEntry> Entries,
        List<AchievementKindOption> KindOptions,
        HashSet<uint> ItemIds);
}
