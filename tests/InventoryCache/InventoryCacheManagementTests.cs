using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using StockMate.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace StockMate.InventoryCacheTests;

public sealed partial class InventoryCacheManagementTests : IDisposable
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

        public int? UnreadableNameIndex { get; set; }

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
            sortedSlotIndex >= 0 && sortedSlotIndex < this.retainers.Length && sortedSlotIndex != this.UnreadableNameIndex
                ? this.retainers[sortedSlotIndex].Name : string.Empty;
    }
}
