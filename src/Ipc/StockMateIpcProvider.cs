using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Game.Inventory;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Market;

namespace StockMate.Ipc;

/// <summary>
/// StockMate 跨插件 IPC 提供端：注册全部 StockMate.* 调用门，并确保在游戏主线程安全读取内存与驱动状态机。
/// </summary>
public sealed class StockMateIpcProvider : IDisposable
{
    public const string IpcApiVersion = "StockMate.ApiVersion";
    public const string IpcIsReady = "StockMate.IsReady";
    public const string IpcIsBusy = "StockMate.IsBusy";
    public const string IpcQueryItems = "StockMate.QueryItems";
    public const string IpcQueryMarketPrices = "StockMate.QueryMarketPrices";
    public const string IpcRequestMarketRefresh = "StockMate.RequestMarketRefresh";
    public const string IpcStartRetainerScan = "StockMate.StartRetainerScan";
    public const string IpcStartWithdraw = "StockMate.StartWithdraw";
    public const string IpcGetWithdrawStatus = "StockMate.GetWithdrawStatus";
    public const string IpcStopWithdraw = "StockMate.StopWithdraw";
    public const string IpcEnsureLocalInventory = "StockMate.EnsureLocalInventory";
    public const string IpcCancelLocalInventory = "StockMate.CancelLocalInventory";
    public const string IpcStartLocalInventoryRefresh = "StockMate.StartLocalInventoryRefresh";
    public const string IpcGetLocalInventoryRefreshStatus = "StockMate.GetLocalInventoryRefreshStatus";
    public const string IpcCancelLocalInventoryRefresh = "StockMate.CancelLocalInventoryRefresh";
    public const string IpcInventoryRevision = "StockMate.InventoryRevision";

    private static readonly GameInventoryType[] BagTypes =
    [
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    ];

    private static readonly GameInventoryType[] ArmoryTypes =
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

    private static readonly GameInventoryType[] SaddleTypes =
    [
        GameInventoryType.SaddleBag1,
        GameInventoryType.SaddleBag2,
    ];

    private static readonly GameInventoryType[] PremiumSaddleTypes =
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

    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IGameInventory gameInventory;
    private readonly IPluginLog log;
    private readonly CharacterItemOwnershipReader ownershipReader;
    private readonly IpcWithdrawCoordinator coordinator;

    private readonly ICallGateProvider<int> apiVersionProvider;
    private readonly ICallGateProvider<bool> isReadyProvider;
    private readonly ICallGateProvider<bool> isBusyProvider;
    private readonly ICallGateProvider<uint[], string> queryItemsProvider;
    private readonly ICallGateProvider<uint[], string> queryMarketPricesProvider;
    private readonly ICallGateProvider<uint[], bool> requestMarketRefreshProvider;
    private readonly ICallGateProvider<string> startRetainerScanProvider;
    private readonly ICallGateProvider<string, string> startWithdrawProvider;
    private readonly ICallGateProvider<string> getWithdrawStatusProvider;
    private readonly ICallGateProvider<object> stopWithdrawProvider;
    private readonly ICallGateProvider<string> ensureLocalInventoryProvider;
    private readonly ICallGateProvider<object> cancelLocalInventoryProvider;
    private readonly ICallGateProvider<string> startLocalRefreshProvider;
    private readonly ICallGateProvider<string, string> localRefreshStatusProvider;
    private readonly ICallGateProvider<string, bool> cancelLocalRefreshProvider;
    private readonly ICallGateProvider<long> inventoryRevisionProvider;

    private bool disposed;

    public StockMateIpcProvider(
        IDalamudPluginInterface pluginInterface,
        Plugin plugin,
        IFramework framework,
        IGameInventory gameInventory,
        IPluginLog log,
        CharacterItemOwnershipReader ownershipReader,
        IpcWithdrawCoordinator coordinator)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.gameInventory = gameInventory;
        this.log = log;
        this.ownershipReader = ownershipReader;
        this.coordinator = coordinator;

