using Dalamud.Plugin.Services;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

// 通过真实框架订阅入口推进，只快进计时器，不指定下一步状态。
public sealed partial class StackMergeService
{
    internal void ExpireReceipt() => this.stateEnteredAtUtc = DateTime.UtcNow.AddSeconds(-AutomationTimings.MoveVerifyTimeoutSeconds);

    internal void TickDuringCooldown()
    {
        this.nextMoveReadyAtUtc = DateTime.UtcNow.AddSeconds(AutomationTimings.MoveCooldownSeconds);
        this.framework.Tick();
    }

    internal void Advance()
    {
        this.nextMoveReadyAtUtc = default;
        this.stateEnteredAtUtc = this.stateEnteredAtUtc.AddSeconds(-1);
        this.framework.Tick();
    }
}

public sealed partial class ServiceTests : IDisposable
{
    private static readonly Cell RetainerHq = new(RetainerPage1, 3, 4, true);
    private static readonly Cell BagHq = new(Inventory1, 0, 4, true);
    private static readonly Cell BagNq = new(Inventory1, 1, 10, false);
    private static readonly StackMergeTarget Bag = new(InventoryScope.PlayerBag, "bag", null, "背包");
    private readonly InventoryScanService inventory = new();
    private readonly StackMergeService service;
    private readonly IFramework framework = new();
    private readonly ManualOverrideStore overrides = new();
    private uint? autoProtected;
    private bool isProtected;
    private bool autoBell = true;

    private readonly CancellationTokenSource shutdown = new();
    private readonly IClientState client = new();
    private readonly IPlayerState player = new();
    private UsageExpansionBand? expansion = UsageExpansionBand.Sb4x;
    private const LowerQualityExpansionScope Policy = LowerQualityExpansionScope.LegacyUpTo6x;
    private const StackMergeMode Full = StackMergeMode.FullConsolidate;

    public ServiceTests()
    {
        Reset([]);
        this.service = new(this.framework, new(), new(), this.client, this.player, new(), new(), this.inventory, () => false,
            id => this.isProtected || ManualOverrideEvaluator.IsProtected(this.overrides.Get(id), this.autoProtected == id),
            () => true, new(), () => this.autoBell, _ => this.expansion, this.shutdown.Token);
        this.overrides.Changed += this.service.OnProtectionChanged;
    }

    public void Dispose()
    {
        this.overrides.Changed -= this.service.OnProtectionChanged;
        this.service.Dispose();
        this.shutdown.Dispose();
    }

    private StackMergeItemRequest Prepare(params Cell[] cells) => Assert.Single(this.Requests(cells));

    private StackMergeItemRequest[] Requests(params Cell[] cells)
    {
        Reset(cells);
        var snapshot = this.inventory.CurrentSnapshot;
        snapshot.CharacterKey = this.inventory.ActiveCharacterKey;
        snapshot.UpdatedAtUtc = DateTime.UtcNow;
        snapshot.Containers = cells.GroupBy(c => (c.Scope, c.RetainerId))
            .SelectMany(g => Enumerable.Range(1, InventoryValidityEvaluator.GetExpectedPageCount(g.Key.Scope))
                .Select(page => this.Page(g.Key.Scope, g.Key.RetainerId, page, g.Where(c => c.Page == page)))).ToList();
        if (snapshot.Containers.All(c => c.Scope != InventoryScope.PlayerBag))
        {
            for (var page = 1; page <= 4; page++)
                snapshot.Containers.Add(this.Page(InventoryScope.PlayerBag, 0, page, []));
        }
        var report = StackFragmentationAnalyzer.Analyze(snapshot, this.inventory.GetItemMetadata,
            liveContext: this.inventory.GetLiveContext());
        return report.MixedQualityGroups.Select(group => new StackMergeItemRequest(group.ItemId, group.DisplayName,
            false, group.StackSize, Bag, group.Locations, group.SaveableSlots, LowerQualityToNq: true)).ToArray();
    }

    private ContainerSnapshot Page(InventoryScope scope, ulong owner, int page, IEnumerable<Cell> cells)
    {
        var key = InventoryKeys.AnonymizeId(owner);
        return new()
        {
            Scope = scope, Page = page,
            ContainerKey = scope switch
            {
                InventoryScope.Retainer => InventoryKeys.RetainerPage(key, page),
                InventoryScope.PlayerBag => InventoryKeys.PlayerBag(page),
                _ => InventoryKeys.SaddleBag(scope == InventoryScope.PremiumSaddleBag, page),
            },
            RetainerKey = owner == 0 ? null : key,
            RetainerName = owner == 0 ? null : owner == 2 ? "甲" : "乙",
            LastScannedAtUtc = this.inventory.CurrentSnapshot.UpdatedAtUtc,
            Items = cells.Select(c => new ItemStackSnapshot
            {
                ItemId = c.ItemId, Slot = c.Slot, Quantity = c.Quantity, IsHq = c.Hq, ItemName = "材料",
            }).ToList(),
        };
    }

