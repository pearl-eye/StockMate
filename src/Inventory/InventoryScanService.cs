using System;
using System.Collections.Generic;
using System.Linq;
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
/// 所有游戏状态读取都在 Framework 线程（主线程）执行，JSON 序列化与磁盘写入在后台线程执行。
/// </summary>
public sealed partial class InventoryScanService : IDisposable
{
    private const double RetainerCheckIntervalSeconds = 0.5d;
    private const double RetainerFallbackGraceSeconds = 2.0d;
    private const double WardrobeCheckIntervalSeconds = 1.0d;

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
    private readonly Dictionary<uint, ItemMetadata> itemMetadataCache = [];

    private ExcelSheet<Item>? itemSheet;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> worldNames = new();
    private uint[]? allCabinetRowIds;
    private ulong activeRetainerId;
    private ulong lastScannedRetainerId;
    private DateTime activeRetainerDetectedAtUtc;
    private long cachedAuditRevision = -1;
    private int cachedAuditContextHash;
    private StackFragmentationReport cachedAuditReport = StackFragmentationReport.Empty;
    private long cachedOwnedQtyRevision = -1;
    private int cachedOwnedQtyContextHash;
    private Dictionary<uint, int> cachedOwnedQtyByItem = [];
    private DateTime lastRetainerCheckUtc = DateTime.MinValue;
    private DateTime lastWardrobeCheckUtc = DateTime.MinValue;
    private bool disposed;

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
            var charKey = InventoryKeys.AnonymizeId(this.playerState.ContentId);
            this.SwitchCharacter(charKey, this.playerState.CharacterName, now);
        }

        this.framework.Update += this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged += this.OnInventoryChanged;
    }

    public DateTime SessionStartedAtUtc => this.lifecycle.SessionStartedAtUtc;

    public CharacterInventorySnapshot? CurrentSnapshot => this.lifecycle.CurrentSnapshot;

    /// <summary>当前角色的匿名角色键（ContentId 哈希），未登录时为 null。</summary>
    public string? ActiveCharacterKey => this.lifecycle.ActiveCharacterKey;

    public long SnapshotRevision => this.lifecycle.SnapshotRevision;

    public bool HasUnsavedChanges => this.lifecycle.HasUnsavedChanges;

    public string? ActiveRetainerName { get; private set; }

    public bool IsLoggedIn => this.clientState.IsLoggedIn && this.playerState.IsLoaded;

    internal bool IsCurrentCharacterReady =>
        this.IsLoggedIn && this.lifecycle.IsCurrentCharacter(this.playerState.ContentId);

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

    // 主动刷新接管窗口期间继续接收库存变更，统一由刷新任务读取这些变化。
    internal bool SuspendPassiveLocalScan { get; set; }

    internal InventoryRefreshScopes PendingLocalScopes => this.lifecycle.PendingLocalScopes;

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
    /// </summary>
    public unsafe InventoryLiveContext GetLiveContext()
    {
        var retainerReady = IsRetainerManagerReady();
        Dictionary<string, LiveRetainerState>? liveRetainers = null;
        if (retainerReady)
        {
            var targets = EnumerateRetainers();
            liveRetainers = new Dictionary<string, LiveRetainerState>(targets.Count, StringComparer.Ordinal);
            for (var i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                liveRetainers[t.RetainerKey] = new LiveRetainerState(
                    t.RetainerKey,
                    t.Name,
                    t.SortOrder,
                    t.IsAvailable,
                    t.ExpectedItemCount);
            }
        }

        return new InventoryLiveContext
        {
            SessionStartedAtUtc = this.SessionStartedAtUtc,
            RetainerListReady = retainerReady,
            LiveRetainers = liveRetainers,
            PremiumSaddleBagAvailable = TryGetPremiumSaddleBagAvailability(),
        };
    }

    public static int ComputeLiveContextSignature(InventoryLiveContext context)
    {
        var hash = new HashCode();
        hash.Add(context.SessionStartedAtUtc);
        hash.Add(context.RetainerListReady);
        hash.Add(context.PremiumSaddleBagAvailable);
        if (context.LiveRetainers is not null)
        {
            hash.Add(context.LiveRetainers.Count);
            foreach (var r in context.LiveRetainers.Values.OrderBy(static x => x.SortOrder))
            {
                hash.Add(r.RetainerKey, StringComparer.Ordinal);
                hash.Add(r.Name, StringComparer.Ordinal);
                hash.Add(r.IsAvailable);
            }
        }

        return hash.ToHashCode();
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
                    IsAlwaysCollectable: row.AlwaysCollectable,
                    CanBeCollectable: row.IsCollectable || row.AlwaysCollectable);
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

        var liveRetainerMap = liveContext.LiveRetainers?.ToDictionary(
            static pair => pair.Key,
            static pair => (pair.Value.SortOrder, pair.Value.Name),
            StringComparer.Ordinal);
        this.cachedAuditReport = StackFragmentationAnalyzer.Analyze(
            this.CurrentSnapshot,
            this.GetItemMetadata,
            liveRetainerMap,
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
    /// </summary>
    public unsafe IReadOnlyList<RetainerScanInfo> GetRetainers()
    {
        var result = new List<RetainerScanInfo>();
        var liveContext = this.GetLiveContext();
        var activeKey = this.ActiveRetainerKey;
        foreach (var retainer in EnumerateRetainers())
        {
            var key = retainer.RetainerKey;
            var status = InventoryValidityEvaluator.EvaluateLogicalContainer(
                this.CurrentSnapshot,
                InventoryScope.Retainer,
                key,
                liveContext);

            result.Add(new RetainerScanInfo(
                retainer.SortOrder,
                key,
                retainer.Name,
                retainer.IsAvailable,
                string.Equals(activeKey, key, StringComparison.Ordinal),
                status.IsScannedThisSession,
                status.LatestScannedAtUtc,
                status.CachedItemCount,
                ReadRetainerComment(retainer.RetainerId)));
        }

        return result;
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
        var context = new InventoryLiveContext
        {
            SessionStartedAtUtc = this.SessionStartedAtUtc,
            PremiumSaddleBagAvailable = TryGetPremiumSaddleBagAvailability(),
        };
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
    internal unsafe IReadOnlyList<AutoScanRetainerTarget> GetRetainerTargetsForAutoScan() => EnumerateRetainers();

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
        this.lastRetainerCheckUtc = DateTime.MinValue;
        this.lastWardrobeCheckUtc = DateTime.MinValue;

        if (!this.framework.IsInFrameworkUpdateThread || !this.IsLoggedIn || this.CurrentSnapshot is null)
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
        if (!this.framework.IsInFrameworkUpdateThread || !this.IsLoggedIn || this.CurrentSnapshot is null)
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
        var normal = SaddleBagTypes.All(IsContainerLoaded)
            && this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now);
        var premium = !includePremium || (PremiumSaddleBagTypes.All(IsContainerLoaded)
            && this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now));
        return (normal && premium) || (allowCache && this.lifecycle.HasSaddleBagCache(includePremium));
    }

    public void Dispose()
    {
        if (this.disposed) return;
        this.disposed = true;
        this.framework.Update -= this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged -= this.OnInventoryChanged;
        if (!this.framework.IsFrameworkUnloading && this.lifecycle.HasPendingContainerCapture)
        {
            if (this.framework.IsInFrameworkUpdateThread)
                this.TryCapturePendingBeforeSave(DateTime.UtcNow);
            else
            {
                try { this.framework.Run(() => this.TryCapturePendingBeforeSave(DateTime.UtcNow)).Wait(TimeSpan.FromMilliseconds(250)); }
                catch (Exception ex) { this.log.Debug(ex, "[StockMate] 卸载前采集待处理库存变化未完成，将保存最后一次有效快照。"); }
            }
        }

        this.lifecycle.FlushSaveNow(DateTime.UtcNow);
    }

    private void TryCapturePendingBeforeSave(DateTime now)
    {
        if (!this.framework.IsInFrameworkUpdateThread || this.framework.IsFrameworkUnloading || this.SuspendPassiveLocalScan) return;
        this.lifecycle.TryCapturePendingBeforeExit(
            () => this.IsCurrentCharacterReady && !HasPendingInventoryOperations(),
            scope => scope switch
            {
                InventoryScope.PlayerBag => this.TryRefreshPlayerScopeAtomic(InventoryScope.PlayerBag, PlayerBagTypes, now),
                InventoryScope.SaddleBag => this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now),
                InventoryScope.PremiumSaddleBag => TryGetPremiumSaddleBagAvailability() is true && this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now),
                _ => false,
            },
            () => { if (this.SuspendPassiveRetainerScan || this.ActiveRetainerKey is null) return false; this.CheckRetainer(now); return !this.lifecycle.RetainerRefreshRequested; });
    }

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events)
    {
        if (this.disposed || this.CurrentSnapshot is null)
        {
            return;
        }

        var scopes = ClassifyChangedScopes(events);
        if (scopes == InventoryRefreshScopes.None)
        {
            return;
        }

        if (this.activeRetainerId != 0 && (scopes & InventoryRefreshScopes.Retainer) == 0)
        {
            // 在打开雇员窗口期间发生背包变更，若事件未显式列出雇员页也补充刷新一次雇员状态。
            scopes |= InventoryRefreshScopes.Retainer;
        }

        this.lifecycle.NotifyScopesChanged(scopes, DateTime.UtcNow);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (this.disposed) return;
        var now = DateTime.UtcNow;

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            if (this.ActiveCharacterKey is not null)
            {
                this.LeaveCharacter(now);
            }

            this.lifecycle.FlushSaveIfDue(now);
            return;
        }

        var contentId = this.playerState.ContentId;
        if (contentId == 0)
        {
            this.lifecycle.FlushSaveIfDue(now);
            return;
        }

        var characterKey = InventoryKeys.AnonymizeId(contentId);
        if (!string.Equals(characterKey, this.ActiveCharacterKey, StringComparison.Ordinal))
        {
            this.SwitchCharacter(characterKey, this.playerState.CharacterName, now);
        }

        this.lifecycle.UpdateCharacterName(this.playerState.CharacterName, now);

        if (!this.SuspendPassiveLocalScan && !HasPendingInventoryOperations())
        {
            if (this.lifecycle.ShouldAttemptPlayerBagRefresh(now))
            {
                this.TryRefreshPlayerScopeAtomic(InventoryScope.PlayerBag, PlayerBagTypes, now);
            }

            var isSaddleOpen = this.IsSaddleBagWindowOpen();
            if (this.lifecycle.ShouldAttemptSaddleBagRefresh(now, isSaddleOpen))
            {
                this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now);
            }

            var premiumAvailable = TryGetPremiumSaddleBagAvailability();
            if (this.lifecycle.ShouldAttemptPremiumSaddleBagRefresh(now, premiumAvailable, isSaddleOpen))
            {
                this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now);
            }
        }

        if (!this.SuspendPassiveLocalScan && !this.SuspendPassiveRetainerScan
            && (this.lifecycle.ShouldAttemptRetainerRefresh(now) || (now - this.lastRetainerCheckUtc).TotalSeconds >= RetainerCheckIntervalSeconds))
        {
            this.lastRetainerCheckUtc = now;
            this.lifecycle.RecordRetainerRefreshAttempt(now);
            this.CheckRetainer(now);
        }

        if ((now - this.lastWardrobeCheckUtc).TotalSeconds >= WardrobeCheckIntervalSeconds)
        {
            this.lastWardrobeCheckUtc = now;
            this.TrySyncArmoireAndGlamourDresser(now);
            if (this.lifecycle.ArmoryRefreshRequested || this.CurrentSnapshot?.ArmoryScannedAtUtc < this.SessionStartedAtUtc)
            {
                this.TrySyncArmoryAndEquipped(now, forceTimestampUpdate: false);
            }
        }

        this.lifecycle.FlushSaveIfDue(now);
    }

    private void SwitchCharacter(string characterKey, string characterName, DateTime now)
    {
        this.lifecycle.SwitchCharacter(characterKey, characterName, now);
        this.activeRetainerId = 0;
        this.lastScannedRetainerId = 0;
        this.activeRetainerDetectedAtUtc = default;
        this.ActiveRetainerName = null;
        this.lastRetainerCheckUtc = DateTime.MinValue;
        this.lastWardrobeCheckUtc = DateTime.MinValue;
    }

    private void LeaveCharacter(DateTime now)
    {
        this.lifecycle.LeaveCharacter(now);
        this.activeRetainerId = 0;
        this.lastScannedRetainerId = 0;
        this.activeRetainerDetectedAtUtc = default;
        this.ActiveRetainerName = null;
    }

    private string ResolveItemName(uint itemId) => this.GetItemMetadata(itemId).Name;
}
