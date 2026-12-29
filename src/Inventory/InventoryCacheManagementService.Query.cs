using System;
using System.Collections.Generic;

namespace StockMate.Inventory;

public sealed partial class InventoryCacheManagementService
{
    /// <summary>
    /// 按需构建角色库存缓存概览；当前角色始终置顶，其余角色按最后更新时间排序。
    /// </summary>
    public CacheOverviewModel BuildOverview(bool sortByLastUpdatedDescending = true)
    {
        var activeKey = this.lifecycle.ActiveCharacterKey;
        var charactersMap = this.lifecycle.Cache.Characters;
        var disambiguators = BuildCharacterDisambiguators(charactersMap);
        var summaries = new List<CachedCharacterSummary>(charactersMap.Count);

        foreach (var (key, snapshot) in charactersMap)
        {
            if (string.IsNullOrWhiteSpace(key) || snapshot is null)
            {
                continue;
            }

            summaries.Add(BuildCharacterSummary(
                key,
                snapshot,
                activeKey,
                disambiguators.GetValueOrDefault(key)));
        }

        summaries.Sort((a, b) => CompareCharacterSummaries(a, b, sortByLastUpdatedDescending));
        return new CacheOverviewModel(
            summaries.Count,
            this.store.TryGetCacheFileSizeBytes(),
            this.lifecycle.HasUnsavedChanges,
            activeKey,
            summaries);
    }

    /// <summary>
    /// 按需构建指定角色的缓存详情；查看历史角色时严格隔离当前登录角色的实时上下文，不切换当前快照。
    /// </summary>
    public CachedCharacterDetailModel? BuildCharacterDetail(string? characterKey)
    {
        if (string.IsNullOrWhiteSpace(characterKey)
            || !this.lifecycle.Cache.Characters.TryGetValue(characterKey, out var snapshot)
            || snapshot is null)
        {
            return null;
        }

        var activeKey = this.lifecycle.ActiveCharacterKey;
        var isCurrent = IsSameKey(characterKey, activeKey);
        var disambiguators = BuildCharacterDisambiguators(this.lifecycle.Cache.Characters);
        var summary = BuildCharacterSummary(
            characterKey,
            snapshot,
            activeKey,
            disambiguators.GetValueOrDefault(characterKey));

        var liveContext = isCurrent && this.isCurrentCharacterReady()
            ? this.getCurrentLiveContext()
            : null;
        var saddleUnlocked = isCurrent && this.isCurrentCharacterReady()
            ? this.isSaddleBagUnlocked()
            : null;
        var sessionStart = isCurrent ? this.lifecycle.SessionStartedAtUtc : (DateTime?)null;

        var playerBag = BuildStandardScopeSection("玩家背包", InventoryScope.PlayerBag, snapshot, isCurrent, liveContext, sessionStart, saddleUnlocked: true);
        var saddleBag = BuildStandardScopeSection("普通陆行鸟鞍囊", InventoryScope.SaddleBag, snapshot, isCurrent, liveContext, sessionStart, saddleUnlocked);
        var premiumSaddleBag = BuildPremiumSaddleBagSection(snapshot, isCurrent, liveContext, saddleUnlocked);
        var armory = BuildSimpleCountSection("已装备与兵装库", snapshot.ArmoryScannedAtUtc, snapshot.ArmoryAndEquippedItemIds.Count, "件装备", isCurrent, sessionStart);
        var armoire = BuildSimpleCountSection("收藏柜", snapshot.ArmoireScannedAtUtc, snapshot.ArmoireCabinetRowIds.Count, "项收藏", isCurrent, sessionStart);
        var glamourDresser = BuildSimpleCountSection("投影台", snapshot.GlamourDresserScannedAtUtc, snapshot.GlamourDresserItemIds.Count, "件幻化装备", isCurrent, sessionStart);
        var achievements = BuildSimpleCountSection("成就完成记录", snapshot.AchievementsScannedAtUtc, snapshot.CompletedAchievementIds.Count, "项成就", isCurrent, sessionStart);
        var unlockedItems = BuildSimpleCountSection("已解锁非入柜道具", snapshot.UnlockedActionsScannedAtUtc, snapshot.UnlockedAchievementItemIds.Count, "项道具", isCurrent, sessionStart);

        var retainers = BuildRetainerDetails(snapshot, isCurrent, liveContext, sessionStart);
        var retainerListConfirmed = isCurrent
            && liveContext is not null
            && liveContext.RetainerListReady
            && liveContext.RetainerListComplete
            && liveContext.LiveRetainers is not null;

        string? liveStatusHint = null;
        if (isCurrent)
        {
            if (!this.isCurrentCharacterReady())
            {
                liveStatusHint = "当前角色状态尚未完全同步，暂时按已保存记录展示。";
            }
            else if (liveContext is null || !liveContext.RetainerListReady)
            {
                liveStatusHint = "当前角色雇员列表尚未同步完成，暂不判定雇员是否解雇。";
            }
            else if (!liveContext.RetainerListComplete)
            {
                liveStatusHint = "当前角色雇员列表尚未完整加载，已保留全部历史雇员记录且不判定已解雇。";
            }
            else if (liveContext.LiveRetainers is { Count: 0 } && retainers.Count > 0)
            {
                liveStatusHint = "当前读取到的雇员列表为空；若已解雇全部雇员，可核对后手动清理历史记录。";
            }
        }

        return new CachedCharacterDetailModel(
            summary,
            playerBag,
            saddleBag,
            premiumSaddleBag,
            armory,
            armoire,
            glamourDresser,
            achievements,
            unlockedItems,
            retainers,
            retainerListConfirmed,
            liveStatusHint);
    }

