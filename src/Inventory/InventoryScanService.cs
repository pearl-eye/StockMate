using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using CsUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using ExcelCabinet = Lumina.Excel.Sheets.Cabinet;

namespace StockMate.Inventory;

/// <summary>
/// 读取玩家背包、陆行鸟包与雇员仓库，按角色缓存并异步落盘。
/// 所有游戏状态读取都在 Framework 线程（主线程）执行。
/// </summary>
public sealed class InventoryScanService : IDisposable
{
    private const double InventoryDebounceSeconds = 0.3d;
    private const double InventoryRetrySeconds = 0.5d;
    private const double RetainerCheckIntervalSeconds = 0.5d;
    private const double RetainerFallbackGraceSeconds = 2.0d;
    private const double WardrobeCheckIntervalSeconds = 1.0d;
    private const double WardrobeTimestampRefreshSeconds = 120.0d;
    private const double SaveDebounceSeconds = 1.5d;

    private static readonly GameInventoryType[] PlayerBagTypes =
    [
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    ];

    private static readonly GameInventoryType[] SaddleBagTypes =
    [
        GameInventoryType.SaddleBag1,
        GameInventoryType.SaddleBag2,
    ];

    private static readonly GameInventoryType[] PremiumSaddleBagTypes =
    [
        GameInventoryType.PremiumSaddleBag1,
        GameInventoryType.PremiumSaddleBag2,
    ];

    private static readonly GameInventoryType[] RetainerPageTypes =
    [
        GameInventoryType.RetainerPage1,
        GameInventoryType.RetainerPage2,
        GameInventoryType.RetainerPage3,
        GameInventoryType.RetainerPage4,
        GameInventoryType.RetainerPage5,
        GameInventoryType.RetainerPage6,
        GameInventoryType.RetainerPage7,
    ];

    private readonly IGameInventory gameInventory;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IDataManager dataManager;
    private readonly IGameGui gameGui;
    private readonly IPluginLog log;
    private readonly InventoryCacheStore store;
    private readonly InventoryCache cache;
    private readonly Dictionary<uint, ItemMetadata> itemMetadataCache = [];

    private ExcelSheet<Item>? itemSheet;
    private uint[]? allCabinetRowIds;
    private string? activeCharacterKey;
    private CharacterInventorySnapshot? currentSnapshot;
    private ulong activeRetainerId;
    private ulong lastScannedRetainerId;
    private DateTime activeRetainerDetectedAtUtc;
    private bool inventoryRefreshRequested;
    private bool forceInventoryRefresh;
    private bool retainerRefreshRequested;
    private bool dirty;
    private long cachedAuditRevision = -1;
    private StackFragmentationReport cachedAuditReport = StackFragmentationReport.Empty;
    private long cachedOwnedQtyRevision = -1;
    private Dictionary<uint, int> cachedOwnedQtyByItem = [];
    private DateTime lastInventoryChangeUtc = DateTime.MinValue;
    private DateTime lastInventoryAttemptUtc = DateTime.MinValue;
    private DateTime lastRetainerCheckUtc = DateTime.MinValue;
    private DateTime lastWardrobeCheckUtc = DateTime.MinValue;
    private DateTime lastDirtyUtc = DateTime.MinValue;

    public InventoryScanService(
        IGameInventory gameInventory,
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IDataManager dataManager,
        IGameGui gameGui,
        IPluginLog log,
        InventoryCacheStore store)
    {
        this.gameInventory = gameInventory;
        this.framework = framework;
        this.clientState = clientState;
        this.playerState = playerState;
        this.dataManager = dataManager;
        this.gameGui = gameGui;
        this.log = log;
        this.store = store;

        this.SessionStartedAtUtc = DateTime.UtcNow;
        this.cache = store.Load();

        this.framework.Update += this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged += this.OnInventoryChanged;
    }

    public DateTime SessionStartedAtUtc { get; }

    public CharacterInventorySnapshot? CurrentSnapshot => this.currentSnapshot;