        this.apiVersionProvider = pluginInterface.GetIpcProvider<int>(IpcApiVersion);
        this.isReadyProvider = pluginInterface.GetIpcProvider<bool>(IpcIsReady);
        this.isBusyProvider = pluginInterface.GetIpcProvider<bool>(IpcIsBusy);
        this.queryItemsProvider = pluginInterface.GetIpcProvider<uint[], string>(IpcQueryItems);
        this.queryMarketPricesProvider = pluginInterface.GetIpcProvider<uint[], string>(IpcQueryMarketPrices);
        this.requestMarketRefreshProvider = pluginInterface.GetIpcProvider<uint[], bool>(IpcRequestMarketRefresh);
        this.startRetainerScanProvider = pluginInterface.GetIpcProvider<string>(IpcStartRetainerScan);
        this.startWithdrawProvider = pluginInterface.GetIpcProvider<string, string>(IpcStartWithdraw);
        this.getWithdrawStatusProvider = pluginInterface.GetIpcProvider<string>(IpcGetWithdrawStatus);
        this.stopWithdrawProvider = pluginInterface.GetIpcProvider<object>(IpcStopWithdraw);
        this.ensureLocalInventoryProvider = pluginInterface.GetIpcProvider<string>(IpcEnsureLocalInventory);
        this.cancelLocalInventoryProvider = pluginInterface.GetIpcProvider<object>(IpcCancelLocalInventory);
        this.startLocalRefreshProvider = pluginInterface.GetIpcProvider<string>(IpcStartLocalInventoryRefresh);
        this.localRefreshStatusProvider = pluginInterface.GetIpcProvider<string, string>(IpcGetLocalInventoryRefreshStatus);
        this.cancelLocalRefreshProvider = pluginInterface.GetIpcProvider<string, bool>(IpcCancelLocalInventoryRefresh);
        this.inventoryRevisionProvider = pluginInterface.GetIpcProvider<long>(IpcInventoryRevision);

