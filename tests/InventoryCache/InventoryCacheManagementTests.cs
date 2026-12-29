using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using Xunit.Abstractions;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryCacheManagementTests : IDisposable
{
    private readonly string tempDir;
    private readonly ITestOutputHelper output;

    public InventoryCacheManagementTests(ITestOutputHelper output)
    {
        this.output = output;
        this.tempDir = Path.Combine(Path.GetTempPath(), "StockMate-CacheMgmtTests-" + Guid.NewGuid().ToString("N"));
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
            // 测试目录清理失败不影响结果。
        }
    }

    [Fact]
    public void SingleCharacter_OverviewAndDetail_ReflectsCurrentSessionAndSaddleUnlockState()
    {
        var t0 = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charSolo", "独行侠", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakeBagPages(1001, 15), t0.AddSeconds(1)));
        Assert.True(coord.FlushSaveNow(t0.AddSeconds(2)));

        var service = new InventoryCacheManagementService(
            coord,
            store,
            getCurrentLiveContext: () => new InventoryLiveContext
            {
                SessionStartedAtUtc = coord.SessionStartedAtUtc,
                RetainerListReady = true,
                RetainerListComplete = true,
                LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal),
                PremiumSaddleBagAvailable = false,
            },
            isSaddleBagUnlocked: () => false);

        var overview = service.BuildOverview();
        var solo = Assert.Single(overview.Characters);
        Assert.True(solo.IsCurrentCharacter);
        Assert.False(solo.CanDelete);
        Assert.Equal(0, solo.RetainerCount);
        Assert.Equal(1, solo.InventoryStackCount);
        Assert.Equal(1, solo.UniqueItemKindCount);

        var detail = service.BuildCharacterDetail("charSolo")!;
        Assert.Equal(CacheContainerCategoryStatus.CurrentSession, detail.PlayerBag.Status);
        Assert.Equal(CacheContainerCategoryStatus.NotUnlocked, detail.SaddleBag.Status);
        Assert.Equal(CacheContainerCategoryStatus.NotUnlocked, detail.PremiumSaddleBag.Status);
        Assert.False(detail.PremiumSaddleBag.CanClear);
        Assert.Equal(CacheContainerCategoryStatus.NotScanned, detail.Armoire.Status);
        Assert.Equal(CacheContainerCategoryStatus.NotScanned, detail.GlamourDresser.Status);
    }

    [Fact]
    public void OverviewAndDetail_MultiCharacter_PinsCurrentSortsByUpdatedAndIsolatesHistorical()
    {
        var t0 = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var seed = new InventoryCache();
        seed.Characters[InventoryKeys.AnonymizeId(1001)] = BuildCharacter(
            InventoryKeys.AnonymizeId(1001), "角色甲", t0.AddDays(5), retainerCount: 2, includePremiumSaddle: true);
        seed.Characters[InventoryKeys.AnonymizeId(1002)] = BuildCharacter(
            InventoryKeys.AnonymizeId(1002), "角色乙", t0.AddDays(2), retainerCount: 4, includePremiumSaddle: true);
        seed.Characters[InventoryKeys.AnonymizeId(1003)] = BuildCharacter(
            InventoryKeys.AnonymizeId(1003), "角色丙", t0.AddDays(8), retainerCount: 1, includePremiumSaddle: false);
        Assert.True(store.SaveNow(seed));

        var charAKey = InventoryKeys.AnonymizeId(1001);
        var charBKey = InventoryKeys.AnonymizeId(1002);
        var charCKey = InventoryKeys.AnonymizeId(1003);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddDays(10));
        coord.SwitchCharacter(charAKey, "角色甲", t0.AddDays(10));

        var liveA = new InventoryLiveContext
        {
            SessionStartedAtUtc = coord.SessionStartedAtUtc,
            RetainerListReady = true,
            RetainerListComplete = true,
            PremiumSaddleBagAvailable = false,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                [RetKey(charAKey, 1)] = new(RetKey(charAKey, 1), "甲雇员1", 0, IsAvailable: true),
            },
        };

        var service = new InventoryCacheManagementService(
            coord,
            store,
            getCurrentLiveContext: () => liveA,
            isSaddleBagUnlocked: () => true);

        var descOverview = service.BuildOverview(sortByLastUpdatedDescending: true);
        Assert.Equal(3, descOverview.CharacterCount);
        Assert.True(descOverview.CacheFileSizeBytes > 0);
        // 当前角色置顶，其余按最后更新时间降序（角色丙 > 角色乙）
        Assert.Equal([charAKey, charCKey, charBKey], descOverview.Characters.Select(static c => c.CharacterKey).ToArray());
        Assert.True(descOverview.Characters[0].IsCurrentCharacter);
        Assert.False(descOverview.Characters[0].CanDelete);
        Assert.True(descOverview.Characters[1].CanDelete);
        Assert.True(descOverview.Characters[2].CanDelete);

        var ascOverview = service.BuildOverview(sortByLastUpdatedDescending: false);
        Assert.Equal([charAKey, charBKey, charCKey], ascOverview.Characters.Select(static c => c.CharacterKey).ToArray());

        // 查看历史角色乙的详情：不得套用角色甲的实时权限或雇员列表，也不得切换 CurrentSnapshot。
        var activeBefore = coord.CurrentSnapshot;
        var detailB = service.BuildCharacterDetail(charBKey);
        Assert.NotNull(detailB);
        Assert.Same(activeBefore, coord.CurrentSnapshot);
        Assert.False(detailB!.Summary.IsCurrentCharacter);
        Assert.Equal(CacheContainerCategoryStatus.Historical, detailB.PlayerBag.Status);
        Assert.Equal(CacheContainerCategoryStatus.Historical, detailB.PremiumSaddleBag.Status);
        Assert.Equal(4, detailB.Retainers.Count);
        Assert.All(detailB.Retainers, r =>
        {
            Assert.Equal(CacheContainerCategoryStatus.Historical, r.Status);
            Assert.True(r.CanDelete);
        });
    }

    [Fact]
    public void DuplicateNames_CharactersAndRetainers_DisambiguatedWithoutExposingRawIdOrHash()
    {
        const ulong id1 = 1900112233445566UL;
        const ulong id2 = 1900998877665544UL;
        const ulong retRaw1 = 7700112233UL;
        const ulong retRaw2 = 7700445566UL;
        var key1 = InventoryKeys.AnonymizeId(id1);
        var key2 = InventoryKeys.AnonymizeId(id2);
        var retKey1 = InventoryKeys.AnonymizeId(retRaw1);
        var retKey2 = InventoryKeys.AnonymizeId(retRaw2);
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);

        var store = new InventoryCacheStore(this.tempDir);
        var cache = new InventoryCache();
        var snap1 = BuildCharacter(key1, "冒险者", t0, retainerCount: 0);
        snap1.Containers.Add(MakeRetainerPage(retKey1, "同名管家", 1, 0, t0, itemId: 5001, qty: 10));
        snap1.Containers.Add(MakeRetainerPage(retKey2, "同名管家", 1, 1, t0, itemId: 5002, qty: 20));
        cache.Characters[key1] = snap1;
        cache.Characters[key2] = BuildCharacter(key2, "冒险者", t0.AddHours(2), retainerCount: 1);
        Assert.True(store.SaveNow(cache));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddDays(1));
        var service = new InventoryCacheManagementService(coord, store);
        var overview = service.BuildOverview();

        Assert.Equal(2, overview.Characters.Count);
        Assert.All(overview.Characters, c =>
        {
            Assert.NotNull(c.DuplicateDisambiguator);
            Assert.DoesNotContain(id1.ToString(), c.FullDisplayName, StringComparison.Ordinal);
            Assert.DoesNotContain(id2.ToString(), c.FullDisplayName, StringComparison.Ordinal);
            Assert.DoesNotContain(key1, c.FullDisplayName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(key2, c.FullDisplayName, StringComparison.OrdinalIgnoreCase);
        });
        Assert.NotEqual(overview.Characters[0].DuplicateDisambiguator, overview.Characters[1].DuplicateDisambiguator);

        var detail = service.BuildCharacterDetail(key1)!;
        Assert.Equal(2, detail.Retainers.Count);
        Assert.All(detail.Retainers, r =>
        {
            Assert.NotNull(r.DuplicateDisambiguator);
            Assert.DoesNotContain(retRaw1.ToString(), r.FullDisplayName, StringComparison.Ordinal);
            Assert.DoesNotContain(retRaw2.ToString(), r.FullDisplayName, StringComparison.Ordinal);
            Assert.DoesNotContain(retKey1, r.FullDisplayName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(retKey2, r.FullDisplayName, StringComparison.OrdinalIgnoreCase);
        });
        Assert.NotEqual(detail.Retainers[0].DuplicateDisambiguator, detail.Retainers[1].DuplicateDisambiguator);
    }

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

        // 雇员列表部分加载：缺失的 ret2 判为 Unconfirmed 且禁止删除
        currentLive = new InventoryLiveContext
        {
            SessionStartedAtUtc = t0,
            RetainerListReady = true,
            RetainerListComplete = false,
            LiveRetainers = new Dictionary<string, LiveRetainerState>(StringComparer.Ordinal)
            {
                ["ret1"] = new("ret1", "雇员一", 0, IsAvailable: true),
            },
        };
        var partialDetail = service.BuildCharacterDetail("charA")!;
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

    [Fact]
    public void LargeScaleMultiCharacterAndRepeatedOpenClose_StaysFastAndConsistent()
    {
        var t0 = new DateTime(2026, 12, 27, 17, 0, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var cache = new InventoryCache();

        // 模拟 12 个角色 × 10 名雇员 × 7 页 × 15 格（约 12,600+ 格物品记录）
        for (var c = 0; c < 12; c++)
        {
            var charKey = InventoryKeys.AnonymizeId(100_000UL + (ulong)c);
            var snap = BuildCharacter(charKey, $"多角色样本{c + 1}", t0.AddHours(-c), retainerCount: 10, pagesPerRetainer: 7, itemsPerPage: 15, includePremiumSaddle: true);
            cache.Characters[charKey] = snap;
        }

        Assert.True(store.SaveNow(cache));

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0.AddHours(1));
        var activeKey = InventoryKeys.AnonymizeId(100_000UL);
        coord.SwitchCharacter(activeKey, "多角色样本1", t0.AddHours(1));

        var service = new InventoryCacheManagementService(coord, store, isSaddleBagUnlocked: () => true);

        // 预热 JIT 后模拟 20 次反复打开/查看详情/关闭
        _ = service.BuildOverview();
        _ = service.BuildCharacterDetail(activeKey);

        var sw = Stopwatch.StartNew();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++)
        {
            var ov = service.BuildOverview();
            Assert.Equal(12, ov.CharacterCount);
            var target = ov.Characters[i % ov.Characters.Count].CharacterKey;
            var dt = service.BuildCharacterDetail(target);
            Assert.NotNull(dt);
            Assert.Equal(10, dt!.Retainers.Count);
        }

        sw.Stop();
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        var avgMs = sw.Elapsed.TotalMilliseconds / 20d;
        var avgKb = (allocBytes / 20d) / 1024d;
        this.output.WriteLine($"[Perf] 12角色×10雇员×7页（~12,600格）单次打开+详情平均耗时：{avgMs:F3} ms，平均分配：{avgKb:F1} KB");

        Assert.True(avgMs < 50d, $"打开与构建单次详情耗时过高：{avgMs:F2} ms");
    }

    private static ItemMetadata DefaultMeta(uint id) => new(id, $"物品{id}", 0, 1, false, 999);

    private static string RetKey(string charKey, int index) => InventoryKeys.AnonymizeId((ulong)(charKey.GetHashCode(StringComparison.Ordinal) & 0xFFFF) * 100UL + (ulong)index);

    private static CharacterInventorySnapshot BuildCharacter(
        string characterKey,
        string name,
        DateTime updatedUtc,
        int retainerCount,
        int pagesPerRetainer = 2,
        int itemsPerPage = 3,
        bool includePremiumSaddle = false)
    {
        var snap = new CharacterInventorySnapshot
        {
            CharacterKey = characterKey,
            CharacterName = name,
            UpdatedAtUtc = updatedUtc,
            ArmoryScannedAtUtc = updatedUtc,
            ArmoryAndEquippedItemIds = [30001, 30002],
            ArmoireScannedAtUtc = updatedUtc,
            ArmoireCabinetRowIds = [101, 102],
            GlamourDresserScannedAtUtc = updatedUtc,
            GlamourDresserItemIds = [40001],
            AchievementsScannedAtUtc = updatedUtc,
            CompletedAchievementIds = [1, 2, 3],
            UnlockedActionsScannedAtUtc = updatedUtc,
            UnlockedAchievementItemIds = [50001],
        };

        for (var p = 1; p <= 4; p++)
        {
            snap.Containers.Add(new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.PlayerBag(p),
                Scope = InventoryScope.PlayerBag,
                Page = p,
                LastScannedAtUtc = updatedUtc,
                HasCollectableMetadata = true,
                Items = [new ItemStackSnapshot { ItemId = (uint)(1000 + p), ItemName = $"背包物{p}", Quantity = 10, Slot = 0 }],
            });
        }

        for (var p = 1; p <= 2; p++)
        {
            snap.Containers.Add(new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.SaddleBag(false, p),
                Scope = InventoryScope.SaddleBag,
                Page = p,
                LastScannedAtUtc = updatedUtc,
                HasCollectableMetadata = true,
                Items = [new ItemStackSnapshot { ItemId = (uint)(2000 + p), ItemName = $"鞍囊物{p}", Quantity = 5, Slot = 0 }],
            });
        }

        if (includePremiumSaddle)
        {
            for (var p = 1; p <= 2; p++)
            {
                snap.Containers.Add(new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.SaddleBag(true, p),
                    Scope = InventoryScope.PremiumSaddleBag,
                    Page = p,
                    LastScannedAtUtc = updatedUtc,
                    HasCollectableMetadata = true,
                    Items = [new ItemStackSnapshot { ItemId = (uint)(3000 + p), ItemName = $"高鞍物{p}", Quantity = 7, Slot = 0 }],
                });
            }
        }

        for (var r = 1; r <= retainerCount; r++)
        {
            var rKey = RetKey(characterKey, r);
            var rName = $"{name}雇员{r}";
            for (var p = 1; p <= pagesPerRetainer; p++)
            {
                var items = new List<ItemStackSnapshot>(itemsPerPage);
                for (var s = 0; s < itemsPerPage; s++)
                {
                    items.Add(new ItemStackSnapshot
                    {
                        ItemId = (uint)(10000 + (r * 100) + (p * 20) + s),
                        ItemName = $"仓库物{r}_{p}_{s}",
                        Quantity = s + 1,
                        Slot = s,
                    });
                }

                snap.Containers.Add(new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.RetainerPage(rKey, p),
                    Scope = InventoryScope.Retainer,
                    Page = p,
                    RetainerKey = rKey,
                    RetainerName = rName,
                    RetainerOrder = r - 1,
                    LastScannedAtUtc = updatedUtc,
                    HasCollectableMetadata = true,
                    Items = items,
                });
            }

            snap.RetainerEquippedByKey[rKey] = new RetainerEquippedSnapshot
            {
                RetainerName = rName,
                ScannedAtUtc = updatedUtc,
                ItemIds = [(uint)(60000 + r)],
            };
        }

        return snap;
    }

    private static ContainerSnapshot MakeRetainerPage(
        string retainerKey,
        string retainerName,
        int page,
        int order,
        DateTime scannedUtc,
        uint itemId,
        int qty) =>
        new()
        {
            ContainerKey = InventoryKeys.RetainerPage(retainerKey, page),
            Scope = InventoryScope.Retainer,
            Page = page,
            RetainerKey = retainerKey,
            RetainerName = retainerName,
            RetainerOrder = order,
            LastScannedAtUtc = scannedUtc,
            HasCollectableMetadata = true,
            Items = [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = qty, Slot = 0 }],
        };

    private static List<ItemStackSnapshot>[] MakeBagPages(uint itemId, int qty) =>
    [
        [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = qty, Slot = 0 }],
        [],
        [],
        [],
    ];

    private sealed class StubLiveProbe : IInventoryLiveProbe
    {
        private readonly bool ready;
        private readonly bool complete;
        private readonly (ulong Id, string Name, bool Available)[] retainers;

        public StubLiveProbe(bool ready, bool complete, (ulong Id, string Name, bool Available)[] retainers)
        {
            this.ready = ready;
            this.complete = complete;
            this.retainers = retainers;
        }

        public bool IsRetainerManagerReady() => this.ready;

        public bool? TryGetPremiumSaddleBagAvailability() => null;

        public bool LastRetainerReadWasComplete => this.complete;

        public int ReadRetainerFingerprints(Span<LiveRetainerFingerprint> buffer)
        {
            var count = Math.Min(buffer.Length, this.retainers.Length);
            for (var i = 0; i < count; i++)
            {
                var r = this.retainers[i];
                buffer[i] = LiveRetainerFingerprint.Create(r.Id, i, r.Available, 0, Encoding.UTF8.GetBytes(r.Name));
            }

            return count;
        }

        public string ReadRetainerName(int sortedSlotIndex, ulong retainerId) =>
            sortedSlotIndex >= 0 && sortedSlotIndex < this.retainers.Length ? this.retainers[sortedSlotIndex].Name : string.Empty;
    }
}
