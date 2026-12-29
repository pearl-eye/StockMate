using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using StockMate.Achievements;
using CsPlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using CsUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using ExcelCabinet = Lumina.Excel.Sheets.Cabinet;

namespace StockMate.Inventory;

public sealed partial class InventoryScanService
{
    /// <summary>
    /// 供自动扫描状态机在目标雇员界面稳定后，定点采集该雇员的 7 页仓库快照。
    /// </summary>
    internal bool TryCaptureActiveRetainerForAutoScan(
        ulong expectedRetainerId,
        int expectedItemCount,
        bool allowFallbackWithoutLoadedFlag,
        out int capturedStacks,
        out bool usedFallback)
    {
        return this.TryCaptureActiveRetainerCore(
            expectedRetainerId,
            expectedItemCount,
            allowFallbackWithoutLoadedFlag,
            allowEmptyOverwrite: false,
            out capturedStacks,
            out usedFallback);
    }

    /// <summary>
    /// 在完成卖店或丢弃等变更后刷新当前雇员的 7 页仓库缓存（允许合法变为空仓库）。
    /// </summary>
    internal bool TryRefreshActiveRetainerAfterMutation(ulong expectedRetainerId)
    {
        return this.TryCaptureActiveRetainerCore(
            expectedRetainerId,
            expectedItemCount: 0,
            allowFallbackWithoutLoadedFlag: true,
            allowEmptyOverwrite: true,
            out _,
            out _);
    }

    private bool TryCaptureActiveRetainerCore(
        ulong expectedRetainerId,
        int expectedItemCount,
        bool allowFallbackWithoutLoadedFlag,
        bool allowEmptyOverwrite,
        out int capturedStacks,
        out bool usedFallback)
    {
        capturedStacks = 0;
        usedFallback = false;

        if (this.currentSnapshot is null || expectedRetainerId == 0)
        {
            return false;
        }

        var currentRetainerId = GetActiveRetainerId();
        if (currentRetainerId != expectedRetainerId)
        {
            return false;
        }

        var allPagesLoaded = AreRetainerPagesLoaded();
        if (!allPagesLoaded && (!allowFallbackWithoutLoadedFlag || !AreRetainerPagesAvailable()))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        var retainerKey = InventoryKeys.AnonymizeId(currentRetainerId);
        var (retainerName, retainerOrder) = ResolveRetainerDetails(currentRetainerId, retainerKey);

        this.activeRetainerId = currentRetainerId;
        this.ActiveRetainerName = retainerName;

        var captured = this.CaptureRetainerPagesCore(retainerKey, retainerName, retainerOrder, now,
            allPagesLoaded, expectedItemCount, allowEmptyOverwrite, out capturedStacks);
        usedFallback = captured && !allPagesLoaded;
        return captured;
    }

    private bool CaptureRetainerPagesCore(
        string retainerKey,
        string retainerName,
        int? retainerOrder,
        DateTime now,
        bool requireLoadedFlag,
        int expectedItemCount,
        bool allowEmptyOverwrite,
        out int capturedStacks)
    {
        capturedStacks = 0;
        if (this.currentSnapshot is null)
        {
            return false;
        }

        // 先整批读取，任意一页未就绪都不写入，避免出现半套快照。
        var pageItems = new List<ItemStackSnapshot>[RetainerPageTypes.Length];
        var totalStacks = 0;
        for (var page = 0; page < RetainerPageTypes.Length; page++)
        {
            if (!this.TryReadContainer(RetainerPageTypes[page], out var items, requireLoadedFlag))
            {
                return false;
            }

            pageItems[page] = items;
            totalStacks += items.Count;
        }

        // 游戏元数据表明该雇员仓库非空但本次读出 0 格，继续等待数据完全同步，防止误覆盖为空快照。
        if (!allowEmptyOverwrite && expectedItemCount > 0 && totalStacks == 0)
        {
            return false;
        }

        // 未置位 IsLoaded 时，全空读取不能覆盖非空缓存，除非刚完成主动变更。
        if (!allowEmptyOverwrite && !requireLoadedFlag && totalStacks == 0)
        {
            var hadItems = this.currentSnapshot.Containers.Any(
                container => container.Scope == InventoryScope.Retainer
                    && string.Equals(container.RetainerKey, retainerKey, StringComparison.Ordinal)
                    && container.Items.Count > 0);
            if (hadItems)
            {
                return false;
            }
        }

        for (var page = 0; page < RetainerPageTypes.Length; page++)
        {
            this.UpsertContainer(
                InventoryKeys.RetainerPage(retainerKey, page + 1),
                InventoryScope.Retainer,
                page + 1,
                retainerKey,
                retainerName,
                retainerOrder,
                pageItems[page],
                now);
        }

        this.CaptureActiveRetainerEquipped(retainerKey, retainerName, now, requireLoadedFlag);

        this.lastScannedRetainerId = this.activeRetainerId;
        this.retainerRefreshRequested = false;
        this.MarkDirty(now);
        capturedStacks = totalStacks;
        return true;
    }

