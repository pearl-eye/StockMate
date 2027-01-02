using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace StockMate.Inventory;

/// <summary>
/// 读取玩家背包、陆行鸟鞍囊、雇员仓库、雇员装备栏以及收藏柜与投影台，按角色缓存并异步写入磁盘。
/// 所有游戏状态读取都在 Framework 线程（主线程）执行，JSON 序列化与磁盘写入在后台线程执行。
/// </summary>
public sealed partial class InventoryScanService : IDisposable
{
    private const double RetainerCheckIntervalSeconds = 0.5d;
    private const double RetainerFallbackGraceSeconds = 2.0d;
    private const double SaddleWindowCheckIntervalSeconds = 0.25d;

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

    private static readonly GameInventoryType[] ArmoryAndEquippedTypes =
    [
        GameInventoryType.EquippedItems,
        GameInventoryType.ArmoryMainHand,
        GameInventoryType.ArmoryOffHand,
        GameInventoryType.ArmoryHead,
        GameInventoryType.ArmoryBody,
        GameInventoryType.ArmoryHands,
        GameInventoryType.ArmoryWaist,
        GameInventoryType.ArmoryLegs,
        GameInventoryType.ArmoryFeets,
        GameInventoryType.ArmoryEar,
        GameInventoryType.ArmoryNeck,
        GameInventoryType.ArmoryWrist,
        GameInventoryType.ArmoryRings,
        GameInventoryType.ArmorySoulCrystal,
    ];

    private readonly IGameInventory gameInventory;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IDataManager dataManager;
    private readonly IGameGui gameGui;
    private readonly IPluginLog log;
    private readonly InventoryCacheStore store;
    private readonly InventoryLifecycleCoordinator lifecycle;
    private readonly InventoryLiveContextCache liveContextCache = new();
    private readonly WardrobeSyncCoordinator wardrobeCoordinator = new();
    private readonly NativeLiveContextProbe liveProbe = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, ItemMetadata> itemMetadataCache = new();
    private readonly HashSet<uint> armoryScratchSet = [];

    private ExcelSheet<Item>? itemSheet;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> worldNames = new();
    private Dictionary<uint, uint>? cabinetItems;
    private ulong activeContentId;
    private volatile uint cachedHomeWorldId;
    private volatile bool cachedCurrentCharacterReady;
    private ulong activeRetainerId;
    private ulong lastScannedRetainerId;
    private DateTime activeRetainerDetectedAtUtc;
    private long armoryChangeVersion = 1;
    private long retainerEquippedChangeVersion = 1;
    private long liveContextFrameSequence = 1;
    private long cachedRetainersFrameSequence = -1;
    private long cachedRetainersSnapshotRevision = -1;
    private int cachedRetainersContextHash;
    private string? cachedRetainersActiveKey;
    private IReadOnlyList<RetainerScanInfo>? cachedRetainers;
    private long cachedAuditRevision = -1;
    private int cachedAuditContextHash;
    private StackFragmentationReport cachedAuditReport = StackFragmentationReport.Empty;
    private long cachedOwnedQtyRevision = -1;
    private int cachedOwnedQtyContextHash;
    private Dictionary<uint, int> cachedOwnedQtyByItem = [];
    private DateTime lastRetainerCheckUtc = DateTime.MinValue;
    private volatile bool disposed;
    private DateTime lastSaddleWindowCheckUtc = DateTime.MinValue;
    private DateTime lastArmoryCheckUtc = DateTime.MinValue;
    private bool cachedSaddleWindowOpen;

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

        var now = DateTime.UtcNow;
        this.lifecycle = new InventoryLifecycleCoordinator(
            store,
            this.GetItemMetadata,
            now,
            msg => log.Debug(msg),
            msg => log.Warning(msg));

        // 热重载或更新插件时角色已在线，立即绑定已有缓存快照，避免首帧出现空状态。
        if (this.clientState.IsLoggedIn && this.playerState.IsLoaded && this.playerState.ContentId != 0)
        {
            var initialContentId = this.playerState.ContentId;
            var charKey = InventoryKeys.AnonymizeId(initialContentId);
            this.SwitchCharacter(initialContentId, charKey, this.playerState.CharacterName, now);
        }

