using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using StockMate.Inventory;
using StockMate.Ipc;
using Xunit;
using Xunit.Abstractions;

namespace StockMate.InventoryCacheTests;

/// <summary>
/// 离线性能测量套件（纯 C# 模拟满载库存规模）：
/// - 10 名雇员 × 175 格（70 页、1,750 格）
/// - 玩家背包 140 格（4 页）
/// - 普通鞍囊 70 格 + 高级鞍囊 70 格（4 页）
/// - 完整收藏柜目录 1,200 条（450 条已存入）
/// - 投影台 800 格（720 格已存放，含 HQ 偏移）
/// - 多处持有同种物品（成就与特殊武器目标物品分布在多容器）
/// 通过直接对比优化前旧算法与当前优化实现，输出可重复的耗时与托管内存分配基线。
/// </summary>
public sealed class InventoryScanningBenchmarks(ITestOutputHelper output)
{
    private const int RetainerCount = 10;
    private const int CabinetCatalogSize = 1200;
    private const int CabinetUnlockedCount = 450;
    private const int PrismBoxSlots = 800;
    private const int PrismBoxFilledSlots = 720;

    [Fact]
    public void RunOfflinePerformanceComparison()
    {
        var data = HeavyDataset.Create();
        var t0 = data.SessionStart;

        // 1) GetLiveContext + ComputeLiveContextSignature 重复调用（模拟 1,000 次跨帧 + 同帧高频调用）
        var (legacyLiveMs, legacyLiveBytes, legacyRetainerEnums) = Measure(() =>
        {
            var enums = 0;
            var sink = 0;
            for (var frame = 0; frame < 500; frame++)
            {
                for (var call = 0; call < 4; call++)
                {
                    enums++;
                    var ctx = LegacyBuildLiveContext(t0, data.Probe);
                    sink ^= LegacyComputeSignature(ctx);
                }
            }

            return (enums, sink);
        });

        var (optLiveMs, optLiveBytes, optLiveRebuilds) = Measure(() =>
        {
            var cache = new InventoryLiveContextCache();
            var sink = 0;
            for (var frame = 0; frame < 500; frame++)
            {
                cache.BeginFrame();
                for (var call = 0; call < 4; call++)
                {
                    var ctx = cache.GetOrRefresh(t0, data.Probe, out _);
                    sink ^= InventoryLiveContextCache.ComputeSignature(ctx);
                }
            }

            return ((int)cache.FullRebuilds, sink);
        });

        // 2) 收藏柜 + 投影台连续 300 秒无变化后台检查（优化前每秒全量扫描 vs 优化后指纹 + 空闲周期）
        var (legacyWardrobeMs, legacyWardrobeBytes, legacyWardrobeScans) = Measure(() =>
        {
            var snap = data.Snapshot.CreateDeepClone();
            snap.ArmoireScannedAtUtc = t0;
            snap.GlamourDresserScannedAtUtc = t0;
            var fullScans = 0;
            for (var sec = 0; sec < 300; sec++)
            {
                fullScans += LegacyReadAndSyncWardrobe(snap, t0, t0.AddSeconds(sec), data.CabinetRowIds, data.CabinetBitset, data.PrismBoxRawIds);
            }

            return (fullScans, snap.ArmoireCabinetRowIds.Count);
        });

        var (optWardrobeMs, optWardrobeBytes, optWardrobeScans) = Measure(() =>
        {
            var snap = data.Snapshot.CreateDeepClone();
            var coord = new WardrobeSyncCoordinator();
            coord.ResetForCharacter(snap.CharacterKey);
            for (var sec = 0; sec < 300; sec++)
            {
                var now = t0.AddSeconds(sec);
                // 模拟前 30 秒在旅馆（PrismBoxLoaded=true），后 270 秒离开旅馆（PrismBoxLoaded=false）
                var prismLoaded = sec < 30;
                if (coord.ShouldPoll(now, snap, t0, prismLoaded))
                {
                    coord.Sync(
                        snap, t0, now, false,
                        cabinetLoaded: true, data.CabinetBitset, () => ReadCabinetRows(data.CabinetRowIds, data.CabinetBitset),
                        prismBoxLoaded: prismLoaded, prismLoaded ? data.PrismBoxRawIds : ReadOnlySpan<uint>.Empty,
                        out _);
                }
            }

            return ((int)(coord.CabinetFullScans + coord.DresserFullScans), snap.ArmoireCabinetRowIds.Count);
        });

        // 3) 数据变化后的单次更新耗时（收藏柜 + 投影台同时发生变动，重复 200 次求均值）
        var (legacyUpdateMs, legacyUpdateBytes, _) = Measure(() =>
        {
            var snap = data.Snapshot.CreateDeepClone();
            var raw = (byte[])data.CabinetBitset.Clone();
            var prism = (uint[])data.PrismBoxRawIds.Clone();
            for (var i = 0; i < 200; i++)
            {
                raw[0] ^= 0x01;
                prism[0] = (i & 1) == 0 ? 55001u : 55002u;
                LegacyReadAndSyncWardrobe(snap, t0, t0.AddSeconds(i + 1), data.CabinetRowIds, raw, prism);
            }

            return (200, snap.GlamourDresserItemIds.Count);
        });

        var (optUpdateMs, optUpdateBytes, _) = Measure(() =>
        {
            var snap = data.Snapshot.CreateDeepClone();
            var coord = new WardrobeSyncCoordinator();
            coord.ResetForCharacter(snap.CharacterKey);
            var raw = (byte[])data.CabinetBitset.Clone();
            var prism = (uint[])data.PrismBoxRawIds.Clone();
            for (var i = 0; i < 200; i++)
            {
                raw[0] ^= 0x01;
                prism[0] = (i & 1) == 0 ? 55001u : 55002u;
                coord.Sync(
                    snap, t0, t0.AddSeconds(i + 1), false,
                    cabinetLoaded: true, raw, () => ReadCabinetRows(data.CabinetRowIds, raw, snap.ArmoireCabinetRowIds.Count),
                    prismBoxLoaded: true, prism, out _);
            }

            return ((int)coord.DresserFullScans, snap.GlamourDresserItemIds.Count);
        });

        // 4) 空闲后台帧循环（模拟主窗口关闭，60 FPS 运行 60 秒 = 3,600 帧稳态无变化）
        var (legacyIdleMs, legacyIdleBytes, _) = Measure(() =>
        {
            var sink = 0;
            for (var frame = 0; frame < 3600; frame++)
            {
                // 旧版 OnFrameworkUpdate 每帧执行 SHA256 + 角色名 UTF-8 解码 + 逻辑容器刷新判断
                var key = LegacyAnonymizeId(data.CharacterContentId);
                var name = Encoding.UTF8.GetString(data.CharacterNameUtf8);
                sink += key.Length + name.Length;
                var status = InventoryValidityEvaluator.EvaluateLogicalContainer(data.Snapshot, InventoryScope.SaddleBag, null, data.LiveContext);
                if (status.IsScannedThisSession)
                {
                    sink++;
                }
            }

            return (3600, sink);
        });

        var idleTempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "StockMate-Bench-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(idleTempPath);
        double optIdleMs;
        long optIdleBytes;
        try
        {
            var lifecycle = new InventoryLifecycleCoordinator(new InventoryCacheStore(idleTempPath), id => new ItemMetadata(id, $"物品{id}", 0, 10, false, 999), t0);
            lifecycle.SwitchCharacter(data.Snapshot.CharacterKey, "测试角色", t0);
            lifecycle.CommitAtomicPlayerScope(InventoryScope.PlayerBag, [[], [], [], []], t0);
            lifecycle.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], t0);
            lifecycle.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], t0);

            var liveCache = new InventoryLiveContextCache();
            var wardrobe = new WardrobeSyncCoordinator();
            wardrobe.ResetForCharacter(data.Snapshot.CharacterKey);
            wardrobe.Sync(
                lifecycle.CurrentSnapshot, t0, t0, false,
                true, data.CabinetBitset, () => ReadCabinetRows(data.CabinetRowIds, data.CabinetBitset, 450),
                true, data.PrismBoxRawIds, out _);

            var idleRun = 0;
            (optIdleMs, optIdleBytes, _) = Measure(() =>
            {
                var startOffset = t0.AddMinutes(++idleRun * 2);
                var activeContentId = data.CharacterContentId;
                var sink = 0;
                for (var frame = 0; frame < 3600; frame++)
                {
                    var now = startOffset.AddMilliseconds(frame * 16.666d);
                    liveCache.BeginFrame();
                    if (activeContentId == data.CharacterContentId)
                    {
                        sink++;
                    }

                    if (lifecycle.HasLocalRefreshWork(now, true, out _, out _, out _))
                    {
                        sink++;
                    }

                    if (wardrobe.ShouldPoll(now, lifecycle.CurrentSnapshot, t0, prismBoxLoaded: false))
                    {
                        wardrobe.Sync(
                            lifecycle.CurrentSnapshot, t0, now, false,
                            true, data.CabinetBitset, data, static d => ReadCabinetRows(d.CabinetRowIds, d.CabinetBitset, 450),
                            false, ReadOnlySpan<uint>.Empty, out _);
                    }
                }

                return ((int)wardrobe.CabinetFullScans, sink);
            });
        }
        finally
        {
            try { System.IO.Directory.Delete(idleTempPath, true); } catch { }
        }

        // 5) 成就收藏柜 + 特殊武器 + IPC 高频混合查询（模拟 100 轮交替查询，数据未变）
        var (legacyOwnershipMs, legacyOwnershipBytes, legacyOwnershipBuilds) = Measure(() =>
        {
            var builds = 0;
            var sink = 0;
            for (var i = 0; i < 100; i++)
            {
                // 旧版：成就页、特殊武器页、IPC 各独立重建全容器持有表 + 收藏柜/投影台
                for (var caller = 0; caller < 3; caller++)
                {
                    builds++;
                    var locs = new Dictionary<uint, List<string>>();
                    var qtys = new Dictionary<uint, int>();
                    CharacterItemOwnershipCache.PopulateFromSnapshot(data.Snapshot, data.LiveContext, null, locs, qtys, out _);
                    sink += locs.Count;
                }
            }

            return (builds, sink);
        });

        var (optOwnershipMs, optOwnershipBytes, optOwnershipBuilds) = Measure(() =>
        {
            var ownershipCache = new CharacterItemOwnershipCache();
            var wardrobe = new WardrobePresenceSnapshot(
                true, t0, true, t0,
                new ReadOnlySetView<uint>(new HashSet<uint>(data.Snapshot.ArmoireCabinetRowIds)),
                new ReadOnlySetView<uint>(new HashSet<uint>(data.CabinetItemIds)),
                new ReadOnlySetView<uint>(new HashSet<uint>(data.Snapshot.GlamourDresserItemIds)));
            var key = new OwnershipCacheKey(true, data.Snapshot.CharacterKey, 1, InventoryLiveContextCache.ComputeSignature(data.LiveContext), null, true, t0, true, t0, 1, 1, true);
            var wKey = new WardrobePresenceCacheKey(data.Snapshot.CharacterKey, true, true, t0, data.Snapshot.ArmoireCabinetRowIds, true, t0, data.Snapshot.GlamourDresserItemIds, wardrobe.GlamourDresserItemIds);

            var sink = 0;
            for (var i = 0; i < 100; i++)
            {
                // 成就页（不含收藏柜位置标签）
                var ach = ownershipCache.GetOrBuildOwnership(key, false, true, false, v =>
                {
                    var locs = new Dictionary<uint, List<string>>();
                    var qtys = new Dictionary<uint, int>();
                    CharacterItemOwnershipCache.PopulateFromSnapshot(data.Snapshot, data.LiveContext, null, locs, qtys, out var rc);
                    return new CharacterItemOwnershipData(v, wardrobe, rc, locs, qtys);
                });
                // 特殊武器页（含收藏柜与投影台位置标签）
                var sw = ownershipCache.GetOrBuildOwnership(key, true, true, false, v =>
                {
                    var locs = new Dictionary<uint, List<string>>();
                    var qtys = new Dictionary<uint, int>();
                    CharacterItemOwnershipCache.PopulateFromSnapshot(data.Snapshot, data.LiveContext, null, locs, qtys, out var rc);
                    return new CharacterItemOwnershipData(v, wardrobe, rc, locs, qtys);
                });
                // IPC 仅查询轻量幻化/收藏柜存在性
                var ipcW = ownershipCache.GetOrBuildWardrobe(wKey, false, () => wardrobe);
                sink += ach.GetLocations(data.SharedItemId).Count + sw.GetLocations(data.SharedItemId).Count + (ipcW.IsInArmoireOrGlamourDresser(data.SharedItemId) ? 1 : 0);
            }

            return ((int)ownershipCache.OwnershipBuilds, sink);
        });

        output.WriteLine("=== StockMate 离线性能基准对比（10雇员×175格 + 140背包 + 140鞍囊 + 1200收藏柜 + 800投影台）===");
        output.WriteLine($"[1] GetLiveContext+Signature (500帧×4次=2000次):");
        output.WriteLine($"    优化前: {legacyLiveMs:F3} ms | 分配 {legacyLiveBytes:N0} B | 雇员枚举 {legacyRetainerEnums} 次");
        output.WriteLine($"    优化后: {optLiveMs:F3} ms | 分配 {optLiveBytes:N0} B | 完整重建 {optLiveRebuilds} 次");
        output.WriteLine($"[2] 收藏柜+投影台无变化检查 (300秒，前30秒旅馆+后270秒空闲):");
        output.WriteLine($"    优化前: {legacyWardrobeMs:F3} ms | 分配 {legacyWardrobeBytes:N0} B | 全量扫描 {legacyWardrobeScans} 次");
        output.WriteLine($"    优化后: {optWardrobeMs:F3} ms | 分配 {optWardrobeBytes:N0} B | 全量扫描 {optWardrobeScans} 次");
        output.WriteLine($"[3] 收藏柜+投影台数据变更更新 (200次双容器变更):");
        output.WriteLine($"    优化前: {legacyUpdateMs:F3} ms ({legacyUpdateMs / 200.0:F4} ms/次) | 分配 {legacyUpdateBytes:N0} B");
        output.WriteLine($"    优化后: {optUpdateMs:F3} ms ({optUpdateMs / 200.0:F4} ms/次) | 分配 {optUpdateBytes:N0} B");
        output.WriteLine($"[4] 空闲后台帧循环 (3600帧=60秒@60FPS，主窗口关闭无变化):");
        output.WriteLine($"    优化前: {legacyIdleMs:F3} ms | 分配 {legacyIdleBytes:N0} B");
        output.WriteLine($"    优化后: {optIdleMs:F3} ms | 分配 {optIdleBytes:N0} B");
        output.WriteLine($"[5] 成就收藏柜+特殊武器+IPC 混合查询 (100轮×3方=300次):");
        output.WriteLine($"    优化前: {legacyOwnershipMs:F3} ms | 分配 {legacyOwnershipBytes:N0} B | 全容器重建 {legacyOwnershipBuilds} 次");
        output.WriteLine($"    优化后: {optOwnershipMs:F3} ms | 分配 {optOwnershipBytes:N0} B | 全容器重建 {optOwnershipBuilds} 次");

        // 断言优化后在次数与内存分配上显著优于优化前。
        Assert.Equal(1, optLiveRebuilds);
        Assert.True(optLiveBytes < legacyLiveBytes / 10);
        Assert.Equal(2, optWardrobeScans); // 仅首次收藏柜 1 次 + 首次投影台 1 次
        Assert.True(optWardrobeBytes < legacyWardrobeBytes / 10);
        Assert.True(optIdleBytes < legacyIdleBytes / 10);
        Assert.Equal(1, optOwnershipBuilds);
        Assert.True(optOwnershipBytes < legacyOwnershipBytes / 10);
    }

    private static (double ElapsedMs, long AllocatedBytes, int Metric) Measure(Func<(int Metric, int Sink)> action)
    {
        // 预热一次消除首次 JIT 与静态初始化干扰
        _ = action();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        var (metric, _) = action();
        sw.Stop();
        var allocAfter = GC.GetAllocatedBytesForCurrentThread();
        return (sw.Elapsed.TotalMilliseconds, Math.Max(0L, allocAfter - allocBefore), metric);
    }

    private static string LegacyAnonymizeId(ulong id)
    {
        Span<byte> source = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(source, id);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(source, hash);
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }

    private static InventoryLiveContext LegacyBuildLiveContext(DateTime sessionStart, InventoryScanningTests.FakeLiveProbe probe)
    {
        var targets = new List<AutoScanRetainerTarget>(probe.Retainers.Count);
        for (var i = 0; i < probe.Retainers.Count; i++)
        {
            var r = probe.Retainers[i];
            var key = LegacyAnonymizeId(r.Id);
            targets.Add(new AutoScanRetainerTarget(i, r.Id, key, r.Name, r.IsAvailable, r.ItemCount));
        }

        var dict = new Dictionary<string, LiveRetainerState>(targets.Count, StringComparer.Ordinal);
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            dict[t.RetainerKey] = new LiveRetainerState(t.RetainerKey, t.Name, t.SortOrder, t.IsAvailable, t.ExpectedItemCount);
        }

        return new InventoryLiveContext
        {
            SessionStartedAtUtc = sessionStart,
            RetainerListReady = probe.RetainerReady,
            LiveRetainers = dict,
            PremiumSaddleBagAvailable = probe.PremiumSaddleBagAvailable,
        };
    }

    private static int LegacyComputeSignature(InventoryLiveContext context)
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

    private static int LegacyReadAndSyncWardrobe(
        CharacterInventorySnapshot snapshot,
        DateTime sessionStart,
        DateTime nowUtc,
        uint[] cabinetRowIds,
        byte[] cabinetBitset,
        uint[] prismBoxRawIds)
    {
        var unlocked = ReadCabinetRows(cabinetRowIds, cabinetBitset);
        if (snapshot.ArmoireScannedAtUtc == default
            || snapshot.ArmoireScannedAtUtc < sessionStart
            || !snapshot.ArmoireCabinetRowIds.SequenceEqual(unlocked))
        {
            snapshot.ArmoireCabinetRowIds = unlocked;
            snapshot.ArmoireScannedAtUtc = nowUtc;
        }

        var uniqueItems = new HashSet<uint>();
        for (var i = 0; i < prismBoxRawIds.Length; i++)
        {
            var raw = prismBoxRawIds[i];
            var baseId = raw >= 1_000_000u ? raw % 1_000_000u : raw;
            if (baseId != 0)
            {
                uniqueItems.Add(baseId);
            }
        }

        var sortedItems = uniqueItems.ToList();
        sortedItems.Sort();
        if (snapshot.GlamourDresserScannedAtUtc == default
            || snapshot.GlamourDresserScannedAtUtc < sessionStart
            || !snapshot.GlamourDresserItemIds.SequenceEqual(sortedItems))
        {
            snapshot.GlamourDresserItemIds = sortedItems;
            snapshot.GlamourDresserScannedAtUtc = nowUtc;
        }

        return 2;
    }

    private static List<uint> ReadCabinetRows(uint[] cabinetRowIds, byte[] bitset, int initialCapacity = 0)
    {
        var list = initialCapacity > 0 ? new List<uint>(initialCapacity) : new List<uint>();
        for (var i = 0; i < cabinetRowIds.Length; i++)
        {
            var rowId = cabinetRowIds[i];
            var byteIdx = (int)(rowId >> 3);
            if (byteIdx < bitset.Length && (bitset[byteIdx] & (1 << (int)(rowId & 7))) != 0)
            {
                list.Add(rowId);
            }
        }

        return list;
    }

    private sealed class HeavyDataset
    {
        public required DateTime SessionStart { get; init; }
        public required ulong CharacterContentId { get; init; }
        public required byte[] CharacterNameUtf8 { get; init; }
        public required uint SharedItemId { get; init; }
        public required CharacterInventorySnapshot Snapshot { get; init; }
        public required InventoryScanningTests.FakeLiveProbe Probe { get; init; }
        public required InventoryLiveContext LiveContext { get; init; }
        public required uint[] CabinetRowIds { get; init; }
        public required byte[] CabinetBitset { get; init; }
        public required uint[] CabinetItemIds { get; init; }
        public required uint[] PrismBoxRawIds { get; init; }

        public static HeavyDataset Create()
        {
            var t0 = new DateTime(2026, 12, 29, 16, 0, 0, DateTimeKind.Utc);
            const ulong charId = 0x1234_5678_9ABC_DEF0UL;
            var charKey = InventoryKeys.AnonymizeId(charId);
            const uint sharedItemId = 40001u;

            var probe = InventoryScanningTests.FakeLiveProbe.CreateWithRetainers(RetainerCount);
            var cache = new InventoryLiveContextCache();
            var liveCtx = cache.GetOrRefresh(t0, probe, out var targets);

            var containers = new List<ContainerSnapshot>(78);
            uint nextItem = 20000u;

            // 背包 4 页 × 35 格 = 140 格
            for (var p = 1; p <= 4; p++)
            {
                var items = new List<ItemStackSnapshot>(35);
                for (var s = 0; s < 35; s++)
                {
                    var itemId = (p == 1 && s == 0) ? sharedItemId : nextItem++;
                    items.Add(new ItemStackSnapshot { ItemId = itemId, ItemName = $"背包物{itemId}", Quantity = 10 + (s % 50), IsHq = (s & 3) == 0, Slot = s });
                }

                containers.Add(new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(p), Scope = InventoryScope.PlayerBag, Page = p,
                    LastScannedAtUtc = t0, HasCollectableMetadata = true, Items = items,
                });
            }

            // 普通鞍囊 2 页 × 35 = 70 格 + 高级鞍囊 2 页 × 35 = 70 格
            for (var prem = 0; prem < 2; prem++)
            {
                var isPrem = prem == 1;
                var scope = isPrem ? InventoryScope.PremiumSaddleBag : InventoryScope.SaddleBag;
                for (var p = 1; p <= 2; p++)
                {
                    var items = new List<ItemStackSnapshot>(35);
                    for (var s = 0; s < 35; s++)
                    {
                        var itemId = (p == 1 && s == 0) ? sharedItemId : nextItem++;
                        items.Add(new ItemStackSnapshot { ItemId = itemId, ItemName = $"鞍囊物{itemId}", Quantity = 5 + (s % 20), Slot = s });
                    }

                    containers.Add(new ContainerSnapshot
                    {
                        ContainerKey = InventoryKeys.SaddleBag(isPrem, p), Scope = scope, Page = p,
                        LastScannedAtUtc = t0, HasCollectableMetadata = true, Items = items,
                    });
                }
            }

            // 10 名雇员 × 7 页 × 25 格 = 1,750 格
            var retEquipped = new Dictionary<string, RetainerEquippedSnapshot>(RetainerCount, StringComparer.Ordinal);
            for (var r = 0; r < targets.Count; r++)
            {
                var t = targets[r];
                for (var p = 1; p <= 7; p++)
                {
                    var items = new List<ItemStackSnapshot>(25);
                    for (var s = 0; s < 25; s++)
                    {
                        var itemId = (p == 1 && s == 0) ? sharedItemId : 30000u + (uint)((r * 175 + (p - 1) * 25 + s) % 900);
                        items.Add(new ItemStackSnapshot { ItemId = itemId, ItemName = $"雇员物{itemId}", Quantity = 20 + (s % 99), IsHq = (s & 1) == 0, Slot = s });
                    }

                    containers.Add(new ContainerSnapshot
                    {
                        ContainerKey = InventoryKeys.RetainerPage(t.RetainerKey, p),
                        Scope = InventoryScope.Retainer,
                        Page = p,
                        RetainerKey = t.RetainerKey,
                        RetainerName = t.Name,
                        RetainerOrder = t.SortOrder,
                        LastScannedAtUtc = t0,
                        HasCollectableMetadata = true,
                        Items = items,
                    });
                }

                retEquipped[t.RetainerKey] = new RetainerEquippedSnapshot
                {
                    RetainerName = t.Name,
                    ScannedAtUtc = t0,
                    ItemIds = [45000u + (uint)r, 45100u + (uint)r, 45200u + (uint)r],
                };
            }

            // 1,200 条收藏柜目录，450 条已存入
            var cabinetRows = new uint[CabinetCatalogSize];
            var cabinetBitset = new byte[(CabinetCatalogSize + 8) / 8 + 1];
            var cabinetItemIds = new List<uint>(CabinetUnlockedCount);
            for (var i = 0; i < CabinetCatalogSize; i++)
            {
                var rowId = (uint)(i + 1);
                cabinetRows[i] = rowId;
                if (i < CabinetUnlockedCount)
                {
                    cabinetBitset[rowId >> 3] |= (byte)(1 << (int)(rowId & 7));
                    cabinetItemIds.Add(i == 0 ? sharedItemId : 60000u + rowId);
                }
            }

            // 800 格投影台，720 格已存放（含 HQ 1_000_000 偏移与重复基础 ID）
            var prismBox = new uint[PrismBoxSlots];
            for (var i = 0; i < PrismBoxFilledSlots; i++)
            {
                if (i == 0)
                {
                    prismBox[i] = 1_000_000u + sharedItemId;
                }
                else
                {
                    var baseId = 70000u + (uint)(i % 650);
                    prismBox[i] = (i & 3) == 0 ? 1_000_000u + baseId : baseId;
                }
            }

            var snapshot = new CharacterInventorySnapshot
            {
                CharacterKey = charKey,
                CharacterName = "满载测试角色",
                UpdatedAtUtc = t0,
                Containers = containers,
                RetainerEquippedByKey = retEquipped,
                ArmoireCabinetRowIds = ReadCabinetRows(cabinetRows, cabinetBitset),
                GlamourDresserItemIds = prismBox.Where(static x => x != 0).Select(static x => x >= 1_000_000u ? x % 1_000_000u : x).Distinct().OrderBy(static x => x).ToList(),
            };

            return new HeavyDataset
            {
                SessionStart = t0,
                CharacterContentId = charId,
                CharacterNameUtf8 = Encoding.UTF8.GetBytes("满载测试角色"),
                SharedItemId = sharedItemId,
                Snapshot = snapshot,
                Probe = probe,
                LiveContext = liveCtx,
                CabinetRowIds = cabinetRows,
                CabinetBitset = cabinetBitset,
                CabinetItemIds = cabinetItemIds.ToArray(),
                PrismBoxRawIds = prismBox,
            };
        }
    }
}