        this.apiVersionProvider.RegisterFunc(GetApiVersion);
        this.isReadyProvider.RegisterFunc(this.HandleIsReady);
        this.isBusyProvider.RegisterFunc(this.HandleIsBusy);
        this.queryItemsProvider.RegisterFunc(this.HandleQueryItems);
        this.queryMarketPricesProvider.RegisterFunc(this.HandleQueryMarketPrices);
        this.requestMarketRefreshProvider.RegisterFunc(this.HandleRequestMarketRefresh);
        this.startRetainerScanProvider.RegisterFunc(this.HandleStartRetainerScan);
        this.startWithdrawProvider.RegisterFunc(this.HandleStartWithdraw);
        this.getWithdrawStatusProvider.RegisterFunc(this.HandleGetWithdrawStatus);
        this.stopWithdrawProvider.RegisterAction(this.HandleStopWithdraw);
        this.ensureLocalInventoryProvider.RegisterFunc(this.HandleEnsureLocalInventory);
        this.cancelLocalInventoryProvider.RegisterAction(this.HandleCancelLocalInventory);
        this.startLocalRefreshProvider.RegisterFunc(this.HandleStartLocalRefresh);
        this.localRefreshStatusProvider.RegisterFunc(this.HandleLocalRefreshStatus);
        this.cancelLocalRefreshProvider.RegisterFunc(this.HandleCancelLocalRefresh);
        this.inventoryRevisionProvider.RegisterFunc(this.HandleInventoryRevision);
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.UnregisterSafe(IpcApiVersion, () => this.apiVersionProvider.UnregisterFunc());
        this.UnregisterSafe(IpcIsReady, () => this.isReadyProvider.UnregisterFunc());
        this.UnregisterSafe(IpcIsBusy, () => this.isBusyProvider.UnregisterFunc());
        this.UnregisterSafe(IpcQueryItems, () => this.queryItemsProvider.UnregisterFunc());
        this.UnregisterSafe(IpcQueryMarketPrices, () => this.queryMarketPricesProvider.UnregisterFunc());
        this.UnregisterSafe(IpcRequestMarketRefresh, () => this.requestMarketRefreshProvider.UnregisterFunc());
        this.UnregisterSafe(IpcStartRetainerScan, () => this.startRetainerScanProvider.UnregisterFunc());
        this.UnregisterSafe(IpcStartWithdraw, () => this.startWithdrawProvider.UnregisterFunc());
        this.UnregisterSafe(IpcGetWithdrawStatus, () => this.getWithdrawStatusProvider.UnregisterFunc());
        this.UnregisterSafe(IpcStopWithdraw, () => this.stopWithdrawProvider.UnregisterAction());
        this.UnregisterSafe(IpcEnsureLocalInventory, () => this.ensureLocalInventoryProvider.UnregisterFunc());
        this.UnregisterSafe(IpcCancelLocalInventory, () => this.cancelLocalInventoryProvider.UnregisterAction());
        this.UnregisterSafe(IpcStartLocalInventoryRefresh, () => this.startLocalRefreshProvider.UnregisterFunc());
        this.UnregisterSafe(IpcGetLocalInventoryRefreshStatus, () => this.localRefreshStatusProvider.UnregisterFunc());
        this.UnregisterSafe(IpcCancelLocalInventoryRefresh, () => this.cancelLocalRefreshProvider.UnregisterFunc());
        this.UnregisterSafe(IpcInventoryRevision, () => this.inventoryRevisionProvider.UnregisterFunc());
    }

    private void UnregisterSafe(string name, Action unregister)
    {
        try
        {
            unregister();
        }
        catch (Exception ex)
        {
            this.log.Warning($"[StockMate] 注销 IPC 接口 {name} 时出现异常：{ex.Message}");
        }
    }

    private static int GetApiVersion() => StockMateIpcJson.CurrentApiVersion;

    private bool HandleIsReady() => this.RunSafe(
        () => this.plugin.Inventory.IsCurrentCharacterReady,
        fallback: false);

    private long HandleInventoryRevision() => this.RunSafe(
        () => this.plugin.Inventory.IsCurrentCharacterReady ? this.plugin.Inventory.SnapshotRevision : 0L,
        fallback: 0L);

    private bool HandleIsBusy() => this.RunSafe(
        () => this.plugin.IsAnyAutomationRunning,
        fallback: false);

    private string HandleQueryItems(uint[]? itemIds) => this.RunOnMainThreadSafe(
        () => this.QueryItemsCore(itemIds ?? []),
        () => StockMateIpcJson.Serialize(new IpcQueryItemsResponse(false, false, [])));

    private string HandleQueryMarketPrices(uint[]? itemIds) => this.RunSafe(() =>
    {
        var ids = itemIds ?? [];
        var enabled = this.plugin.Configuration.Market.Enabled;
        var status = this.plugin.Market.GetStatus();
        var refreshing = enabled && (status.PendingCount + status.InFlightCount) > 0;
        var worldId = enabled ? this.plugin.Inventory.CurrentHomeWorldId : 0u;
        var response = StockMateIpcPlanner.BuildQueryMarketPricesResponse(
            enabled,
            refreshing,
            ids,
            id => this.plugin.Market.TryGetPrice(id, worldId, out var snap) ? snap : null);
        return StockMateIpcJson.Serialize(response);
    }, () => StockMateIpcJson.Serialize(new IpcQueryMarketPricesResponse(false, false, [])));

    private bool HandleRequestMarketRefresh(uint[]? itemIds) => this.RunSafe(() =>
    {
        if (!this.plugin.Configuration.Market.Enabled)
        {
            return false;
        }

        var ids = (itemIds ?? [])
            .Where(static id => id != 0)
            .Distinct()
            .Where(id => this.plugin.Inventory.GetItemMetadata(id).IsMarketable)
            .ToArray();
        if (ids.Length > 0)
        {
            this.plugin.Market.RequestImmediatePrices(ids, this.plugin.Inventory.CurrentHomeWorldId);
        }

        return true;
    }, fallback: false);

    private string HandleStartRetainerScan() => this.RunOnMainThreadSafe(() =>
    {
        var started = this.coordinator.TryStartRetainerScan(out var message);
        return StockMateIpcJson.Serialize(new IpcActionStartResponse(started, message));
    }, () => StockMateIpcJson.Serialize(new IpcActionStartResponse(false, "启动雇员扫描失败。")));

    private string HandleStartWithdraw(string? payloadJson) => this.RunOnMainThreadSafe(() =>
    {
        IpcWithdrawStartRequest? req;
        try
        {
            req = StockMateIpcJson.Deserialize<IpcWithdrawStartRequest>(payloadJson);
        }
        catch (JsonException ex)
        {
            this.log.Warning(ex, "[StockMate] StartWithdraw 参数 JSON 解析失败。");
            return StockMateIpcJson.Serialize(new IpcActionStartResponse(false, "提取请求参数格式无效。"));
        }

        var started = this.coordinator.TryStartWithdraw(req, out var message);
        return StockMateIpcJson.Serialize(new IpcActionStartResponse(started, message));
    }, () => StockMateIpcJson.Serialize(new IpcActionStartResponse(false, "启动物品提取失败。")));

    private string HandleGetWithdrawStatus() => this.RunOnMainThreadSafe(
        () => StockMateIpcJson.Serialize(this.coordinator.GetStatus()),
        () => StockMateIpcJson.Serialize(new IpcWithdrawStatusResponse("Idle", false, 0, 0, "空闲", "状态读取失败。", [])));

    private string HandleEnsureLocalInventory() =>
        this.RunOnMainThreadSafe(this.plugin.LocalInventory.Ensure, () => "Failed");

    private string HandleStartLocalRefresh() => this.RunOnMainThreadSafe(
        () => StockMateIpcJson.Serialize(this.plugin.LocalInventory.StartRefresh()),
        () => StockMateIpcJson.Serialize(new IpcLocalInventoryStart(false, "", "Failed", "启动库存刷新失败。")));

    private string HandleLocalRefreshStatus(string? id) => this.RunOnMainThreadSafe(
        () => StockMateIpcJson.Serialize(this.plugin.LocalInventory.GetRefreshStatus(id)),
        () => StockMateIpcJson.Serialize(IpcLocalInventoryStatus.Empty(id ?? "", "Failed", "读取刷新状态失败。")));

    private bool HandleCancelLocalRefresh(string? id) => this.RunOnMainThreadSafe(
        () => this.plugin.LocalInventory.CancelRefresh(id), () => false);

    private void HandleCancelLocalInventory()
    {
        this.RunOnMainThreadSafe(() =>
        {
            this.plugin.LocalInventory.Cancel();
            return true;
        }, () => false);
    }

    private void HandleStopWithdraw()
    {
        this.RunOnMainThreadSafe(() =>
        {
            this.coordinator.StopAll();
            return true;
        }, () => false);
    }

    private string QueryItemsCore(uint[] requestedIds)
    {
        var inventory = this.plugin.Inventory;
        var snapshot = inventory.CurrentSnapshot;
        if (!inventory.IsCurrentCharacterReady)
        {
            return StockMateIpcJson.Serialize(new IpcQueryItemsResponse(false, false, []));
        }

        var wantedSet = new HashSet<uint>(requestedIds.Where(static id => id != 0));
        var liveContext = inventory.GetLiveContext();
        var liveRetainers = inventory.GetRetainers();
        var hasFreshRetainerScan = StockMateIpcPlanner.ComputeHasFreshRetainerScan(
            snapshot, liveRetainers, inventory.SessionStartedAtUtc, liveContext.RetainerListReady);

        if (wantedSet.Count == 0)
        {
            return StockMateIpcJson.Serialize(new IpcQueryItemsResponse(true, hasFreshRetainerScan, []));
        }

        var liveBag = new Dictionary<uint, (int Nq, int Hq)>();
        var hasLiveBag = this.TryReadLiveScopedCounts(BagTypes, wantedSet, liveBag);

        var liveArmory = new Dictionary<uint, int>();
        var hasLiveArmory = InventoryScanService.AreAllArmoryAndEquippedLoaded();
        if (hasLiveArmory)
        {
            foreach (var type in ArmoryTypes)
            {
                foreach (var item in this.gameInventory.GetInventoryItems(type))
                {
                    if (item.IsEmpty || item.Quantity <= 0 || !wantedSet.Contains(item.BaseItemId))
                    {
                        continue;
                    }

                    liveArmory[item.BaseItemId] = liveArmory.GetValueOrDefault(item.BaseItemId) + item.Quantity;
                }
            }
        }

        var liveSaddle = new Dictionary<uint, (int Nq, int Hq)>();
        var unlocked = this.plugin.LocalInventory.SaddleBagUnlocked != false;
        var hasLiveSaddle = unlocked && this.TryReadLiveScopedCounts(SaddleTypes, wantedSet, liveSaddle);
        var hasLivePremiumSaddle = unlocked && liveContext.PremiumSaddleBagAvailable != false
            && this.TryReadLiveScopedCounts(PremiumSaddleTypes, wantedSet, liveSaddle);

        var liveRetainerEquipped = new HashSet<uint>();
        var hasLiveRetainerEquipped = false;
        string? liveRetainerEquippedKey = null;
        IpcLiveRetainerOverride? liveActiveRetainer = null;
        if (inventory.ActiveRetainerKey is { } activeKey)
        {
            if (inventory.ReadConfirmedRetainerEquipment(activeKey) is { } equipped)
            {
                foreach (var item in equipped)
                {
                    if (!item.IsEmpty && item.Quantity > 0 && wantedSet.Contains(item.BaseItemId))
                    {
                        liveRetainerEquipped.Add(item.BaseItemId);
                    }
                }

                hasLiveRetainerEquipped = true;
                liveRetainerEquippedKey = activeKey;
            }

            RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.Retainer, out var retainerReady);
            if (retainerReady)
            {
                var activeCounts = new Dictionary<uint, (int Nq, int Hq)>();
                foreach (var type in RetainerPageTypes)
                {
                    var page = this.gameInventory.GetInventoryItems(type);
                    if (page.IsEmpty)
                    {
                        retainerReady = false;
                        break;
                    }

                    foreach (var item in page)
                    {
                        if (item.IsEmpty || item.Quantity <= 0 || !wantedSet.Contains(item.BaseItemId))
                        {
                            continue;
                        }

                        activeCounts.TryGetValue(item.BaseItemId, out var cur);
                        activeCounts[item.BaseItemId] = item.IsHq
                            ? (cur.Nq, cur.Hq + item.Quantity)
                            : (cur.Nq + item.Quantity, cur.Hq);
                    }
                }

                if (retainerReady && inventory.ActiveRetainerKey == activeKey)
                {
                    var activeInfo = liveRetainers.FirstOrDefault(r => r.RetainerKey == activeKey);
                    liveActiveRetainer = new IpcLiveRetainerOverride(
                        activeKey,
                        !string.IsNullOrWhiteSpace(activeInfo?.Name)
                            ? activeInfo.Name
                            : inventory.ActiveRetainerName ?? activeKey,
                        activeInfo?.SortOrder ?? 0,
                        activeCounts);
                }
            }
        }

        var ownership = this.ownershipReader.Capture(
            DateTime.UtcNow,
            wantedSet,
            includeArmoireInLocations: false,
            includeDresserInLocations: false);

        var liveRetainerMap = liveRetainers.ToDictionary(
            static r => r.RetainerKey,
            static r => (r.SortOrder, r.Name),
            StringComparer.Ordinal);

        var response = StockMateIpcPlanner.BuildQueryItemsResponse(
            characterReady: true,
            hasFreshRetainerScan,
            requestedIds,
            snapshot,
            id =>
            {
                var bag = liveBag.GetValueOrDefault(id);
                var saddle = liveSaddle.GetValueOrDefault(id);
                return new IpcLiveContainerCounts(
                    bag.Nq,
                    bag.Hq,
                    hasLiveBag,
                    liveArmory.GetValueOrDefault(id),
                    saddle.Nq,
                    saddle.Hq,
                    hasLiveSaddle,
                    hasLivePremiumSaddle,
                    liveRetainerEquipped.Contains(id),
                    ownership.IsInArmoire(id) || ownership.IsInGlamourDresser(id),
                    hasLiveArmory,
                    hasLiveRetainerEquipped,
                    liveRetainerEquippedKey);
            },
            liveRetainerMap,
            liveActiveRetainer,
            liveContext,
            unlocked);

        return StockMateIpcJson.Serialize(response);
    }

    private bool TryReadLiveScopedCounts(
        GameInventoryType[] types,
        HashSet<uint> wantedSet,
        Dictionary<uint, (int Nq, int Hq)> accumulator)
    {
        // 普通和高级鞍囊共用合计结果，任一类别读取失败时只回退该类别的完整快照。
        var counts = new Dictionary<uint, (int Nq, int Hq)>();
        foreach (var type in types)
        {
            var page = this.plugin.Inventory.ReadLocalPage(type);
            if (page.IsEmpty)
            {
                return false;
            }

            foreach (var item in page)
            {
                if (item.IsEmpty || !wantedSet.Contains(item.BaseItemId))
                {
                    continue;
                }

                counts.TryGetValue(item.BaseItemId, out var cur);
                counts[item.BaseItemId] = item.IsHq
                    ? (cur.Nq, cur.Hq + item.Quantity)
                    : (cur.Nq + item.Quantity, cur.Hq);
            }
        }

        foreach (var (id, count) in counts)
        {
            var previous = accumulator.GetValueOrDefault(id);
            accumulator[id] = (previous.Nq + count.Nq, previous.Hq + count.Hq);
        }

        return true;
    }

    private T RunSafe<T>(Func<T> func, T fallback)
    {
        if (this.disposed)
        {
            return fallback;
        }

        try
        {
            return func();
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] IPC 调用发生异常。");
            return fallback;
        }
    }

    private T RunSafe<T>(Func<T> func, Func<T> fallbackFactory)
    {
        if (this.disposed)
        {
            return fallbackFactory();
        }

        try
        {
            return func();
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] IPC 调用发生异常。");
            return fallbackFactory();
        }
    }

    private T RunOnMainThreadSafe<T>(Func<T> func, Func<T> fallbackFactory)
    {
        if (this.disposed || this.framework.IsFrameworkUnloading)
        {
            return fallbackFactory();
        }

        try
        {
            if (this.framework.IsInFrameworkUpdateThread)
            {
                return func();
            }

            return this.framework.RunOnFrameworkThread(func).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] IPC 主线程调用发生异常。");
            return fallbackFactory();
        }
    }
}