    /// <summary>当前角色的匿名角色键（ContentId 哈希），未登录时为 null。</summary>
    public string? ActiveCharacterKey => this.activeCharacterKey;

    public long SnapshotRevision { get; private set; } = 1;

    public string? ActiveRetainerName { get; private set; }

    public bool IsLoggedIn => this.clientState.IsLoggedIn && this.playerState.IsLoaded;

    public string CacheFilePath => this.store.FilePath;

    /// <summary>
    /// 自动扫描状态机接管雇员切换时置为 true，避免被动轮询在切换瞬间读取未稳定的仓库数据。
    /// </summary>
    public bool SuspendPassiveRetainerScan { get; set; }

    public ulong ActiveRetainerId => GetActiveRetainerId();

    public string? ActiveRetainerKey => this.activeRetainerId == 0
        ? null
        : InventoryKeys.AnonymizeId(this.activeRetainerId);

    public bool IsRetainerListOpen
    {
        get
        {
            var addon = this.gameGui.GetAddonByName("RetainerList", 1);
            return !addon.IsNull && addon.IsVisible;
        }
    }

    public ItemMetadata GetItemMetadata(uint itemId)
    {
        if (this.itemMetadataCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var metadata = new ItemMetadata(itemId, string.Empty, 0u, 0u, false, 1u, IsUnique: false);
        try
        {
            this.itemSheet ??= this.dataManager.GetExcelSheet<Item>();
            if (this.itemSheet is not null && this.itemSheet.TryGetRow(itemId, out var row))
            {
                metadata = new ItemMetadata(
                    itemId,
                    row.Name.ExtractText(),
                    row.Icon,
                    row.PriceLow,
                    row.IsIndisposable,
                    Math.Max(1u, row.StackSize),
                    IsUnique: row.IsUnique);
            }
        }
        catch (Exception ex)
        {
            this.log.Debug(ex, $"[StockMate] 解析物品元数据失败：{itemId}");
        }

        this.itemMetadataCache[itemId] = metadata;
        return metadata;
    }

    /// <summary>
    /// 返回当前角色跨雇员与四类容器的分散堆叠体检报告（按 SnapshotRevision 缓存，避免每帧重复计算）。
    /// </summary>
    public StackFragmentationReport GetStackFragmentationReport()
    {
        if (this.currentSnapshot is null)
        {
            return StackFragmentationReport.Empty;
        }

        if (this.cachedAuditRevision == this.SnapshotRevision)
        {
            return this.cachedAuditReport;
        }

        var liveRetainerMap = this.GetRetainers()
            .ToDictionary(
                static r => r.RetainerKey,
                static r => (r.SortOrder, r.Name),
                StringComparer.Ordinal);
        this.cachedAuditReport = StackFragmentationAnalyzer.Analyze(
            this.currentSnapshot,
            this.GetItemMetadata,
            liveRetainerMap);
        this.cachedAuditRevision = this.SnapshotRevision;
        return this.cachedAuditReport;
    }

    /// <summary>
    /// 返回当前角色跨所有容器（雇员/背包/陆行鸟包）按物品 ID 聚合的总持有数量（按 SnapshotRevision 缓存）。
    /// </summary>
    public IReadOnlyDictionary<uint, int> GetOwnedQuantityByItem()
    {
        if (this.currentSnapshot is null)
        {
            return this.cachedOwnedQtyByItem.Count == 0
                ? this.cachedOwnedQtyByItem
                : (this.cachedOwnedQtyByItem = []);
        }

        if (this.cachedOwnedQtyRevision == this.SnapshotRevision)
        {
            return this.cachedOwnedQtyByItem;
        }

        var map = new Dictionary<uint, int>();
        foreach (var container in this.currentSnapshot.Containers)
        {
            foreach (var stack in container.Items)
            {
                if (stack.ItemId == 0 || stack.Quantity <= 0)
                {
                    continue;
                }

                map.TryGetValue(stack.ItemId, out var existing);
                map[stack.ItemId] = existing + stack.Quantity;
            }
        }

        this.cachedOwnedQtyByItem = map;
        this.cachedOwnedQtyRevision = this.SnapshotRevision;
        return map;
    }

    /// <summary>
    /// 按游戏内雇员列表顺序返回雇员及其缓存状态。只读取，不发送任何操作。
    /// </summary>
    public unsafe IReadOnlyList<RetainerScanInfo> GetRetainers()
    {
        var result = new List<RetainerScanInfo>();
        var retainerManager = RetainerManager.Instance();
        if (retainerManager is null || !retainerManager->IsReady)
        {
            return result;
        }

        var count = retainerManager->GetRetainerCount();
        for (uint i = 0; i < count; i++)
        {
            var retainer = retainerManager->GetRetainerBySortedIndex(i);
            if (retainer is null || retainer->RetainerId == 0)
            {
                continue;
            }

            var key = InventoryKeys.AnonymizeId(retainer->RetainerId);
            var name = retainer->NameString;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"雇员 {key[..4]}";
            }

            var containers = this.currentSnapshot?.Containers
                .Where(container => container.Scope == InventoryScope.Retainer
                    && string.Equals(container.RetainerKey, key, StringComparison.Ordinal))
                .ToList();
            var lastScanned = containers is { Count: > 0 }
                ? containers.Max(static container => container.LastScannedAtUtc)
                : (DateTime?)null;
            var cachedItemCount = containers?.Sum(static container => container.Items.Count) ?? 0;
            var scannedThisSession = lastScanned.HasValue && lastScanned.Value >= this.SessionStartedAtUtc;

            result.Add(new RetainerScanInfo(
                (int)i,
                key,
                name,
                retainer->Available,
                string.Equals(this.ActiveRetainerKey, key, StringComparison.Ordinal),
                scannedThisSession,
                lastScanned,
                cachedItemCount,
                ReadRetainerComment(retainer->RetainerId)));
        }

        return result;
    }

