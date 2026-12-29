using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed class OrganizationBoundaryTests
{
    private const string Bag = "";
    private const string Normal = SaddleBagKey;
    private const string Premium = PremiumSaddleBagKey;
    private const string A = "retainer-a";
    private const string B = "retainer-b";

    [Fact]
    public void CrossSaddleBagDuplicateUniqueItems_DrainFirstCopyBeforeWithdrawingSecond()
    {
        // 普通鞍囊与高级鞍囊共用窗口：两份同款珍稀物品分别目标雇员 A 与雇员 B，应先存入第一份再取出第二份。
        const uint uniqueItemId = 9001;
        var game = new UniquePairGame();
        game.Put(Normal, 0, uniqueItemId, 1);
        game.Put(Premium, 0, uniqueItemId, 1);

        OrganizationMoveEntry[] entries =
        [
            new()
            {
                EntryKey = "e1",
                ItemId = uniqueItemId,
                DisplayName = "珍稀戒指",
                IconId = 0,
                IsHq = false,
                TotalQuantity = 1,
                SourceSlotCount = 1,
                SourceSlots = [(1, 0, 1)],
                StackSize = 1,
                IsUnique = true,
                SourceScope = InventoryScope.SaddleBag,
                SourceRetainerKey = Normal,
                SourceName = "陆行鸟鞍囊",
                MatchedRuleId = "r1",
                MatchedRuleName = "规则1",
                TargetScope = InventoryScope.Retainer,
                TargetRetainerKey = A,
                TargetRetainerName = "雇员A",
                RuleCandidateRetainerKeys = [A],
                Effect = OrganizationMoveEffect.UseEmptySlot,
                EstimatedNewTargetSlots = 1,
            },
            new()
            {
                EntryKey = "e2",
                ItemId = uniqueItemId,
                DisplayName = "珍稀戒指",
                IconId = 0,
                IsHq = false,
                TotalQuantity = 1,
                SourceSlotCount = 1,
                SourceSlots = [(1, 0, 1)],
                StackSize = 1,
                IsUnique = true,
                SourceScope = InventoryScope.PremiumSaddleBag,
                SourceRetainerKey = Premium,
                SourceName = "高级陆行鸟鞍囊",
                MatchedRuleId = "r2",
                MatchedRuleName = "规则2",
                TargetScope = InventoryScope.Retainer,
                TargetRetainerKey = B,
                TargetRetainerName = "雇员B",
                RuleCandidateRetainerKeys = [B],
                Effect = OrganizationMoveEffect.UseEmptySlot,
                EstimatedNewTargetSlots = 1,
            },
        ];

        var result = game.Run(entries);
        Assert.Equal(OrganizationExecStatus.Completed, result.Status);
        Assert.Equal(2, result.Completed);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, game.CountItem(A, uniqueItemId));
        Assert.Equal(1, game.CountItem(B, uniqueItemId));
        Assert.Equal(0, game.CountItem(Normal, uniqueItemId));
        Assert.Equal(0, game.CountItem(Premium, uniqueItemId));
    }

    [Fact]
    public void OrganizationTransferHasRoom_RejectsNqAndHqCopiesOfSameUniqueItem()
    {
        const uint uniqueId = 9010;
        var nqEntry = new OrganizationMoveEntry
        {
            EntryKey = "e-nq",
            ItemId = uniqueId,
            DisplayName = "珍稀饰品",
            IconId = 0,
            IsHq = false,
            TotalQuantity = 1,
            SourceSlotCount = 1,
            SourceSlots = [(1, 0, 1)],
            StackSize = 1,
            IsUnique = true,
            SourceScope = InventoryScope.Retainer,
            SourceRetainerKey = A,
            SourceName = "雇员A",
            MatchedRuleId = "r1",
            MatchedRuleName = "规则1",
            TargetScope = InventoryScope.Retainer,
            TargetRetainerKey = B,
            TargetRetainerName = "雇员B",
            RuleCandidateRetainerKeys = [B],
            Effect = OrganizationMoveEffect.UseEmptySlot,
            EstimatedNewTargetSlots = 1,
        };
        var hqEntry = new OrganizationMoveEntry
        {
            EntryKey = "e-hq",
            ItemId = uniqueId,
            DisplayName = "珍稀饰品",
            IconId = 0,
            IsHq = true,
            TotalQuantity = 1,
            SourceSlotCount = 1,
            SourceSlots = [(1, 1, 1)],
            StackSize = 1,
            IsUnique = true,
            SourceScope = InventoryScope.Retainer,
            SourceRetainerKey = A,
            SourceName = "雇员A",
            MatchedRuleId = "r1",
            MatchedRuleName = "规则1",
            TargetScope = InventoryScope.Retainer,
            TargetRetainerKey = B,
            TargetRetainerName = "雇员B",
            RuleCandidateRetainerKeys = [B],
            Effect = OrganizationMoveEffect.UseEmptySlot,
            EstimatedNewTargetSlots = 1,
        };

        var nqRoute = new OrganizationTransfer(nqEntry);
        nqRoute.Transit[(1, 0)] = 1;
        var hqRoute = new OrganizationTransfer(hqEntry);

        var destination = new[]
        {
            new OrganizationSlot(new LiveSlotSpec(0, 1, 0, 0), 0, false, false),
            new OrganizationSlot(new LiveSlotSpec(0, 1, 1, 0), 0, false, false),
        };

        var hasRoom = hqRoute.HasRoom(destination, [nqRoute, hqRoute], extra: 1, out var reason);
        Assert.False(hasRoom);
        Assert.Contains("珍稀", reason);
    }

    [Fact]
    public void NormalizeRule_PreservesBroadBundleSelectionsAndMigratesLegacyOnlyRules()
    {
        // 同时含 Remaining 大类（无子项）与旧 Meals 时，不得缩窄为仅 Meals。
        var broadRemaining = new RetainerOrganizationRule
        {
            Name = "全部剩余",
            RuleVersion = 1,
            MaterialCategories = [MaterialCategoryGroup.Remaining, MaterialCategoryGroup.Meals],
            UiCategoryIds = [61u, 63u],
        };
        var normalizedBroad = RetainerOrganizationRule.Normalize(broadRemaining, new HashSet<string>(StringComparer.Ordinal));
        Assert.Contains(MaterialCategoryGroup.Remaining, normalizedBroad.MaterialCategories);
        Assert.Empty(normalizedBroad.RemainingSubCategoryIds);
        Assert.Empty(normalizedBroad.RemainingSpecialSubtypes);

        // 含 Housing 大类（无子项）与旧家具 UiCategoryId 时，不得缩窄为单一家具子类。
        var broadHousing = new RetainerOrganizationRule
        {
            Name = "全部家具",
            RuleVersion = 1,
            MaterialCategories = [MaterialCategoryGroup.Housing],
            UiCategoryIds = [65u],
        };
        var normalizedHousing = RetainerOrganizationRule.Normalize(broadHousing, new HashSet<string>(StringComparer.Ordinal));
        Assert.Contains(MaterialCategoryGroup.Housing, normalizedHousing.MaterialCategories);
        Assert.Empty(normalizedHousing.HousingSubCategoryIds);

        // 仅含旧 Meals（不含 Remaining）时，应正常迁移为 Remaining + Meals 子类。
        var legacyMealsOnly = new RetainerOrganizationRule
        {
            Name = "仅食物",
            RuleVersion = 1,
            MaterialCategories = [MaterialCategoryGroup.Meals],
        };
        var normalizedMeals = RetainerOrganizationRule.Normalize(legacyMealsOnly, new HashSet<string>(StringComparer.Ordinal));
        Assert.Contains(MaterialCategoryGroup.Remaining, normalizedMeals.MaterialCategories);
        Assert.Contains(46u, normalizedMeals.RemainingSubCategoryIds);
    }

    [Fact]
    public void UnnormalizedRuleNegativeLevelsAndNonFiniteDifficulty_DoNotWrapOrFalseReject()
    {
        var rule = new RetainerOrganizationRule
        {
            Enabled = true,
            RuleVersion = RetainerOrganizationRule.CurrentRuleVersion,
            IncludeCraftingMaterials = true,
            MinItemLevel = -5,
            MaxItemLevel = 999,
            MinDifficultyScore = double.NaN,
            MaxDifficultyScore = double.PositiveInfinity,
        };

        var fact = new OrganizationItemFact(
            ItemId: 5001,
            DisplayName: "铁矿",
            IconId: 0,
            StackSize: 999,
            UiCategoryId: 48u,
            IsMaterialInScope: true,
            Usage: MaterialUsageSummary.Empty,
            EffectiveSources: [],
            EffectiveVerdict: RuleVerdict.LowDifficulty,
            IsWhitelisted: false,
            WhitelistNote: string.Empty,
            DifficultyScore: null,
            ItemLevel: 10u);

        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, fact));
        Assert.True(rule.MatchesDifficulty(RuleVerdict.LowDifficulty, null));
    }

    [Fact]
    public void StoreAddRuleAndNormalizeDictionary_RejectBlankKeyNormalizeTemplateAndMergeTrimCollisions()
    {
        var store = new RetainerOrganizationStore();
        Assert.Throws<ArgumentException>(() => store.AddRule("   "));

        var rawTemplate = new RetainerOrganizationRule
        {
            RuleId = "dup-id",
            Name = "  模板规则  ",
            MinItemLevel = 600,
            MaxItemLevel = 500, // 反序，应自动交换
            MinDifficultyScore = -2, // 负数，应清除
            TargetItemIds = [0, 5, 2500], // 0 和水晶 5 应被过滤
            AssignedRetainerKeys = [" retA ", "retA"],
        };
        var first = store.AddRule(" char1 ", rawTemplate);
        var second = store.AddRule("char1", rawTemplate);

        Assert.Equal(500, first.MinItemLevel);
        Assert.Equal(600, first.MaxItemLevel);
        Assert.Null(first.MinDifficultyScore);
        Assert.Equal([2500u], first.TargetItemIds);
        Assert.Equal(["retA"], first.AssignedRetainerKeys);
        // 第二条同模板规则不得重复 RuleId；允许与首条规则共享同一雇员，单条规则内仍自动去重
        Assert.NotEqual(first.RuleId, second.RuleId);
        Assert.Equal(["retA"], second.AssignedRetainerKeys);

        // NormalizeDictionary 遇到 Trim 后碰撞的键时必须合并而非覆盖，且维持 RuleId 唯一性与单条规则内雇员去重。
        var colliding = new Dictionary<string, List<RetainerOrganizationRule>>(StringComparer.Ordinal)
        {
            ["charA"] = [new RetainerOrganizationRule { RuleId = "same", Name = "一", AssignedRetainerKeys = ["retA"] }],
            [" charA "] = [new RetainerOrganizationRule { RuleId = "same", Name = "二", AssignedRetainerKeys = ["retA", "retB", "retA"] }],
        };
        var normalized = RetainerOrganizationStore.NormalizeDictionary(colliding);
        Assert.Single(normalized);
        Assert.Equal(2, normalized["charA"].Count);
        Assert.NotEqual(normalized["charA"][0].RuleId, normalized["charA"][1].RuleId);
        Assert.Equal(["retA"], normalized["charA"][0].AssignedRetainerKeys);
        Assert.Equal(["retA", "retB"], normalized["charA"][1].AssignedRetainerKeys);
    }

    [Fact]
    public void InventoryTransferPlanner_RejectsEmptyDestinationStorageKey()
    {
        var session = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = "charA",
            Containers = Enumerable.Range(1, 4).Select(p => new ContainerSnapshot
            {
                ContainerKey = $"bag:{p}",
                Scope = InventoryScope.PlayerBag,
                Page = p,
                LastScannedAtUtc = session,
                HasCollectableMetadata = true,
                Items = p == 1 ? [new ItemStackSnapshot { ItemId = 2001, ItemName = "铜矿", Quantity = 10, Slot = 0 }] : [],
            }).ToList(),
        };

        var bogusTarget = new OrganizationStorageTarget(
            StorageKey: "",
            Scope: InventoryScope.Retainer,
            Name: "空键",
            SortOrder: 0,
            IsAvailable: true,
            MaxSlots: RetainerMaxSlots,
            CachedItemCount: 1,
            LastScannedAtUtc: session,
            IsScannedThisSession: true,
            Comment: string.Empty);

        var fact = new OrganizationItemFact(2001, "铜矿", 0, 999, 48u, true, MaterialUsageSummary.Empty, [], RuleVerdict.LowDifficulty, false, string.Empty);
        var selection = new InventoryTransferSelection(
            InventoryScope.PlayerBag,
            RetainerKey: null,
            SourceName: "背包",
            Item: fact,
            IsHq: false,
            IsProtected: false,
            Quantity: 10,
            Slots: [(1, 0, 10)]);

        var plan = InventoryTransferPlanner.Build(
            snapshot,
            session,
            new OrganizationPlanningContext(PlayerBagReady: true, ArmoryReady: true),
            [bogusTarget],
            bogusTarget,
            [selection]);

        Assert.Empty(plan.Moves);
        Assert.Single(plan.Lines);
        Assert.NotEmpty(plan.Lines[0].Reason);
    }

    [Fact]
    public void RetainerSwapPlanner_DetectsUniqueConflictWithTargetEquippedOrMarketItems()
    {
        var itemsA = new[]
        {
            new SwapItemSnapshot(10000, 1, 0, 8001, "珍稀主手", false, 1, IsUnique: true),
            new SwapItemSnapshot(10000, 1, 1, 8002, "普通材料", false, 50, IsUnique: false),
        };
        var itemsB = new[]
        {
            new SwapItemSnapshot(10000, 1, 0, 8003, "珍稀副手", false, 1, IsUnique: true),
        };

        // 雇员 B 装备栏/市场出售栏持有 8001，雇员 A 装备栏持有 8003。
        var preview = RetainerSwapPlanner.BuildPreview(
            A, "雇员A", string.Empty, itemsA,
            B, "雇员B", string.Empty, itemsB,
            playerHeldUniqueLocations: new Dictionary<uint, string>(),
            playerBagEmptySlots: 10,
            swapComments: false,
            retainerAOtherHeldUniqueIds: new HashSet<uint> { 8003 },
            retainerBOtherHeldUniqueIds: new HashSet<uint> { 8001 });

        Assert.True(preview.CanExecute);
        Assert.Equal(1, preview.MovableSlotsA); // 仅 8002 可移
        Assert.Equal(1, preview.SkippedSlotsA); // 8001 因 B 装备/市场冲突跳过
        Assert.Equal(0, preview.MovableSlotsB); // 8003 因 A 装备冲突跳过
        Assert.Equal(1, preview.SkippedSlotsB);
        Assert.Contains(8001u, preview.SkippedUniqueItemIds);
        Assert.Contains(8003u, preview.SkippedUniqueItemIds);
        Assert.Equal(2, preview.Conflicts.Count);
    }

    private sealed class UniquePairGame : IOrganizationRuntime
    {
        private readonly Dictionary<string, OrganizationSlot[]> storage = new(StringComparer.Ordinal);
        private string currentWindow = string.Empty;

        public UniquePairGame()
        {
            this.storage[Bag] = MakeEmpty(140, 1);
            this.storage[Normal] = MakeEmpty(70, 2);
            this.storage[Premium] = MakeEmpty(70, 3);
            this.storage[A] = MakeEmpty(175, 4);
            this.storage[B] = MakeEmpty(175, 5);
        }

        public bool Pending => false;

        public void Put(string key, int slotIndex, uint itemId, int qty)
        {
            var s = this.storage[key][slotIndex];
            this.storage[key][slotIndex] = new OrganizationSlot(s.Spec with { Quantity = qty }, itemId, false, false);
        }

        public int CountItem(string key, uint itemId)
            => this.storage[key].Where(s => s.ItemId == itemId).Sum(s => s.Spec.Quantity);

        public string Name(string key) => key switch
        {
            Bag => "背包",
            Normal => "陆行鸟鞍囊",
            Premium => "高级陆行鸟鞍囊",
            _ => key,
        };

        public bool Check(out string reason) { reason = string.Empty; return true; }
        public bool Extend(string key, out string reason) { reason = string.Empty; return true; }
        public bool CanWithdrawTo(string target, bool fromSaddle, out string reason) { reason = string.Empty; return true; }
        public bool CanCarryUnique(uint itemId, out string location)
        {
            if (this.storage[Bag].Any(s => s.ItemId == itemId))
            {
                location = "背包";
                return false;
            }

            location = string.Empty;
            return true;
        }

        public bool CanReceiveUnique(string target, uint itemId, out string reason) { reason = string.Empty; return true; }
        public bool Ensure(string key, DateTime now, out string step, out string error)
        {
            this.currentWindow = key;
            step = key;
            error = string.Empty;
            return true;
        }

        public bool Restore(DateTime now, out string step, out string error)
        {
            this.currentWindow = string.Empty;
            step = string.Empty;
            error = string.Empty;
            return true;
        }

        public bool Read(string key, out OrganizationSlot[] slots)
        {
            slots = [.. this.storage[key]];
            return true;
        }

        public bool Move(OrganizationMoveEntry item, LiveSlotSpec source, LiveSlotSpec destination, out int code)
        {
            code = 0;
            var srcKey = this.KeyForContainer(source.ContainerKey);
            var dstKey = this.KeyForContainer(destination.ContainerKey);
            var srcArr = this.storage[srcKey];
            var dstArr = this.storage[dstKey];
            var srcIdx = Array.FindIndex(srcArr, s => s.Spec.ContainerKey == source.ContainerKey && s.Spec.Page == source.Page && s.Spec.Slot == source.Slot);
            var dstIdx = Array.FindIndex(dstArr, s => s.Spec.ContainerKey == destination.ContainerKey && s.Spec.Page == destination.Page && s.Spec.Slot == destination.Slot);
            var moved = (int)Math.Min(srcArr[srcIdx].Spec.Quantity, (long)item.StackSize - dstArr[dstIdx].Spec.Quantity);
            var nextSrcQty = srcArr[srcIdx].Spec.Quantity - moved;
            var nextDstQty = dstArr[dstIdx].Spec.Quantity + moved;
            srcArr[srcIdx] = new OrganizationSlot(srcArr[srcIdx].Spec with { Quantity = nextSrcQty }, nextSrcQty == 0 ? 0u : item.ItemId, false, false);
            dstArr[dstIdx] = new OrganizationSlot(dstArr[dstIdx].Spec with { Quantity = nextDstQty }, item.ItemId, false, false);
            return true;
        }

        public bool Capture(string key) => true;
        public bool Sort(string key) => true;
        public bool SortFinished(string key) => true;

        public OrganizationExecution Run(IReadOnlyList<OrganizationMoveEntry> entries)
        {
            var now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
            var exec = new OrganizationExecution(this, entries, autoSort: false, now);
            for (var i = 0; i < 200 && exec.Status == OrganizationExecStatus.Running; i++)
            {
                now = now.AddMilliseconds(400);
                exec.Tick(now, CancellationToken.None);
            }

            return exec;
        }

        private string KeyForContainer(int containerKey) => containerKey switch
        {
            1 => Bag,
            2 => Normal,
            3 => Premium,
            4 => A,
            5 => B,
            _ => throw new InvalidOperationException(),
        };

        private static OrganizationSlot[] MakeEmpty(int count, int containerKey)
        {
            var arr = new OrganizationSlot[count];
            for (var i = 0; i < count; i++)
            {
                arr[i] = new OrganizationSlot(new LiveSlotSpec(containerKey, (i / 35) + 1, i % 35, 0), 0, false, false);
            }

            return arr;
        }
    }
}
