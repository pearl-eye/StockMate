using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using CsPlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using CsUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using ExcelCabinet = Lumina.Excel.Sheets.Cabinet;

namespace StockMate.Inventory;

public sealed partial class InventoryScanService
{
    private bool activeRetainerNamePending;
    private bool retainerEquipmentPending;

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
    /// 在完成卖店、丢弃、提取或整理等变更后刷新当前雇员的 7 页仓库缓存（允许合法变为空仓库）。
    /// </summary>
    internal bool TryRefreshActiveRetainerAfterMutation(ulong expectedRetainerId)
    {
        if (HasPendingInventoryOperations())
        {
            return false;
        }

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

        if (!this.IsCurrentCharacterReady || expectedRetainerId == 0)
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
        var (retainerName, retainerOrder, liveItemCount, confirmedInLiveList, liveRetainerKeys) =
            this.ResolveRetainerDetails(currentRetainerId, retainerKey, forceRefresh: true);

        if (this.activeRetainerId != currentRetainerId)
        {
            this.retainerEquippedChangeVersion++;
        }

        this.activeRetainerId = currentRetainerId;
        this.SetActiveRetainerName(retainerKey, retainerName);

        var effectiveExpected = expectedItemCount > 0 ? expectedItemCount : (liveItemCount ?? 0);

        var captured = this.CaptureRetainerPagesCore(
            retainerKey,
            retainerName,
            retainerOrder,
            now,
            allPagesLoaded,
            effectiveExpected,
            allowEmptyOverwrite,
            confirmedInLiveList,
            out capturedStacks);

        if (captured && this.CanAutoPruneRetainers(confirmedInLiveList, liveRetainerKeys))
        {
            this.lifecycle.PruneRemovedRetainers(liveRetainerKeys!, now, retainerKey, retainerListComplete: true);
        }

        usedFallback = captured && !allPagesLoaded;
        return captured;
    }

    private bool CaptureRetainerPagesCore(
        string retainerKey,
        string retainerName,
        int? retainerOrder,
        DateTime now,
        bool allPagesLoaded,
        int expectedItemCount,
        bool allowEmptyOverwrite,
        bool retainerListConfirmed,
        out int capturedStacks)
    {
        capturedStacks = 0;
        if (this.CurrentSnapshot is null)
        {
            return false;
        }

        this.verifiedRetainerScans.Remove(retainerKey);
        // 先整批读取全部 7 页，任意一页未就绪都不写入，避免出现半套快照。
        var pageItems = new List<ItemStackSnapshot>[RetainerPageTypes.Length];
        for (var page = 0; page < RetainerPageTypes.Length; page++)
        {
            if (!this.TryReadContainer(RetainerPageTypes[page], out var items, requireLoadedFlag: allPagesLoaded))
            {
                return false;
            }

            pageItems[page] = items;
        }

        var equippedCapture = this.TryReadActiveRetainerEquipped(allPagesLoaded);
        if (this.ActiveRetainerKey != retainerKey)
        {
            return false;
        }

        if (!this.lifecycle.TryCommitRetainerCapture(
                retainerKey,
                retainerName,
                retainerOrder,
                pageItems,
                allPagesLoaded,
                expectedItemCount,
                allowEmptyOverwrite,
                retainerListConfirmed,
                now,
                equippedCapture,
                out capturedStacks))
        {
            return false;
        }

        this.VerifyRetainerScan(retainerKey, allPagesLoaded, retainerListConfirmed, expectedItemCount, pageItems);
        this.lastScannedRetainerId = this.activeRetainerId;
        this.retainerEquipmentPending = equippedCapture is not { IsLoaded: true };
        this.InvalidateLiveContext();
        return true;
    }

    internal GameInventoryItem[]? ReadConfirmedRetainerEquipment(string expectedKey)
    {
        return this.TryReadConfirmedRetainerEquipment(expectedKey, out var items)
            ? items.ToArray()
            : null;
    }

