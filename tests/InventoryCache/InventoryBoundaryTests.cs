using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Ipc;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryBoundaryTests : IDisposable
{
    private readonly string tempDir;

    public InventoryBoundaryTests()
    {
        this.tempDir = Path.Combine(Path.GetTempPath(), "StockMate-BoundaryTests-" + Guid.NewGuid().ToString("N"));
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
        }
    }

    private static ItemMetadata DefaultMeta(uint itemId) => new(
        itemId,
        $"物品{itemId}",
        0,
        10,
        false,
        StackSize: 999,
        IsUnique: false,
        IsMarketable: true,
        ItemLevel: 1,
        IsAlwaysCollectable: false,
        CanBeCollectable: false);

    private static List<List<ItemStackSnapshot>> MakePages(int pageCount, uint itemId, int quantity)
    {
        var pages = new List<List<ItemStackSnapshot>>(pageCount);
        for (var i = 0; i < pageCount; i++)
        {
            pages.Add(i == 0
                ? [new ItemStackSnapshot { ItemId = itemId, ItemName = $"物品{itemId}", Quantity = quantity, Slot = 0 }]
                : []);
        }

        return pages;
    }

    [Fact]
    public void WriteSnapshotAtomic_BackupSeedFailureStillAdvancesLastWrittenVersionFence()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var warnings = new List<string>();
        var store = new InventoryCacheStore(this.tempDir, logWarning: warnings.Add);

        var cacheV5 = new InventoryCache();
        cacheV5.Characters["charA"] = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            CharacterName = "角色甲",
            UpdatedAtUtc = t0,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = "bag:1",
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = t0,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 50, Slot = 0 }],
                },
            ],
        };

        // 主文件首次落盘后，立即补建 .bak 时抛 IOException：主文件已提交，版本号栅栏必须推进到 5。
        store.BeforeBackupReplaceHook = () => throw new IOException("模拟 .bak 写入受阻");
        var firstOutcome = store.SaveDetachedNowWithOutcome(cacheV5, snapshotVersion: 5);
        Assert.Equal(InventorySaveOutcome.Saved, firstOutcome);
        Assert.Equal(5, store.LastWrittenVersion);
        Assert.True(File.Exists(store.FilePath));
        Assert.NotEmpty(warnings);

        // 旧版本号（v3 < v5）写入必须被单调版本栅栏拒绝，避免回退已提交的 v5 主文件。
        store.BeforeBackupReplaceHook = null;
        var staleCache = new InventoryCache();
        staleCache.Characters["charA"] = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            CharacterName = "旧快照",
            UpdatedAtUtc = t0.AddMinutes(-5),
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = "bag:1",
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = t0.AddMinutes(-5),
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 1, Slot = 0 }],
                },
            ],
        };

        var staleOutcome = store.SaveDetachedNowWithOutcome(staleCache, snapshotVersion: 3);
        Assert.Equal(InventorySaveOutcome.SkippedStaleVersion, staleOutcome);

        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(50, reloaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task FlushSaveNow_DetachesTimedOutPendingTaskSoSubsequentFlushSucceeds()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 10, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var enteredLockHook = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStuckTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstHookUsed = 0;

        store.BeforeAcquireSaveLockHook = async (_, ct) =>
        {
            if (Interlocked.Exchange(ref firstHookUsed, 1) == 0)
            {
                enteredLockHook.TrySetResult();
                try
                {
                    await releaseStuckTask.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
            }
        };

        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakePages(4, 1001, 12), t0));
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(2)));
        await enteredLockHook.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // 同步 FlushSaveNow 等待极短超时：应剥离并取消挂起的旧异步任务，再直接同步落盘。
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakePages(4, 1001, 34), t0.AddSeconds(3)));
        var flushed = coord.FlushSaveNow(t0.AddSeconds(3), TimeSpan.FromMilliseconds(30));
        Assert.True(flushed);
        Assert.False(coord.HasUnsavedChanges);
        Assert.False(coord.HasPendingSaveTask);

        // 后续继续改动并触发异步落盘，不得被之前的旧任务阻塞。
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakePages(4, 1001, 56), t0.AddSeconds(5)));
        Assert.True(coord.FlushSaveIfDue(t0.AddSeconds(7)));
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (coord.HasPendingSaveTask && DateTime.UtcNow < deadline)
        {
            coord.PollPendingSaveCompletion(t0.AddSeconds(8));
            await Task.Delay(15);
        }

        coord.PollPendingSaveCompletion(t0.AddSeconds(8));
        Assert.False(coord.HasUnsavedChanges);
        var loaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(56, loaded.Characters["charA"].Containers.First(c => c.Page == 1).Items[0].Quantity);
        releaseStuckTask.TrySetResult();
    }

    [Fact]
    public void PremiumSaddleBag_TransitionFromFalseToTrueReArmsRefreshAndStopsSpinningAfterCapture()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 20, 0, DateTimeKind.Utc);
        var coord = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        // 先完成普通背包与普通鞍囊同步，高级鞍囊初始权限为 false。
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakePages(4, 1001, 5), t0));
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.SaddleBag, MakePages(2, 1002, 6), t0));
        Assert.False(coord.HasLocalRefreshWork(t0.AddSeconds(1), premiumAvailable: false, out _, out _, out var checkPrem1));
        Assert.False(checkPrem1);

        // 高级鞍囊权限变为 true（无变更事件）：应重新触发刷新机会。
        Assert.True(coord.HasLocalRefreshWork(t0.AddSeconds(2), premiumAvailable: true, out _, out _, out var checkPrem2));
        Assert.True(checkPrem2);

        // 完成高级鞍囊同步后，不再空转。
        Assert.True(coord.CommitAtomicPlayerScope(InventoryScope.PremiumSaddleBag, MakePages(2, 1003, 7), t0.AddSeconds(2)));
        Assert.False(coord.HasLocalRefreshWork(t0.AddSeconds(3), premiumAvailable: true, out _, out _, out var checkPrem3));
        Assert.False(checkPrem3);
    }

    [Fact]
    public void CacheManagementAndValidity_DoNotMarkHistoricalOrUnscannedBagsAsCurrent()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 30, 0, DateTimeKind.Utc);
        var store = new InventoryCacheStore(this.tempDir);
        var coord = new InventoryLifecycleCoordinator(store, DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);
        coord.CommitAtomicPlayerScope(InventoryScope.PlayerBag, MakePages(4, 1001, 8), t0);
        coord.LeaveCharacter(t0.AddMinutes(1));

        // 再次登录同一角色（新会话），尚未完成本会话刷新且当前角色处于过渡态（liveContext=null）。
        var t1 = t0.AddMinutes(5);
        coord.SwitchCharacter("charA", "角色甲", t1);
        var mgmt = new InventoryCacheManagementService(
            coord,
            store,
            isCurrentCharacterReady: () => false,
            getCurrentLiveContext: () => null);

        var detail = mgmt.BuildCharacterDetail("charA");
        Assert.NotNull(detail);
        Assert.Equal(CacheContainerCategoryStatus.Historical, detail!.PlayerBag.Status);

        // 容器 LastScannedAtUtc == default 且无 liveContext 时，不得判定为 Current。
        var defaultScanSnapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charDefault",
            Containers = Enumerable.Range(1, 4).Select(p => new ContainerSnapshot
            {
                Scope = InventoryScope.PlayerBag,
                Page = p,
                LastScannedAtUtc = default,
                HasCollectableMetadata = true,
            }).ToList(),
        };
        var logical = InventoryValidityEvaluator.EvaluateLogicalContainer(defaultScanSnapshot, InventoryScope.PlayerBag, null, context: null);
        Assert.NotEqual(InventoryDataFreshness.Current, logical.Freshness);
    }

    [Fact]
    public void UpdateRetainerEquippedIfNeeded_RejectsUnloadedEmptyCaptureForBothNewAndExistingRetainers()
    {
        var t0 = new DateTime(2026, 12, 29, 10, 40, 0, DateTimeKind.Utc);
        var coord = new InventoryLifecycleCoordinator(new InventoryCacheStore(this.tempDir), DefaultMeta, t0);
        coord.SwitchCharacter("charA", "角色甲", t0);

        // 未加载空捕获不得写入新雇员装备记录。
        Assert.False(coord.UpdateRetainerEquippedIfNeeded("ret1", "雇员甲", new RetainerEquippedCapture(false, []), t0));
        Assert.False(coord.CurrentSnapshot!.RetainerEquippedByKey.ContainsKey("ret1"));

        // 先写入一条合法的空装备记录（已加载），后续未加载空捕获仍不得刷新其时间或递增版本。
        Assert.True(coord.UpdateRetainerEquippedIfNeeded("ret1", "雇员甲", new RetainerEquippedCapture(true, []), t0.AddSeconds(1)));
        var revBefore = coord.SnapshotRevision;
        Assert.False(coord.UpdateRetainerEquippedIfNeeded("ret1", "雇员甲", new RetainerEquippedCapture(false, []), t0.AddSeconds(5)));
        Assert.Equal(revBefore, coord.SnapshotRevision);
        Assert.Equal(t0.AddSeconds(1), coord.CurrentSnapshot.RetainerEquippedByKey["ret1"].ScannedAtUtc);
    }

    [Fact]
    public void CacheStoreReaderAndWriter_EnforceStructuralValidationAndLocalDateTimeUtcRoundtrip()
    {
        var store = new InventoryCacheStore(this.tempDir);
        var localTime = DateTime.SpecifyKind(new DateTime(2026, 6, 15, 8, 30, 0), DateTimeKind.Local);
        var expectedUtc = localTime.ToUniversalTime();

        var cache = new InventoryCache();
        cache.Characters["charLocal"] = new CharacterInventorySnapshot
        {
            CharacterKey = "charLocal",
            CharacterName = "本地时间测试",
            UpdatedAtUtc = localTime,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = "bag:1",
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = localTime,
                    Items = [new ItemStackSnapshot { ItemId = 1001, ItemName = "铜矿", Quantity = 1, Slot = 0 }],
                },
            ],
        };
        Assert.Equal(InventorySaveOutcome.Saved, store.SaveDetachedNowWithOutcome(cache, snapshotVersion: 1));
        var roundtripped = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(DateTimeKind.Utc, roundtripped.Characters["charLocal"].UpdatedAtUtc.Kind);
        Assert.Equal(expectedUtc, roundtripped.Characters["charLocal"].UpdatedAtUtc);

        // 构造含结构性异常的 JSON：CharacterKey 与外层键不一致、雇员 RetainerKey 为空、页码越界、重复容器（保留较新的 LastScannedAtUtc）。
        var corruptDir = Path.Combine(this.tempDir, "struct-corrupt");
        Directory.CreateDirectory(corruptDir);
        var corruptStore = new InventoryCacheStore(corruptDir);
        var rawJson = """
        {
          "Version": 3,
          "Characters": {
            "dictKeyA": {
              "CharacterKey": "mismatchedKey",
              "CharacterName": "角色测试",
              "UpdatedAtUtc": "2026-12-29T10:00:00Z",
              "Containers": [
                { "ContainerKey": "bag:1", "Scope": 0, "Page": 1, "LastScannedAtUtc": "2026-12-29T09:00:00Z", "Items": [{ "ItemId": 1001, "ItemName": "旧铜矿", "Quantity": 1, "Slot": 0 }] },
                { "ContainerKey": "bag:1", "Scope": 0, "Page": 1, "LastScannedAtUtc": "2026-12-29T10:00:00Z", "Items": [{ "ItemId": 1001, "ItemName": "新铜矿", "Quantity": 9, "Slot": 0 }] },
                { "ContainerKey": "bag:99", "Scope": 0, "Page": 99, "LastScannedAtUtc": "2026-12-29T10:00:00Z", "Items": [{ "ItemId": 1002, "ItemName": "越界页", "Quantity": 2, "Slot": 0 }] },
                { "ContainerKey": "ret::1", "Scope": 3, "RetainerKey": "   ", "Page": 1, "LastScannedAtUtc": "2026-12-29T10:00:00Z", "Items": [{ "ItemId": 1003, "ItemName": "空雇员键", "Quantity": 3, "Slot": 0 }] }
              ]
            }
          }
        }
        """;
        File.WriteAllText(corruptStore.FilePath, rawJson);

        var salvaged = corruptStore.Load();
        Assert.Equal(InventoryCacheLoadOutcome.SalvagedCorruptPrimary, corruptStore.LastLoadOutcome);
        Assert.True(salvaged.Characters.TryGetValue("dictKeyA", out var snap));
        Assert.Equal("dictKeyA", snap!.CharacterKey);
        Assert.Single(snap.Containers);
        Assert.Equal(9, snap.Containers[0].Items[0].Quantity);
    }

    [Fact]
    public void StackFragmentationAnalyzer_HandlesCollectableUncertainExactMultiplesAndIntOverflow()
    {
        var t0 = new DateTime(2026, 12, 29, 11, 0, 0, DateTimeKind.Utc);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                // 缺少收藏品元数据的旧快照 + CanBeCollectable 物品：必须跳过避免误合收藏品。
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = t0,
                    HasCollectableMetadata = false,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 5001, ItemName = "可收藏品", Quantity = 1, Slot = 0, IsCollectable = false },
                        new ItemStackSnapshot { ItemId = 5001, ItemName = "可收藏品", Quantity = 1, Slot = 1, IsCollectable = false },
                    ],
                },
                // 恰好满组（999 × 2）：不可省格，不应产生报告条目。
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PlayerBag,
                    Page = 2,
                    LastScannedAtUtc = t0,
                    HasCollectableMetadata = true,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 5002, ItemName = "满组矿石", Quantity = 999, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 5002, ItemName = "满组矿石", Quantity = 999, Slot = 1 },
                    ],
                },
                // 超大数量边界（两格合计超过 int.MaxValue）：不得抛出 OverflowException。
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PlayerBag,
                    Page = 3,
                    LastScannedAtUtc = t0,
                    HasCollectableMetadata = true,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 5003, ItemName = "巨量材料", Quantity = int.MaxValue - 10, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 5003, ItemName = "巨量材料", Quantity = 500, Slot = 1 },
                    ],
                },
            ],
        };

        var report = StackFragmentationAnalyzer.Analyze(
            snapshot,
            id => id == 5001
                ? new ItemMetadata(id, "可收藏品", 0, 10, false, StackSize: 999, IsUnique: false, IsMarketable: true, ItemLevel: 1, IsAlwaysCollectable: false, CanBeCollectable: true)
                : new ItemMetadata(id, $"物品{id}", 0, 10, false, StackSize: 999, IsUnique: false, IsMarketable: true, ItemLevel: 1, IsAlwaysCollectable: false, CanBeCollectable: false));

        Assert.DoesNotContain(report.AllIssues, g => g.ItemId == 5001);
        Assert.DoesNotContain(report.AllIssues, g => g.ItemId == 5002);
        // 5003 不抛出 OverflowException，且统计结果保持正值饱和。
        Assert.All(report.AllIssues, g => Assert.True(g.TotalQuantity > 0));
    }

    [Fact]
    public void IpcPlanner_MixedRequireHqSameItem_DoesNotDoubleAllocateInSaddleBagOrRetainers()
    {
        var t0 = new DateTime(2026, 12, 29, 11, 10, 0, DateTimeKind.Utc);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                // 鞍囊仅有 2 NQ + 5 HQ（合计 7 个）
                new ContainerSnapshot
                {
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    LastScannedAtUtc = t0,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 2001, ItemName = "铁锭", Quantity = 2, IsHq = false, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 2001, ItemName = "铁锭", Quantity = 5, IsHq = true, Slot = 1 },
                    ],
                },
                // 雇员仅有 1 NQ + 4 HQ（合计 5 个）
                new ContainerSnapshot
                {
                    Scope = InventoryScope.Retainer,
                    RetainerKey = "retA",
                    RetainerName = "雇员甲",
                    RetainerOrder = 0,
                    Page = 1,
                    LastScannedAtUtc = t0,
                    Items =
                    [
                        new ItemStackSnapshot { ItemId = 2001, ItemName = "铁锭", Quantity = 1, IsHq = false, Slot = 0 },
                        new ItemStackSnapshot { ItemId = 2001, ItemName = "铁锭", Quantity = 4, IsHq = true, Slot = 1 },
                    ],
                },
            ],
        };

        // 故意把 RequireHq=false 放前面，验证规划器仍先满足 RequireHq=true 且总量绝不超过可用库存。
        IpcWithdrawItemRequest[] requests =
        [
            new() { ItemId = 2001, Quantity = 5, RequireHq = false, IncludeSaddleBag = true },
            new() { ItemId = 2001, Quantity = 5, RequireHq = true, IncludeSaddleBag = true },
        ];

        var saddleTasks = StockMateIpcPlanner.BuildSaddleBagTasks(requests, snapshot, DefaultMeta);
        Assert.Equal(5, saddleTasks.Where(t => t.RequireHq).Sum(t => t.QuantityNeeded));
        Assert.Equal(2, saddleTasks.Where(t => !t.RequireHq).Sum(t => t.QuantityNeeded));

        var retainerTasks = StockMateIpcPlanner.BuildRetainerTasks(requests, snapshot, DefaultMeta);
        Assert.Equal(4, retainerTasks.Where(t => t.RequireHq).Sum(t => t.QuantityNeeded));
        Assert.Equal(1, retainerTasks.Where(t => !t.RequireHq).Sum(t => t.QuantityNeeded));
    }

    [Fact]
    public void IpcPlanner_ComputeSatisfiedFromBagDelta_AllocatesHqOnceWithoutDoubleCounting()
    {
        IpcWithdrawItemRequest[] requests =
        [
            new() { ItemId = 2001, Quantity = 5, RequireHq = false, IncludeSaddleBag = true },
            new() { ItemId = 2001, Quantity = 5, RequireHq = true, IncludeSaddleBag = true },
        ];

        var before = new Dictionary<uint, (int Nq, int Hq)> { [2001] = (1, 0) };
        var after = new Dictionary<uint, (int Nq, int Hq)> { [2001] = (3, 6) }; // 实际新增 2 NQ + 6 HQ

        var satisfied = StockMateIpcPlanner.ComputeSatisfiedFromBagDelta(requests, before, after);
        // RequireHq=true 消耗 5 HQ，剩余 1 HQ + 2 NQ = 3 满足 RequireHq=false。
        Assert.Equal(5, satisfied[(2001, true)]);
        Assert.Equal(3, satisfied[(2001, false)]);
    }

    [Fact]
    public void IpcPlanner_EmptyLiveSaddleBagOverride_DoesNotFallBackToStaleSnapshot()
    {
        var t0 = new DateTime(2026, 12, 29, 11, 20, 0, DateTimeKind.Utc);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                new ContainerSnapshot
                {
                    Scope = InventoryScope.SaddleBag,
                    Page = 1,
                    LastScannedAtUtc = t0,
                    Items = [new ItemStackSnapshot { ItemId = 2001, ItemName = "铁锭", Quantity = 10, Slot = 0 }],
                },
            ],
        };

        IpcWithdrawItemRequest[] requests =
        [
            new() { ItemId = 2001, Quantity = 5, RequireHq = false, IncludeSaddleBag = true },
        ];

        var overriddenScopes = new HashSet<InventoryScope> { InventoryScope.SaddleBag };
        var tasks = StockMateIpcPlanner.BuildSaddleBagTasks(
            requests,
            snapshot,
            DefaultMeta,
            liveSaddleOverrides: null,
            liveContext: null,
            liveOverriddenScopes: overriddenScopes);

        Assert.Empty(tasks);
    }

    [Fact]
    public void RecipeRestockPlanner_LargeQuantitiesSaturateWithoutOverflow()
    {
        var t0 = new DateTime(2026, 12, 29, 11, 30, 0, DateTimeKind.Utc);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers =
            [
                new ContainerSnapshot
                {
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    LastScannedAtUtc = t0,
                    Items = [new ItemStackSnapshot { ItemId = 3001, ItemName = "超量矿", Quantity = int.MaxValue - 5, Slot = 0 }],
                },
                new ContainerSnapshot
                {
                    Scope = InventoryScope.Retainer,
                    RetainerKey = "retA",
                    RetainerName = "雇员甲",
                    Page = 1,
                    LastScannedAtUtc = t0,
                    Items = [new ItemStackSnapshot { ItemId = 3001, ItemName = "超量矿", Quantity = 100, Slot = 0 }],
                },
            ],
        };

        var summary = RecipeRestockPlanner.Evaluate(
            recipeId: 1,
            resultItemId: 4001,
            resultName: "成品",
            resultIconId: 0,
            yieldPerCraft: 1,
            craftCount: 999,
            ingredients: [new RecipeIngredientSpec(3001, AmountPerCraft: 1, IsCrystal: false, Depth: 0, RequiredTotalOverride: int.MaxValue)],
            snapshot: snapshot,
            crystalBagCounts: new Dictionary<uint, int>(),
            resolveMetadata: DefaultMeta);

        Assert.Single(summary.Materials);
        Assert.Equal(0, summary.Materials[0].Shortage);
        Assert.Equal(int.MaxValue, summary.TotalCraftableWithAllStock);
    }
}