    private static CachedCharacterSummary BuildCharacterSummary(
        string characterKey,
        CharacterInventorySnapshot snapshot,
        string? activeCharacterKey,
        string? disambiguator)
    {
        var retainerKeys = new HashSet<string>(StringComparer.Ordinal);
        var uniqueItems = new HashSet<uint>();
        var stackCount = 0;
        var totalQuantity = 0;
        var lastUpdated = snapshot.UpdatedAtUtc;

        for (var i = 0; i < snapshot.Containers.Count; i++)
        {
            var container = snapshot.Containers[i];
            if (container is null) continue;
            if (container.LastScannedAtUtc > lastUpdated) lastUpdated = container.LastScannedAtUtc;
            if (container.Scope == InventoryScope.Retainer && !string.IsNullOrWhiteSpace(container.RetainerKey))
            {
                retainerKeys.Add(container.RetainerKey);
            }

            for (var j = 0; j < container.Items.Count; j++)
            {
                var stack = container.Items[j];
                if (stack is null || stack.Quantity <= 0 || stack.ItemId == 0) continue;
                stackCount++;
                totalQuantity += stack.Quantity;
                uniqueItems.Add(stack.ItemId);
            }
        }

        foreach (var (retKey, equipped) in snapshot.RetainerEquippedByKey)
        {
            if (!string.IsNullOrWhiteSpace(retKey)) retainerKeys.Add(retKey);
            if (equipped is not null && equipped.ScannedAtUtc > lastUpdated) lastUpdated = equipped.ScannedAtUtc;
        }

        if (snapshot.ArmoryScannedAtUtc > lastUpdated) lastUpdated = snapshot.ArmoryScannedAtUtc;
        if (snapshot.ArmoireScannedAtUtc > lastUpdated) lastUpdated = snapshot.ArmoireScannedAtUtc;
        if (snapshot.GlamourDresserScannedAtUtc > lastUpdated) lastUpdated = snapshot.GlamourDresserScannedAtUtc;
        if (snapshot.AchievementsScannedAtUtc > lastUpdated) lastUpdated = snapshot.AchievementsScannedAtUtc;
        if (snapshot.UnlockedActionsScannedAtUtc > lastUpdated) lastUpdated = snapshot.UnlockedActionsScannedAtUtc;

        var isCurrent = IsSameKey(characterKey, activeCharacterKey);
        return new CachedCharacterSummary(
            characterKey,
            ResolveCharacterDisplayName(snapshot.CharacterName),
            disambiguator,
            isCurrent,
            retainerKeys.Count,
            stackCount,
            uniqueItems.Count,
            totalQuantity,
            lastUpdated,
            CanDelete: !isCurrent);
    }

