using System;
using System.Collections.Generic;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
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
/// 1) 从本地游戏表构建全部 192 个「成就界面道具奖励」目录（含 94 个可入收藏柜装备与 98 个坐骑/宠物/鸟甲/幻卡等其他道具，以及失物管理人回购信息）；
/// 2) 实时读取角色成就完成位图、成就奖励领取位图、收藏柜（实时优先 + 本地持久化缓存兜底）、投影台（实时优先 + 本地持久化缓存兜底）、非入柜消耗品解锁状态与各容器持有位置；
/// 3) 生成「待领取 / 待存入收藏柜 / 已领取未使用 / 疑似丢弃可回购 / 待确认收藏柜 / 已入收藏柜 / 已解锁」分类报告；
/// 4) 支持调用 AgentAchievement.OpenById 一键定位到游戏内对应成就。
/// 全程只读本地游戏状态与数据表，不会自动领取奖励或移动任何物品。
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

    /// <summary>奖励领取位图可用位数（26 字节 × 8）。</summary>
    private const int RewardBitmapCapacityBits = RewardBitmapByteLength * 8;

    private const string RepurchaseShopNamePrefix = "再次购买成就报酬";
    private const double EvaluationIntervalSeconds = 0.75d;
    private const double AutoRequestRetrySeconds = 6.0d;
    private const int MaxAutoRequestAttempts = 3;

    private static readonly (GameInventoryType Type, string Label)[] LiveHeldContainers =
    [
        (GameInventoryType.EquippedItems, "已装备"),
        (GameInventoryType.ArmoryMainHand, "兵装库"),
        (GameInventoryType.ArmoryOffHand, "兵装库"),
        (GameInventoryType.ArmoryHead, "兵装库"),
        (GameInventoryType.ArmoryBody, "兵装库"),
        (GameInventoryType.ArmoryHands, "兵装库"),
        (GameInventoryType.ArmoryWaist, "兵装库"),
        (GameInventoryType.ArmoryLegs, "兵装库"),
        (GameInventoryType.ArmoryFeets, "兵装库"),
        (GameInventoryType.ArmoryEar, "兵装库"),
        (GameInventoryType.ArmoryNeck, "兵装库"),
        (GameInventoryType.ArmoryWrist, "兵装库"),
        (GameInventoryType.ArmoryRings, "兵装库"),
        (GameInventoryType.ArmorySoulCrystal, "兵装库"),
    ];

    private readonly IDataManager dataManager;
    private readonly IGameInventory gameInventory;
    private readonly IPluginLog log;
    private readonly InventoryScanService inventory;

    private CatalogData? catalog;
    private bool catalogBuildFailed;
    private string? lastCharacterKey;
    private DateTime lastEvaluationUtc = DateTime.MinValue;
    private long lastEvaluatedSnapshotRevision = -1;
    private AchievementArmoireReport cachedReport = AchievementArmoireReport.Empty;
    private DateTime lastRequestAttemptUtc = DateTime.MinValue;
    private int autoRequestAttempts;
    private bool bitmapDiagnosticLogged;

    public AchievementArmoireService(
        IDataManager dataManager,
        IGameInventory gameInventory,
        IPluginLog log,
        InventoryScanService inventory)
    {
        this.dataManager = dataManager;
        this.gameInventory = gameInventory;
        this.log = log;
        this.inventory = inventory;
    }

    /// <summary>是否已成功读取到当前角色的成就完成位图（需先请求成就列表或打开过游戏内成就界面）。</summary>
    public unsafe bool IsAchievementDataLoaded
    {
        get
        {
            var achievement = CsAchievement.Instance();
            return achievement != null && achievement->IsLoaded();
        }
    }

    /// <summary>是否正在等待服务端返回角色成就数据。</summary>
    public unsafe bool IsAchievementRequestPending
    {
        get
        {
            var achievement = CsAchievement.Instance();
            return achievement != null && achievement->State == CsAchievement.AchievementState.Requested;
        }
    }

    /// <summary>
    /// 返回当前角色成就与收藏柜检索报告（0.75 秒节流 + 库存快照修订号 + 角色切换检测，可在绘制循环中安全调用）。
    /// </summary>
    public AchievementArmoireReport GetReport()
    {
        this.HandleCharacterChangeIfNeeded();

        var now = DateTime.UtcNow;
        var snapshotRevision = this.inventory.SnapshotRevision;
        if (this.cachedReport.CatalogReady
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

        this.lastEvaluationUtc = now;
        this.cachedReport = this.Evaluate(this.catalog, now);
        this.lastEvaluatedSnapshotRevision = this.inventory.SnapshotRevision;
        return this.cachedReport;
    }

    /// <summary>强制下一次 GetReport 重新评估（用于手动刷新按钮）。</summary>
    public void Invalidate()
    {
        this.lastEvaluationUtc = DateTime.MinValue;
        this.lastEvaluatedSnapshotRevision = -1;
    }

    /// <summary>
    /// 进入本页时自动请求一次成就数据（等价于打开游戏内成就界面时的数据拉取）。
    /// 失败后间隔重试，最多自动尝试 3 次，之后由玩家手动点击「读取成就数据」或打开游戏成就界面。
    /// </summary>
    public unsafe void EnsureAchievementDataRequested()
    {
        this.HandleCharacterChangeIfNeeded();

        if (!this.inventory.IsLoggedIn)
        {
            return;
        }

        var achievement = CsAchievement.Instance();
        if (achievement == null)
        {
            return;
        }

        if (achievement->IsLoaded())
        {
            this.autoRequestAttempts = 0;
            return;
        }

        if (achievement->State == CsAchievement.AchievementState.Requested
            || this.autoRequestAttempts >= MaxAutoRequestAttempts)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - this.lastRequestAttemptUtc).TotalSeconds < AutoRequestRetrySeconds)
        {
            return;
        }

        this.lastRequestAttemptUtc = now;
        this.autoRequestAttempts++;
        achievement->RequestCompletedAchievements();
        this.log.Information($"[StockMate] 已自动请求角色成就数据（第 {this.autoRequestAttempts} 次）。");
    }

    /// <summary>手动请求角色成就数据（由玩家点击按钮触发）。</summary>
    public unsafe bool RequestAchievementData()
    {
        this.HandleCharacterChangeIfNeeded();

        if (!this.inventory.IsLoggedIn)
        {
            return false;
        }

        var achievement = CsAchievement.Instance();
        if (achievement == null || achievement->IsLoaded())
        {
            return false;
        }

        this.lastRequestAttemptUtc = DateTime.UtcNow;
        this.autoRequestAttempts = 0;
        if (achievement->State != CsAchievement.AchievementState.Requested)
        {
            achievement->RequestCompletedAchievements();
            this.log.Information("[StockMate] 已手动请求角色成就数据。");
        }

        return true;
    }

    /// <summary>打开游戏内成就界面（角色 → 成就）。</summary>
    public unsafe bool OpenAchievementUi()
    {
        if (!this.inventory.IsLoggedIn)
        {
            return false;
        }

        var agent = AgentAchievement.Instance();
        if (agent == null)
        {
            return false;
        }

        agent->Show();
        return true;
    }

    /// <summary>一键打开游戏内成就界面并直接定位到指定成就（便于直接点击领取奖励）。</summary>
    public unsafe bool OpenAchievementById(uint achievementId)
    {
        if (!this.inventory.IsLoggedIn || achievementId == 0)
        {
            return false;
        }

        var agent = AgentAchievement.Instance();
        if (agent == null)
        {
            return false;
        }

        agent->OpenById(achievementId);
        return true;
    }

    private void HandleCharacterChangeIfNeeded()
    {
        var currentKey = this.inventory.IsLoggedIn ? this.inventory.ActiveCharacterKey : null;
        if (string.Equals(currentKey, this.lastCharacterKey, StringComparison.Ordinal))
        {
            return;
        }

        this.lastCharacterKey = currentKey;
        this.autoRequestAttempts = 0;
        this.lastRequestAttemptUtc = DateTime.MinValue;
        this.lastEvaluationUtc = DateTime.MinValue;
        this.lastEvaluatedSnapshotRevision = -1;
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

            var achievementName = ach.Name.ExtractText().Trim();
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
                categoryName = categoryRow.Name.ExtractText().Trim();
                categoryOrder = categoryRow.Order;
                kindId = categoryRow.AchievementKind.RowId;
                if (kindSheet is not null && kindSheet.TryGetRow(kindId, out var kindRow))
                {
                    kindName = kindRow.Name.ExtractText().Trim();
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
                itemUiCategoryName = uiCatRow.Name.ExtractText().Trim();
            }

            var cabinetRowId = 0u;
            var cabinetSubCategoryName = string.Empty;
            if (cabinetRowByItem.TryGetValue(itemId, out var cabinetRow))
            {
                cabinetRowId = cabinetRow.RowId;
                if (cabinetSubCategorySheet is not null
                    && cabinetSubCategorySheet.TryGetRow(cabinetRow.SubCategory.RowId, out var subCategoryRow))
                {
                    cabinetSubCategoryName = subCategoryRow.Name.ExtractText().Trim();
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
                ach.Description.ExtractText().Trim(),
                kindId,
                kindName,
                categoryId,
                categoryName,
                categoryPath,
                ach.Points,
                rewardIndex,
                rewardSource,
                itemId,
                itemRow.Name.ExtractText().Trim(),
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

            var shopName = shop.Name.ExtractText().Trim();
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

    private unsafe AchievementArmoireReport Evaluate(CatalogData data, DateTime nowUtc)
    {
        var snapshot = this.inventory.CurrentSnapshot;

        var achievement = CsAchievement.Instance();
        var achievementLoaded = this.inventory.IsLoggedIn && achievement != null && achievement->IsLoaded();

        var uiState = CsUIState.Instance();
        var cabinetLive = this.inventory.IsLoggedIn && uiState != null && uiState->Cabinet.IsCabinetLoaded();

        var mirage = MirageManager.Instance();
        var dresserLive = this.inventory.IsLoggedIn && mirage != null && mirage->PrismBoxLoaded;

        // 若实时内存里收藏柜或投影台刚加载好，顺带触发一次持久化缓存更新。
        if (cabinetLive || dresserLive)
        {
            this.inventory.TrySyncArmoireAndGlamourDresser(nowUtc);
        }

        var cabinetCachedAtUtc = snapshot?.ArmoireScannedAtUtc ?? default;
        var hasCabinetData = cabinetLive || cabinetCachedAtUtc != default;
        HashSet<uint>? cachedCabinetRows = null;
        if (!cabinetLive && snapshot is not null && cabinetCachedAtUtc != default)
        {
            cachedCabinetRows = [.. snapshot.ArmoireCabinetRowIds];
        }

        var dresserCachedAtUtc = snapshot?.GlamourDresserScannedAtUtc ?? default;
        HashSet<uint>? dresserItemIds = null;
        if (dresserLive)
        {
            dresserItemIds = [];
            var prismBoxItemIds = mirage->PrismBoxItemIds;
            for (var i = 0; i < prismBoxItemIds.Length; i++)
            {
                var baseId = AchievementArmoireEvaluator.NormalizePrismBoxItemId(prismBoxItemIds[i]);
                if (baseId != 0)
                {
                    dresserItemIds.Add(baseId);
                }
            }
        }
        else if (snapshot is not null && dresserCachedAtUtc != default)
        {
            dresserItemIds = [.. snapshot.GlamourDresserItemIds];
        }

        var liveHeld = new Dictionary<uint, List<string>>();
        var snapshotHeld = new Dictionary<uint, List<string>>();
        if (achievementLoaded)
        {
            // 1) 实时兵装库 / 装备栏（不在库存快照范围内，单独读取）。
            foreach (var (type, label) in LiveHeldContainers)
            {
                var items = this.gameInventory.GetInventoryItems(type);
                foreach (var item in items)
                {
                    if (item.IsEmpty || item.Quantity <= 0)
                    {
                        continue;
                    }

                    var itemId = item.BaseItemId;
                    if (data.ItemIds.Contains(itemId))
                    {
                        AddLocation(liveHeld, itemId, label);
                    }
                }
            }

            // 1.5) 实时当前打开雇员的装备栏（若当前正打开雇员，实时优先于本地缓存）。
            string? liveRetainerEquippedKey = null;
            if (this.inventory.ActiveRetainerId != 0)
            {
                var invManager = InventoryManager.Instance();
                var retEqContainer = invManager != null
                    ? invManager->GetInventoryContainer((InventoryType)GameInventoryType.RetainerEquippedItems)
                    : null;
                if (retEqContainer != null && (retEqContainer->IsLoaded || (retEqContainer->Items != null && retEqContainer->Size > 0)))
                {
                    liveRetainerEquippedKey = this.inventory.ActiveRetainerKey;
                    var activeRetName = this.inventory.ActiveRetainerName;
                    var eqLabel = string.IsNullOrWhiteSpace(activeRetName)
                        ? "当前雇员装备中"
                        : $"雇员「{activeRetName}」装备中";
                    var eqItems = this.gameInventory.GetInventoryItems(GameInventoryType.RetainerEquippedItems);
                    foreach (var item in eqItems)
                    {
                        if (item.IsEmpty || item.Quantity <= 0)
                        {
                            continue;
                        }

                        var itemId = item.BaseItemId;
                        if (data.ItemIds.Contains(itemId))
                        {
                            AddLocation(liveHeld, itemId, eqLabel);
                        }
                    }
                }
            }

            // 2) 背包 / 陆行鸟包 / 已缓存的雇员仓库与雇员装备栏（复用库存快照）。
            if (snapshot is not null)
            {
                foreach (var container in snapshot.Containers)
                {
                    var label = FormatContainerLocation(container);
                    foreach (var stack in container.Items)
                    {
                        if (stack.Quantity > 0 && data.ItemIds.Contains(stack.ItemId))
                        {
                            AddLocation(snapshotHeld, stack.ItemId, label);
                        }
                    }
                }

                foreach (var (retKey, equippedSnap) in snapshot.RetainerEquippedByKey)
                {
                    if (string.Equals(retKey, liveRetainerEquippedKey, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var eqLabel = string.IsNullOrWhiteSpace(equippedSnap.RetainerName)
                        ? "雇员装备中"
                        : $"雇员「{equippedSnap.RetainerName}」装备中";
                    foreach (var itemId in equippedSnap.ItemIds)
                    {
                        if (data.ItemIds.Contains(itemId))
                        {
                            AddLocation(snapshotHeld, itemId, eqLabel);
                        }
                    }
                }
            }
        }

        var rewardBitmapSpan = achievementLoaded
            ? new ReadOnlySpan<byte>((byte*)achievement + RewardBitmapOffset, RewardBitmapByteLength)
            : ReadOnlySpan<byte>.Empty;

        var statuses = new List<AchievementRewardStatus>(data.Entries.Count);
        foreach (var entry in data.Entries)
        {
            var completed = achievementLoaded && achievement->IsComplete((int)entry.AchievementId);
            var rawBit = completed && AchievementArmoireEvaluator.ReadRewardBitmapBit(rewardBitmapSpan, entry.RewardIndex);
            var claimed = rawBit;

            var inArmoire = false;
            if (entry.CanStoreInArmoire && hasCabinetData)
            {
                inArmoire = cabinetLive
                    ? uiState->Cabinet.IsItemInCabinet(entry.CabinetRowId)
                    : cachedCabinetRows is not null && cachedCabinetRows.Contains(entry.CabinetRowId);
            }

            var unlockStatus = ItemUnlockStatus.NotApplicable;
            if (completed && !entry.CanStoreInArmoire && uiState != null)
            {
                var itemExdPtr = ExdModule.GetItemRowById(entry.ItemId);
                if (itemExdPtr != null)
                {
                    unlockStatus = AchievementArmoireEvaluator.MapActionUnlockResult(
                        uiState->IsItemActionUnlocked(itemExdPtr));
                }
                else
                {
                    unlockStatus = ItemUnlockStatus.Unknown;
                }
            }

            var heldLocations = new List<string>();
            if (completed)
            {
                if (liveHeld.TryGetValue(entry.ItemId, out var liveLocations))
                {
                    AddUniqueRange(heldLocations, liveLocations);
                }

                if (snapshotHeld.TryGetValue(entry.ItemId, out var snapshotLocations))
                {
                    AddUniqueRange(heldLocations, snapshotLocations);
                }
            }

            var heldInDresser = completed && dresserItemIds is not null && dresserItemIds.Contains(entry.ItemId);
            if (heldInDresser)
            {
                AddUnique(heldLocations, dresserLive ? "投影台" : "投影台(缓存)");
            }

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

        if (achievementLoaded && !this.bitmapDiagnosticLogged)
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
            cabinetDataLive: cabinetLive,
            cabinetCachedAtUtc: cabinetCachedAtUtc,
            glamourDresserDataLive: dresserLive,
            glamourDresserCachedAtUtc: dresserCachedAtUtc,
            entries: statuses,
            kindOptions: data.KindOptions);
    }

    private static string FormatContainerLocation(ContainerSnapshot container) => container.Scope switch
    {
        InventoryScope.PlayerBag => $"背包第{container.Page}页",
        InventoryScope.SaddleBag => $"陆行鸟包第{container.Page}页",
        InventoryScope.PremiumSaddleBag => $"高级陆行鸟包第{container.Page}页",
        InventoryScope.Retainer => string.IsNullOrWhiteSpace(container.RetainerName)
            ? "雇员仓库"
            : $"雇员「{container.RetainerName}」",
        _ => "库存",
    };

    private static void AddLocation(Dictionary<uint, List<string>> map, uint itemId, string label)
    {
        if (!map.TryGetValue(itemId, out var labels))
        {
            labels = [];
            map[itemId] = labels;
        }

        AddUnique(labels, label);
    }

    private static void AddUnique(List<string> labels, string label)
    {
        if (!labels.Contains(label))
        {
            labels.Add(label);
        }
    }

    private static void AddUniqueRange(List<string> target, List<string> source)
    {
        foreach (var label in source)
        {
            AddUnique(target, label);
        }
    }

    private sealed record RepurchaseOffer(string ShopName, uint Price, bool IsAchievementRepurchaseShop);

    private sealed record CatalogData(
        List<AchievementRewardEntry> Entries,
        List<AchievementKindOption> KindOptions,
        HashSet<uint> ItemIds);
}