    private void CaptureActiveRetainerEquipped(
        string retainerKey,
        string retainerName,
        DateTime now,
        bool requireLoadedFlag)
    {
        if (this.currentSnapshot is null)
        {
            return;
        }

        var readable = requireLoadedFlag
            ? IsContainerLoaded(GameInventoryType.RetainerEquippedItems)
            : IsContainerAvailable(GameInventoryType.RetainerEquippedItems);
        if (!readable)
        {
            return;
        }

        var uniqueIds = new HashSet<uint>();
        var items = this.gameInventory.GetInventoryItems(GameInventoryType.RetainerEquippedItems);
        foreach (var item in items)
        {
            if (item.IsEmpty || item.Quantity <= 0)
            {
                continue;
            }

            var baseItemId = item.BaseItemId;
            if (baseItemId != 0)
            {
                uniqueIds.Add(baseItemId);
            }
        }

        var sortedIds = uniqueIds.ToList();
        sortedIds.Sort();

        this.currentSnapshot.RetainerEquippedByKey[retainerKey] = new RetainerEquippedSnapshot
        {
            RetainerName = retainerName,
            ScannedAtUtc = now,
            ItemIds = sortedIds,
        };
    }

    private bool RefreshPlayerContainers(DateTime now)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        var playerBagsComplete = true;
        for (var page = 1; page <= PlayerBagTypes.Length; page++)
        {
            var read = this.TryUpdateContainer(
                PlayerBagTypes[page - 1],
                InventoryKeys.PlayerBag(page),
                InventoryScope.PlayerBag,
                page,
                null,
                null,
                now);
            playerBagsComplete &= read;
        }

        for (var page = 1; page <= SaddleBagTypes.Length; page++)
        {
            this.TryUpdateContainer(
                SaddleBagTypes[page - 1],
                InventoryKeys.SaddleBag(false, page),
                InventoryScope.SaddleBag,
                page,
                null,
                null,
                now);
        }

        for (var page = 1; page <= PremiumSaddleBagTypes.Length; page++)
        {
            this.TryUpdateContainer(
                PremiumSaddleBagTypes[page - 1],
                InventoryKeys.SaddleBag(true, page),
                InventoryScope.PremiumSaddleBag,
                page,
                null,
                null,
                now);
        }

