using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed partial class InventoryCacheManagementTests
{
    [Fact]
    public void DeleteCurrentCharacter_BlockedDirectlyAndBlockedIfSwitchedDuringConfirmation()
    {
        var t0 = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 1);
        seed.Characters["charB"] = BuildCharacter("charB", "角色乙", t0.AddHours(-1), retainerCount: 2);
        Assert.True(store.SaveNow(seed));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddHours(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddHours(1));
        var service = new InventoryCacheManagementService(coord, store);

        var direct = service.TryDeleteHistoricalCharacter("charA");
        Assert.False(direct.Succeeded);
        Assert.Equal(CacheCleanupFailureReason.CannotDeleteCurrentCharacter, direct.FailureReason);
        Assert.True(coord.Cache.Characters.ContainsKey("charA"));

        // 模拟打开角色乙确认框后，在点击确认前玩家切换登录到了角色乙。
        var overviewBeforeSwitch = service.BuildOverview();
        Assert.True(overviewBeforeSwitch.Characters.Single(c => c.CharacterKey == "charB").CanDelete);
        coord.SwitchCharacter("charB", "角色乙", t0.AddHours(2));

        var afterSwitch = service.TryDeleteHistoricalCharacter("charB");
        Assert.False(afterSwitch.Succeeded);
        Assert.Equal(CacheCleanupFailureReason.CannotDeleteCurrentCharacter, afterSwitch.FailureReason);
        Assert.True(coord.Cache.Characters.ContainsKey("charB"));
    }

    [Fact]
    public void DeleteHistoricalCharacter_KeepsOtherCharactersDoesNotBumpSnapshotRevisionAndNeverResurrects()
    {
        var t0 = new DateTime(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 2);
        seed.Characters["charB"] = BuildCharacter("charB", "角色乙", t0.AddHours(-2), retainerCount: 3);
        seed.Characters["charC"] = BuildCharacter("charC", "角色丙", t0.AddHours(-4), retainerCount: 1);
        Assert.True(store.SaveNow(seed));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddHours(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddHours(1));
        var snapRevBefore = coord.SnapshotRevision;
        var catalogRevBefore = coord.CacheCatalogRevision;

        var activeMutated = false;
        var service = new InventoryCacheManagementService(
            coord,
            store,
            onActiveCharacterMutated: _ => activeMutated = true,
            utcNow: () => t0.AddHours(2));

        var result = service.TryDeleteHistoricalCharacter("charB");
        Assert.True(result.Succeeded);
        Assert.False(activeMutated);
        Assert.Equal(snapRevBefore, coord.SnapshotRevision);
        Assert.True(coord.CacheCatalogRevision > catalogRevBefore);
        Assert.False(coord.Cache.Characters.ContainsKey("charB"));
        Assert.True(coord.Cache.Characters.ContainsKey("charA"));
        Assert.True(coord.Cache.Characters.ContainsKey("charC"));

        // 重启后角色乙不会重新出现。
        var reload1 = new InventoryCacheStore(this.tempDir).Load();
        Assert.False(reload1.Characters.ContainsKey("charB"));
        Assert.Equal(2, reload1.Characters.Count);

        // 即使主文件在删除后损坏并触发备份恢复，角色乙依然不会从旧 .bak 复活。
        File.WriteAllText(store.FilePath, "{corrupt-json");
        var recoverStore = new InventoryCacheStore(this.tempDir);
        var recovered = recoverStore.Load();
        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, recoverStore.LastLoadOutcome);
        Assert.False(recovered.Characters.ContainsKey("charB"));
        Assert.True(recovered.Characters.ContainsKey("charA"));
        Assert.True(recovered.Characters.ContainsKey("charC"));
    }

    [Fact]
    public void DeleteLastHistoricalCharacter_DistinguishedFromAccidentalEmptyWriteProtection()
    {
        var t0 = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charOnly"] = BuildCharacter("charOnly", "唯一历史角色", t0, retainerCount: 1);
        Assert.True(store.SaveNow(seed));

        // 1) 普通自动保存传入空缓存仍被拦截，磁盘原记录保持完好。
        Assert.Equal(InventorySaveOutcome.SkippedEmptyProtected, store.SaveDetachedNowWithOutcome(new InventoryCache(), snapshotVersion: 0));
        var afterBlockedEmpty = new InventoryCacheStore(this.tempDir).Load();
        Assert.True(afterBlockedEmpty.Characters.ContainsKey("charOnly"));

        // 2) 用户在未登录状态主动删除最后一份历史角色缓存：主备同步清空，重启后不再复活。
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddHours(1));
        var service = new InventoryCacheManagementService(coord, store, utcNow: () => t0.AddHours(1));
        var res = service.TryDeleteHistoricalCharacter("charOnly");
        Assert.True(res.Succeeded);
        Assert.Empty(coord.Cache.Characters);

        var reloadedStore = new InventoryCacheStore(this.tempDir);
        var reloaded = reloadedStore.Load();
        Assert.Equal(InventoryCacheLoadOutcome.EmptyPrimaryFresh, reloadedStore.LastLoadOutcome);
        Assert.Empty(reloaded.Characters);
    }

    [Fact]
    public void RecoveryState_ExplicitDelete_RollsBackIfBackupLockedAndPersistsCleanlyWhenUnlocked()
    {
        var t0 = new DateTime(2026, 12, 27, 10, 30, 0, DateTimeKind.Utc);
        var seedStore = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 1);
        seed.Characters["charB"] = BuildCharacter("charB", "角色乙", t0.AddHours(-1), retainerCount: 1);
        Assert.True(seedStore.SaveNow(seed));

        // 模拟主文件丢失，仅靠 .bak 恢复启动（PrimaryOnDiskVerifiedValid == false）。
        File.Delete(seedStore.FilePath);
        var recoveryStore = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(recoveryStore, DefaultMeta, t0.AddHours(1));
        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, recoveryStore.LastLoadOutcome);
        Assert.False(recoveryStore.PrimaryOnDiskVerifiedValid);

        recoveryStore.BeforeBackupReplaceHook = () => throw new IOException("模拟恢复态备份被占用");
        var service = new InventoryCacheManagementService(coord, recoveryStore, utcNow: () => t0.AddHours(2));
        var failed = service.TryDeleteHistoricalCharacter("charB");
        Assert.False(failed.Succeeded);
        Assert.True(coord.Cache.Characters.ContainsKey("charB"));
        var verifyAfterFail = new InventoryCacheStore(this.tempDir).Load();
        Assert.True(verifyAfterFail.Characters.ContainsKey("charB"));

        // 解除备份占用后再次删除，主备同步更新且不再复活。
        recoveryStore.BeforeBackupReplaceHook = null;
        Assert.True(service.TryDeleteHistoricalCharacter("charB").Succeeded);
        var verifyAfterSuccess = new InventoryCacheStore(this.tempDir).Load();
        Assert.False(verifyAfterSuccess.Characters.ContainsKey("charB"));
        Assert.True(verifyAfterSuccess.Characters.ContainsKey("charA"));
    }

    [Fact]
    public void DeleteSingleRetainer_RemovesBothWarehouseAndEquippedAndHandlesEquipmentOnlyAndRename()
    {
        var t0 = new DateTime(2026, 12, 27, 11, 0, 0, DateTimeKind.Utc);
        var retKeep = InventoryKeys.AnonymizeId(9001);
        var retDismissed = InventoryKeys.AnonymizeId(9002);
        var retEquipOnly = InventoryKeys.AnonymizeId(9003);

        var store = new InventoryCacheStore(this.tempDir);
        var snap = BuildCharacter("charA", "角色甲", t0, retainerCount: 0);
        snap.Containers.Add(MakeRetainerPage(retKeep, "旧名称雇员", 1, 0, t0, 5001, 10));
        snap.RetainerEquippedByKey[retKeep] = new RetainerEquippedSnapshot { RetainerName = "旧名称雇员", ScannedAtUtc = t0, ItemIds = [7001] };
        snap.Containers.Add(MakeRetainerPage(retDismissed, "已解雇雇员", 1, 1, t0, 5002, 20));
        snap.RetainerEquippedByKey[retDismissed] = new RetainerEquippedSnapshot { RetainerName = "已解雇雇员", ScannedAtUtc = t0, ItemIds = [7002] };
        snap.RetainerEquippedByKey[retEquipOnly] = new RetainerEquippedSnapshot { RetainerName = "仅装备历史雇员", ScannedAtUtc = t0, ItemIds = [7003, 7004] };

        var seed = new InventoryCache();
        seed.Characters["charA"] = snap;
        Assert.True(store.SaveNow(seed));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddHours(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddHours(1));
        var live = new InventoryLiveContext
        {
            SessionStartedAtUtc = coord.SessionStartedAtUtc,
            RetainerListReady = true,
            RetainerListComplete = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                [retKeep] = new(retKeep, "改名后的雇员", 0, IsAvailable: true),
            },
        };

        var activeMutatedCalls = 0;
        var service = new InventoryCacheManagementService(
            coord,
            store,
            getCurrentLiveContext: () => live,
            onActiveCharacterMutated: _ => activeMutatedCalls++,
            utcNow: () => t0.AddHours(2));

        var detail = service.BuildCharacterDetail("charA")!;
        Assert.Equal(3, detail.Retainers.Count);
        var keepInfo = detail.Retainers.Single(r => r.RetainerKey == retKeep);
        Assert.Equal("改名后的雇员", keepInfo.DisplayName);
        Assert.False(keepInfo.CanDelete);

        var eqOnlyInfo = detail.Retainers.Single(r => r.RetainerKey == retEquipOnly);
        Assert.True(eqOnlyInfo.IsEquipmentOnly);
        Assert.Equal(2, eqOnlyInfo.EquippedItemCount);
        Assert.Equal(CacheContainerCategoryStatus.Removed, eqOnlyInfo.Status);
        Assert.True(eqOnlyInfo.CanDelete);

        // 在用雇员不能删除
        var blockedActive = service.TryDeleteRetainerCache("charA", retKeep);
        Assert.False(blockedActive.Succeeded);
        Assert.Equal(CacheCleanupFailureReason.TargetStillActiveOrUnconfirmed, blockedActive.FailureReason);

        // 写盘失败时雇员仓库与装备记录完整回滚
        store.BeforePrimaryReplaceHook = () => throw new IOException("模拟写入受阻");
        var failedRetDel = service.TryDeleteRetainerCache("charA", retDismissed);
        Assert.False(failedRetDel.Succeeded);
        Assert.Contains(coord.CurrentSnapshot!.Containers, c => c.RetainerKey == retDismissed);
        Assert.True(coord.CurrentSnapshot.RetainerEquippedByKey.ContainsKey(retDismissed));
        Assert.Equal(0, activeMutatedCalls);
        store.BeforePrimaryReplaceHook = null;

        // 删除已解雇雇员：仓库与装备记录同时清空，且触发当前角色刷新与版本递增
        var snapRevBefore = coord.SnapshotRevision;
        Assert.True(service.TryDeleteRetainerCache("charA", retDismissed).Succeeded);
        Assert.Equal(1, activeMutatedCalls);
        Assert.True(coord.SnapshotRevision > snapRevBefore);
        Assert.DoesNotContain(coord.CurrentSnapshot.Containers, c => c.RetainerKey == retDismissed);
        Assert.False(coord.CurrentSnapshot.RetainerEquippedByKey.ContainsKey(retDismissed));
        Assert.Contains(coord.CurrentSnapshot.Containers, c => c.RetainerKey == retKeep);

        // 删除仅含装备记录的雇员
        Assert.True(service.TryDeleteRetainerCache("charA", retEquipOnly).Succeeded);
        Assert.False(coord.CurrentSnapshot.RetainerEquippedByKey.ContainsKey(retEquipOnly));

        // 重启后已删雇员不复活，改名雇员完好保留
        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        var charReloaded = reloaded.Characters["charA"];
        Assert.False(charReloaded.RetainerEquippedByKey.ContainsKey(retDismissed));
        Assert.False(charReloaded.RetainerEquippedByKey.ContainsKey(retEquipOnly));
        Assert.True(charReloaded.RetainerEquippedByKey.ContainsKey(retKeep));
    }

    [Fact]
    public void DuplicateRetainerId_BlocksRemovalAndPublishesUniqueTargetsUntilRosterRecovers()
    {
        var now = DateTime.UtcNow;
        var cache = new InventoryLiveContextCache();
        (ulong Id, string Name, bool Available)[] slots = [(100, "一号", true), (200, "二号", true)];
        var probe = new StubLiveProbe(true, true, slots);
        var normal = cache.GetOrRefresh(now, probe, out _);
        var second = slots[1];
        var secondKey = InventoryKeys.AnonymizeId(second.Id);

        slots[1] = slots[0];
        cache.BeginFrame();
        var duplicate = cache.GetOrRefresh(now, probe, out var targets);
        Assert.False(duplicate.RetainerListComplete);
        Assert.Equal(slots[0].Id, Assert.Single(targets).RetainerId);
        Assert.Single(duplicate.LiveRetainers!);
        Assert.Equal(InventoryContainerAvailability.Unconfirmed,
            InventoryValidityEvaluator.EvaluateAvailability(InventoryScope.Retainer, secondKey, duplicate));

        slots[1] = second;
        cache.BeginFrame();
        var restored = cache.GetOrRefresh(now, probe, out targets);
        Assert.True(restored.RetainerListComplete);
        Assert.Equal(2, targets.Count);
        Assert.Equal(InventoryLiveContextCache.ComputeSignature(normal), InventoryLiveContextCache.ComputeSignature(restored));
    }

    [Fact]
    public void MissingRetainerName_RetriesNextFrameEvenWithUnchangedFingerprints()
    {
        var now = DateTime.UtcNow;
        var cache = new InventoryLiveContextCache();
        var probe = new StubLiveProbe(true, true, [(100, "一号", true), (200, "二号", false)]);
        var normal = cache.GetOrRefresh(now, probe, out _);
        probe.UnreadableNameIndex = 1;
        var partial = cache.GetOrRefresh(now, probe, out _, forceRefresh: true);
        Assert.False(partial.RetainerListComplete);
        Assert.Same(partial, cache.GetOrRefresh(now, probe, out _));

        probe.UnreadableNameIndex = null;
        cache.BeginFrame();
        var recovered = cache.GetOrRefresh(now, probe, out var targets);
        Assert.True(recovered.RetainerListComplete);
        Assert.Equal("二号", targets[1].Name);
        Assert.Equal(InventoryLiveContextCache.ComputeSignature(normal), InventoryLiveContextCache.ComputeSignature(recovered));
        cache.BeginFrame();
        Assert.Same(recovered, cache.GetOrRefresh(now, probe, out _));
    }

    [Fact]
    public void RetainerSafetyGuards_UnloadedPartialEmptyExpiredAndLastDismissed()
    {
        var t0 = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        var snap = coord.CurrentSnapshot!;
        snap.Containers.Add(MakeRetainerPage("ret1", "雇员一", 1, 0, t0, 5001, 5));
        snap.Containers.Add(MakeRetainerPage("ret2", "雇员二", 1, 1, t0, 5002, 8));
        snap.RetainerEquippedByKey["ret2"] = new RetainerEquippedSnapshot { RetainerName = "雇员二", ScannedAtUtc = t0, ItemIds = [8001] };
        coord.MarkDirty(t0);
        Assert.True(coord.FlushSaveNow(t0));

        // 1) 空列表、未完整列表、当前活跃雇员不在列表中时，PruneRemovedRetainers 一律拒绝误删。
        Assert.False(coord.PruneRemovedRetainers(new HashSet<string>(StringComparer.Ordinal), t0.AddSeconds(1)));
        Assert.False(coord.PruneRemovedRetainers(new HashSet<string>(StringComparer.Ordinal) { "ret1" }, t0.AddSeconds(1), "ret1", retainerListComplete: false));
        Assert.False(coord.PruneRemovedRetainers(new HashSet<string>(StringComparer.Ordinal) { "ret1" }, t0.AddSeconds(1), "retOther", retainerListComplete: true));
        Assert.Equal(2, snap.Containers.Count);

        // 2) LiveContextCache 接收到部分加载探测（LastRetainerReadWasComplete == false）时，缺失雇员判为 Unconfirmed。
        var liveCache = new InventoryLiveContextCache();
        var partialProbe = new StubLiveProbe(ready: true, complete: false, [(100UL, "雇员一", true)]);
        var partialCtx = liveCache.GetOrRefresh(t0, partialProbe, out _);
        Assert.True(partialCtx.RetainerListReady);
        Assert.False(partialCtx.RetainerListComplete);
        Assert.Equal(InventoryContainerAvailability.Unconfirmed,
            InventoryValidityEvaluator.EvaluateAvailability(InventoryScope.Retainer, "ret2", partialCtx));

        // 3) 未加载列表、部分加载列表、额外雇员到期、最后一名雇员解雇下的缓存管理表现
        InventoryLiveContext? currentLive = new InventoryLiveContext { SessionStartedAtUtc = t0, RetainerListReady = false };
        var service = new InventoryCacheManagementService(coord, store, getCurrentLiveContext: () => currentLive, utcNow: () => t0.AddMinutes(1));

        // 雇员列表未加载：拒绝删除
        Assert.All(service.BuildCharacterDetail("charA")!.Retainers, r => Assert.False(r.CanDelete));
        Assert.False(service.TryDeleteRetainerCache("charA", "ret2").Succeeded);

        // 雇员列表部分加载：已读到的停用雇员和缺失雇员都不能删除。
        currentLive = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            RetainerListComplete = false,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["ret1"] = new("ret1", "雇员一", 0, IsAvailable: false),
            },
        };
        var partialDetail = service.BuildCharacterDetail("charA")!;
        Assert.All(partialDetail.Retainers, r => Assert.False(r.CanDelete));
        Assert.False(service.TryDeleteRetainerCache("charA", "ret1").Succeeded);
        Assert.Equal(CacheContainerCategoryStatus.Unconfirmed, partialDetail.Retainers.Single(r => r.RetainerKey == "ret2").Status);
        Assert.False(service.TryDeleteRetainerCache("charA", "ret2").Succeeded);

        // 额外雇员权限到期（Available == false）：绝不自动清理，状态明确为已停用，允许用户主动确认删除
        currentLive = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            RetainerListComplete = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["ret1"] = new("ret1", "雇员一", 0, IsAvailable: true),
                ["ret2"] = new("ret2", "雇员二", 1, IsAvailable: false),
            },
        };
        Assert.False(coord.PruneRemovedRetainers(new HashSet<string>(currentLive.LiveRetainers.Keys, StringComparer.Ordinal), t0.AddSeconds(2), "ret1", true));
        var expiredRet2 = service.BuildCharacterDetail("charA")!.Retainers.Single(r => r.RetainerKey == "ret2");
        Assert.Equal(CacheContainerCategoryStatus.Unavailable, expiredRet2.Status);
        Assert.True(expiredRet2.CanDelete);
        Assert.True(service.TryDeleteRetainerCache("charA", "ret2").Succeeded);
        Assert.DoesNotContain(snap.Containers, c => c.RetainerKey == "ret2");

        // 最后一名雇员解雇（完整列表为空）：不自动删除，但在管理界面标为未出现在列表且允许手动删除
        currentLive = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            RetainerListComplete = true,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal),
        };
        Assert.False(coord.PruneRemovedRetainers(new HashSet<string>(StringComparer.Ordinal), t0.AddSeconds(3), null, true));
        Assert.Contains(snap.Containers, c => c.RetainerKey == "ret1");
        var lastRet = service.BuildCharacterDetail("charA")!.Retainers.Single(r => r.RetainerKey == "ret1");
        Assert.Equal(CacheContainerCategoryStatus.NotInEmptyRoster, lastRet.Status);
        Assert.True(lastRet.CanDelete);
        Assert.True(service.TryDeleteRetainerCache("charA", "ret1").Succeeded);
        Assert.Empty(snap.Containers);
    }

    [Fact]
    public void PremiumSaddleBag_PreservedWhenExpired_BlocksWhenActiveOrUnconfirmed_AllowsExplicitClearWhenExpired()
    {
        var t0 = new DateTime(2026, 12, 27, 13, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 0, includePremiumSaddle: true);
        Assert.True(store.SaveNow(seed));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddHours(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddHours(1));

        bool? premiumAvailable = null;
        var premiumClearedNotified = false;
        var service = new InventoryCacheManagementService(
            coord,
            store,
            getCurrentLiveContext: () => new InventoryLiveContext
            {
                SessionStartedAtUtc = coord.SessionStartedAtUtc,
                RetainerListReady = true,
                RetainerListComplete = true,
                LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal),
                PremiumSaddleBagAvailable = premiumAvailable,
            },
            isSaddleBagUnlocked: () => true,
            onActiveCharacterMutated: clearedPremium => premiumClearedNotified = clearedPremium,
            utcNow: () => t0.AddHours(2));

        // 权限未确认（null）：保留记录，禁止清除
        Assert.Equal(CacheContainerCategoryStatus.Unconfirmed, service.BuildCharacterDetail("charA")!.PremiumSaddleBag.Status);
        Assert.False(service.BuildCharacterDetail("charA")!.PremiumSaddleBag.CanClear);
        Assert.False(service.TryClearUnavailablePremiumSaddleBag("charA").Succeeded);

        // 已开通（true）：禁止清除
        premiumAvailable = true;
        Assert.False(service.BuildCharacterDetail("charA")!.PremiumSaddleBag.CanClear);
        Assert.False(service.TryClearUnavailablePremiumSaddleBag("charA").Succeeded);

        // 服务到期（false）：不自动删除，排除出可用库存，且允许用户主动确认清除
        premiumAvailable = false;
        Assert.Equal(InventoryContainerAvailability.Unavailable,
            InventoryValidityEvaluator.EvaluateAvailability(InventoryScope.PremiumSaddleBag, null,
                new InventoryLiveContext { PremiumSaddleBagAvailable = false }));
        Assert.False(InventoryValidityEvaluator.CanIncludeInActiveStock(InventoryContainerAvailability.Unavailable));

        var expiredSection = service.BuildCharacterDetail("charA")!.PremiumSaddleBag;
        Assert.Equal(CacheContainerCategoryStatus.Unavailable, expiredSection.Status);
        Assert.True(expiredSection.CanClear);
        Assert.NotNull(expiredSection.StatusNote);

        // 写盘失败时高级鞍囊历史记录回滚保留
        store.BeforePrimaryReplaceHook = () => throw new IOException("模拟写入受阻");
        Assert.False(service.TryClearUnavailablePremiumSaddleBag("charA").Succeeded);
        Assert.Contains(coord.CurrentSnapshot!.Containers, c => c.Scope == InventoryScope.PremiumSaddleBag);
        Assert.False(premiumClearedNotified);
        store.BeforePrimaryReplaceHook = null;

        Assert.True(service.TryClearUnavailablePremiumSaddleBag("charA").Succeeded);
        Assert.True(premiumClearedNotified);
        Assert.DoesNotContain(coord.CurrentSnapshot.Containers, c => c.Scope == InventoryScope.PremiumSaddleBag);

        // 重启后不会从旧备份复活高级鞍囊历史记录
        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.DoesNotContain(reloaded.Characters["charA"].Containers, c => c.Scope == InventoryScope.PremiumSaddleBag);
    }

    [Fact]
    public async Task ExplicitDelete_DuringDelayedInFlightAsyncSave_OlderSaveCannotOverwriteDeletion()
    {
        var t0 = new DateTime(2026, 12, 27, 14, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 1);
        seed.Characters["charB"] = BuildCharacter("charB", "角色乙", t0, retainerCount: 1);
        Assert.True(store.SaveNow(seed));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddMinutes(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddMinutes(1));

        // 触发一个带旧快照（仍含 charB）的异步保存，并卡在进入写入锁之前。
        var oldSaveEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOldSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedFirst = 0;
        store.BeforeAcquireSaveLockHook = async (_, _) =>
        {
            if (Interlocked.Exchange(ref blockedFirst, 1) == 0)
            {
                oldSaveEntered.TrySetResult();
                await releaseOldSave.Task.ConfigureAwait(false);
            }
        };

        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(6001, 42), t0.AddMinutes(2)));
        Assert.True(coord.FlushSaveIfDue(t0.AddMinutes(3)));
        await oldSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 在旧异步保存尚未完成期间执行主动删除 charB。
        var service = new InventoryCacheManagementService(coord, store, utcNow: () => t0.AddMinutes(4));
        var del = service.TryDeleteHistoricalCharacter("charB");
        Assert.True(del.Succeeded);

        // 放行迟到的旧异步保存任务，等待其被版本锁安全拦截。
        releaseOldSave.TrySetResult();
        await Task.Delay(80);
        coord.PollPendingSaveCompletion(t0.AddMinutes(5));

        // 磁盘上仍应是删除后的最新状态（不含 charB，且保留 charA 的最新背包数量 42）。
        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.False(reloaded.Characters.ContainsKey("charB"));
        Assert.Equal(42, reloaded.Characters["charA"].Containers.First(c => c.Scope == InventoryScope.PlayerBag && c.Page == 1).Items[0].Quantity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeleteWriteFailure_PrimaryOrBackupLocked_RollsBackMemoryAndPreservesDiskAndUnsavedWork(bool failPrimary)
    {
        var t0 = new DateTime(2026, 12, 27, 15, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 1);
        seed.Characters["charB"] = BuildCharacter("charB", "角色乙", t0, retainerCount: 2);
        Assert.True(store.SaveNow(seed));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddMinutes(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddMinutes(1));
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(7001, 99), t0.AddMinutes(2)));
        Assert.True(coord.HasUnsavedChanges);

        var snapRevBefore = coord.SnapshotRevision;
        var catalogRevBefore = coord.CacheCatalogRevision;
        if (failPrimary)
        {
            store.BeforePrimaryReplaceHook = () => throw new IOException("模拟主文件被占用");
        }
        else
        {
            store.BeforeBackupReplaceHook = () => throw new IOException("模拟备份文件被占用");
        }

        var service = new InventoryCacheManagementService(coord, store, utcNow: () => t0.AddMinutes(3));
        var res = service.TryDeleteHistoricalCharacter("charB");

        Assert.False(res.Succeeded);
        Assert.Equal(CacheCleanupFailureReason.PersistenceFailed, res.FailureReason);
        Assert.True(coord.Cache.Characters.ContainsKey("charB"));
        Assert.True(coord.HasUnsavedChanges);
        Assert.Equal(snapRevBefore, coord.SnapshotRevision);
        Assert.Equal(catalogRevBefore, coord.CacheCatalogRevision);

        var diskCache = new InventoryCacheStore(this.tempDir).Load();
        Assert.True(diskCache.Characters.ContainsKey("charA"));
        Assert.True(diskCache.Characters.ContainsKey("charB"));

        store.BeforePrimaryReplaceHook = null;
        store.BeforeBackupReplaceHook = null;
        Assert.True(service.TryDeleteHistoricalCharacter("charB").Succeeded);
        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.False(reloaded.Characters.ContainsKey("charB"));
        Assert.Equal(99, reloaded.Characters["charA"].Containers.First(c => c.Scope == InventoryScope.PlayerBag && c.Page == 1).Items[0].Quantity);
    }

    [Fact]
    public void Cleanup_DoesNotTouchWhitelistOrganizationRulesOrAutomationGuards()
    {
        var t0 = new DateTime(2026, 12, 27, 16, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters["charA"] = BuildCharacter("charA", "角色甲", t0, retainerCount: 1);
        seed.Characters["charB"] = BuildCharacter("charB", "角色乙", t0, retainerCount: 1);
        Assert.True(store.SaveNow(seed));

        var retBKey = RetKey("charB", 1);
        var whitelist = new ManualOverrideStore();
        whitelist.SetProtected(5001, true);
        whitelist.SetNote(5001, "保留材料");

        var orgStore = new RetainerOrganizationStore();
        var rule = orgStore.AddRule("charB", new RetainerOrganizationRule
        {
            Name = "矿石专仓",
            AssignedRetainerKeys = [retBKey],
        });

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddMinutes(1));
        coord.SwitchCharacter("charA", "角色甲", t0.AddMinutes(1));

        var automationRunning = true;
        var transitioning = false;
        var shuttingDown = false;
        var service = new InventoryCacheManagementService(
            coord,
            store,
            isAutomationRunning: () => automationRunning,
            isShuttingDown: () => shuttingDown,
            isCharacterTransitioning: () => transitioning,
            utcNow: () => t0.AddMinutes(2));

        Assert.Equal(CacheCleanupFailureReason.AutomationRunning, service.TryDeleteHistoricalCharacter("charB").FailureReason);

        automationRunning = false;
        transitioning = true;
        Assert.Equal(CacheCleanupFailureReason.CharacterStateUnconfirmed, service.TryDeleteHistoricalCharacter("charB").FailureReason);

        transitioning = false;
        shuttingDown = true;
        Assert.Equal(CacheCleanupFailureReason.PluginShuttingDown, service.TryDeleteHistoricalCharacter("charB").FailureReason);

        shuttingDown = false;
        Assert.True(service.TryDeleteRetainerCache("charB", retBKey).Succeeded);
        Assert.True(service.TryDeleteHistoricalCharacter("charB").Succeeded);

        Assert.True(whitelist.Get(5001)?.IsProtected);
        Assert.Equal("保留材料", whitelist.Get(5001)?.Note);
        var rulesB = orgStore.GetRules("charB");
        var keptRule = Assert.Single(rulesB);
        Assert.Contains(retBKey, keptRule.AssignedRetainerKeys);
    }
}