    private void Start(StackMergeItemRequest request, StackMergeMode mode = Full) => this.StartAll([request], mode);

    private void StartAll(StackMergeItemRequest[] requests, StackMergeMode mode = Full)
    {
        Assert.True(this.service.TryPreviewLowerQuality(mode, requests, Policy, out var confirmation, out var reason), reason);
        Assert.Empty(Commands);
        Assert.True(this.service.TryStartConfirmed(confirmation!, false, out var message), message);
        Assert.True(this.service.IsRunning);
        Assert.Empty(Commands);
    }


    private void AdvanceUntil(Func<bool> ready)
    {
        for (var i = 0; i < 100 && this.service.IsRunning && !ready(); i++) this.service.Advance();
        Assert.True(ready(), this.service.CurrentStepDescription + this.service.LastSummaryMessage);
    }

    private void Finish()
    {
        this.AdvanceUntil(() => !this.service.IsRunning);
        Assert.False(this.inventory.SuspendPassiveRetainerScan);
        var count = Commands.Count;
        this.service.Advance();
        Assert.Equal(count, Commands.Count);
    }

    [Fact]
    public void A_RetainerQuantityGrewAfterConfirmation_NoActions()
    {
        var request = this.Prepare(RetainerHq, BagNq);
        this.Start(request);
        ShowPrompt = true;
        Cells = [RetainerHq with { Quantity = 70 }, BagNq];
        this.Finish();
        Assert.True(Commands.Count == 0, string.Join("\n", Commands));
        Assert.Equal(4, this.service.ConfirmedHqQuantity);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
        Assert.Equal(0, this.service.LoweredStacksCount);
    }

    [Fact]
    public void B_ServerMergedIntoUnauthorizedStack_RequiresInspection()
    {
        var other = BagHq with { Slot = 5, Quantity = 70 };
        var request = this.Prepare(RetainerHq, other, new Cell(RetainerPage1, 2, 10, false));
        AutoStack = other;
        this.Start(request with { Target = RetainerTarget, IncludePlayerBagPartials = false });
        this.Finish();
        var move = Assert.Single(Commands);
        Assert.Equal(("Move", RetainerHq, other with { Quantity = 74 }), (move.Kind, move.Source, move.Destination));
        Assert.Equal(new Cell(Inventory1, 0, 0, false, 0), move.RequestedTarget);
        Assert.Contains(other with { Quantity = 74 }, Cells);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains("检查", this.service.LastSummaryMessage);
        Assert.Contains("中转", this.service.LastSummaryMessage);
    }

    [Fact]
    public void C_NoPrompt_RetrievesAndLowersOnlyConfirmedQuantity()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.Finish();
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Equal(1, this.service.LoweredStacksCount);
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Equal(4, this.service.ConfirmedHqQuantity);
        Assert.Equal(new Command("Move", RetainerHq, BagHq, new(Inventory1, 0, 0, false, 0)), Commands[0]);
        Assert.Equal(new Command("Lower", BagHq, BagHq with { Hq = false }),
            Assert.Single(Commands, c => c.Kind == "Lower"));
        Assert.DoesNotContain(Commands, c => c.Kind == "Confirm");
        Assert.Equal(BagNq with { Quantity = 14 }, Assert.Single(Cells));
    }

    [Fact]
    public void D_FullStackNotAuthorized()
    {
        var full = BagHq with { Slot = 2, Quantity = 999 };
        var request = this.Prepare(full, BagHq, BagNq);
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var confirmation, out var reason), reason);
        var line = Assert.Single(confirmation!.Plan.Lines).Value;
        Assert.Equal((1003, 4, 999), (line.TotalHq, line.PlannedQuantity, line.FullHq));
        Assert.True(this.service.TryStartConfirmed(confirmation, false, out var message), message);
        this.Finish();
        Assert.Equal(BagHq, Assert.Single(Commands, c => c.Kind == "Lower").Source);
        Assert.DoesNotContain(Commands, c => c.Source.Slot == full.Slot || c.Destination.Slot == full.Slot);
        Assert.Contains(full, Cells);
    }

    [Fact]
    public void E_SecondStackChangedAfterFirstCompleted_NoRetry()
    {
        var second = BagHq with { Slot = 2, Quantity = 6 };
        this.Start(this.Prepare(BagHq, second, BagNq));
        this.AdvanceUntil(() => this.service.LoweredStacksCount == 1);
        var changed = second with { Quantity = 70 };
        Cells[Cells.IndexOf(second)] = changed;
        this.Finish();
        Assert.Equal(BagHq, Assert.Single(Commands, c => c.Kind == "Lower").Source);
        Assert.Contains(changed, Cells);
        Assert.Equal(10, this.service.ConfirmedHqQuantity);
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
        Assert.Contains("已", this.service.LastSummaryMessage);
        Assert.Contains("剩余", this.service.LastSummaryMessage);
    }

    [Fact]
    public void ProtectionEnabledDuringTask_PreventsDowngrade()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        this.isProtected = true;
        this.Finish();
        Assert.Empty(Commands);
    }
}
