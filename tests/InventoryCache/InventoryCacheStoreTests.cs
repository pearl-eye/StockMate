using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using StockMate.Inventory;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryCacheStoreTests : IDisposable
{
    private readonly string tempDir;

    public InventoryCacheStoreTests()
    {
        this.tempDir = Path.Combine(Path.GetTempPath(), "StockMate-InventoryCacheTests-" + Guid.NewGuid().ToString("N"));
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
            // 测试目录清理失败不影响断言结果。
        }
    }

    [Fact]
    public async Task Load_EmptyCharactersInPrimary_RecoversBackupAndProtectsBackupOnNextSave()
    {
        var store = new InventoryCacheStore(this.tempDir);
        var validCache = BuildSampleCache("charA", "角色甲", itemId: 5001, quantity: 99);
        Assert.True(await store.SaveAsync(validCache));
        Assert.True(File.Exists(store.BackupPath));

        // 模拟主文件被覆盖为空角色字典，而 .bak 仍保留完整库存。
        await File.WriteAllTextAsync(store.FilePath, """{"Version": 1, "Characters": {}}""");

        var reloadStore = new InventoryCacheStore(this.tempDir);
        var loaded = reloadStore.Load();

        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, reloadStore.LastLoadOutcome);
        Assert.False(reloadStore.PrimaryOnDiskVerifiedValid);
        Assert.True(loaded.Characters.TryGetValue("charA", out var restored));
        Assert.Equal(99, restored!.Containers[0].Items[0].Quantity);

        // 首次恢复后再次保存新数据，不得先把损坏/空主文件复制到 .bak。
        restored.Containers[0] = new ContainerSnapshot
        {
            ContainerKey = InventoryKeys.PlayerBag(1),
            Scope = InventoryScope.PlayerBag,
            Page = 1,
            LastScannedAtUtc = new DateTime(2026, 12, 29, 3, 0, 0, DateTimeKind.Utc),
            HasCollectableMetadata = true,
            Items = [new ItemStackSnapshot { ItemId = 5001, ItemName = "铜矿", Quantity = 120, Slot = 0 }],
        };
        Assert.True(await reloadStore.SaveAsync(loaded));

        // .bak 仍保留原始有效数据（99 个）。
        var bakCheckDir = Path.Combine(this.tempDir, "bak-check");
        Directory.CreateDirectory(bakCheckDir);
        File.Copy(reloadStore.BackupPath, Path.Combine(bakCheckDir, "inventory-cache.json"));
        var bakStore = new InventoryCacheStore(bakCheckDir);
        var bakLoaded = bakStore.Load();
        Assert.Equal(InventoryCacheLoadOutcome.CleanPrimary, bakStore.LastLoadOutcome);
        Assert.Equal(99, bakLoaded.Characters["charA"].Containers[0].Items[0].Quantity);

        // 第二次保存时主文件已验证有效，.bak 才会原子轮转到上一次有效主文件（120 个）。
        restored.Containers[0] = new ContainerSnapshot
        {
            ContainerKey = InventoryKeys.PlayerBag(1),
            Scope = InventoryScope.PlayerBag,
            Page = 1,
            LastScannedAtUtc = new DateTime(2026, 12, 29, 4, 0, 0, DateTimeKind.Utc),
            HasCollectableMetadata = true,
            Items = [new ItemStackSnapshot { ItemId = 5001, ItemName = "铜矿", Quantity = 150, Slot = 0 }],
        };
        Assert.True(await reloadStore.SaveAsync(loaded));

        File.Copy(reloadStore.BackupPath, Path.Combine(bakCheckDir, "inventory-cache.json"), overwrite: true);
        var rotatedBak = new InventoryCacheStore(bakCheckDir).Load();
        Assert.Equal(120, rotatedBak.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Theory]
    [InlineData("Containers", true)]
    [InlineData("Containers", false)]
    [InlineData("Items", true)]
    [InlineData("Items", false)]
    public async Task Load_MissingOrNullArray_DoesNotDiscardInventory(string field, bool missing)
    {
        var store = new InventoryCacheStore(this.tempDir);
        var cache = BuildSampleCache("charA", "角色甲", 5001, 99);
        cache.Characters["charA"].CompletedAchievementIds = [1];
        Assert.True(await store.SaveAsync(cache));
        var originalBackup = await File.ReadAllTextAsync(store.BackupPath);
        var damaged = JsonNode.Parse(await File.ReadAllTextAsync(store.FilePath))!;
        var character = damaged["Characters"]!["charA"]!;
        var parent = field == "Containers" ? character : character["Containers"]![0]!;
        if (missing)
        {
            Assert.True(parent.AsObject().Remove(field));
        }
        else
        {
            parent[field] = null;
        }

        await File.WriteAllTextAsync(store.FilePath, damaged.ToJsonString());
        var reader = new InventoryCacheStore(this.tempDir);
        var restored = reader.Load();
        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, reader.LastLoadOutcome);
        Assert.Equal(99, restored.Characters["charA"].Containers[0].Items[0].Quantity);
        Assert.True(await reader.SaveAsync(restored));
        Assert.Equal(originalBackup, await File.ReadAllTextAsync(store.BackupPath));
    }

    [Fact]
    public async Task Load_ExplicitlyEmptiedPage_DoesNotRestoreOldItems()
    {
        var store = new InventoryCacheStore(this.tempDir);
        var cache = BuildSampleCache("charA", "角色甲", 5001, 99);
        Assert.True(await store.SaveAsync(cache));
        cache.Characters["charA"].Containers[0].Items.Clear();
        Assert.True(await store.SaveAsync(cache));

        var reader = new InventoryCacheStore(this.tempDir);
        var loaded = reader.Load();
        Assert.Equal(InventoryCacheLoadOutcome.CleanPrimary, reader.LastLoadOutcome);
        Assert.Empty(loaded.Characters["charA"].Containers[0].Items);
    }

    [Fact]
    public async Task Load_PartialFieldCorruptionInPrimary_RecoversCleanBackupAndArchivesPrimary()
    {
        var store = new InventoryCacheStore(this.tempDir);
        var validCache = BuildSampleCache("charA", "角色甲", itemId: 6001, quantity: 42);
        Assert.True(await store.SaveAsync(validCache));

        // 模拟主文件语法合法但部分字段类型损坏。
        const string damagedPrimary = """
        {
          "Version": 2,
          "Characters": {
            "charA": {
              "CharacterKey": "charA",
              "CharacterName": "角色甲",
              "Containers": [
                {
                  "ContainerKey": "player-bag-1",
                  "Scope": 0,
                  "Page": 1,
                  "Items": [
                    { "ItemId": 6001, "Quantity": "not-a-number", "IsHq": false, "Slot": 0 }
                  ]
                }
              ]
            }
          }
        }
        """;
        await File.WriteAllTextAsync(store.FilePath, damagedPrimary);

        var reloadStore = new InventoryCacheStore(this.tempDir);
        var loaded = reloadStore.Load();

        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, reloadStore.LastLoadOutcome);
        Assert.Equal(42, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
        Assert.NotEmpty(Directory.GetFiles(this.tempDir, "inventory-cache.json.corrupt-*"));
    }

    [Fact]
    public async Task Load_PartialFieldCorruptionWithoutBackup_SalvagesReadableEntriesAndArchivesOriginal()
    {
        var store = new InventoryCacheStore(this.tempDir);
        const string damagedPrimary = """
        {
          "Version": 2,
          "Characters": {
            "charA": {
              "CharacterKey": "charA",
              "CharacterName": "角色甲",
              "Containers": [
                {
                  "ContainerKey": "player-bag-1",
                  "Scope": 0,
                  "Page": 1,
                  "LastScannedAtUtc": "2026-12-29T01:00:00Z",
                  "HasCollectableMetadata": true,
                  "Items": [
                    { "ItemId": 7001, "ItemName": "铁矿", "Quantity": 33, "IsHq": false, "IsCollectable": false, "Slot": 0 },
                    { "ItemId": "broken", "Quantity": 10, "IsHq": false, "Slot": 1 }
                  ]
                }
              ]
            }
          }
        }
        """;
        await File.WriteAllTextAsync(store.FilePath, damagedPrimary);

        var loaded = store.Load();
        Assert.Equal(InventoryCacheLoadOutcome.SalvagedCorruptPrimary, store.LastLoadOutcome);
        var stack = Assert.Single(loaded.Characters["charA"].Containers[0].Items);
        Assert.Equal(7001u, stack.ItemId);
        Assert.Equal(33, stack.Quantity);
        Assert.NotEmpty(Directory.GetFiles(this.tempDir, "inventory-cache.json.corrupt-*"));
    }

    [Fact]
    public async Task Load_TruncatedPrimary_RecoversValidBackup()
    {
        var store = new InventoryCacheStore(this.tempDir);
        Assert.True(await store.SaveAsync(BuildSampleCache("charA", "角色甲", 8001, 15)));

        await File.WriteAllTextAsync(store.FilePath, """{"Version": 2, "Characters": {"charA": {"Containers": [""");

        var reloadStore = new InventoryCacheStore(this.tempDir);
        var loaded = reloadStore.Load();

        Assert.Equal(InventoryCacheLoadOutcome.RecoveredFromBackup, reloadStore.LastLoadOutcome);
        Assert.Equal(15, loaded.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task Load_BothPrimaryAndBackupCorrupt_ArchivesPrimarySkipsEmptyOverwriteAndSeedsFreshBackupOnValidSave()
    {
        var store = new InventoryCacheStore(this.tempDir);
        await File.WriteAllTextAsync(store.FilePath, "{corrupt primary");
        await File.WriteAllTextAsync(store.BackupPath, "{corrupt backup");

        var loaded = store.Load();
        Assert.Equal(InventoryCacheLoadOutcome.EmptyAfterCorruption, store.LastLoadOutcome);
        Assert.Empty(loaded.Characters);
        Assert.NotEmpty(Directory.GetFiles(this.tempDir, "inventory-cache.json.corrupt-*"));

        // 空缓存写入应被跳过，不破坏现有文件。
        Assert.True(await store.SaveAsync(new InventoryCache()));
        Assert.Equal("{corrupt primary", await File.ReadAllTextAsync(store.FilePath));

        // 写入有效角色数据后，主文件更新且同步补齐一份可读备份。
        Assert.True(await store.SaveAsync(BuildSampleCache("charNew", "新角色", 9010, 7)));
        Assert.True(store.PrimaryOnDiskVerifiedValid);

        var verifyDir = Path.Combine(this.tempDir, "bak-seed-verify");
        Directory.CreateDirectory(verifyDir);
        File.Copy(store.BackupPath, Path.Combine(verifyDir, "inventory-cache.json"));
        var bakStore = new InventoryCacheStore(verifyDir);
        var bakCache = bakStore.Load();
        Assert.Equal(InventoryCacheLoadOutcome.CleanPrimary, bakStore.LastLoadOutcome);
        Assert.Equal(7, bakCache.Characters["charNew"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task Load_LegacyV1WithoutIsCollectable_PreservesDataAndMarksHasCollectableMetadataFalse()
    {
        var store = new InventoryCacheStore(this.tempDir);
        const string legacyV1Json = """
        {
          "Version": 1,
          "Characters": {
            "charLegacy": {
              "CharacterKey": "charLegacy",
              "CharacterName": "旧版角色",
              "UpdatedAtUtc": "2026-10-01T00:00:00Z",
              "Containers": [
                {
                  "ContainerKey": "retainer-ret1-page-1",
                  "Scope": 3,
                  "Page": 1,
                  "RetainerKey": "ret1",
                  "RetainerName": "老雇员",
                  "RetainerOrder": 0,
                  "LastScannedAtUtc": "2026-10-01T00:00:00Z",
                  "Items": [
                    { "ItemId": 9001, "ItemName": "收藏品矿石", "Quantity": 1, "IsHq": false, "Slot": 0 }
                  ]
                },
                {
                  "ContainerKey": "retainer-ret1-page-2",
                  "Scope": 3,
                  "Page": 2,
                  "RetainerKey": "ret1",
                  "RetainerName": "老雇员",
                  "RetainerOrder": 0,
                  "LastScannedAtUtc": "2026-10-01T00:00:00Z",
                  "Items": []
                }
              ],
              "ArmoireScannedAtUtc": "2026-10-01T00:00:00Z",
              "ArmoireCabinetRowIds": [12, 5, 12],
              "UnlockedActionsScannedAtUtc": "2026-10-01T00:00:00Z",
              "UnlockedAchievementItemIds": [300, 100, 300]
            }
          }
        }
        """;
        await File.WriteAllTextAsync(store.FilePath, legacyV1Json);

        var loaded = store.Load();
        Assert.Equal(InventoryCacheLoadOutcome.CleanPrimary, store.LastLoadOutcome);
        var snap = loaded.Characters["charLegacy"];
        Assert.Equal(2, snap.Containers.Count);
        Assert.False(snap.Containers[0].HasCollectableMetadata);
        Assert.True(snap.Containers[1].HasCollectableMetadata);
        Assert.Equal([5u, 12u], snap.ArmoireCabinetRowIds);
        Assert.Equal([100u, 300u], snap.UnlockedAchievementItemIds);

        // 保存升级到 V2 后，尚未重新扫描的旧容器仍保留 HasCollectableMetadata == false。
        Assert.True(await store.SaveAsync(loaded));
        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(InventoryCache.CurrentVersion, reloaded.Version);
        Assert.False(reloaded.Characters["charLegacy"].Containers[0].HasCollectableMetadata);
    }

    [Fact]
    public async Task SaveAsync_ReturnsFalseOnFailureAndPreservesBackup()
    {
        var store = new InventoryCacheStore(this.tempDir);
        Assert.True(await store.SaveAsync(BuildSampleCache("charA", "角色甲", 1001, 10)));

        store.BeforePrimaryReplaceHook = () => throw new IOException("模拟磁盘写入失败");
        var failed = await store.SaveAsync(BuildSampleCache("charA", "角色甲", 1001, 25));
        Assert.False(failed);

        // 原主文件与备份都应保持完整可读（10 个）。
        var reloadStore = new InventoryCacheStore(this.tempDir);
        var reloaded = reloadStore.Load();
        Assert.Equal(InventoryCacheLoadOutcome.CleanPrimary, reloadStore.LastLoadOutcome);
        Assert.Equal(10, reloaded.Characters["charA"].Containers[0].Items[0].Quantity);

        // 故障解除后重试写入成功。
        store.BeforePrimaryReplaceHook = null;
        Assert.True(await store.SaveAsync(BuildSampleCache("charA", "角色甲", 1001, 25)));
        var afterRetry = new InventoryCacheStore(this.tempDir).Load();
        Assert.Equal(25, afterRetry.Characters["charA"].Containers[0].Items[0].Quantity);
    }

    [Fact]
    public async Task SaveDetachedSnapshotAsync_FiveCharacters10150Slots_OffloadsSerializationFromMainThreadAndResistsConcurrentMutation()
    {
        var cache = new InventoryCache();
        var now = new DateTime(2026, 12, 29, 2, 0, 0, DateTimeKind.Utc);

        // 5 个角色 × 58 页 × 35 格 = 10,150 格库存。
        for (var c = 0; c < 5; c++)
        {
            var charKey = $"char{c:D4}";
            var snap = new CharacterInventorySnapshot
            {
                CharacterKey = charKey,
                CharacterName = $"测试角色{c}",
                UpdatedAtUtc = now,
            };

            for (var p = 0; p < 58; p++)
            {
                var scope = p < 4 ? InventoryScope.PlayerBag
                    : p < 6 ? InventoryScope.SaddleBag
                    : p < 8 ? InventoryScope.PremiumSaddleBag
                    : InventoryScope.Retainer;
                var retIdx = (p - 8) / 7;
                var page = scope switch
                {
                    InventoryScope.PlayerBag => p + 1,
                    InventoryScope.SaddleBag => (p - 4) + 1,
                    InventoryScope.PremiumSaddleBag => (p - 6) + 1,
                    _ => ((p - 8) % 7) + 1,
                };
                var retKey = scope == InventoryScope.Retainer ? $"ret{c}_{retIdx:D2}" : null;
                var items = new List<ItemStackSnapshot>(35);
                for (var s = 0; s < 35; s++)
                {
                    items.Add(new ItemStackSnapshot
                    {
                        ItemId = (uint)(10000 + (p * 35) + s),
                        ItemName = $"测试材料_{p}_{s}",
                        Quantity = (s % 99) + 1,
                        IsHq = (s & 1) == 1,
                        IsCollectable = false,
                        Slot = s,
                    });
                }

                snap.Containers.Add(new ContainerSnapshot
                {
                    ContainerKey = scope == InventoryScope.Retainer
                        ? InventoryKeys.RetainerPage(retKey!, page)
                        : scope == InventoryScope.PlayerBag
                            ? InventoryKeys.PlayerBag(page)
                            : InventoryKeys.SaddleBag(scope == InventoryScope.PremiumSaddleBag, page),
                    Scope = scope,
                    Page = page,
                    RetainerKey = retKey,
                    RetainerName = retKey is not null ? $"雇员{retIdx}" : null,
                    RetainerOrder = retKey is not null ? retIdx : null,
                    LastScannedAtUtc = now,
                    HasCollectableMetadata = true,
                    Items = items,
                });
            }

            cache.Characters[charKey] = snap;
        }

        var store = new InventoryCacheStore(this.tempDir);

        // 预热 JIT 后测量主线程开销（仅构建解耦快照并投递后台任务）。
        _ = cache.CreateDetachedSnapshot();
        var sw = Stopwatch.StartNew();
        var detached = cache.CreateDetachedSnapshot();
        var saveTask = store.SaveDetachedSnapshotAsync(detached);
        sw.Stop();

        // 在后台序列化同时并发修改主线程原缓存集合，验证无并发异常且落盘结果一致。
        var char0 = cache.Characters["char0000"];
        for (var m = 0; m < 200; m++)
        {
            char0.Containers[0] = new ContainerSnapshot
            {
                ContainerKey = InventoryKeys.PlayerBag(1),
                Scope = InventoryScope.PlayerBag,
                Page = 1,
                LastScannedAtUtc = now.AddSeconds(m + 1),
                HasCollectableMetadata = true,
                Items = [new ItemStackSnapshot { ItemId = 99999, ItemName = "新物品", Quantity = m + 1, Slot = 0 }],
            };
        }

        Assert.True(await saveTask);
        Assert.True(sw.Elapsed.TotalMilliseconds < 5.0d, $"主线程快照投递耗时过高：{sw.Elapsed.TotalMilliseconds:F2} ms");

        var reloaded = new InventoryCacheStore(this.tempDir).Load();
        var totalReloadedStacks = reloaded.Characters.Values.Sum(ch => ch.Containers.Sum(ct => ct.Items.Count));
        Assert.Equal(10150, totalReloadedStacks);
    }

    private static InventoryCache BuildSampleCache(string charKey, string charName, uint itemId, int quantity)
    {
        var now = new DateTime(2026, 12, 29, 2, 0, 0, DateTimeKind.Utc);
        return new InventoryCache
        {
            Characters = new Dictionary<string, CharacterInventorySnapshot>(StringComparer.Ordinal)
            {
                [charKey] = new CharacterInventorySnapshot
                {
                    CharacterKey = charKey,
                    CharacterName = charName,
                    UpdatedAtUtc = now,
                    Containers =
                    [
                        new ContainerSnapshot
                        {
                            ContainerKey = InventoryKeys.PlayerBag(1),
                            Scope = InventoryScope.PlayerBag,
                            Page = 1,
                            LastScannedAtUtc = now,
                            HasCollectableMetadata = true,
                            Items = [new ItemStackSnapshot { ItemId = itemId, ItemName = "铜矿", Quantity = quantity, Slot = 0 }],
                        },
                    ],
                },
            },
        };
    }
}