        return playerBagsComplete;
    }

    private void CheckRetainer(DateTime now)
    {
        var currentRetainerId = GetActiveRetainerId();
        if (currentRetainerId == 0)
        {
            this.activeRetainerId = 0;
            this.lastScannedRetainerId = 0;
            this.activeRetainerDetectedAtUtc = default;
            this.ActiveRetainerName = null;
            this.retainerRefreshRequested = false;
            return;
        }

        if (this.currentSnapshot is null)
        {
            return;
        }

        if (this.activeRetainerId != currentRetainerId)
        {
            this.activeRetainerDetectedAtUtc = now;
        }

        this.activeRetainerId = currentRetainerId;
        var retainerKey = InventoryKeys.AnonymizeId(currentRetainerId);
        var (retainerName, retainerOrder) = ResolveRetainerDetails(currentRetainerId, retainerKey);
        this.ActiveRetainerName = retainerName;

        var needsScan = this.lastScannedRetainerId != currentRetainerId || this.retainerRefreshRequested;
        if (!needsScan)
        {
            return;
        }

        var allPagesLoaded = AreRetainerPagesLoaded();
        var retainerSettled = (now - this.activeRetainerDetectedAtUtc).TotalSeconds >= RetainerFallbackGraceSeconds;
        var fallbackReady = !allPagesLoaded && retainerSettled && AreRetainerPagesAvailable();
        if (!allPagesLoaded && !fallbackReady)
        {
            return;
        }

        if (this.CaptureRetainerPagesCore(retainerKey, retainerName, retainerOrder, now,
            allPagesLoaded, expectedItemCount: 0, allowEmptyOverwrite: false, out _))
        {
            this.log.Debug($"[StockMate] 已刷新雇员仓库：{retainerName}");
        }
    }

    private bool TryUpdateContainer(
        GameInventoryType type,
        string containerKey,
        InventoryScope scope,
        int page,
        string? retainerKey,
        string? retainerName,
        DateTime now)
    {
        if (this.currentSnapshot is null || !this.TryReadContainer(type, out var items))
        {
            return false;
        }

        this.UpsertContainer(containerKey, scope, page, retainerKey, retainerName, null, items, now);
        this.MarkDirty(now);
        return true;
    }

    private void UpsertContainer(
        string containerKey,
        InventoryScope scope,
        int page,
        string? retainerKey,
        string? retainerName,
        int? retainerOrder,
        List<ItemStackSnapshot> items,
        DateTime now)
    {
        if (this.currentSnapshot is null)
        {
            return;
        }

        var container = this.currentSnapshot.Containers.FirstOrDefault(
            existing => string.Equals(existing.ContainerKey, containerKey, StringComparison.Ordinal));
        if (container is null)
        {
            container = new ContainerSnapshot { ContainerKey = containerKey };
            this.currentSnapshot.Containers.Add(container);
        }

        container.Scope = scope;
        container.Page = page;
        container.RetainerKey = retainerKey;
        container.RetainerName = retainerName;
        if (retainerOrder.HasValue)
        {
            container.RetainerOrder = retainerOrder.Value;
        }

        container.LastScannedAtUtc = now;
        container.Items = items;
        this.currentSnapshot.UpdatedAtUtc = now;
    }

    private bool TryReadContainer(GameInventoryType type, out List<ItemStackSnapshot> items, bool requireLoadedFlag = true)
    {
        items = [];
        var readable = requireLoadedFlag ? IsContainerLoaded(type) : IsContainerAvailable(type);
        if (!readable)
        {
            return false;
        }

        var inventoryItems = this.gameInventory.GetInventoryItems(type);
        foreach (var item in inventoryItems)
        {
            if (item.IsEmpty || item.Quantity <= 0)
            {
                continue;
            }

            var baseItemId = item.BaseItemId;
            if (baseItemId == 0)
            {
                continue;
            }

            items.Add(new ItemStackSnapshot
            {
                ItemId = baseItemId,
                ItemName = this.ResolveItemName(baseItemId),
                Quantity = item.Quantity,
                IsHq = item.IsHq,
                IsCollectable = item.IsCollectable,
                Slot = unchecked((int)item.InventorySlot),
            });
        }

        return true;
    }

    /// <summary>
    /// 若当前内存中收藏柜（爱藏品柜）或投影台已加载，将其内容同步并持久化到当前角色快照中。
    /// </summary>
    public unsafe void TrySyncArmoireAndGlamourDresser(DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        if (this.currentSnapshot is not null)
        {
            this.ReadAndSyncWardrobe(nowUtc, forceTimestampUpdate);
        }
    }

    internal unsafe (bool CabinetLive, bool CabinetSynced, HashSet<uint>? DresserItems) ReadAndSyncWardrobe(
        DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        if (!this.IsLoggedIn)
        {
            return default;
        }

        bool ShouldUpdate(List<uint> cached, List<uint> live, DateTime scannedAt) =>
            scannedAt == default || forceTimestampUpdate
            || (nowUtc - scannedAt).TotalSeconds >= WardrobeTimestampRefreshSeconds
            || !cached.SequenceEqual(live);

        var snapshot = this.currentSnapshot;
        var uiState = CsUIState.Instance();
        var cabinetLive = uiState is not null && uiState->Cabinet.IsCabinetLoaded();
        var cabinetSynced = false;
        if (cabinetLive && snapshot is not null)
        {
            var cabinetRowIds = this.EnsureCabinetRowIds();
            if (cabinetRowIds.Length > 0)
            {
                var unlocked = new List<uint>();
                for (var i = 0; i < cabinetRowIds.Length; i++)
                {
                    var rowId = cabinetRowIds[i];
                    if (uiState->Cabinet.IsItemInCabinet(rowId))
                    {
                        unlocked.Add(rowId);
                    }
                }

                cabinetSynced = true;
                if (ShouldUpdate(snapshot.ArmoireCabinetRowIds, unlocked, snapshot.ArmoireScannedAtUtc))
                {
                    snapshot.ArmoireCabinetRowIds = unlocked;
                    snapshot.ArmoireScannedAtUtc = nowUtc;
                    snapshot.UpdatedAtUtc = nowUtc;
                    this.MarkDirty(nowUtc);
                }
            }
        }

        var mirage = MirageManager.Instance();
        if (mirage is null || !mirage->PrismBoxLoaded)
        {
            return (cabinetLive, cabinetSynced, null);
        }

        var uniqueItems = new HashSet<uint>();
        var prismBoxItemIds = mirage->PrismBoxItemIds;
        for (var i = 0; i < prismBoxItemIds.Length; i++)
        {
            var baseId = AchievementArmoireEvaluator.NormalizePrismBoxItemId(prismBoxItemIds[i]);
            if (baseId != 0)
            {
                uniqueItems.Add(baseId);
            }
        }

        if (snapshot is not null)
        {
            var sortedItems = uniqueItems.ToList();
            sortedItems.Sort();
            if (ShouldUpdate(snapshot.GlamourDresserItemIds, sortedItems, snapshot.GlamourDresserScannedAtUtc))
            {
                snapshot.GlamourDresserItemIds = sortedItems;
                snapshot.GlamourDresserScannedAtUtc = nowUtc;
                snapshot.UpdatedAtUtc = nowUtc;
                this.MarkDirty(nowUtc);
            }
        }

        return (cabinetLive, cabinetSynced, uniqueItems);
    }

    private uint[] EnsureCabinetRowIds()
    {
        if (this.allCabinetRowIds is not null)
        {
            return this.allCabinetRowIds;
        }

        try
        {
            var sheet = this.dataManager.GetExcelSheet<ExcelCabinet>();
            if (sheet is null)
            {
                return [];
            }

            var list = new List<uint>();
            foreach (var row in sheet)
            {
                if (row.RowId != 0 && row.Item.RowId != 0)
                {
                    list.Add(row.RowId);
                }
            }

            list.Sort();
            this.allCabinetRowIds = list.ToArray();
            return this.allCabinetRowIds;
        }
        catch (Exception ex)
        {
            this.log.Debug(ex, "[StockMate] 读取 Cabinet 表行号失败。");
            return [];
        }
    }

    internal static unsafe bool IsPremiumSaddleBagAvailable()
    {
        var state = CsPlayerState.Instance();
        return state is not null && state->IsLoaded && state->HasPremiumSaddlebag;
    }

    private static unsafe bool IsContainerLoaded(GameInventoryType type)
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null)
        {
            return false;
        }

        var container = inventoryManager->GetInventoryContainer((InventoryType)type);
        return container is not null && container->IsLoaded;
    }

    private static unsafe bool AreRetainerPagesLoaded()
    {
        for (var i = 0; i < RetainerPageTypes.Length; i++)
        {
            if (!IsContainerLoaded(RetainerPageTypes[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static unsafe bool IsContainerAvailable(GameInventoryType type)
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null)
        {
            return false;
        }

        var container = inventoryManager->GetInventoryContainer((InventoryType)type);
        return container is not null && container->Items is not null && container->Size > 0;
    }

    private static unsafe bool AreRetainerPagesAvailable()
    {
        for (var i = 0; i < RetainerPageTypes.Length; i++)
        {
            if (!IsContainerAvailable(RetainerPageTypes[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static unsafe ulong GetActiveRetainerId()
    {
        var itemOrderModule = ItemOrderModule.Instance();
        return itemOrderModule is not null ? itemOrderModule->ActiveRetainerId : 0UL;
    }

    private static unsafe (string Name, int? SortOrder) ResolveRetainerDetails(ulong retainerId, string retainerKey)
    {
        foreach (var retainer in EnumerateRetainers())
        {
            if (retainer.RetainerId == retainerId)
            {
                return (retainer.Name, retainer.SortOrder);
            }
        }

        return (UnnamedRetainer(retainerKey), null);
    }
}