        this.framework.Update += this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged += this.OnInventoryChanged;
        this.clientState.TerritoryChanged += this.OnTerritoryChanged;
    }

    public DateTime SessionStartedAtUtc => this.lifecycle.SessionStartedAtUtc;

    public CharacterInventorySnapshot? CurrentSnapshot => this.lifecycle.CurrentSnapshot;

    /// <summary>当前角色的匿名角色键（ContentId 哈希），未登录时为 null。</summary>
    public string? ActiveCharacterKey => this.lifecycle.ActiveCharacterKey;

    public long SnapshotRevision => this.lifecycle.SnapshotRevision;

    public long CacheCatalogRevision => this.lifecycle.CacheCatalogRevision;

    public bool HasUnsavedChanges => this.lifecycle.HasUnsavedChanges;

    public string? ActiveRetainerName { get; private set; }

    public bool IsLoggedIn => this.clientState.IsLoggedIn && this.playerState.IsLoaded;

    internal long ArmoryChangeVersion => this.armoryChangeVersion;

    internal long RetainerEquippedChangeVersion => this.retainerEquippedChangeVersion;

    internal bool IsCurrentCharacterReady
    {
        get
        {
            if (!this.framework.IsInFrameworkUpdateThread)
            {
                return !this.disposed && this.cachedCurrentCharacterReady;
            }

            return this.IsLoggedIn
                && this.playerState.ContentId is var id
                && id != 0
                && ((id == this.activeContentId && this.CurrentSnapshot is not null)
                    || this.lifecycle.IsCurrentCharacter(id));
        }
    }

    internal bool IsCharacterTransitioning =>
        (this.clientState.IsLoggedIn && !this.IsCurrentCharacterReady)
        || (!this.clientState.IsLoggedIn && (this.ActiveCharacterKey is not null || this.activeContentId != 0));

    internal InventoryCacheManagementService CreateCacheManagementService(
        Func<bool> isAutomationRunning,
        Func<bool> isShuttingDown) =>
        new(
            this.lifecycle,
            this.store,
            isAutomationRunning,
            () => this.disposed || isShuttingDown(),
            () => this.IsCurrentCharacterReady,
            () => this.IsCharacterTransitioning,
            () => this.IsCurrentCharacterReady ? this.GetLiveContext() : null,
            () => this.IsCurrentCharacterReady ? Automation.LocalInventoryRuntime.IsSaddleBagUnlocked() : null,
            this.NotifyActiveCharacterCacheMutated);

    internal void NotifyActiveCharacterCacheMutated(bool premiumSaddleBagCleared)
    {
        this.verifiedRetainerScans.Clear();
        this.liveContextCache.Invalidate();
        this.cachedRetainers = null;
        this.cachedAuditRevision = -1;
        this.cachedOwnedQtyRevision = -1;
        this.retainerEquippedChangeVersion++;
        if (premiumSaddleBagCleared)
        {
            this.lastSaddleWindowCheckUtc = DateTime.MinValue;
        }
    }

    public uint CurrentHomeWorldId
    {
        get
        {
            if (!this.framework.IsInFrameworkUpdateThread)
            {
                return this.cachedHomeWorldId;
            }

            try
            {
                var worldId = this.IsLoggedIn ? this.playerState.HomeWorld.RowId : 0u;
                this.cachedHomeWorldId = worldId;
                return worldId;
            }
            catch (InvalidOperationException)
            {
                return this.cachedHomeWorldId;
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

    // 主动刷新接管窗口期间继续接收库存变更，统一由刷新任务读取这些变化。
    internal bool SuspendPassiveLocalScan { get; set; }

    internal InventoryRefreshScopes PendingLocalScopes => this.lifecycle.PendingLocalScopes;

    internal bool CanUseLiveScope(InventoryScope scope, bool firstPageHasItems, bool secondPageHasItems) =>
        this.lifecycle.CanUseLiveScope(scope, firstPageHasItems, secondPageHasItems);

    internal bool IsLocalInventoryCurrent(bool unlocked, bool premium) =>
        this.IsCurrentCharacterReady && !HasPendingInventoryOperations()
        && (!unlocked || TryGetPremiumSaddleBagAvailability() == premium)
        && this.lifecycle.IsLocalInventoryCurrent(unlocked, premium);

    public ulong ActiveRetainerId => GetActiveRetainerId();

    public string? ActiveRetainerKey =>
        InventoryLifecycleCoordinator.ResolveActiveRetainerKey(this.activeRetainerId, GetActiveRetainerId());

    public bool IsRetainerListOpen
    {
        get
        {
            var addon = this.gameGui.GetAddonByName("RetainerList", 1);
            return !addon.IsNull && addon.IsVisible;
        }
    }

    /// <summary>
    /// 返回当前登录态的实时上下文，供库存展示、备料、分仓、堆叠体检与 IPC 统一判断容器可用性与新鲜度。
    /// 同帧未失效时直接复用不可变实例；跨帧先比对原生雇员与权限原始指纹，无变化时跳过重复枚举与字典分配。
    /// </summary>
    public InventoryLiveContext GetLiveContext() => this.GetLiveContext(forceRefresh: false);

    public InventoryLiveContext GetLiveContext(bool forceRefresh) =>
        this.liveContextCache.GetOrRefresh(this.SessionStartedAtUtc, this.liveProbe, out _, forceRefresh);

    internal InventoryLiveContext GetLiveContextWithTargets(out IReadOnlyList<AutoScanRetainerTarget> targets, bool forceRefresh = false) =>
        this.liveContextCache.GetOrRefresh(this.SessionStartedAtUtc, this.liveProbe, out targets, forceRefresh);

    internal void InvalidateLiveContext()
    {
        this.liveContextCache.Invalidate();
        this.cachedRetainers = null;
    }

    public static int ComputeLiveContextSignature(InventoryLiveContext context) =>
        InventoryLiveContextCache.ComputeSignature(context);

    public ItemMetadata GetItemMetadata(uint itemId)
    {
        if (this.itemMetadataCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var metadata = new ItemMetadata(itemId, string.Empty, 0u, 0u, false, 1u, IsUnique: false);
        try
        {
            var sheet = System.Threading.Volatile.Read(ref this.itemSheet);
            if (sheet is null)
            {
                sheet = this.dataManager.GetExcelSheet<Item>();
                if (sheet is not null)
                {
                    System.Threading.Volatile.Write(ref this.itemSheet, sheet);
                }
            }

            if (sheet is not null && sheet.TryGetRow(itemId, out var row))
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
                    IsAlwaysCollectable: row.AlwaysCollectable,
                    CanBeCollectable: row.IsCollectable || row.AlwaysCollectable);
            }
        }
        catch (Exception ex)
        {
            this.log.Debug(ex, $"[StockMate] 解析物品元数据失败：{itemId}");
        }

        return this.itemMetadataCache.GetOrAdd(itemId, metadata);
    }

    /// <summary>
    /// 返回当前角色跨四类容器（雇员仓库、背包、陆行鸟鞍囊、高级陆行鸟鞍囊）的分散堆叠体检报告（按 SnapshotRevision 与运行态签名缓存）。
    /// </summary>
    public StackFragmentationReport GetStackFragmentationReport()
    {
        if (this.CurrentSnapshot is null)
        {
            return StackFragmentationReport.Empty;
        }

        var liveContext = this.GetLiveContext();
        var contextHash = ComputeLiveContextSignature(liveContext);
        if (this.cachedAuditRevision == this.SnapshotRevision && this.cachedAuditContextHash == contextHash)
        {
            return this.cachedAuditReport;
        }

        this.cachedAuditReport = StackFragmentationAnalyzer.Analyze(
            this.CurrentSnapshot,
            this.GetItemMetadata,
            liveRetainerMap: null,
            liveContext);
        this.cachedAuditRevision = this.SnapshotRevision;
        this.cachedAuditContextHash = contextHash;
        return this.cachedAuditReport;
    }

    /// <summary>
    /// 返回当前角色跨所有可用容器（雇员、背包、陆行鸟包）按物品 ID 聚合的总持有数量，自动排除已解雇雇员与已停用容器。
    /// </summary>
    public IReadOnlyDictionary<uint, int> GetOwnedQuantityByItem()
    {
        var snapshot = this.CurrentSnapshot;
        if (snapshot is null)
        {
            return this.cachedOwnedQtyByItem.Count == 0
                ? this.cachedOwnedQtyByItem
                : (this.cachedOwnedQtyByItem = []);
        }

        var liveContext = this.GetLiveContext();
        var contextHash = ComputeLiveContextSignature(liveContext);
        if (this.cachedOwnedQtyRevision == this.SnapshotRevision && this.cachedOwnedQtyContextHash == contextHash)
        {
            return this.cachedOwnedQtyByItem;
        }

        var map = new Dictionary<uint, int>();
        foreach (var container in snapshot.Containers)
        {
            var availability = InventoryValidityEvaluator.EvaluateAvailability(
                container.Scope,
                container.RetainerKey,
                liveContext);
            if (!InventoryValidityEvaluator.CanIncludeInActiveStock(availability))
            {
                continue;
            }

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
        this.cachedOwnedQtyContextHash = contextHash;
        return map;
    }

    /// <summary>
    /// 按游戏内雇员列表顺序返回雇员及其缓存状态。只读取，不发送任何操作。
    /// 复用实时上下文缓存的排序雇员列表，避免在同一次调用或同一帧内重复枚举 RetainerManager。
    /// </summary>
    public IReadOnlyList<RetainerScanInfo> GetRetainers()
    {
        var liveContext = this.GetLiveContextWithTargets(out var targets);
        var contextHash = ComputeLiveContextSignature(liveContext);
        var activeKey = this.ActiveRetainerKey;
        var revision = this.SnapshotRevision;
        if (this.cachedRetainers is not null
            && this.cachedRetainersFrameSequence == this.liveContextFrameSequence
            && this.cachedRetainersSnapshotRevision == revision
            && this.cachedRetainersContextHash == contextHash
            && string.Equals(this.cachedRetainersActiveKey, activeKey, StringComparison.Ordinal))
        {
            return this.cachedRetainers;
        }

        var result = new RetainerScanInfo[targets.Count];
        var snapshot = this.CurrentSnapshot;
        for (var i = 0; i < targets.Count; i++)
        {
            var retainer = targets[i];
            var key = retainer.RetainerKey;
            var status = InventoryValidityEvaluator.EvaluateLogicalContainer(
                snapshot,
                InventoryScope.Retainer,
                key,
                liveContext);

            result[i] = new RetainerScanInfo(
                retainer.SortOrder,
                key,
                retainer.Name,
                retainer.IsAvailable,
                string.Equals(activeKey, key, StringComparison.Ordinal),
                status.IsScannedThisSession,
                status.LatestScannedAtUtc,
                status.CachedItemCount,
                ReadRetainerComment(retainer.RetainerId));
        }

        var readOnly = Array.AsReadOnly(result);
        this.cachedRetainers = readOnly;
        this.cachedRetainersFrameSequence = this.liveContextFrameSequence;
        this.cachedRetainersSnapshotRevision = revision;
        this.cachedRetainersContextHash = contextHash;
        this.cachedRetainersActiveKey = activeKey;
        return readOnly;
    }

    /// <summary>
    /// 分仓预演需要当前角色的完整背包快照。珍稀物品经背包中转时还需确认已装备与兵装库。
    /// </summary>
    public OrganizationPlanningContext GetOrganizationPlanningContext() => this.IsCurrentCharacterReady
        ? new OrganizationPlanningContext(
            this.lifecycle.IsLocalInventoryCurrent(unlocked: false, premium: false),
            !this.lifecycle.ArmoryRefreshRequested && this.CurrentSnapshot?.ArmoryScannedAtUtc >= this.SessionStartedAtUtc)
        : default;

    /// <summary>保留不可用节点供规则编辑和历史容量展示，实际搬运仅允许本次登录已完整扫描的仓库。</summary>
    public IReadOnlyList<OrganizationStorageTarget> GetOrganizationStorageTargets() =>
        this.GetOrganizationStorageTargets(this.GetRetainers());

    public IReadOnlyList<OrganizationStorageTarget> GetOrganizationStorageTargets(IReadOnlyList<RetainerScanInfo> retainers)
    {
        var result = new List<OrganizationStorageTarget>(retainers.Count + 2);
        if (!this.IsCurrentCharacterReady)
        {
            return result;
        }

        foreach (var retainer in retainers)
        {
            var pending = retainer.IsActive && this.lifecycle.RetainerRefreshRequested;
            result.Add(OrganizationStorageTarget.FromRetainer(retainer, pending));
        }

        var unlocked = Automation.LocalInventoryRuntime.IsSaddleBagUnlocked();
        var context = this.GetLiveContext();
        AddSaddleBag(InventoryScope.SaddleBag, this.lifecycle.IsSaddleBagRefreshPending);
        AddSaddleBag(InventoryScope.PremiumSaddleBag, this.lifecycle.IsPremiumSaddleBagRefreshPending);
        return result;

        void AddSaddleBag(InventoryScope scope, bool pending)
        {
            var status = InventoryValidityEvaluator.EvaluateLogicalContainer(this.CurrentSnapshot, scope, null, context);
            result.Add(OrganizationStorageTarget.FromSaddleBag(status, unlocked, context.PremiumSaddleBagAvailable, pending));
        }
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
    internal IReadOnlyList<AutoScanRetainerTarget> GetRetainerTargetsForAutoScan()
    {
        this.GetLiveContextWithTargets(out var targets, forceRefresh: true);
        return targets;
    }

    private static string UnnamedRetainer(string key) => $"雇员 {key[..Math.Min(4, key.Length)]}";

    internal static unsafe bool IsRetainerManagerReady()
    {
        var retainerManager = RetainerManager.Instance();
        return retainerManager is not null && retainerManager->IsReady;
    }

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
        if (this.disposed) return;
        var now = DateTime.UtcNow;
        if (this.framework.IsInFrameworkUpdateThread && !this.framework.IsFrameworkUnloading)
            this.TryCapturePendingBeforeSave(now);
        this.lifecycle.RequestImmediateSave(now);
    }

    internal void MarkSnapshotModified(DateTime now) => this.lifecycle.MarkDirty(now);

    internal bool UpdateActiveRetainerEquipped(string retainerKey, string retainerName, RetainerEquippedCapture capture, DateTime now)
    {
        if (!this.lifecycle.UpdateRetainerEquippedIfNeeded(retainerKey, retainerName, capture, now))
        {
            return false;
        }

        if (this.CurrentSnapshot is not null)
        {
            this.CurrentSnapshot.UpdatedAtUtc = now;
        }

        this.lifecycle.MarkDirty(now);
        return true;
    }

    /// <summary>
    /// 立即刷新当前已加载的背包、陆行鸟鞍囊、高级鞍囊、兵装库、收藏柜与投影台；
    /// 尚未加载的容器保持重试状态，雇员窗口打开且未挂起被动扫描时一并刷新当前雇员。
    /// </summary>
    public void RequestImmediateRefresh()
    {
        var now = DateTime.UtcNow;
        this.lifecycle.RequestImmediateRefresh(now, forceTimestampUpdate: true);
        this.liveContextCache.Invalidate();
        this.cachedRetainers = null;
        this.armoryChangeVersion++;
        this.retainerEquippedChangeVersion++;
        this.wardrobeCoordinator.RequestImmediateCheck();
        this.lastRetainerCheckUtc = DateTime.MinValue;
        this.lastSaddleWindowCheckUtc = DateTime.MinValue;

        if (!this.framework.IsInFrameworkUpdateThread || !this.IsCurrentCharacterReady || this.CurrentSnapshot is null)
        {
            return;
        }

        if (!this.SuspendPassiveLocalScan && !HasPendingInventoryOperations())
        {
            this.TryRefreshPlayerScopeAtomic(InventoryScope.PlayerBag, PlayerBagTypes, now, forceTimestampOverride: true);
            this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now, forceTimestampOverride: true);
            if (TryGetPremiumSaddleBagAvailability() is true)
            {
                this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now, forceTimestampOverride: true);
            }

            if (!this.SuspendPassiveRetainerScan)
            {
                this.CheckRetainer(now);
            }
        }

        this.TrySyncArmoryAndEquipped(now, forceTimestampUpdate: true);
        this.TrySyncArmoireAndGlamourDresser(now, forceTimestampUpdate: true);
    }

    /// <summary>
    /// 在陆行鸟鞍囊仍然打开且已加载时，立即捕获背包与鞍囊的最终状态（含刚清空的情况）。
    /// </summary>
    internal void TryRefreshPlayerAndSaddleBagsNow()
    {
        if (!this.framework.IsInFrameworkUpdateThread
            || !this.IsCurrentCharacterReady
            || this.CurrentSnapshot is null
            || HasPendingInventoryOperations())
        {
            return;
        }

        var now = DateTime.UtcNow;
        this.TryRefreshPlayerScopeAtomic(InventoryScope.PlayerBag, PlayerBagTypes, now, forceTimestampOverride: false);
        this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now, forceTimestampOverride: false);
        if (TryGetPremiumSaddleBagAvailability() is true)
        {
            this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now, forceTimestampOverride: false);
        }
    }

    internal bool TryCapturePlayerBag() => this.TryCapturePlayerBag(out _);

    internal bool TryCapturePlayerBag(out string reason) =>
        this.TryCaptureLocalScope(InventoryScope.PlayerBag, PlayerBagTypes, out reason);

    internal bool TryCaptureSaddleBag(bool premium, out string reason) => premium
        ? this.TryCaptureLocalScope(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, out reason)
        : this.TryCaptureLocalScope(InventoryScope.SaddleBag, SaddleBagTypes, out reason);

    internal bool TryCaptureSaddleBags(bool includePremium, bool allowCache)
    {
        if (!this.IsCurrentCharacterReady || HasPendingInventoryOperations())
        {
            return false;
        }

        var now = DateTime.UtcNow;
        var normal = this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now);
        var premium = !includePremium ||
            this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now);
        return (normal && premium) || (allowCache && this.lifecycle.CanReuseSaddleBagCache(includePremium));
    }

    private sealed class NativeLiveContextProbe : IInventoryLiveProbe
    {
        private bool lastReadComplete;

        public bool LastRetainerReadWasComplete => this.lastReadComplete;

        public bool IsRetainerManagerReady() => InventoryScanService.IsRetainerManagerReady();

        public bool? TryGetPremiumSaddleBagAvailability() => InventoryScanService.TryGetPremiumSaddleBagAvailability();

        public unsafe int ReadRetainerFingerprints(Span<LiveRetainerFingerprint> buffer)
        {
            var retainerManager = RetainerManager.Instance();
            if (retainerManager is null || !retainerManager->IsReady)
            {
                this.lastReadComplete = false;
                return 0;
            }

            var count = retainerManager->GetRetainerCount();
            var complete = count <= buffer.Length;
            var written = 0;
            for (uint i = 0; i < count && written < buffer.Length; i++)
            {
                var retainer = retainerManager->GetRetainerBySortedIndex(i);
                if (retainer is null || retainer->RetainerId == 0)
                {
                    complete = false;
                    continue;
                }

                if (retainer->Name.IsEmpty || retainer->Name[0] == 0)
                {
                    complete = false;
                }

                buffer[written++] = LiveRetainerFingerprint.Create(
                    retainer->RetainerId,
                    (int)i,
                    retainer->Available,
                    retainer->ItemCount,
                    retainer->Name);
            }

            if (written != count)
            {
                complete = false;
            }

            this.lastReadComplete = complete;
            return written;
        }

        public unsafe string ReadRetainerName(int sortedSlotIndex, ulong retainerId)
        {
            var retainerManager = RetainerManager.Instance();
            if (retainerManager is null || !retainerManager->IsReady || sortedSlotIndex < 0)
            {
                return string.Empty;
            }

            var retainer = retainerManager->GetRetainerBySortedIndex((uint)sortedSlotIndex);
            if (retainer is not null && retainer->RetainerId == retainerId)
            {
                return retainer->NameString;
            }

            return string.Empty;
        }
    }

    private string ResolveItemName(uint itemId) => this.GetItemMetadata(itemId).Name;
}
