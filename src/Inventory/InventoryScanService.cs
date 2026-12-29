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

namespace StockMate.Inventory;

/// <summary>
/// 读取玩家背包、陆行鸟鞍囊、雇员仓库、雇员装备栏以及收藏柜与投影台，按角色缓存并异步写入磁盘。
/// 所有游戏状态读取都在 Framework 线程（主线程）执行。
/// </summary>
public sealed partial class InventoryScanService : IDisposable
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
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> worldNames = new();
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
    private Task? pendingSaveTask;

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

        // 热重载或更新插件时角色已在线，立即绑定已有缓存快照，避免首帧出现空状态。
        if (this.clientState.IsLoggedIn && this.playerState.IsLoaded && this.playerState.ContentId != 0)
        {
            var charKey = InventoryKeys.AnonymizeId(this.playerState.ContentId);
            this.SwitchCharacter(charKey, this.playerState.CharacterName, this.SessionStartedAtUtc);
        }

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

    public uint CurrentHomeWorldId
    {
        get
        {
            try
            {
                return this.IsLoggedIn ? this.playerState.HomeWorld.RowId : 0u;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }
    }

    public string CurrentHomeWorldName =>
        this.CurrentHomeWorldId is > 0 and var id ? this.GetWorldName(id) : string.Empty;

    public string GetWorldName(uint worldId)
    {
        if (this.worldNames.TryGetValue(worldId, out var name))
        {
            return name;
        }

        try
        {
            if (this.dataManager.GetExcelSheet<World>().TryGetRow(worldId, out var world))
            {
                name = world.Name.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return this.worldNames.GetOrAdd(worldId, name);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // 角色切换期间可能暂时无法读取数据表。
        }

        return $"服务器 {worldId}";
    }

    public string CacheFilePath => this.store.FilePath;

    /// <summary>
    /// 雇员自动化任务接管雇员切换时置为 true，避免被动轮询在切换瞬间读取未稳定的仓库数据。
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
                    row.Name.ToString(),
                    row.Icon,
                    row.PriceLow,
                    row.IsIndisposable,
                    Math.Max(1u, row.StackSize),
                    IsUnique: row.IsUnique,
                    IsMarketable: !row.IsUntradable && row.ItemSearchCategory.RowId != 0,
                    ItemLevel: row.LevelItem.RowId,
                    IsAlwaysCollectable: row.AlwaysCollectable);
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
    /// 返回当前角色跨四类容器（雇员仓库、背包、陆行鸟鞍囊、高级陆行鸟鞍囊）的分散堆叠体检报告（按 SnapshotRevision 缓存，避免每帧重复计算）。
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
        foreach (var retainer in EnumerateRetainers())
        {
            var key = retainer.RetainerKey;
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
                retainer.SortOrder,
                key,
                retainer.Name,
                retainer.IsAvailable,
                string.Equals(this.ActiveRetainerKey, key, StringComparison.Ordinal),
                scannedThisSession,
                lastScanned,
                cachedItemCount,
                ReadRetainerComment(retainer.RetainerId)));
        }

        return result;
    }

    /// <summary>
    /// 返回分仓整理可用的全部仓库节点（雇员、陆行鸟鞍囊，以及已开通或已有缓存的高级陆行鸟鞍囊）。
    /// </summary>
    public unsafe IReadOnlyList<OrganizationStorageTarget> GetOrganizationStorageTargets() =>
        this.GetOrganizationStorageTargets(this.GetRetainers());

    public unsafe IReadOnlyList<OrganizationStorageTarget> GetOrganizationStorageTargets(IReadOnlyList<RetainerScanInfo> retainers)
    {
        var result = new List<OrganizationStorageTarget>(retainers.Count + 2);
        for (var i = 0; i < retainers.Count; i++)
        {
            result.Add(OrganizationStorageTarget.FromRetainer(retainers[i]));
        }

        if (this.currentSnapshot is null)
        {
            return result;
        }

        result.Add(this.BuildSaddleBagTarget(
            OrganizationStorageKeys.SaddleBagKey,
            InventoryScope.SaddleBag,
            "陆行鸟鞍囊",
            sortOrder: 1000,
            isAvailable: true));

        var premiumAvailable = IsPremiumSaddleBagAvailable();
        var premiumTarget = this.BuildSaddleBagTarget(
            OrganizationStorageKeys.PremiumSaddleBagKey,
            InventoryScope.PremiumSaddleBag,
            "高级陆行鸟鞍囊",
            sortOrder: 1001,
            isAvailable: premiumAvailable);
        if (premiumAvailable || premiumTarget.CachedItemCount > 0)
        {
            result.Add(premiumTarget);
        }

        return result;
    }

    private OrganizationStorageTarget BuildSaddleBagTarget(
        string storageKey,
        InventoryScope scope,
        string name,
        int sortOrder,
        bool isAvailable)
    {
        var containers = this.currentSnapshot?.Containers
            .Where(container => container.Scope == scope)
            .ToList();
        var lastScanned = containers is { Count: > 0 }
            ? containers.Max(static container => container.LastScannedAtUtc)
            : (DateTime?)null;
        var cachedItemCount = containers?.Sum(static container => container.Items.Count) ?? 0;
        var scannedThisSession = lastScanned.HasValue && lastScanned.Value >= this.SessionStartedAtUtc;

        return new OrganizationStorageTarget(
            storageKey,
            scope,
            name,
            sortOrder,
            isAvailable,
            OrganizationStorageKeys.SaddleBagMaxSlots,
            cachedItemCount,
            lastScanned,
            scannedThisSession);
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
    /// 按游戏内列表顺序返回全部雇员目标（包含可用状态），供雇员自动化流程与备料控制器在内存中使用（原始 RetainerId 不写入磁盘，也不输出到日志）。
    /// </summary>
    internal unsafe IReadOnlyList<AutoScanRetainerTarget> GetRetainerTargetsForAutoScan() => EnumerateRetainers();

    private static string UnnamedRetainer(string key) => $"雇员 {key[..Math.Min(4, key.Length)]}";

    internal static unsafe IReadOnlyList<AutoScanRetainerTarget> EnumerateRetainers()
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
                name = UnnamedRetainer(key);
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

    public void FlushSaveNow()
    {
        this.WaitForPendingSave();
        if (this.dirty)
        {
            this.dirty = false;
            this.store.SaveNow(this.cache);
        }
    }

    internal void MarkSnapshotModified(DateTime now) => this.MarkDirty(now);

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

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged -= this.OnInventoryChanged;

        this.FlushSaveNow();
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
        if (this.activeCharacterKey is not null)
        {
            this.FlushSaveNow();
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
        this.FlushSaveNow();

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

    private string ResolveItemName(uint itemId) => this.GetItemMetadata(itemId).Name;

    private void MarkDirty(DateTime now)
    {
        this.dirty = true;
        this.SnapshotRevision++;
        this.lastDirtyUtc = now;
    }

    private void FlushSaveIfDue(DateTime now)
    {
        if (!this.dirty
            || (now - this.lastDirtyUtc).TotalSeconds < SaveDebounceSeconds
            || this.pendingSaveTask is { IsCompleted: false })
        {
            return;
        }

        this.dirty = false;
        this.pendingSaveTask = this.PersistCacheAsync();
    }

    private void WaitForPendingSave()
    {
        var task = this.pendingSaveTask;
        if (task is null || task.IsCompleted)
        {
            return;
        }

        try
        {
            task.Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, "[StockMate] 等待库存缓存落盘完成时发生异常。");
        }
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
}