    internal bool TryReadConfirmedRetainerEquipment(string expectedKey, out ReadOnlySpan<GameInventoryItem> items)
    {
        const GameInventoryType type = GameInventoryType.RetainerEquippedItems;
        if (!IsContainerLoaded(type))
        {
            items = default;
            return false;
        }

        var span = this.gameInventory.GetInventoryItems(type);
        if (span.Length > 0 && this.ActiveRetainerKey == expectedKey)
        {
            items = span;
            return true;
        }

        items = default;
        return false;
    }

    private RetainerEquippedCapture? TryReadActiveRetainerEquipped(bool requireLoadedFlag)
    {
        var isLoaded = IsContainerLoaded(GameInventoryType.RetainerEquippedItems);
        var readable = requireLoadedFlag ? isLoaded : (isLoaded || IsContainerAvailable(GameInventoryType.RetainerEquippedItems));
        if (!readable)
        {
            return null;
        }

        var uniqueIds = new HashSet<uint>();
        var items = this.gameInventory.GetInventoryItems(GameInventoryType.RetainerEquippedItems);
        if (items.IsEmpty)
        {
            return null;
        }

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
        if (!isLoaded && sortedIds.Count == 0)
        {
            return null;
        }

        return new RetainerEquippedCapture(isLoaded, sortedIds);
    }

    private bool TryCaptureLocalScope(InventoryScope scope, GameInventoryType[] types, out string reason)
    {
        if (!this.IsCurrentCharacterReady)
        {
            reason = "角色库存尚未就绪。";
            return false;
        }

        if (HasPendingInventoryOperations())
        {
            reason = "正在等待游戏完成库存操作。";
            return false;
        }

        if (scope == InventoryScope.PremiumSaddleBag && TryGetPremiumSaddleBagAvailability() is not true)
        {
            reason = "无法确认高级陆行鸟鞍囊已开通。";
            return false;
        }

        var captured = this.TryRefreshPlayerScopeAtomic(scope, types, DateTime.UtcNow, out var failedPage);
        if (captured)
        {
            this.InvalidateLiveContext();
        }

        reason = captured ? string.Empty : failedPage > 0
            ? $"{InventoryKeys.GetScopeTitle(scope)}第 {failedPage} 页尚未完整加载。"
            : $"无法更新{InventoryKeys.GetScopeTitle(scope)}缓存。";
        return captured;
    }

    private bool TryRefreshPlayerScopeAtomic(
        InventoryScope scope,
        GameInventoryType[] types,
        DateTime now,
        bool? forceTimestampOverride = null) =>
        this.TryRefreshPlayerScopeAtomic(scope, types, now, out _, forceTimestampOverride);

    private bool TryRefreshPlayerScopeAtomic(
        InventoryScope scope,
        GameInventoryType[] types,
        DateTime now,
        out int failedPage,
        bool? forceTimestampOverride = null)
    {
        failedPage = 0;
        if (this.CurrentSnapshot is null)
        {
            return false;
        }

        // 先校验整组容器全部已加载并完成读取，任意一页未就绪都保持原历史记录并继续重试。
        var pageItems = new List<ItemStackSnapshot>[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            if (!this.TryReadContainer(types[i], out var items, localPage: true))
            {
                failedPage = i + 1;
                this.lifecycle.RecordScopeRefreshFailed(scope, now);
                return false;
            }

            pageItems[i] = items;
        }

        return scope == InventoryScope.PlayerBag
            ? this.lifecycle.CommitAtomicPlayerScope(scope, pageItems, now, forceTimestampOverride)
            : this.lifecycle.TryCommitSaddleBagRead(scope, pageItems, now,
                this.GetEmptySaddleBagWindow(scope, pageItems[0].Count > 0, pageItems[1].Count > 0), forceTimestampOverride);
    }

