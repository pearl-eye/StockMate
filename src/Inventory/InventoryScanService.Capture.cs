using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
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

        if (this.CurrentSnapshot is null || expectedRetainerId == 0)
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
        this.ActiveRetainerName = retainerName;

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

        if (captured && confirmedInLiveList && liveRetainerKeys is not null)
        {
            this.lifecycle.PruneRemovedRetainers(liveRetainerKeys, now);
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

        this.lastScannedRetainerId = this.activeRetainerId;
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

        return this.lifecycle.CommitAtomicPlayerScope(scope, pageItems, now, forceTimestampOverride);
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

        if (this.CurrentSnapshot is null || HasPendingInventoryOperations())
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
        var needsScan = !alreadyScannedActive || this.lifecycle.RetainerRefreshRequested;
        if (!needsScan && !retainerChanged && !string.IsNullOrEmpty(this.ActiveRetainerName))
        {
            return;
        }

        var retainerKey = InventoryKeys.AnonymizeId(currentRetainerId);
        var (retainerName, retainerOrder, liveItemCount, confirmedInLiveList, liveRetainerKeys) =
            this.ResolveRetainerDetails(currentRetainerId, retainerKey, forceRefresh: false);
        this.ActiveRetainerName = retainerName;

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
            if (confirmedInLiveList && liveRetainerKeys is not null)
            {
                this.lifecycle.PruneRemovedRetainers(liveRetainerKeys, now);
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
    public unsafe bool TrySyncArmoryAndEquipped(DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        var snapshot = this.CurrentSnapshot;
        if (!this.IsLoggedIn || snapshot is null || !AreAllArmoryAndEquippedLoaded())
        {
            return false;
        }

        this.armoryScratchSet.Clear();
        this.armoryScratchList.Clear();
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
                if (baseId != 0 && this.armoryScratchSet.Add(baseId))
                {
                    this.armoryScratchList.Add(baseId);
                }
            }
        }

        this.armoryScratchList.Sort();

        var needsUpdate = snapshot.ArmoryScannedAtUtc == default
            || snapshot.ArmoryScannedAtUtc < this.SessionStartedAtUtc
            || forceTimestampUpdate
            || !CollectionsMarshal.AsSpan(snapshot.ArmoryAndEquippedItemIds).SequenceEqual(CollectionsMarshal.AsSpan(this.armoryScratchList));

        this.lifecycle.ArmoryRefreshRequested = false;
        if (needsUpdate)
        {
            var effectiveNow = nowUtc >= this.SessionStartedAtUtc ? nowUtc : this.SessionStartedAtUtc;
            snapshot.ArmoryAndEquippedItemIds = new List<uint>(this.armoryScratchList);
            snapshot.ArmoryScannedAtUtc = effectiveNow;
            snapshot.UpdatedAtUtc = effectiveNow;
            this.lifecycle.MarkDirty(effectiveNow);
        }

        return true;
    }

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
        if (!this.IsLoggedIn)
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

    private unsafe List<uint> ReadLiveCabinetUnlockedRowIds(CsUIState* uiState)
    {
        var cabinetRowIds = this.EnsureCabinetRowIds();
        if (uiState is null || cabinetRowIds.Length == 0)
        {
            return [];
        }

        var unlocked = new List<uint>(Math.Max(16, this.CurrentSnapshot?.ArmoireCabinetRowIds.Count ?? 0));
        for (var i = 0; i < cabinetRowIds.Length; i++)
        {
            var rowId = cabinetRowIds[i];
            if (uiState->Cabinet.IsItemInCabinet(rowId))
            {
                unlocked.Add(rowId);
            }
        }

        return unlocked;
    }

    private static unsafe bool IsPrismBoxLoaded()
    {
        var mirage = MirageManager.Instance();
        return mirage is not null && mirage->PrismBoxLoaded;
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

    private (string Name, int? SortOrder, int? ExpectedItemCount, bool ConfirmedInLiveList, HashSet<string>? LiveKeys)
        ResolveRetainerDetails(ulong retainerId, string retainerKey, bool forceRefresh)
    {
        this.GetLiveContextWithTargets(out var retainers, forceRefresh);
        if (retainers.Count == 0)
        {
            return (UnnamedRetainer(retainerKey), null, null, false, null);
        }

        HashSet<string>? keySet = null;
        AutoScanRetainerTarget? matched = null;
        for (var i = 0; i < retainers.Count; i++)
        {
            var r = retainers[i];
            keySet ??= new HashSet<string>(retainers.Count, StringComparer.Ordinal);
            keySet.Add(r.RetainerKey);
            if (r.RetainerId == retainerId)
            {
                matched = r;
            }
        }

        if (matched is { } hit)
        {
            return (hit.Name, hit.SortOrder, hit.ExpectedItemCount, true, keySet);
        }

        return (UnnamedRetainer(retainerKey), null, null, false, null);
    }

    private bool IsSaddleBagWindowOpen()
    {
        var normal = this.gameGui.GetAddonByName("InventoryBuddy", 1);
        if (!normal.IsNull && normal.IsVisible)
        {
            return true;
        }

        var two = this.gameGui.GetAddonByName("InventoryBuddy2", 1);
        return !two.IsNull && two.IsVisible;
    }

    private static InventoryRefreshScopes ClassifyChangedScopes(IReadOnlyCollection<InventoryEventArgs> events)
    {
        if (events.Count == 0)
        {
            return InventoryRefreshScopes.AllContainers;
        }

        var scopes = InventoryRefreshScopes.None;
        foreach (var ev in events)
        {
            switch (ev)
            {
                case InventoryItemAddedArgs added:
                    scopes |= MapInventoryTypeToScope(added.Inventory);
                    break;
                case InventoryItemChangedArgs changed:
                    scopes |= MapInventoryTypeToScope(changed.Inventory);
                    break;
                case InventoryItemRemovedArgs removed:
                    scopes |= MapInventoryTypeToScope(removed.Inventory);
                    break;
                case InventoryComplexEventArgs complex:
                    scopes |= MapInventoryTypeToScope(complex.SourceInventory);
                    scopes |= MapInventoryTypeToScope(complex.TargetInventory);
                    break;
                default:
                    scopes |= InventoryRefreshScopes.AllContainers;
                    break;
            }
        }

        return scopes;
    }

    private static InventoryRefreshScopes MapInventoryTypeToScope(GameInventoryType type) => type switch
    {
        GameInventoryType.Inventory1 or GameInventoryType.Inventory2 or GameInventoryType.Inventory3 or GameInventoryType.Inventory4 =>
            InventoryRefreshScopes.PlayerBag,
        GameInventoryType.SaddleBag1 or GameInventoryType.SaddleBag2 =>
            InventoryRefreshScopes.SaddleBag,
        GameInventoryType.PremiumSaddleBag1 or GameInventoryType.PremiumSaddleBag2 =>
            InventoryRefreshScopes.PremiumSaddleBag,
        GameInventoryType.RetainerPage1 or GameInventoryType.RetainerPage2 or GameInventoryType.RetainerPage3
            or GameInventoryType.RetainerPage4 or GameInventoryType.RetainerPage5 or GameInventoryType.RetainerPage6
            or GameInventoryType.RetainerPage7 or GameInventoryType.RetainerEquippedItems =>
            InventoryRefreshScopes.Retainer,
        GameInventoryType.EquippedItems or GameInventoryType.ArmoryMainHand or GameInventoryType.ArmoryOffHand
            or GameInventoryType.ArmoryHead or GameInventoryType.ArmoryBody or GameInventoryType.ArmoryHands
            or GameInventoryType.ArmoryWaist or GameInventoryType.ArmoryLegs or GameInventoryType.ArmoryFeets
            or GameInventoryType.ArmoryEar or GameInventoryType.ArmoryNeck or GameInventoryType.ArmoryWrist
            or GameInventoryType.ArmoryRings or GameInventoryType.ArmorySoulCrystal =>
            InventoryRefreshScopes.Armory,
        _ => InventoryRefreshScopes.None,
    };
}