    /// <summary>读取游戏原生雇员备注，保留原文中的空格与标点。</summary>
    internal static unsafe string ReadRetainerComment(ulong retainerId)
    {
        var module = RetainerCommentModule.Instance();
        if (module is null || retainerId == 0)
        {
            return string.Empty;
        }

        var comment = module->GetComment(retainerId);
        return comment.HasValue ? MemoryHelper.ReadStringNullTerminated((nint)comment.Value) : string.Empty;
    }

    /// <summary>
    /// 返回按游戏内排序的可用雇员列表，供自动扫描状态机在内存中使用（原始 RetainerId 不落盘、不写日志）。
    /// </summary>
    internal unsafe IReadOnlyList<AutoScanRetainerTarget> GetRetainerTargetsForAutoScan()
    {
        var result = new List<AutoScanRetainerTarget>();
        var retainerManager = RetainerManager.Instance();
        if (retainerManager is null || !retainerManager->IsReady)
        {
            return result;
        }

        var count = retainerManager->GetRetainerCount();
        for (uint i = 0; i < count; i++)
        {
            var retainer = retainerManager->GetRetainerBySortedIndex(i);
            if (retainer is null || retainer->RetainerId == 0)
            {
                continue;
            }

            var key = InventoryKeys.AnonymizeId(retainer->RetainerId);
            var name = retainer->NameString;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"雇员 {key[..4]}";
            }

            result.Add(new AutoScanRetainerTarget(
                (int)i,
                retainer->RetainerId,
                key,
                name,
                retainer->Available,
                retainer->ItemCount));
        }

