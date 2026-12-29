using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using StockMate.Inventory;
using StockMate.Ipc;
using StockMate.Rules;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryScanningTests : IDisposable
{
    private readonly string tempDir;

    public InventoryScanningTests()
    {
        this.tempDir = Path.Combine(Path.GetTempPath(), "StockMate-ScanningTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(this.tempDir))
            {
                Directory.Delete(this.tempDir, recursive: true);
            }
        }
        catch
        {
            // 测试临时目录清理失败不影响结果。
        }
    }

    // 1. 同一帧多次读取实时上下文 + 不可变性防篡改
    [Fact]
    public void LiveContextCache_ReusesImmutableInstanceWithinSameFrameAndBlocksMutation()
    {
        var session = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var probe = FakeLiveProbe.CreateWithRetainers(10);
        var cache = new InventoryLiveContextCache();

        var first = cache.GetOrRefresh(session, probe, out var targets1);
        var second = cache.GetOrRefresh(session, probe, out var targets2);
        var third = cache.GetOrRefresh(session, probe, out var targets3);

        Assert.Same(first, second);
        Assert.Same(first, third);
        Assert.Same(targets1, targets2);
        Assert.Same(targets1, targets3);
        Assert.Equal(1, cache.FullRebuilds);
        Assert.Equal(2, cache.SameFrameHits);
        Assert.Equal(1, probe.ReadFingerprintCalls);
        Assert.Equal(10, probe.ReadNameCalls);

        // 共享字典与雇员列表不可被调用方强转修改。
        Assert.IsNotType<Dictionary<string, LiveRetainerState>>(first.LiveRetainers);
        var asDict = Assert.IsAssignableFrom<IDictionary<string, LiveRetainerState>>(first.LiveRetainers);
        Assert.True(asDict.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => asDict.Clear());
        var asList = Assert.IsAssignableFrom<IList<AutoScanRetainerTarget>>(targets1);
        Assert.True(asList.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => asList.Clear());

        // 跨帧但原生数据未变化时，复用指纹命中的同一实例且不重新解码雇员名。
        cache.BeginFrame();
        var nextFrame = cache.GetOrRefresh(session, probe, out var nextTargets);
        Assert.Same(first, nextFrame);
        Assert.Same(targets1, nextTargets);
        Assert.Equal(1, cache.FullRebuilds);
        Assert.Equal(1, cache.FingerprintHits);
        Assert.Equal(2, probe.ReadFingerprintCalls);
        Assert.Equal(10, probe.ReadNameCalls);
    }

    // 2. 雇员列表或可用状态发生变化（改名、改序、停用、增删、物品数变化）
    [Fact]
    public void LiveContextCache_InvalidatesAndUpdatesSignatureWhenRetainerStateChanges()
    {
        var session = new DateTime(2026, 12, 29, 10, 5, 0, DateTimeKind.Utc);
        var probe = FakeLiveProbe.CreateWithRetainers(3);
        var cache = new InventoryLiveContextCache();

        var ctx0 = cache.GetOrRefresh(session, probe, out _);
        var sig0 = InventoryLiveContextCache.ComputeSignature(ctx0);

        // 停用第 2 名雇员
        probe.Retainers[1] = probe.Retainers[1] with { IsAvailable = false };
        cache.BeginFrame();
        var ctx1 = cache.GetOrRefresh(session, probe, out _);
        var sig1 = InventoryLiveContextCache.ComputeSignature(ctx1);
        Assert.NotSame(ctx0, ctx1);
        Assert.NotEqual(sig0, sig1);
        Assert.False(ctx1.LiveRetainers![InventoryKeys.AnonymizeId(probe.Retainers[1].Id)].IsAvailable);

        // 重命名第 1 名雇员
        probe.Retainers[0] = probe.Retainers[0] with { Name = "仓库管家改名" };
        cache.BeginFrame();
        var ctx2 = cache.GetOrRefresh(session, probe, out _);
        var sig2 = InventoryLiveContextCache.ComputeSignature(ctx2);
        Assert.NotSame(ctx1, ctx2);
        Assert.NotEqual(sig1, sig2);
        Assert.Equal("仓库管家改名", ctx2.LiveRetainers![InventoryKeys.AnonymizeId(probe.Retainers[0].Id)].Name);

        // 调整顺序
        (probe.Retainers[0], probe.Retainers[2]) = (probe.Retainers[2], probe.Retainers[0]);
        cache.BeginFrame();
        var ctx3 = cache.GetOrRefresh(session, probe, out var targets3);
        var sig3 = InventoryLiveContextCache.ComputeSignature(ctx3);
        Assert.NotEqual(sig2, sig3);
        Assert.Equal(probe.Retainers[0].Id, targets3[0].RetainerId);

        // 仅雇员 ExpectedItemCount 变化时，重建上下文供自动扫描获取最新件数，但不扰动展示签名。
        probe.Retainers[0] = probe.Retainers[0] with { ItemCount = 123 };
        cache.BeginFrame();
        var ctx4 = cache.GetOrRefresh(session, probe, out var targets4);
        Assert.NotSame(ctx3, ctx4);
        Assert.Equal(123, targets4[0].ExpectedItemCount);
        Assert.Equal(sig3, InventoryLiveContextCache.ComputeSignature(ctx4));

        // 雇员列表暂未就绪
        probe.RetainerReady = false;
        cache.BeginFrame();
        var ctx5 = cache.GetOrRefresh(session, probe, out var targets5);
        Assert.False(ctx5.RetainerListReady);
        Assert.Null(ctx5.LiveRetainers);
        Assert.Empty(targets5);
        Assert.NotEqual(sig3, InventoryLiveContextCache.ComputeSignature(ctx5));
    }

    // 3. 高级鞍囊权限发生变化
    [Fact]
    public void PremiumSaddleBagPermissionChange_InvalidatesLiveContextAndLocalRefreshWork()
    {
        var session = new DateTime(2026, 12, 29, 10, 10, 0, DateTimeKind.Utc);
        var probe = FakeLiveProbe.CreateWithRetainers(2);
        probe.PremiumSaddleBagAvailable = null;
        var cache = new InventoryLiveContextCache();

        var ctxNull = cache.GetOrRefresh(session, probe, out _);
        Assert.Null(ctxNull.PremiumSaddleBagAvailable);

        probe.PremiumSaddleBagAvailable = true;
        cache.BeginFrame();
        var ctxTrue = cache.GetOrRefresh(session, probe, out _);
        Assert.True(ctxTrue.PremiumSaddleBagAvailable);
        Assert.NotEqual(
            InventoryLiveContextCache.ComputeSignature(ctxNull),
            InventoryLiveContextCache.ComputeSignature(ctxTrue));

        probe.PremiumSaddleBagAvailable = false;
        cache.BeginFrame();
        var ctxFalse = cache.GetOrRefresh(session, probe, out _);
        Assert.False(ctxFalse.PremiumSaddleBagAvailable);
        Assert.NotEqual(
            InventoryLiveContextCache.ComputeSignature(ctxTrue),
            InventoryLiveContextCache.ComputeSignature(ctxFalse));

        // 同步验证 InventoryLifecycleCoordinator.HasLocalRefreshWork 随权限变化生效。
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, session);
        coordinator.SwitchCharacter("charA", "角色甲", session);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 1), session));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], session));

        // 权限未确认时暂不触发高级鞍囊读取。
        Assert.False(coordinator.HasLocalRefreshWork(session.AddSeconds(1), null, out _, out _, out var checkPremNull));
        Assert.False(checkPremNull);

        // 权限确认为开通时安排高级鞍囊读取；提交后空闲帧全部跳过。
        Assert.True(coordinator.HasLocalRefreshWork(session.AddSeconds(1), true, out _, out _, out var checkPremTrue));
        Assert.True(checkPremTrue);
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, [[], []], session.AddSeconds(1)));
        Assert.False(coordinator.HasLocalRefreshWork(session.AddSeconds(2), true, out _, out _, out _));

        // 权限确认为停用时停止高级鞍囊轮询。
        coordinator.RequestImmediateRefresh(session.AddSeconds(3));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(100, 1), session.AddSeconds(3)));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], session.AddSeconds(3)));
        Assert.False(coordinator.HasLocalRefreshWork(session.AddSeconds(4), false, out _, out _, out var checkPremFalse));
        Assert.False(checkPremFalse);
    }

    // 4. 角色切换及重新登录
    [Fact]
    public void CharacterSwitchAndRelogin_ResetWardrobeAndLiveContextTransientState()
    {
        var t0 = new DateTime(2026, 12, 29, 11, 0, 0, DateTimeKind.Utc);
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, t0);
        var wardrobe = new WardrobeSyncCoordinator();
        var liveCache = new InventoryLiveContextCache();
        var probe = FakeLiveProbe.CreateWithRetainers(2);

        coordinator.SwitchCharacter("charA", "角色甲", t0);
        wardrobe.ResetForCharacter("charA");
        var ctxA = liveCache.GetOrRefresh(coordinator.SessionStartedAtUtc, probe, out _);

        byte[] cabBytesA = [0b0000_0101, 0x00];
        uint[] dresserA = MakePrismBox([5001u, 1_005_002u]);
        wardrobe.Sync(
            coordinator.CurrentSnapshot, coordinator.SessionStartedAtUtc, t0.AddSeconds(1), false,
            cabinetLoaded: true, cabBytesA, () => [1u, 3u],
            prismBoxLoaded: true, dresserA, out var modA);
        Assert.True(modA);
        Assert.Equal([1u, 3u], coordinator.CurrentSnapshot!.ArmoireCabinetRowIds);
        Assert.Equal([5001u, 5002u], coordinator.CurrentSnapshot.GlamourDresserItemIds);

        // 切换到角色乙，即使原始字节偶发相同也必须完整扫描并写入角色乙快照。
        var t1 = t0.AddMinutes(2);
        coordinator.SwitchCharacter("charB", "角色乙", t1);
        liveCache.Reset();
        wardrobe.ResetForCharacter("charB");
        var ctxB = liveCache.GetOrRefresh(coordinator.SessionStartedAtUtc, probe, out _);
        Assert.NotSame(ctxA, ctxB);
        Assert.Equal(t1, ctxB.SessionStartedAtUtc);

        wardrobe.Sync(
            coordinator.CurrentSnapshot, coordinator.SessionStartedAtUtc, t1.AddSeconds(1), false,
            cabinetLoaded: true, cabBytesA, () => [1u, 3u],
            prismBoxLoaded: true, dresserA, out var modB);
        Assert.True(modB);
        Assert.Equal(2, wardrobe.CabinetFullScans);
        Assert.Equal(2, wardrobe.DresserFullScans);

        // 登出后重新登录角色甲：上次扫描时间早于新会话起点，必须重新核对并推进扫描时间。
        var t2 = t0.AddMinutes(5);
        coordinator.LeaveCharacter(t2);
        liveCache.Reset();
        wardrobe.ResetForCharacter(null);

        var t3 = t0.AddMinutes(6);
        coordinator.SwitchCharacter("charA", "角色甲", t3);
        wardrobe.ResetForCharacter("charA");
        wardrobe.Sync(
            coordinator.CurrentSnapshot, coordinator.SessionStartedAtUtc, t3.AddSeconds(1), false,
            cabinetLoaded: true, cabBytesA, () => [1u, 3u],
            prismBoxLoaded: true, dresserA, out var modRelogin);
        Assert.True(modRelogin);
        Assert.Equal(t3.AddSeconds(1), coordinator.CurrentSnapshot!.ArmoireScannedAtUtc);
        Assert.Equal(t3.AddSeconds(1), coordinator.CurrentSnapshot.GlamourDresserScannedAtUtc);
    }

    // 5. 收藏柜和投影台首次加载
    [Fact]
    public void WardrobeCoordinator_CapturesPromptlyOnFirstLoadAfterBeingUnloaded()
    {
        var t0 = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
        var snap = new CharacterInventorySnapshot { CharacterKey = "charA" };
        var wardrobe = new WardrobeSyncCoordinator();
        wardrobe.ResetForCharacter("charA");

        // 初始未加载：不触发全量扫描，不污染快照时间。
        Assert.True(wardrobe.ShouldPoll(t0, snap, t0, prismBoxLoaded: false));
        var r0 = wardrobe.Sync(
            snap, t0, t0, false,
            cabinetLoaded: false, ReadOnlySpan<byte>.Empty, () => throw new InvalidOperationException("未加载不应回调"),
            prismBoxLoaded: false, ReadOnlySpan<uint>.Empty, out var mod0);
        Assert.False(mod0);
        Assert.False(r0.CabinetLive);
        Assert.Null(r0.LiveDresserItems);
        Assert.Equal(default, snap.ArmoireScannedAtUtc);
        Assert.Equal(default, snap.GlamourDresserScannedAtUtc);

        // 1 秒后仍保持活跃检查周期（1s），玩家打开收藏柜与投影台后立即采集。
        Assert.False(wardrobe.ShouldPoll(t0.AddSeconds(0.5), snap, t0, prismBoxLoaded: false));
        Assert.True(wardrobe.ShouldPoll(t0.AddSeconds(1.0), snap, t0, prismBoxLoaded: true));

        byte[] cabBytes = [0x0A, 0x00, 0x01];
        uint[] prism = MakePrismBox([10001u, 1_010_002u, 10001u]);
        var r1 = wardrobe.Sync(
            snap, t0, t0.AddSeconds(1.0), false,
            cabinetLoaded: true, cabBytes, () => [2u, 4u, 17u],
            prismBoxLoaded: true, prism, out var mod1);
        Assert.True(mod1);
        Assert.True(r1.CabinetLive);
        Assert.True(r1.CabinetSynced);
        Assert.NotNull(r1.LiveDresserItems);
        Assert.Equal([2u, 4u, 17u], snap.ArmoireCabinetRowIds);
        Assert.Equal([10001u, 10002u], snap.GlamourDresserItemIds);
        Assert.Equal(1, wardrobe.CabinetFullScans);
        Assert.Equal(1, wardrobe.DresserFullScans);
    }

    // 6. 长时间没有库存变化（空闲周期退避 + 指纹零全量扫描）
    [Fact]
    public void WardrobeCoordinator_RelaxesPollingAndSkipsFullScansWhenUnchanged()
    {
        var t0 = new DateTime(2026, 12, 29, 12, 10, 0, DateTimeKind.Utc);
        var snap = new CharacterInventorySnapshot { CharacterKey = "charA" };
        var wardrobe = new WardrobeSyncCoordinator();
        wardrobe.ResetForCharacter("charA");

        byte[] cabBytes = [0xFF, 0x0F, 0x01, 0x00];
        uint[] prism = MakePrismBox([20001u, 20002u, 20003u]);

        Assert.True(wardrobe.ShouldPoll(t0, snap, t0, prismBoxLoaded: true));
        var first = wardrobe.Sync(
            snap, t0, t0, false,
            cabinetLoaded: true, cabBytes, () => [1u, 2u, 3u],
            prismBoxLoaded: true, prism, out var modFirst);
        Assert.True(modFirst);

        // 仍在旅馆且投影台已加载时保持 1 秒检测，但原始字节未变 -> 跳过全量扫描并复用集合引用。
        for (var sec = 1; sec <= 10; sec++)
        {
            var now = t0.AddSeconds(sec);
            Assert.True(wardrobe.ShouldPoll(now, snap, t0, prismBoxLoaded: true));
            var res = wardrobe.Sync(
                snap, t0, now, false,
                cabinetLoaded: true, cabBytes, () => throw new InvalidOperationException("指纹未变不应全量遍历收藏柜"),
                prismBoxLoaded: true, prism, out var modified);
            Assert.False(modified);
            Assert.Same(first.LiveDresserItems, res.LiveDresserItems);
        }

        Assert.Equal(1, wardrobe.CabinetFullScans);
        Assert.Equal(10, wardrobe.CabinetFingerprintSkips);
        Assert.Equal(1, wardrobe.DresserFullScans);
        Assert.Equal(10, wardrobe.DresserFingerprintSkips);

        // 离开旅馆（prismBoxLoaded = false）后，空闲轮询周期放宽至 5 秒。
        var leaveTime = t0.AddSeconds(10);
        Assert.False(wardrobe.ShouldPoll(leaveTime.AddSeconds(1.0), snap, t0, prismBoxLoaded: false));
        Assert.False(wardrobe.ShouldPoll(leaveTime.AddSeconds(4.9), snap, t0, prismBoxLoaded: false));
        Assert.True(wardrobe.ShouldPoll(leaveTime.AddSeconds(5.0), snap, t0, prismBoxLoaded: false));

        // 背包或兵装库收到变更事件后，0.3 秒防抖后提前触发核对。
        var hintTime = leaveTime.AddSeconds(5.2);
        wardrobe.NotifyInventoryChanged(hintTime);
        Assert.False(wardrobe.ShouldPoll(hintTime.AddSeconds(0.1), snap, t0, prismBoxLoaded: false));
        Assert.True(wardrobe.ShouldPoll(hintTime.AddSeconds(0.35), snap, t0, prismBoxLoaded: false));
    }

    // 7. 收藏柜或投影台新增、移除及合法清空物品
    [Fact]
    public void WardrobeCoordinator_HandlesAddRemoveAndLegitimateClear()
    {
        var t0 = new DateTime(2026, 12, 29, 12, 20, 0, DateTimeKind.Utc);
        var snap = new CharacterInventorySnapshot { CharacterKey = "charA" };
        var wardrobe = new WardrobeSyncCoordinator();

        byte[] cab1 = [0b0000_0001];
        uint[] prism1 = MakePrismBox([30001u]);
        wardrobe.Sync(snap, t0, t0, false, true, cab1, () => [1u], true, prism1, out var mod1);
        Assert.True(mod1);

        // 新增物品
        byte[] cab2 = [0b0000_0011];
        uint[] prism2 = MakePrismBox([30001u, 30002u]);
        wardrobe.Sync(snap, t0, t0.AddSeconds(2), false, true, cab2, () => [1u, 2u], true, prism2, out var mod2);
        Assert.True(mod2);
        Assert.Equal([1u, 2u], snap.ArmoireCabinetRowIds);
        Assert.Equal([30001u, 30002u], snap.GlamourDresserItemIds);

        // 移除部分物品
        byte[] cab3 = [0b0000_0010];
        uint[] prism3 = MakePrismBox([30002u]);
        wardrobe.Sync(snap, t0, t0.AddSeconds(4), false, true, cab3, () => [2u], true, prism3, out var mod3);
        Assert.True(mod3);
        Assert.Equal([2u], snap.ArmoireCabinetRowIds);
        Assert.Equal([30002u], snap.GlamourDresserItemIds);

        // 合法清空（容器已加载，所有位与格子全部归零）
        byte[] cabEmpty = [0x00];
        uint[] prismEmpty = MakePrismBox([]);
        wardrobe.Sync(snap, t0, t0.AddSeconds(6), false, true, cabEmpty, () => [], true, prismEmpty, out var mod4);
        Assert.True(mod4);
        Assert.Empty(snap.ArmoireCabinetRowIds);
        Assert.Empty(snap.GlamourDresserItemIds);
    }

    // 8. 未加载容器不能清空旧缓存
    [Fact]
    public void UnloadedWardrobeContainers_PreserveHistoricalCache()
    {
        var t0 = new DateTime(2026, 12, 29, 12, 30, 0, DateTimeKind.Utc);
        var snap = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            ArmoireScannedAtUtc = t0.AddHours(-1),
            ArmoireCabinetRowIds = [10u, 20u],
            GlamourDresserScannedAtUtc = t0.AddHours(-1),
            GlamourDresserItemIds = [40001u, 40002u],
        };
        var wardrobe = new WardrobeSyncCoordinator();

        var res = wardrobe.Sync(
            snap, t0, t0.AddSeconds(5), forceRefresh: true,
            cabinetLoaded: false, ReadOnlySpan<byte>.Empty, () => [],
            prismBoxLoaded: false, ReadOnlySpan<uint>.Empty, out var modified);

        Assert.False(modified);
        Assert.False(res.CabinetLive);
        Assert.Null(res.LiveDresserItems);
        Assert.Equal([10u, 20u], snap.ArmoireCabinetRowIds);
        Assert.Equal([40001u, 40002u], snap.GlamourDresserItemIds);
    }

    // 9. 重复抓取相同数据时不会错误增加库存版本
    [Fact]
    public void RepeatedIdenticalCaptures_DoNotBumpSnapshotRevision()
    {
        var t0 = new DateTime(2026, 12, 29, 12, 40, 0, DateTimeKind.Utc);
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(5001, 15), t0));
        var retPages = Enumerable.Range(0, 7).Select(_ => new List<ItemStackSnapshot>()).ToList();
        retPages[0].Add(new ItemStackSnapshot { ItemId = 5002, ItemName = "物品5002", Quantity = 8, Slot = 0 });
        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, retPages, true, 1, false, true, t0,
            new RetainerEquippedCapture(true, [9001u, 9002u]), out _));

        var wardrobe = new WardrobeSyncCoordinator();
        byte[] cabBytes = [0x05];
        uint[] prism = MakePrismBox([60001u]);
        wardrobe.Sync(coordinator.CurrentSnapshot, coordinator.SessionStartedAtUtc, t0, false, true, cabBytes, () => [1u, 3u], true, prism, out var mod1);
        Assert.True(mod1);
        coordinator.MarkDirty(t0);

        var stableRevision = coordinator.SnapshotRevision;

        // 重复抓取完全相同的背包、雇员、雇员装备与收藏柜/投影台，均不得递增 SnapshotRevision。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(5001, 15), t0.AddSeconds(2), forceTimestampOverride: false));
        Assert.True(coordinator.TryCommitRetainerCapture(
            "ret1", "雇员甲", 0, retPages, true, 1, false, true, t0.AddSeconds(2),
            new RetainerEquippedCapture(true, [9001u, 9002u]), out _));
        wardrobe.Sync(coordinator.CurrentSnapshot, coordinator.SessionStartedAtUtc, t0.AddSeconds(2), false, true, cabBytes, () => [1u, 3u], true, prism, out var mod2);
        Assert.False(mod2);
        Assert.Equal(stableRevision, coordinator.SnapshotRevision);
    }

    // 10. 主动刷新后立即通过 IPC 查询库存
    [Fact]
    public void ActiveRefreshFollowedByImmediateIpcQuery_ReadsLatestInventoryAndWardrobe()
    {
        var t0 = new DateTime(2026, 12, 29, 13, 0, 0, DateTimeKind.Utc);
        var coordinator = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, t0);
        coordinator.SwitchCharacter("charA", "角色甲", t0);

        // 初始缓存：背包 2 个，普通鞍囊 5 个，高级鞍囊 7 个，雇员 10 个。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(7001, 2), t0));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, MakeTwoPages(7001, 5), t0));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakeTwoPages(7001, 7), t0));
        var retPages = Enumerable.Range(0, 7).Select(_ => new List<ItemStackSnapshot>()).ToList();
        retPages[0].Add(new ItemStackSnapshot { ItemId = 7001, ItemName = "物品7001", Quantity = 10, Slot = 0 });
        var retKey = InventoryKeys.AnonymizeId(1001UL);
        Assert.True(coordinator.TryCommitRetainerCapture(retKey, "雇员1", 0, retPages, true, 1, false, true, t0, null, out _));

        var liveCache = new InventoryLiveContextCache();
        var probe = new FakeLiveProbe
        {
            RetainerReady = true,
            PremiumSaddleBagAvailable = true,
            Retainers = [new FakeRetainer(1001UL, "雇员1", true, 1)],
        };

        // 主动刷新后背包变为 9、普通鞍囊清空、高级鞍囊变为 3，同时使实时上下文失效。
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(7001, 9), t0.AddSeconds(1)));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.SaddleBag, [[], []], t0.AddSeconds(1)));
        Assert.True(coordinator.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakeTwoPages(7001, 3), t0.AddSeconds(1)));
        liveCache.Invalidate();

        var liveCtx = liveCache.GetOrRefresh(coordinator.SessionStartedAtUtc, probe, out _);
        var hasFreshRetainerScan = StockMateIpcPlanner.ComputeHasFreshRetainerScan(coordinator.CurrentSnapshot, liveCtx);
        Assert.True(hasFreshRetainerScan);

        var wardrobe = new WardrobePresenceSnapshot(
            cabinetDataLive: true,
            cabinetCachedAtUtc: t0.AddSeconds(1),
            glamourDresserDataLive: false,
            glamourDresserCachedAtUtc: default,
            armoireCabinetRowIds: new ReadOnlySetView<uint>([1u]),
            armoireItemIds: new ReadOnlySetView<uint>([7001u]),
            glamourDresserItemIds: new ReadOnlySetView<uint>([]));

        var response = StockMateIpcPlanner.BuildQueryItemsResponse(
            characterReady: true,
            hasFreshRetainerScan,
            [7001u],
            coordinator.CurrentSnapshot,
            id => new IpcLiveContainerCounts(0, 0, HasLiveBag: false, 0, 0, 0, false, false, false, wardrobe.IsInArmoireOrGlamourDresser(id), HasLiveArmory: false),
            liveRetainerMap: null,
            liveActiveRetainer: null,
            liveContext: liveCtx,
            saddleBagUnlocked: true);

        Assert.True(response.CharacterReady);
        Assert.True(response.HasFreshRetainerScan);
        var entry = Assert.Single(response.Items);
        Assert.Equal(9, entry.BagNq);
        Assert.Equal(3, entry.SaddleBagNq);
        Assert.Equal(10, entry.RetainerNq);
        Assert.True(entry.GlamourOrArmoire);
    }

    // 11. 玩家装备与兵装库变化 & 12. 多仓库物品持有位置更新
    [Fact]
    public void OwnershipCache_SharesSingleBuildAcrossViewsAndInvalidatesOnArmoryOrInventoryChanges()
    {
        var t0 = new DateTime(2026, 12, 29, 13, 30, 0, DateTimeKind.Utc);
        var ret1Key = InventoryKeys.AnonymizeId(101UL);
        var ret2Key = InventoryKeys.AnonymizeId(102UL);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            ArmoireScannedAtUtc = t0,
            ArmoireCabinetRowIds = [10u],
            GlamourDresserScannedAtUtc = t0,
            GlamourDresserItemIds = [8001u],
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1), Scope = InventoryScope.PlayerBag, Page = 1,
                    LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 1, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(false, 1), Scope = InventoryScope.SaddleBag, Page = 1,
                    LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 2, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(ret1Key, 1), Scope = InventoryScope.Retainer, Page = 1,
                    RetainerKey = ret1Key, RetainerName = "一号", LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 3, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(ret2Key, 1), Scope = InventoryScope.Retainer, Page = 1,
                    RetainerKey = ret2Key, RetainerName = "二号", LastScannedAtUtc = t0, HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 8001, Quantity = 4, Slot = 0 }],
                },
            ],
            RetainerEquippedByKey = new Dictionary<string, RetainerEquippedSnapshot>(StringComparer.Ordinal)
            {
                [ret1Key] = new RetainerEquippedSnapshot { RetainerName = "一号", ScannedAtUtc = t0, ItemIds = [8002u] },
            },
        };

        var liveCtx = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            PremiumSaddleBagAvailable = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                [ret1Key] = new(ret1Key, "一号", 0, IsAvailable: true),
                [ret2Key] = new(ret2Key, "二号", 1, IsAvailable: false), // 停用雇员保留并标记(已停用)
            },
        };

        var ownershipCache = new CharacterItemOwnershipCache();
        var wardrobe = new WardrobePresenceSnapshot(
            cabinetDataLive: true,
            cabinetCachedAtUtc: t0,
            glamourDresserDataLive: true,
            glamourDresserCachedAtUtc: t0,
            armoireCabinetRowIds: new ReadOnlySetView<uint>([10u]),
            armoireItemIds: new ReadOnlySetView<uint>([8001u]),
            glamourDresserItemIds: new ReadOnlySetView<uint>([8001u]));

        CharacterItemOwnershipData Build(long version, bool equippedItem8003)
        {
            var locs = new Dictionary<uint, List<string>>();
            var qtys = new Dictionary<uint, int>();
            if (equippedItem8003)
            {
                CharacterItemOwnershipCache.AddLocation(locs, 8003u, "已装备");
                CharacterItemOwnershipCache.AddQuantity(qtys, 8003u, 1);
            }
            else
            {
                CharacterItemOwnershipCache.AddLocation(locs, 8003u, "兵装库");
                CharacterItemOwnershipCache.AddQuantity(qtys, 8003u, 1);
            }

            CharacterItemOwnershipCache.PopulateFromSnapshot(snapshot, liveCtx, null, locs, qtys, out var retCount);
            return new CharacterItemOwnershipData(version, wardrobe, retCount, locs, qtys);
        }

        var key1 = new OwnershipCacheKey(true, "charA", 1, InventoryLiveContextCache.ComputeSignature(liveCtx), null, true, t0, true, t0, ArmoryChangeVersion: 1, RetainerEquippedChangeVersion: 1, AllArmoryLoaded: true);

        // 成就页视图（不含收藏柜位置标签，含投影台）与特殊武器页视图（同时含收藏柜与投影台）共享同一次构建！
        var achView = ownershipCache.GetOrBuildOwnership(key1, includeArmoireInLocations: false, includeDresserInLocations: true, forceRefresh: false, v => Build(v, equippedItem8003: false));
        var swView = ownershipCache.GetOrBuildOwnership(key1, includeArmoireInLocations: true, includeDresserInLocations: true, forceRefresh: false, v => Build(v, equippedItem8003: false));

        Assert.Equal(1, ownershipCache.OwnershipBuilds);
        Assert.Equal(1, ownershipCache.OwnershipHits);
        Assert.Equal(achView.Version, swView.Version);

        var achLocs = achView.GetLocations(8001u);
        var swLocs = swView.GetLocations(8001u);
        Assert.DoesNotContain("收藏柜", achLocs);
        Assert.Contains("投影台", achLocs);
        Assert.Contains("收藏柜", swLocs);
        Assert.Contains("投影台", swLocs);
        Assert.Contains("背包第1页", swLocs);
        Assert.Contains("陆行鸟鞍囊第1页", swLocs);
        Assert.Contains("雇员「一号」", swLocs);
        Assert.Contains("雇员「二号」(已停用)", swLocs);
        Assert.Equal(10, swView.GetQuantity(8001u));
        Assert.Contains("雇员「一号」装备中", swView.GetLocations(8002u));
        Assert.Contains("兵装库", swView.GetLocations(8003u));

        // 玩家穿戴兵装库装备 -> ArmoryChangeVersion 递增 -> 缓存立即失效并反映新位置「已装备」。
        var key2 = key1 with { ArmoryChangeVersion = 2 };
        var afterEquip = ownershipCache.GetOrBuildOwnership(key2, true, true, forceRefresh: false, v => Build(v, equippedItem8003: true));
        Assert.Equal(2, ownershipCache.OwnershipBuilds);
        Assert.NotEqual(swView.Version, afterEquip.Version);
        Assert.Contains("已装备", afterEquip.GetLocations(8003u));
        Assert.DoesNotContain("兵装库", afterEquip.GetLocations(8003u));
    }

    // 13. 自动化任务执行期间的实时状态更新 & 14. 强制刷新绕过允许复用的旧数据
    [Fact]
    public void AutomationAndForceRefresh_BypassCachedLiveContextWardrobeAndOwnership()
    {
        var t0 = new DateTime(2026, 12, 29, 14, 0, 0, DateTimeKind.Utc);
        var probe = FakeLiveProbe.CreateWithRetainers(2);
        var liveCache = new InventoryLiveContextCache();

        var ctx1 = liveCache.GetOrRefresh(t0, probe, out _);
        // 模拟同一帧内自动化任务执行后雇员物品数变更
        probe.Retainers[0] = probe.Retainers[0] with { ItemCount = 77 };

        // 未失效且不强制时同帧复用
        var sameFrame = liveCache.GetOrRefresh(t0, probe, out var sameTargets, forceRefresh: false);
        Assert.Same(ctx1, sameFrame);
        Assert.NotEqual(77, sameTargets[0].ExpectedItemCount);

        // 强制刷新必须绕过同帧复用并读取最新状态
        var forced = liveCache.GetOrRefresh(t0, probe, out var forcedTargets, forceRefresh: true);
        Assert.NotSame(ctx1, forced);
        Assert.Equal(77, forcedTargets[0].ExpectedItemCount);

        // 收藏柜/投影台强制刷新必须绕过原始字节指纹跳过
        var snap = new CharacterInventorySnapshot { CharacterKey = "charA" };
        var wardrobe = new WardrobeSyncCoordinator();
        byte[] cabBytes = [0x01];
        uint[] prism = MakePrismBox([90001u]);
        wardrobe.Sync(snap, t0, t0, false, true, cabBytes, () => [1u], true, prism, out _);
        Assert.Equal(1, wardrobe.CabinetFullScans);
        Assert.Equal(1, wardrobe.DresserFullScans);

        wardrobe.Sync(snap, t0, t0.AddSeconds(1), forceRefresh: true, true, cabBytes, () => [1u], true, prism, out var forcedMod);
        Assert.True(forcedMod);
        Assert.Equal(2, wardrobe.CabinetFullScans);
        Assert.Equal(2, wardrobe.DresserFullScans);
        Assert.Equal(t0.AddSeconds(1), snap.ArmoireScannedAtUtc);
        Assert.Equal(t0.AddSeconds(1), snap.GlamourDresserScannedAtUtc);

        // 持有快照强制刷新绕过缓存
        var ownershipCache = new CharacterItemOwnershipCache();
        var oKey = new OwnershipCacheKey(true, "charA", 1, 123, null, true, t0, true, t0, 1, 1, true);
        var s1 = ownershipCache.GetOrBuildOwnership(oKey, true, true, false, v => new CharacterItemOwnershipData(v, WardrobePresenceSnapshot.Empty, 0, [], []));
        var s2 = ownershipCache.GetOrBuildOwnership(oKey, true, true, true, v => new CharacterItemOwnershipData(v, WardrobePresenceSnapshot.Empty, 0, [], []));
        Assert.Equal(2, ownershipCache.OwnershipBuilds);
        Assert.NotEqual(s1.Version, s2.Version);
    }

    // 15. 旧有库存有效性判定及特殊武器保护回归测试
    [Fact]
    public void LegacyValidityAndSpecialWeaponProtection_RegressionChecks()
    {
        var t0 = new DateTime(2026, 12, 29, 15, 0, 0, DateTimeKind.Utc);
        var liveRetKey = InventoryKeys.AnonymizeId(10UL);
        var removedRetKey = InventoryKeys.AnonymizeId(20UL);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                // 正常雇员：完整 7 页但只有 3 页在本次登录扫描 -> Partial
                .. Enumerable.Range(1, 7).Select(page => new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(liveRetKey, page),
                    Scope = InventoryScope.Retainer,
                    Page = page,
                    RetainerKey = liveRetKey,
                    RetainerName = "现役雇员",
                    LastScannedAtUtc = page <= 3 ? t0.AddSeconds(5) : t0.AddDays(-1),
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = 41001, Quantity = 1, Slot = 0 }],
                }),
                // 已解雇雇员
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(removedRetKey, 1),
                    Scope = InventoryScope.Retainer,
                    Page = 1,
                    RetainerKey = removedRetKey,
                    RetainerName = "已解雇雇员",
                    LastScannedAtUtc = t0.AddDays(-2),
                    HasCollectableMetadata = false,
                    Items = [new ItemStackSnapshot { ItemId = 41002, Quantity = 1, Slot = 0 }],
                },
            ],
        };

        var liveCtx = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            PremiumSaddleBagAvailable = false,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                [liveRetKey] = new(liveRetKey, "现役雇员", 0, IsAvailable: true),
            },
        };

        var liveStatus = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.Retainer, liveRetKey, liveCtx);
        Assert.Equal(InventoryContainerAvailability.Available, liveStatus.Availability);
        Assert.Equal(InventoryDataFreshness.Partial, liveStatus.Freshness);
        Assert.Equal(7, liveStatus.PresentPageCount);
        Assert.Equal(3, liveStatus.FreshPageCount);
        Assert.Equal(4, liveStatus.StalePageCount);
        Assert.False(liveStatus.IsScannedThisSession);

        var removedStatus = InventoryValidityEvaluator.EvaluateLogicalContainer(snapshot, InventoryScope.Retainer, removedRetKey, liveCtx);
        Assert.Equal(InventoryContainerAvailability.Removed, removedStatus.Availability);
        Assert.False(InventoryValidityEvaluator.CanIncludeInOwnership(removedStatus.Availability));
        Assert.False(InventoryValidityEvaluator.CanIncludeInActiveStock(removedStatus.Availability));

        // 持有位置汇总不得包含已解雇雇员。
        var locs = new Dictionary<uint, List<string>>();
        var qtys = new Dictionary<uint, int>();
        CharacterItemOwnershipCache.PopulateFromSnapshot(snapshot, liveCtx, null, locs, qtys, out var cachedCount);
        Assert.Equal(1, cachedCount);
        Assert.True(locs.ContainsKey(41001));
        Assert.False(locs.ContainsKey(41002));

        // 特殊武器自动保护回归：开启自动保护且未人工强制可精简时受保护；人工强制可精简后允许覆盖。
        Assert.True(ManualOverrideEvaluator.IsProtected(null, autoProtectSpecialWeapon: true));
        Assert.False(ManualOverrideEvaluator.IsProtected(null, autoProtectSpecialWeapon: false));
        var forcedLow = new ManualItemOverrideEntry { ItemId = 41001, VerdictOverride = ManualVerdictOverride.ForceLowDifficulty };
        Assert.False(ManualOverrideEvaluator.IsProtected(forcedLow, autoProtectSpecialWeapon: true));
    }

    private static ItemMetadata DefaultMeta(uint id) => new(id, $"物品{id}", 0, 10, false, 999);

    private static List<List<ItemStackSnapshot>> MakeBagPages(uint itemId, int qty) =>
    [
        [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = qty, Slot = 0 }],
        [],
        [],
        [],
    ];

    private static List<List<ItemStackSnapshot>> MakeTwoPages(uint itemId, int qty) =>
    [
        [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = qty, Slot = 0 }],
        [],
    ];

    private static uint[] MakePrismBox(uint[] itemIds)
    {
        var box = new uint[800];
        Array.Copy(itemIds, box, Math.Min(itemIds.Length, box.Length));
        return box;
    }

    internal sealed record FakeRetainer(ulong Id, string Name, bool IsAvailable, int ItemCount);

    internal sealed class FakeLiveProbe : IInventoryLiveProbe
    {
        public bool RetainerReady { get; set; } = true;

        public bool? PremiumSaddleBagAvailable { get; set; } = true;

        public List<FakeRetainer> Retainers { get; set; } = [];

        public int ReadFingerprintCalls { get; private set; }

        public int ReadNameCalls { get; private set; }

        public static FakeLiveProbe CreateWithRetainers(int count)
        {
            var list = new List<FakeRetainer>(count);
            for (var i = 0; i < count; i++)
            {
                list.Add(new FakeRetainer(10_000UL + (ulong)i, $"测试雇员{i + 1}", IsAvailable: true, ItemCount: 150 + i));
            }

            return new FakeLiveProbe { Retainers = list };
        }

        public bool IsRetainerManagerReady() => this.RetainerReady;

        public bool? TryGetPremiumSaddleBagAvailability() => this.PremiumSaddleBagAvailable;

        public int ReadRetainerFingerprints(Span<LiveRetainerFingerprint> buffer)
        {
            this.ReadFingerprintCalls++;
            var written = 0;
            Span<byte> utf8 = stackalloc byte[64];
            for (var i = 0; i < this.Retainers.Count && written < buffer.Length; i++)
            {
                var r = this.Retainers[i];
                var byteCount = Encoding.UTF8.GetBytes(r.Name, utf8);
                buffer[written++] = LiveRetainerFingerprint.Create(r.Id, i, r.IsAvailable, r.ItemCount, utf8[..byteCount]);
            }

            return written;
        }

        public string ReadRetainerName(int sortedSlotIndex, ulong retainerId)
        {
            this.ReadNameCalls++;
            return sortedSlotIndex >= 0 && sortedSlotIndex < this.Retainers.Count
                ? this.Retainers[sortedSlotIndex].Name
                : string.Empty;
        }
    }
}