    private void CheckRetainer(DateTime now)
    {
        var currentRetainerId = GetActiveRetainerId();
        if (currentRetainerId == 0)
        {
            if (this.activeRetainerId != 0)
            {
                this.retainerEquippedChangeVersion++;
                this.cachedRetainers = null;
            }

            this.activeRetainerId = 0;
            this.lastScannedRetainerId = 0;
            this.activeRetainerDetectedAtUtc = default;
            this.ActiveRetainerName = null;
            this.lifecycle.RetainerRefreshRequested = false;
            return;
        }

        if (!this.IsCurrentCharacterReady || HasPendingInventoryOperations())
        {
            return;
        }

        var retainerChanged = this.activeRetainerId != currentRetainerId;
        if (retainerChanged)
        {
            this.activeRetainerDetectedAtUtc = now;
            this.activeRetainerId = currentRetainerId;
            this.retainerEquippedChangeVersion++;
            this.cachedRetainers = null;
        }

        var alreadyScannedActive = this.lastScannedRetainerId == currentRetainerId;
        var needsScan = retainerChanged || !alreadyScannedActive || this.lifecycle.RetainerRefreshRequested;
        if (!needsScan && this.retainerEquipmentPending
            && this.TryReadActiveRetainerEquipped(requireLoadedFlag: true) is { } equipped
            && this.ActiveRetainerKey is { } key)
        {
            this.UpdateActiveRetainerEquipped(key, this.ActiveRetainerName ?? key, equipped, now);
            this.retainerEquipmentPending = false;
        }

        if (!needsScan && !this.activeRetainerNamePending)
        {
            return;
        }

        var retainerKey = InventoryKeys.AnonymizeId(currentRetainerId);
        var (retainerName, retainerOrder, liveItemCount, confirmedInLiveList, liveRetainerKeys) =
            this.ResolveRetainerDetails(currentRetainerId, retainerKey, forceRefresh: false);
        this.SetActiveRetainerName(retainerKey, retainerName);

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

        // 若本次打开该雇员已成功扫描过，后续因玩家手动取空仓库触发刷新且全部页面已加载，则允许写回空仓库。
        var allowEmptyOverwrite = alreadyScannedActive && allPagesLoaded;
        var expectedItemCount = alreadyScannedActive ? 0 : (liveItemCount ?? 0);

        if (this.CaptureRetainerPagesCore(
                retainerKey,
                retainerName,
                retainerOrder,
                now,
                allPagesLoaded,
                expectedItemCount,
                allowEmptyOverwrite,
                confirmedInLiveList,
                out _))
        {
            if (this.CanAutoPruneRetainers(confirmedInLiveList, liveRetainerKeys))
            {
                this.lifecycle.PruneRemovedRetainers(liveRetainerKeys!, now, retainerKey, retainerListComplete: true);
            }

            this.log.Debug($"[StockMate] 已刷新雇员仓库：{retainerName}");
        }
    }