        return result;
    }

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

        var pageItems = new List<ItemStackSnapshot>?[RetainerPageTypes.Length];
        var totalStacks = 0;
        for (var page = 0; page < RetainerPageTypes.Length; page++)
        {
            if (!this.TryReadContainer(RetainerPageTypes[page], out var items, requireLoadedFlag: allPagesLoaded))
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

        if (!allowEmptyOverwrite && !allPagesLoaded)
        {
            var hadItems = this.currentSnapshot.Containers.Any(
                container => container.Scope == InventoryScope.Retainer
                    && string.Equals(container.RetainerKey, retainerKey, StringComparison.Ordinal)
                    && container.Items.Count > 0);
            if (hadItems && totalStacks == 0)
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
                pageItems[page]!,
                now);
        }

        this.CaptureActiveRetainerEquipped(retainerKey, retainerName, now, requireLoadedFlag: allPagesLoaded);

        this.lastScannedRetainerId = currentRetainerId;
        this.retainerRefreshRequested = false;
        this.MarkDirty(now);
        capturedStacks = totalStacks;
        usedFallback = !allPagesLoaded;
        return true;
    }

    public void FlushSaveNow()
    {
        if (this.dirty)
        {
            this.dirty = false;
            this.store.SaveNow(this.cache);
        }
    }

    /// <summary>
    /// 立即重试当前角色背包、陆行鸟包；若雇员窗口打开且仓库页已加载，也一并刷新；
    /// 若收藏柜或投影台当前已在内存中加载，也会立刻同步到本地持久化缓存。
    /// </summary>
    public void RequestImmediateRefresh()
    {
        this.forceInventoryRefresh = true;
        this.inventoryRefreshRequested = true;
        this.retainerRefreshRequested = true;
        this.lastInventoryChangeUtc = DateTime.UtcNow.AddSeconds(-1d);
        this.lastInventoryAttemptUtc = DateTime.MinValue;
        this.lastRetainerCheckUtc = DateTime.MinValue;
        this.lastWardrobeCheckUtc = DateTime.MinValue;
        this.TrySyncArmoireAndGlamourDresser(DateTime.UtcNow, forceTimestampUpdate: true);
    }

    /// <summary>
    /// 若当前内存中收藏柜（爱藏品柜）或投影台已加载，将其内容同步并持久化到当前角色快照中。
    /// </summary>
    public unsafe void TrySyncArmoireAndGlamourDresser(DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        var snapshot = this.currentSnapshot;
        if (snapshot is null || !this.IsLoggedIn)
        {
            return;
        }

        var uiState = CsUIState.Instance();
        if (uiState is not null && uiState->Cabinet.IsCabinetLoaded())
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

                var changed = snapshot.ArmoireScannedAtUtc == default
                    || !snapshot.ArmoireCabinetRowIds.SequenceEqual(unlocked);
                var timestampStale = forceTimestampUpdate
                    || (nowUtc - snapshot.ArmoireScannedAtUtc).TotalSeconds >= WardrobeTimestampRefreshSeconds;
                if (changed || timestampStale)
                {
                    snapshot.ArmoireCabinetRowIds = unlocked;
                    snapshot.ArmoireScannedAtUtc = nowUtc;
                    snapshot.UpdatedAtUtc = nowUtc;
                    this.MarkDirty(nowUtc);
                }
            }
        }

        var mirage = MirageManager.Instance();
        if (mirage is not null && mirage->PrismBoxLoaded)
        {
            var uniqueItems = new HashSet<uint>();
            var prismBoxItemIds = mirage->PrismBoxItemIds;
            for (var i = 0; i < prismBoxItemIds.Length; i++)
            {
                var rawId = prismBoxItemIds[i];
                if (rawId == 0)
                {
                    continue;
                }

                var baseId = rawId >= 1_000_000u ? rawId % 1_000_000u : rawId;
                if (baseId != 0)
                {
                    uniqueItems.Add(baseId);
                }
            }

            var sortedItems = uniqueItems.ToList();
            sortedItems.Sort();

            var changed = snapshot.GlamourDresserScannedAtUtc == default
                || !snapshot.GlamourDresserItemIds.SequenceEqual(sortedItems);
            var timestampStale = forceTimestampUpdate
                || (nowUtc - snapshot.GlamourDresserScannedAtUtc).TotalSeconds >= WardrobeTimestampRefreshSeconds;
            if (changed || timestampStale)
            {
                snapshot.GlamourDresserItemIds = sortedItems;
                snapshot.GlamourDresserScannedAtUtc = nowUtc;
                snapshot.UpdatedAtUtc = nowUtc;
                this.MarkDirty(nowUtc);
            }
        }
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged -= this.OnInventoryChanged;

        if (this.dirty)
        {
            this.dirty = false;
            this.store.SaveNow(this.cache);
        }
    }

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events)
    {
        if (this.currentSnapshot is null)
        {
            return;
        }

        this.inventoryRefreshRequested = true;
        this.lastInventoryChangeUtc = DateTime.UtcNow;
        if (this.activeRetainerId != 0)
        {
            this.retainerRefreshRequested = true;
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            if (this.activeCharacterKey is not null)
            {
                this.LeaveCharacter();
            }

            this.FlushSaveIfDue(now);
            return;
        }

        var contentId = this.playerState.ContentId;
        if (contentId == 0)
        {
            return;
        }

        var characterKey = InventoryKeys.AnonymizeId(contentId);
        if (!string.Equals(characterKey, this.activeCharacterKey, StringComparison.Ordinal))
        {
            this.SwitchCharacter(characterKey, this.playerState.CharacterName, now);
        }

        if (this.currentSnapshot is not null
            && !string.Equals(this.currentSnapshot.CharacterName, this.playerState.CharacterName, StringComparison.Ordinal))
        {
            this.currentSnapshot.CharacterName = this.playerState.CharacterName;
            this.MarkDirty(now);
        }

        var forceDue = this.forceInventoryRefresh
            && (now - this.lastInventoryAttemptUtc).TotalSeconds >= InventoryRetrySeconds;
        var eventDue = this.inventoryRefreshRequested
            && (now - this.lastInventoryChangeUtc).TotalSeconds >= InventoryDebounceSeconds;

        if (forceDue || eventDue)
        {
            this.lastInventoryAttemptUtc = now;
            var playerContainersComplete = this.RefreshPlayerContainers(now);
            if (playerContainersComplete)
            {
                this.forceInventoryRefresh = false;
                this.inventoryRefreshRequested = false;
            }
            else
            {
                this.forceInventoryRefresh = true;
                this.inventoryRefreshRequested = false;
            }
        }

        if (!this.SuspendPassiveRetainerScan
            && (now - this.lastRetainerCheckUtc).TotalSeconds >= RetainerCheckIntervalSeconds)
        {
            this.lastRetainerCheckUtc = now;
            this.CheckRetainer(now);
        }

        if ((now - this.lastWardrobeCheckUtc).TotalSeconds >= WardrobeCheckIntervalSeconds)
        {
            this.lastWardrobeCheckUtc = now;
            this.TrySyncArmoireAndGlamourDresser(now);
        }

        this.FlushSaveIfDue(now);
    }

    private void SwitchCharacter(string characterKey, string characterName, DateTime now)
    {
        if (this.activeCharacterKey is not null && this.dirty)
        {
            this.dirty = false;
            this.store.SaveNow(this.cache);
        }

        this.activeCharacterKey = characterKey;
        if (!this.cache.Characters.TryGetValue(characterKey, out var snapshot))
        {
            snapshot = new CharacterInventorySnapshot
            {
                CharacterKey = characterKey,
                CharacterName = characterName,
                UpdatedAtUtc = now,
            };
            this.cache.Characters[characterKey] = snapshot;
        }

        this.currentSnapshot = snapshot;
        this.SnapshotRevision++;
        this.activeRetainerId = 0;
        this.lastScannedRetainerId = 0;
        this.activeRetainerDetectedAtUtc = default;
        this.ActiveRetainerName = null;
        this.forceInventoryRefresh = true;
        this.inventoryRefreshRequested = true;
        this.retainerRefreshRequested = true;
        this.lastInventoryAttemptUtc = DateTime.MinValue;
        this.lastRetainerCheckUtc = DateTime.MinValue;
        this.lastWardrobeCheckUtc = DateTime.MinValue;

        this.log.Debug($"[StockMate] 当前库存角色：{characterName}");
    }

    private void LeaveCharacter()
    {
        if (this.dirty)
        {
            this.dirty = false;
            this.store.SaveNow(this.cache);
        }

        this.activeCharacterKey = null;
        this.currentSnapshot = null;
        this.SnapshotRevision++;
        this.activeRetainerId = 0;
        this.lastScannedRetainerId = 0;
        this.activeRetainerDetectedAtUtc = default;
        this.ActiveRetainerName = null;
        this.forceInventoryRefresh = false;
        this.inventoryRefreshRequested = false;
        this.retainerRefreshRequested = false;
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

        if (this.RefreshRetainerContainers(retainerKey, retainerName, retainerOrder, now, requireLoadedFlag: allPagesLoaded))
        {
            this.lastScannedRetainerId = currentRetainerId;
            this.retainerRefreshRequested = false;
            this.log.Debug($"[StockMate] 已刷新雇员仓库：{retainerName}");
        }
    }

    private bool RefreshRetainerContainers(
        string retainerKey,
        string retainerName,
        int? retainerOrder,
        DateTime now,
        bool requireLoadedFlag)
    {
        if (this.currentSnapshot is null)
        {
            return false;
        }

        // 先整批读取，任意一页未就绪都不写入，避免出现半套快照。
        var pageItems = new List<ItemStackSnapshot>?[RetainerPageTypes.Length];
        for (var page = 0; page < RetainerPageTypes.Length; page++)
        {
            if (!this.TryReadContainer(RetainerPageTypes[page], out var items, requireLoadedFlag))
            {
                return false;
            }

            pageItems[page] = items;
        }

        if (!requireLoadedFlag)
        {
            // IsLoaded 尚未置位时使用兜底读取；若旧快照有物品但兜底读到全空，先保留旧快照，避免把未初始化数据写进缓存。
            var hadItems = this.currentSnapshot.Containers.Any(
                container => container.Scope == InventoryScope.Retainer
                    && string.Equals(container.RetainerKey, retainerKey, StringComparison.Ordinal)
                    && container.Items.Count > 0);
            if (hadItems && pageItems.All(static items => items is null || items.Count == 0))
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
                pageItems[page]!,
                now);
        }

        this.CaptureActiveRetainerEquipped(retainerKey, retainerName, now, requireLoadedFlag);

        this.MarkDirty(now);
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
                Slot = unchecked((int)item.InventorySlot),
            });
        }

        return true;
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

    private string ResolveItemName(uint itemId) => this.GetItemMetadata(itemId).Name;

    private void MarkDirty(DateTime now)
    {
        this.dirty = true;
        this.SnapshotRevision++;
        this.lastDirtyUtc = now;
    }

    private void FlushSaveIfDue(DateTime now)
    {
        if (!this.dirty || (now - this.lastDirtyUtc).TotalSeconds < SaveDebounceSeconds)
        {
            return;
        }

        this.dirty = false;
        _ = this.PersistCacheAsync();
    }

    private async Task PersistCacheAsync()
    {
        try
        {
            await this.store.SaveAsync(this.cache).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 异步保存库存缓存失败。");
        }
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
        var retainerManager = RetainerManager.Instance();
        if (retainerManager is not null && retainerManager->IsReady)
        {
            var count = retainerManager->GetRetainerCount();
            for (uint i = 0; i < count; i++)
            {
                var retainer = retainerManager->GetRetainerBySortedIndex(i);
                if (retainer is not null && retainer->RetainerId == retainerId)
                {
                    var name = retainer->NameString;
                    var resolvedName = string.IsNullOrWhiteSpace(name)
                        ? $"未命名({retainerKey[..Math.Min(4, retainerKey.Length)]})"
                        : name;
                    return (resolvedName, (int)i);
                }
            }
        }

        return ($"未命名({retainerKey[..Math.Min(4, retainerKey.Length)]})", null);
    }
}