    private static CachedSectionSummary BuildStandardScopeSection(
        string title,
        InventoryScope scope,
        CharacterInventorySnapshot snapshot,
        bool isCurrent,
        InventoryLiveContext? liveContext,
        DateTime? sessionStart,
        bool? saddleUnlocked)
    {
        var expectedPages = InventoryValidityEvaluator.GetExpectedPageCount(scope);
        CollectScopeStats(snapshot, scope, out var presentPages, out var stackCount, out var uniqueKinds, out var latestScan);
        var hasData = presentPages > 0;
        var summary = hasData ? $"{presentPages}/{expectedPages} 页 · {stackCount:N0} 格（{uniqueKinds:N0} 种）" : "暂无记录";

        if (!isCurrent)
        {
            return new CachedSectionSummary(
                title,
                hasData ? CacheContainerCategoryStatus.Historical : CacheContainerCategoryStatus.NotScanned,
                hasData ? "历史记录" : "无历史记录",
                summary,
                latestScan,
                stackCount,
                uniqueKinds,
                hasData,
                CanClear: false);
        }

        if (scope == InventoryScope.SaddleBag && saddleUnlocked is false)
        {
            return new CachedSectionSummary(
                title,
                hasData ? CacheContainerCategoryStatus.Unavailable : CacheContainerCategoryStatus.NotUnlocked,
                hasData ? "尚未解锁（保留历史记录）" : "尚未解锁",
                hasData ? summary : "未解锁",
                latestScan,
                stackCount,
                uniqueKinds,
                hasData,
                CanClear: false);
        }

        if (!hasData)
        {
            return new CachedSectionSummary(
                title,
                CacheContainerCategoryStatus.NotScanned,
                "尚未扫描",
                "暂无记录",
                null,
                0,
                0,
                HasCachedData: false,
                CanClear: false);
        }

        var evalContext = liveContext ?? (sessionStart.HasValue
            ? new InventoryLiveContext { SessionStartedAtUtc = sessionStart }
            : null);
        var status = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, scope, null, evalContext);
        var (categoryStatus, label) = MapFreshnessForCurrent(status.Freshness, status.Availability);
        return new CachedSectionSummary(
            title,
            categoryStatus,
            label,
            $"{status.PresentPageCount}/{status.ExpectedPageCount} 页 · {stackCount:N0} 格（{uniqueKinds:N0} 种）",
            status.LatestScannedAtUtc ?? latestScan,
            stackCount,
            uniqueKinds,
            HasCachedData: true,
            CanClear: false);
    }

    private static CachedSectionSummary BuildPremiumSaddleBagSection(
        CharacterInventorySnapshot snapshot,
        bool isCurrent,
        InventoryLiveContext? liveContext,
        bool? saddleUnlocked)
    {
        const string title = "高级陆行鸟鞍囊";
        var expectedPages = InventoryValidityEvaluator.PremiumSaddleBagPageCount;
        CollectScopeStats(snapshot, InventoryScope.PremiumSaddleBag, out var presentPages, out var stackCount, out var uniqueKinds, out var latestScan);
        var hasData = presentPages > 0;
        var summaryText = hasData ? $"{presentPages}/{expectedPages} 页 · {stackCount:N0} 格（{uniqueKinds:N0} 种）" : "暂无记录";

        if (!isCurrent)
        {
            return new CachedSectionSummary(
                title,
                hasData ? CacheContainerCategoryStatus.Historical : CacheContainerCategoryStatus.NotScanned,
                hasData ? "历史记录" : "无历史记录",
                summaryText,
                latestScan,
                stackCount,
                uniqueKinds,
                hasData,
                CanClear: hasData);
        }

        if (saddleUnlocked is false && !hasData)
        {
            return new CachedSectionSummary(
                title,
                CacheContainerCategoryStatus.NotUnlocked,
                "尚未解锁陆行鸟鞍囊",
                "未解锁",
                null,
                0,
                0,
                HasCachedData: false,
                CanClear: false);
        }

        var premiumAvailable = liveContext?.PremiumSaddleBagAvailable;
        if (premiumAvailable is false)
        {
            return new CachedSectionSummary(
                title,
                CacheContainerCategoryStatus.Unavailable,
                hasData ? "已停用（保留历史记录）" : "未开通",
                hasData ? summaryText : "未开通",
                latestScan,
                stackCount,
                uniqueKinds,
                hasData,
                CanClear: hasData,
                StatusNote: hasData
                    ? "高级陆行鸟鞍囊服务到期不代表其中物品消失。历史记录已自动保留供查看，不参与当前可用库存、分仓与备料计算。"
                    : null);
        }

        if (premiumAvailable is null)
        {
            return new CachedSectionSummary(
                title,
                CacheContainerCategoryStatus.Unconfirmed,
                hasData ? "权限暂时无法确认（历史记录）" : "权限暂时无法确认",
                summaryText,
                latestScan,
                stackCount,
                uniqueKinds,
                hasData,
                CanClear: false,
                StatusNote: hasData ? "待游戏状态同步确认权限后更新，期间保留历史缓存。" : null);
        }

        if (!hasData)
        {
            return new CachedSectionSummary(
                title,
                CacheContainerCategoryStatus.NotScanned,
                "已开通，尚未扫描",
                "暂无记录",
                null,
                0,
                0,
                HasCachedData: false,
                CanClear: false);
        }

        var status = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.PremiumSaddleBag, null, liveContext);
        var (categoryStatus, label) = MapFreshnessForCurrent(status.Freshness, status.Availability);
        return new CachedSectionSummary(
            title,
            categoryStatus,
            label,
            $"{status.PresentPageCount}/{status.ExpectedPageCount} 页 · {stackCount:N0} 格（{uniqueKinds:N0} 种）",
            status.LatestScannedAtUtc ?? latestScan,
            stackCount,
            uniqueKinds,
            HasCachedData: true,
            CanClear: false);
    }

    private static CachedSectionSummary BuildSimpleCountSection(
        string title,
        DateTime scannedAtUtc,
        int count,
        string unit,
        bool isCurrent,
        DateTime? sessionStart)
    {
        var hasScanned = scannedAtUtc != default;
        if (!hasScanned && count <= 0)
        {
            return new CachedSectionSummary(
                title,
                CacheContainerCategoryStatus.NotScanned,
                isCurrent ? "尚未扫描" : "无历史记录",
                "暂无记录",
                null,
                0,
                0,
                HasCachedData: false,
                CanClear: false);
        }

        var currentFresh = isCurrent && sessionStart.HasValue && scannedAtUtc >= sessionStart.Value;
        return new CachedSectionSummary(
            title,
            currentFresh ? CacheContainerCategoryStatus.CurrentSession : CacheContainerCategoryStatus.Historical,
            currentFresh ? "本次登录已扫描" : "历史记录",
            $"{count:N0} {unit}",
            hasScanned ? scannedAtUtc : null,
            count,
            count,
            HasCachedData: true,
            CanClear: false);
    }

    private static IReadOnlyList<CachedRetainerDetail> BuildRetainerDetails(
        CharacterInventorySnapshot snapshot,
        bool isCurrent,
        InventoryLiveContext? liveContext,
        DateTime? sessionStart)
    {
        var pagesByKey = new Dictionary<string, List<ContainerSnapshot>>(StringComparer.Ordinal);
        var allKeys = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < snapshot.Containers.Count; i++)
        {
            var container = snapshot.Containers[i];
            if (container is null || container.Scope != InventoryScope.Retainer || string.IsNullOrWhiteSpace(container.RetainerKey))
            {
                continue;
            }

            allKeys.Add(container.RetainerKey);
            if (!pagesByKey.TryGetValue(container.RetainerKey, out var list))
            {
                list = [];
                pagesByKey[container.RetainerKey] = list;
            }

            list.Add(container);
        }

        foreach (var retKey in snapshot.RetainerEquippedByKey.Keys)
        {
            if (!string.IsNullOrWhiteSpace(retKey)) allKeys.Add(retKey);
        }

        if (allKeys.Count == 0) return Array.Empty<CachedRetainerDetail>();

        var rawNames = new Dictionary<string, string>(allKeys.Count, StringComparer.Ordinal);
        foreach (var key in allKeys)
        {
            rawNames[key] = ResolveRetainerDisplayName(
                key,
                pagesByKey.GetValueOrDefault(key),
                snapshot.RetainerEquippedByKey.GetValueOrDefault(key),
                isCurrent ? liveContext : null);
        }

        var disambiguators = BuildNameDisambiguators(rawNames, "同名雇员");
        var details = new List<CachedRetainerDetail>(allKeys.Count);

        foreach (var key in allKeys)
        {
            pagesByKey.TryGetValue(key, out var pages);
            snapshot.RetainerEquippedByKey.TryGetValue(key, out var equipped);

            var uniqueItems = new HashSet<uint>();
            var stackCount = 0;
            var distinctPages = new HashSet<int>();
            DateTime? latestScan = null;
            var cachedOrder = int.MaxValue;

            if (pages is not null)
            {
                for (var i = 0; i < pages.Count; i++)
                {
                    var page = pages[i];
                    if (page.Page is >= 1 and <= InventoryValidityEvaluator.RetainerPageCount) distinctPages.Add(page.Page);
                    if (page.RetainerOrder.HasValue && page.RetainerOrder.Value < cachedOrder) cachedOrder = page.RetainerOrder.Value;
                    if (page.LastScannedAtUtc != default && (!latestScan.HasValue || page.LastScannedAtUtc > latestScan.Value))
                    {
                        latestScan = page.LastScannedAtUtc;
                    }

                    for (var j = 0; j < page.Items.Count; j++)
                    {
                        var stack = page.Items[j];
                        if (stack is null || stack.Quantity <= 0 || stack.ItemId == 0) continue;
                        stackCount++;
                        uniqueItems.Add(stack.ItemId);
                    }
                }
            }

            var equippedCount = equipped?.ItemIds.Count ?? 0;
            if (equipped is not null && equipped.ScannedAtUtc != default
                && (!latestScan.HasValue || equipped.ScannedAtUtc > latestScan.Value))
            {
                latestScan = equipped.ScannedAtUtc;
            }

            var isEquipmentOnly = distinctPages.Count == 0 && equipped is not null;
            var (sortOrder, status, statusLabel, canDelete, actionHint) = ResolveRetainerStatus(
                key,
                pages,
                equipped,
                distinctPages.Count,
                isEquipmentOnly,
                cachedOrder,
                isCurrent,
                liveContext,
                sessionStart);

            details.Add(new CachedRetainerDetail(
                key,
                rawNames[key],
                disambiguators.GetValueOrDefault(key),
                sortOrder,
                distinctPages.Count,
                stackCount,
                uniqueItems.Count,
                equippedCount,
                isEquipmentOnly,
                latestScan,
                status,
                statusLabel,
                canDelete,
                actionHint));
        }

        details.Sort(static (a, b) =>
        {
            var orderCmp = a.SortOrder.CompareTo(b.SortOrder);
            if (orderCmp != 0) return orderCmp;
            var nameCmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.Ordinal);
            return nameCmp != 0 ? nameCmp : string.Compare(a.RetainerKey, b.RetainerKey, StringComparison.Ordinal);
        });
        return details;
    }

    private static (int SortOrder, CacheContainerCategoryStatus Status, string Label, bool CanDelete, string? Hint) ResolveRetainerStatus(
        string key,
        List<ContainerSnapshot>? pages,
        RetainerEquippedSnapshot? equipped,
        int cachedPageCount,
        bool isEquipmentOnly,
        int cachedOrder,
        bool isCurrent,
        InventoryLiveContext? liveContext,
        DateTime? sessionStart)
    {
        if (!isCurrent)
        {
            return (cachedOrder, CacheContainerCategoryStatus.Historical, isEquipmentOnly ? "历史装备记录" : "历史记录", true, null);
        }

        if (liveContext is null || !liveContext.RetainerListReady || liveContext.LiveRetainers is null)
        {
            return (cachedOrder, CacheContainerCategoryStatus.Unconfirmed, "雇员列表未同步", false, "雇员列表尚未加载完成，暂无法确认状态。");
        }

        if (!liveContext.RetainerListComplete)
        {
            return (cachedOrder, CacheContainerCategoryStatus.Unconfirmed, "雇员列表未完整加载", false,
                "雇员列表仅加载了一部分，已保留记录以防误删。");
        }

        if (liveContext.LiveRetainers.TryGetValue(key, out var liveState))
        {
            if (!liveState.IsAvailable)
            {
                return (liveState.SortOrder, CacheContainerCategoryStatus.Unavailable, "已停用（历史记录）", true,
                    "额外雇员服务到期不会自动删除记录，确认不再需要时可手动清理。");
            }

            if (cachedPageCount > 0)
            {
                var logical = InventoryValidityEvaluator.EvaluateLogicalContainerPages(InventoryScope.Retainer, key, pages!, liveContext);
                var (status, label) = MapFreshnessForCurrent(logical.Freshness, logical.Availability);
                return (liveState.SortOrder, status, label, false, "当前角色在用雇员无需在此清理。");
            }

            var eqFresh = sessionStart.HasValue && equipped is not null && equipped.ScannedAtUtc >= sessionStart.Value;
            return (liveState.SortOrder,
                eqFresh ? CacheContainerCategoryStatus.CurrentSession : CacheContainerCategoryStatus.Historical,
                eqFresh ? "本次登录已扫描装备" : (isEquipmentOnly ? "历史装备记录" : "历史记录"),
                false,
                "当前角色在用雇员无需在此清理。");
        }

        if (liveContext.LiveRetainers.Count == 0)
        {
            return (cachedOrder, CacheContainerCategoryStatus.NotInEmptyRoster, "未出现在当前雇员列表", true,
                "当前雇员列表为空；若已解雇全部雇员，可确认后手动删除。");
        }

        return (cachedOrder, CacheContainerCategoryStatus.Removed, "已从当前雇员列表移除", true,
            "该雇员已不在当前雇员列表中，可安全删除其本地缓存。");
    }

    private static void CollectScopeStats(
        CharacterInventorySnapshot snapshot,
        InventoryScope scope,
        out int presentPages,
        out int stackCount,
        out int uniqueKinds,
        out DateTime? latestScan)
    {
        var pageNumbers = new HashSet<int>();
        var items = new HashSet<uint>();
        stackCount = 0;
        latestScan = null;
        var expectedPages = InventoryValidityEvaluator.GetExpectedPageCount(scope);

        for (var i = 0; i < snapshot.Containers.Count; i++)
        {
            var container = snapshot.Containers[i];
            if (container is null || container.Scope != scope) continue;
            if (container.Page >= 1 && container.Page <= expectedPages) pageNumbers.Add(container.Page);
            if (container.LastScannedAtUtc != default && (!latestScan.HasValue || container.LastScannedAtUtc > latestScan.Value))
            {
                latestScan = container.LastScannedAtUtc;
            }

            for (var j = 0; j < container.Items.Count; j++)
            {
                var stack = container.Items[j];
                if (stack is null || stack.Quantity <= 0 || stack.ItemId == 0) continue;
                stackCount++;
                items.Add(stack.ItemId);
            }
        }

        presentPages = pageNumbers.Count;
        uniqueKinds = items.Count;
    }

    private static (CacheContainerCategoryStatus Status, string Label) MapFreshnessForCurrent(
        InventoryDataFreshness freshness,
        InventoryContainerAvailability availability)
    {
        if (availability == InventoryContainerAvailability.Unavailable)
        {
            return (CacheContainerCategoryStatus.Unavailable, "已停用（历史记录）");
        }

        if (availability == InventoryContainerAvailability.Removed)
        {
            return (CacheContainerCategoryStatus.Removed, "已从当前雇员列表移除");
        }

        return freshness switch
        {
            InventoryDataFreshness.Current => (CacheContainerCategoryStatus.CurrentSession, "本次登录已扫描"),
            InventoryDataFreshness.Partial => (CacheContainerCategoryStatus.PartialSession, "部分页面已扫描"),
            InventoryDataFreshness.Unconfirmed => (CacheContainerCategoryStatus.Unconfirmed, "暂时无法确认"),
            _ => (CacheContainerCategoryStatus.Historical, "历史记录"),
        };
    }

    private static Dictionary<string, string> BuildCharacterDisambiguators(
        IReadOnlyDictionary<string, CharacterInventorySnapshot> characters)
    {
        var names = new Dictionary<string, string>(characters.Count, StringComparer.Ordinal);
        foreach (var (key, snapshot) in characters)
        {
            if (!string.IsNullOrWhiteSpace(key) && snapshot is not null)
            {
                names[key] = ResolveCharacterDisplayName(snapshot.CharacterName);
            }
        }

        return BuildNameDisambiguators(names, "同名记录");
    }

    private static Dictionary<string, string> BuildNameDisambiguators(
        IReadOnlyDictionary<string, string> displayNameByKey,
        string prefix)
    {
        var byName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (key, name) in displayNameByKey)
        {
            if (!byName.TryGetValue(name, out var keys))
            {
                keys = [];
                byName[name] = keys;
            }

            keys.Add(key);
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var keys in byName.Values)
        {
            if (keys.Count <= 1) continue;
            keys.Sort(StringComparer.Ordinal);
            for (var i = 0; i < keys.Count; i++)
            {
                result[keys[i]] = $"{prefix} {i + 1}";
            }
        }

        return result;
    }

    private static int CompareCharacterSummaries(
        CachedCharacterSummary a,
        CachedCharacterSummary b,
        bool sortByLastUpdatedDescending)
    {
        if (a.IsCurrentCharacter != b.IsCurrentCharacter) return a.IsCurrentCharacter ? -1 : 1;
        var timeCmp = sortByLastUpdatedDescending
            ? b.LastUpdatedAtUtc.CompareTo(a.LastUpdatedAtUtc)
            : a.LastUpdatedAtUtc.CompareTo(b.LastUpdatedAtUtc);
        if (timeCmp != 0) return timeCmp;
        var nameCmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.Ordinal);
        return nameCmp != 0 ? nameCmp : string.Compare(a.CharacterKey, b.CharacterKey, StringComparison.Ordinal);
    }

    private static string ResolveCharacterDisplayName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "未命名角色" : name.Trim();

    private static string FormatCharacterLabel(CharacterInventorySnapshot snapshot, string? disambiguator)
    {
        var name = ResolveCharacterDisplayName(snapshot.CharacterName);
        return string.IsNullOrEmpty(disambiguator) ? name : $"{name}（{disambiguator}）";
    }

    private static string ResolveRetainerDisplayName(
        string retainerKey,
        List<ContainerSnapshot>? pages,
        RetainerEquippedSnapshot? equipped,
        InventoryLiveContext? liveContext)
    {
        if (liveContext?.LiveRetainers is not null
            && liveContext.LiveRetainers.TryGetValue(retainerKey, out var live)
            && !string.IsNullOrWhiteSpace(live.Name))
        {
            return live.Name.Trim();
        }

        if (pages is not null)
        {
            ContainerSnapshot? latestNamed = null;
            for (var i = 0; i < pages.Count; i++)
            {
                var page = pages[i];
                if (!string.IsNullOrWhiteSpace(page.RetainerName)
                    && (latestNamed is null || page.LastScannedAtUtc > latestNamed.LastScannedAtUtc))
                {
                    latestNamed = page;
                }
            }

            if (latestNamed is not null) return latestNamed.RetainerName!.Trim();
        }

        return !string.IsNullOrWhiteSpace(equipped?.RetainerName) ? equipped.RetainerName.Trim() : "未命名雇员";
    }
}