    private bool TryReadContainer(
        GameInventoryType type,
        out List<ItemStackSnapshot> items,
        bool requireLoadedFlag = true,
        bool localPage = false)
    {
        items = [];
        if (!localPage && !(requireLoadedFlag ? IsContainerLoaded(type) : IsContainerAvailable(type)))
        {
            return false;
        }

        var inventoryItems = localPage ? this.ReadLocalPage(type) : this.gameInventory.GetInventoryItems(type);
        // 空仓库仍有物品格。没有任何格子表示容器尚不可读。
        if (inventoryItems.IsEmpty)
        {
            return false;
        }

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
    /// 当已装备栏与全部 13 个兵装库容器均已加载时，将其物品 ID 同步到当前角色快照。
    /// 任一容器尚未加载时跳过写入，保护已有兵装库缓存不被残缺读取覆写。
    /// </summary>
    public bool TrySyncArmoryAndEquipped(DateTime nowUtc, bool forceTimestampUpdate = false) =>
        this.TrySyncArmoryAndEquipped(nowUtc, forceTimestampUpdate, null, null);

    internal bool TrySyncArmoryAndEquipped(
        DateTime nowUtc, bool forceTimestampUpdate, HashSet<uint>? requested, Dictionary<uint, int>? counts)
    {
        if (!this.IsCurrentCharacterReady || this.CurrentSnapshot is null || !AreAllArmoryAndEquippedLoaded())
        {
            return false;
        }

        this.armoryScratchSet.Clear();
        for (var i = 0; i < ArmoryAndEquippedTypes.Length; i++)
        {
            var items = this.gameInventory.GetInventoryItems(ArmoryAndEquippedTypes[i]);
            foreach (var item in items)
            {
                if (item.IsEmpty || item.Quantity <= 0)
                {
                    continue;
                }

                var baseId = item.BaseItemId;
                if (counts is not null && requested?.Contains(baseId) == true)
                {
                    counts[baseId] = counts.GetValueOrDefault(baseId) + item.Quantity;
                }

                if (baseId != 0) this.armoryScratchSet.Add(baseId);
            }
        }

        this.CommitArmoryAndEquipped(this.armoryScratchSet, nowUtc, forceTimestampUpdate);
        return true;
    }

    internal void CommitArmoryAndEquipped(HashSet<uint> itemIds, DateTime nowUtc, bool forceTimestampUpdate = false) =>
        this.lifecycle.CommitArmoryAndEquipped(itemIds, nowUtc, forceTimestampUpdate);

    /// <summary>
    /// 若当前内存中收藏柜（爱藏品柜）或投影台已加载，将其内容同步并持久化到当前角色快照中。
    /// </summary>
    public unsafe void TrySyncArmoireAndGlamourDresser(DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        if (this.CurrentSnapshot is not null)
        {
            this.ReadAndSyncWardrobe(nowUtc, forceTimestampUpdate);
        }
    }

    internal unsafe WardrobeSyncResult ReadAndSyncWardrobe(
        DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        if (!this.IsCurrentCharacterReady)
        {
            return default;
        }

        var snapshot = this.CurrentSnapshot;
        var uiState = CsUIState.Instance();
        var cabinetLive = uiState is not null && uiState->Cabinet.IsCabinetLoaded();
        ReadOnlySpan<byte> cabinetRawBytes = default;
        if (cabinetLive)
        {
            ref var unlockedVec = ref uiState->Cabinet.UnlockedItems;
            if (unlockedVec.First is not null && unlockedVec.Count > 0)
            {
                cabinetRawBytes = unlockedVec.AsSpan();
            }
        }

        var mirage = MirageManager.Instance();
        var prismBoxLoaded = mirage is not null && mirage->PrismBoxLoaded;
        ReadOnlySpan<uint> prismBoxRawIds = prismBoxLoaded ? mirage->PrismBoxItemIds : default;

        var result = this.wardrobeCoordinator.Sync(
            snapshot,
            this.SessionStartedAtUtc,
            nowUtc,
            forceTimestampUpdate,
            cabinetLive,
            cabinetRawBytes,
            (Service: this, UiStatePtr: (nint)uiState),
            static state => state.Service.ReadLiveCabinetUnlockedRowIds((CsUIState*)state.UiStatePtr),
            prismBoxLoaded,
            prismBoxRawIds,
            out var modified);

        if (modified && snapshot is not null)
        {
            this.lifecycle.MarkDirty(snapshot.UpdatedAtUtc);
        }

        return result;
    }

    private unsafe List<uint>? ReadLiveCabinetUnlockedRowIds(CsUIState* uiState)
    {
        var cabinetMap = this.GetCabinetItems();
        if (uiState is null || cabinetMap is null)
        {
            return null;
        }

        var unlocked = new List<uint>(Math.Max(16, this.CurrentSnapshot?.ArmoireCabinetRowIds.Count ?? 0));
        foreach (var rowId in cabinetMap.Keys)
        {
            if (uiState->Cabinet.IsItemInCabinet(rowId))
            {
                unlocked.Add(rowId);
            }
        }

        unlocked.Sort();
        return unlocked;
    }

    private static unsafe bool IsPrismBoxLoaded()
    {
        var mirage = MirageManager.Instance();
        return mirage is not null && mirage->PrismBoxLoaded;
    }

    internal IReadOnlyDictionary<uint, uint>? GetCabinetItems()
    {
        if (this.cabinetItems is not null)
        {
            return this.cabinetItems;
        }

        try
        {
            var sheet = this.dataManager.GetExcelSheet<ExcelCabinet>();
            if (sheet is null)
            {
                return null;
            }

            var items = new Dictionary<uint, uint>();
            foreach (var row in sheet)
            {
                if (row.RowId != 0 && row.Item.RowId != 0)
                {
                    items[row.RowId] = row.Item.RowId;
                }
            }

            if (items.Count == 0)
            {
                return null;
            }

            this.cabinetItems = items;
            return this.cabinetItems;
        }
        catch (Exception ex)
        {
            this.log.Debug(ex, "[StockMate] 读取 Cabinet 表行号失败。");
            return null;
        }
    }

    internal static unsafe bool IsPremiumSaddleBagAvailable() =>
        TryGetPremiumSaddleBagAvailability() is true;

    internal static unsafe bool? TryGetPremiumSaddleBagAvailability()
    {
        var state = CsPlayerState.Instance();
        if (state is null || !state->IsLoaded)
        {
            return null;
        }

        return state->HasPremiumSaddlebag;
    }

    // 采集和 IPC 查询采用同一套页面完整性检查。空 Span 表示读取失败。
    internal unsafe ReadOnlySpan<GameInventoryItem> ReadLocalPage(GameInventoryType type)
    {
        var manager = InventoryManager.Instance();
        var page = manager is null ? null : manager->GetInventoryContainer((InventoryType)type);
        if (page is null || page->Type != (InventoryType)type
            || !InventoryValidityEvaluator.IsLocalPageReady(page->IsLoaded, page->Items is not null, page->Size))
        {
            return default;
        }

        var items = this.gameInventory.GetInventoryItems(type);
        if (items.Length != InventoryValidityEvaluator.LocalPageSize)
        {
            return default;
        }

        foreach (var item in items)
        {
            if (!item.IsEmpty && (item.Quantity <= 0 || item.BaseItemId == 0))
            {
                return default;
            }
        }

        return items;
    }

    internal static unsafe bool IsContainerLoaded(GameInventoryType type)
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null)
        {
            return false;
        }

        var container = inventoryManager->GetInventoryContainer((InventoryType)type);
        return container is not null && container->IsLoaded;
    }

    internal static unsafe bool AreAllArmoryAndEquippedLoaded()
    {
        for (var i = 0; i < ArmoryAndEquippedTypes.Length; i++)
        {
            if (!IsContainerLoaded(ArmoryAndEquippedTypes[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static unsafe bool HasPendingInventoryOperations()
    {
        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager is null)
        {
            return false;
        }

        foreach (ref readonly var operation in inventoryManager->PendingOperations)
        {
            if (!operation.IsEmpty)
            {
                return true;
            }
        }

        return false;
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

    private void SetActiveRetainerName(string key, string name)
    {
        // 仓库可能先于雇员列表就绪。占位名不能阻止下一轮查询真实名称。
        this.ActiveRetainerName = name;
        this.activeRetainerNamePending = string.Equals(name, UnnamedRetainer(key), StringComparison.Ordinal);
    }

    private bool CanAutoPruneRetainers(bool confirmedInLiveList, HashSet<string>? liveRetainerKeys) =>
        this.IsCurrentCharacterReady && !this.activeRetainerNamePending && confirmedInLiveList && liveRetainerKeys is { Count: > 0 };

    private (string Name, int? SortOrder, int? ExpectedItemCount, bool ConfirmedInLiveList, HashSet<string>? LiveKeys)
        ResolveRetainerDetails(ulong retainerId, string retainerKey, bool forceRefresh)
    {
        var liveContext = this.GetLiveContextWithTargets(out var retainers, forceRefresh);
        if (retainers.Count == 0)
        {
            return (UnnamedRetainer(retainerKey), null, null, false, null);
        }

        var listCompleteAndReady = liveContext.RetainerListReady && liveContext.RetainerListComplete;
        HashSet<string>? keySet = null;
        AutoScanRetainerTarget? matched = null;
        for (var i = 0; i < retainers.Count; i++)
        {
            var r = retainers[i];
            if (listCompleteAndReady)
            {
                keySet ??= new HashSet<string>(retainers.Count, StringComparer.Ordinal);
                keySet.Add(r.RetainerKey);
            }

            if (r.RetainerId == retainerId)
            {
                matched = r;
            }
        }

        if (matched is { } hit)
        {
            return (hit.Name, hit.SortOrder, hit.ExpectedItemCount, listCompleteAndReady, keySet);
        }

        return (UnnamedRetainer(retainerKey), null, null, false, null);
    }
}
