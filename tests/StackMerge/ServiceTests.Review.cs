using StockMate.Inventory;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    private static readonly Cell EmptyBag = new(Inventory1, 0, 0, false, 0);
    private static readonly Cell SixInBag = BagHq with { Quantity = 6 };
    private static readonly Command RetrieveFour = new("Move", RetainerHq, BagHq, EmptyBag);
    private static Command LowerCommand(Cell stack) => new("Lower", stack, stack with { Hq = false });
    private static Command ConfirmCommand(Cell stack) => new("Confirm", stack, stack with { Hq = false });
    private static Command MergeNq(Cell hq, int countBefore) => new("Move", hq with { Hq = false },
        BagNq with { Quantity = countBefore + hq.Quantity }, BagNq with { Quantity = countBefore });

    private void AssertActions(params Command[] expected)
    {
        var actual = Commands.Select(c => $"{c.Kind} ID{c.Source.ItemId} {c.Source.RetainerId}:{c.Source.InventoryType}[{c.Source.Slot}]"
            + $" {(c.Source.Hq ? "HQ" : "NQ")}{c.Source.Quantity} → {c.Destination.RetainerId}:{c.Destination.InventoryType}[{c.Destination.Slot}]"
            + $" {(c.Destination.Hq ? "HQ" : "NQ")}{c.Destination.Quantity}");
        Assert.True(expected.SequenceEqual(Commands), $"预期 {expected.Length} 条，实际 {Commands.Count} 条：{string.Join("；", actual)}。"
            + this.service.LastSummaryMessage + string.Join("；", this.service.RemainingDetails));
    }

    private void AssertInvalidated(bool waitingForPrompt, Cell bagStack, bool retrieved)
    {
        var expected = new List<Command>();
        if (retrieved) expected.Add(RetrieveFour);
        if (waitingForPrompt) expected.Add(LowerCommand(bagStack));
        this.AssertActions(expected.ToArray());
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(0, this.service.LoweredStacksCount);
        Assert.Contains(bagStack, Cells);
        Assert.Contains("重新确认", this.service.LastSummaryMessage);
        Assert.Equal(waitingForPrompt ? bagStack : null, Prompt);
        if (waitingForPrompt)
            Assert.Contains(this.service.RemainingDetails, d => d.Contains("降质结果未确认") && d.Contains("取消"));
    }

    private void StartWithWarehouseOpen()
    {
        var request = this.Prepare(SixInBag, BagNq, RetainerHq);
        this.inventory.ActiveRetainerId = Active = 2;
        ShowPrompt = Owned = true;
        this.Start(request);
        Assert.Equal(10, this.service.ConfirmedHqQuantity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void R1_OneReadableFrameOfRefillRevokesTheGrant(bool prompt, bool preserveCount)
    {
        var other = RetainerHq with { Slot = 7, ItemId = 444 };
        this.Start(this.Prepare(RetainerHq, other, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        Assert.Equal(2ul, Active);
        var refill = RetainerHq with { Quantity = 70 };
        if (preserveCount) Cells.Remove(other);
        Cells.Add(refill);
        this.service.Advance();
        var stoppedImmediately = !this.service.IsRunning;
        Cells.Remove(refill);
        if (preserveCount) Cells.Add(other);
        this.Finish();
        this.AssertInvalidated(prompt, BagHq, retrieved: true);
        Assert.True(stoppedImmediately);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("甲") && d.Contains("背包第 1 页第 1 格 4 件"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void R1_IndeterminateReadOrUnrelatedOccupancyCanRecover(bool prompt, bool unrelated)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        var other = RetainerHq with { Slot = 7, ItemId = 444 };
        if (unrelated) Cells.Add(other);
        else Unreadable = InventoryScope.Retainer;
        this.service.Advance();
        this.AssertActions(prompt ? [RetrieveFour, LowerCommand(BagHq)] : [RetrieveFour]);
        Assert.True(this.service.IsRunning);
        Unreadable = null;
        Cells.Remove(other);
        this.AssertComplete(4, 1);
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
    }

    [Theory]
    [InlineData(false, "quantity")]
    [InlineData(true, "quantity")]
    [InlineData(false, "slot")]
    [InlineData(true, "extra")]
    [InlineData(false, "closed")]
    [InlineData(true, "closed")]
    [InlineData(false, "changed-owner")]
    [InlineData(true, "changed-window")]
    [InlineData(false, "unavailable")]
    public void R2_InitiallyOpenSourceCannotBeDroppedDuringBagPhase(bool prompt, string change)
    {
        this.StartWithWarehouseOpen();
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        var before = Cells.ToList();
        switch (change)
        {
            case "quantity": Cells[Cells.IndexOf(RetainerHq)] = RetainerHq with { Quantity = 70 }; break;
            case "slot": Cells[Cells.IndexOf(RetainerHq)] = RetainerHq with { Slot = 8 }; break;
            case "extra": Cells.Add(RetainerHq with { Slot = 6 }); break;
            case "closed": this.inventory.ActiveRetainerId = Active = 0; break;
            case "changed-owner": this.inventory.ActiveRetainerId = Active = 3; break;
            case "changed-window": this.inventory.WarehouseId++; break;
            case "unavailable": this.inventory.Available = false; break;
        }
        this.service.Advance();
        var stoppedImmediately = !this.service.IsRunning;
        Cells.RemoveAll(c => c.Scope == InventoryScope.Retainer);
        Cells.AddRange(before.Where(c => c.Scope == InventoryScope.Retainer));
        this.inventory.ActiveRetainerId = Active = 2;
        this.inventory.WarehouseId = 20;
        this.inventory.Available = true;
        this.Finish();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
        Assert.True(stoppedImmediately);
        Assert.Empty(Visits);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("雇员「甲」 第 1 页第 4 格：4 件"));
    }

    [Theory]
    [InlineData("quantity")]
    [InlineData("window")]
    public void R2_RecheckInitialSourceInsideFinalNativeCallback(string change)
    {
        this.StartWithWarehouseOpen();
        this.AdvanceUntil(() => Prompt != null);
        var reachedCallback = false;
        BeforeConfirm = () =>
        {
            reachedCallback = true;
            if (change == "window") this.inventory.WarehouseId++;
            else Cells[Cells.IndexOf(RetainerHq)] = RetainerHq with { Quantity = 70 };
        };
        this.Finish();
        Assert.True(reachedCallback);
        this.AssertInvalidated(true, SixInBag, retrieved: false);
        Assert.Empty(Visits);
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("before-lower")]
    [InlineData("before-confirm")]
    public void R2_UnchangedInitialSourceAndTemporaryReadFailureCompleteOnce(string phase)
    {
        this.StartWithWarehouseOpen();
        if (phase != "normal")
        {
            if (phase == "before-confirm") this.AdvanceUntil(() => Prompt != null);
            Unreadable = InventoryScope.Retainer;
            this.service.Advance();
            this.AssertActions(phase == "before-confirm" ? [LowerCommand(SixInBag)] : []);
            Assert.True(this.service.IsRunning);
            Unreadable = null;
        }
        this.AssertComplete(10, 2);
        this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), MergeNq(SixInBag, 10),
            RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 16));
        Assert.Equal(BagNq with { Quantity = 20 }, Assert.Single(Cells));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R2_PersistentFourToSeventyInOpenWarehouseStopsBeforeBagAction(bool prompt)
    {
        this.StartWithWarehouseOpen();
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        var seventy = RetainerHq with { Quantity = 70 };
        Cells[Cells.IndexOf(RetainerHq)] = seventy;
        this.Finish();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
        Assert.Contains(seventy, Cells);
        Assert.Empty(Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R1_ThrottleDoesNotHideAReadableRefill(bool prompt)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        var refill = RetainerHq with { Quantity = 70 };
        Cells.Add(refill);
        this.inventory.Throttled = true;
        this.service.TickDuringCooldown();
        var stoppedImmediately = !this.service.IsRunning;
        this.inventory.Throttled = false;
        Cells.Remove(refill);
        this.Finish();
        this.AssertInvalidated(prompt, BagHq, retrieved: true);
        Assert.True(stoppedImmediately);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R2_UnrelatedOpenWarehouseDoesNotBecomeAnAuthorizedSource(bool prompt)
    {
        var request = this.Prepare(SixInBag, BagNq, RetainerHq);
        this.inventory.ActiveRetainerId = Active = 3;
        ShowPrompt = Owned = prompt;
        this.Start(request);
        var other = RetainerHq with { RetainerId = 3, Quantity = 70 };
        Cells.Add(other);
        this.AssertComplete(10, 2);
        var expected = new List<Command> { LowerCommand(SixInBag) };
        if (prompt) expected.Add(ConfirmCommand(SixInBag));
        expected.AddRange([MergeNq(SixInBag, 10), RetrieveFour, LowerCommand(BagHq)]);
        if (prompt) expected.Add(ConfirmCommand(BagHq));
        expected.Add(MergeNq(BagHq, 16));
        this.AssertActions(expected.ToArray());
        Assert.Contains(other, Cells);
        Assert.Equal(new ulong[] { 2 }, Visits);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void R1_ReadableSourceMismatchOutranksAnUnreadableBag(bool preopened, bool prompt)
    {
        if (preopened) this.StartWithWarehouseOpen();
        else
        {
            this.Start(this.Prepare(RetainerHq, BagNq));
            ShowPrompt = Owned = true;
            this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        }
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        var changed = RetainerHq with { Quantity = 70 };
        Cells.Remove(RetainerHq);
        Cells.Add(changed);
        Unreadable = InventoryScope.PlayerBag;
        this.service.Advance();
        var aborted = this.service.Status == StackMergeStatus.Aborted;
        Unreadable = null;
        Cells.Remove(changed);
        if (preopened) Cells.Add(RetainerHq);
        this.Finish();
        this.AssertInvalidated(prompt, preopened ? SixInBag : BagHq, retrieved: !preopened);
        Assert.True(aborted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R2_ReadFailureCannotExtendDeadline(bool prompt)
    {
        this.StartWithWarehouseOpen();
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        Unreadable = InventoryScope.Retainer;
        this.Finish();
        Unreadable = null;
        this.service.Advance();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
        Assert.Contains("超时", this.service.LastSummaryMessage);
        Assert.Empty(Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R2_ReadingOneItemCannotMaskAChangedSecondItemInTheSameWarehouse(bool prompt)
    {
        var second = new Cell(RetainerPage2, 4, 7, true, 43);
        var requests = this.Requests(SixInBag, BagNq, RetainerHq, second, BagNq with { ItemId = 43, Slot = 8 });
        this.inventory.ActiveRetainerId = Active = 2;
        ShowPrompt = Owned = true;
        this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        Cells[Cells.IndexOf(second)] = second with { Quantity = 70 };
        this.service.Advance();
        var stoppedImmediately = !this.service.IsRunning;
        Cells.RemoveAll(c => c.ItemId == 43 && c.RetainerId == 2);
        Cells.Add(second);
        this.Finish();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
        Assert.True(stoppedImmediately);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("甲") && d.Contains("第 2 页第 5 格：7 件"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R1_AChangeDuringCooldownCannotBeHiddenByUnreadableSource(bool preopened)
    {
        if (preopened) this.StartWithWarehouseOpen();
        else
        {
            this.Start(this.Prepare(RetainerHq, BagNq));
            this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        }
        var authorized = preopened ? SixInBag : BagHq;
        var changed = authorized with { Quantity = 70 };
        Cells[Cells.IndexOf(authorized)] = changed;
        Unreadable = InventoryScope.Retainer;
        this.service.TickDuringCooldown();
        var stoppedImmediately = !this.service.IsRunning;
        Cells[Cells.IndexOf(changed)] = authorized;
        Unreadable = null;
        this.Finish();
        this.AssertInvalidated(false, authorized, retrieved: !preopened);
        Assert.True(stoppedImmediately);
    }

    [Fact]
    public void R3_OrdinaryConsolidationFreesOneSlotForAGuardedDeposit()
    {
        var first = new Cell(RetainerPage1, 2, 3, false, 43);
        var second = new Cell(RetainerPage1, 4, 10, false, 43);
        var fillers = Enumerable.Range(0, 175).Where(i => i != 2 && i != 4)
            .Select(i => new Cell(RetainerPage1 + i / 25, i % 25, 999, false, 100));
        var request = this.Prepare([BagHq, BagNq, first, second, ..fillers]);
        var group = StackFragmentationAnalyzer.Analyze(this.inventory.CurrentSnapshot, this.inventory.GetItemMetadata,
            liveContext: this.inventory.GetLiveContext()).MergeableGroups.Single(g => g.ItemId == 43);
        StackMergeItemRequest ordinary = new(43, "同品质", false, 999, RetainerTarget, group.Locations, 1);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        this.StartAll([request with { Target = RetainerTarget }, ordinary]);
        this.AdvanceUntil(() => this.service.CompletedMoves == 2);
        Assert.Equal(174, Cells.Count(c => c.RetainerId == 2));
        this.Finish();
        var merged = second with { Quantity = 13 };
        var stored = first with { ItemId = 42, Quantity = 14 };
        this.AssertActions(LowerCommand(BagHq), MergeNq(BagHq, 10), new("Move", first, merged, second),
            new("Move", BagNq with { Quantity = 14 }, stored, first with { ItemId = 0, Quantity = 0 }));
        Assert.Equal(new ulong[] { 2, 2 }, Visits);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        Assert.Equal(stored, Assert.Single(Cells, c => c.ItemId == 42));
        Assert.Equal(merged, Assert.Single(Cells, c => c.ItemId == 43));
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Empty(this.service.SkippedDetails);
        Assert.Empty(this.service.RemainingDetails);
    }

    [Fact]
    public void R4_SplitIntoTwoReservedNqStacksListsBothAndAllUntouchedSources()
    {
        var b = new Cell(RetainerPage1, 4, 6, true) { RetainerId = 3 };
        var first = BagNq with { Quantity = 997 };
        var second = new Cell(Inventory2, 2, 991, false);
        var request = this.Prepare(RetainerHq, first, second, b);
        IgnoreLower = true;
        this.Start(request with { IncludePlayerBagPartials = false });
        this.AdvanceUntil(() => Commands.Count == 2);
        Assert.True(Cells.Remove(BagHq));
        Cells[Cells.IndexOf(first)] = first with { Quantity = 999 };
        Cells[Cells.IndexOf(second)] = second with { Quantity = 993 };
        this.Finish();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq));
        Assert.Equal(new ulong[] { 2 }, Visits);
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Contains(b, Cells);
        var details = this.service.RemainingDetails;
        Assert.Single(details, d => d.Contains("雇员「甲」 第 1 页第 4 格：4 件"));
        Assert.Single(details, d => d.Contains("第 1 页第 2 格") && d.Contains("999 件"));
        Assert.Single(details, d => d.Contains("第 2 页第 3 格") && d.Contains("993 件"));
        Assert.Single(details, d => d.Contains("雇员「乙」 第 1 页第 5 格：6 件"));
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R2_PreopenedSourceRemainsBoundWhenFirstRowOnlyUsesBag(bool prompt)
    {
        var second = RetainerHq with { ItemId = 43 };
        var requests = this.Requests(SixInBag, BagNq, second, BagNq with { ItemId = 43, Slot = 8 });
        this.inventory.ActiveRetainerId = Active = 2;
        ShowPrompt = Owned = true;
        this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
        if (prompt) this.AdvanceUntil(() => Prompt != null);
        var refill = second with { Quantity = 70 };
        Cells[Cells.IndexOf(second)] = refill;
        this.service.Advance();
        var stopped = !this.service.IsRunning;
        Cells[Cells.IndexOf(refill)] = second;
        this.Finish();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
        Assert.True(stopped);
        Assert.Empty(Visits);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void R1_VisibleHalfOfMoveReceiptCannotHideConflictingStack(bool sourceUnreadable, bool mismatch)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Commands.Count == 1);
        this.AssertActions(RetrieveFour);
        Assert.Equal(0, this.service.CompletedMoves);
        var unexpected = (sourceUnreadable ? BagHq : RetainerHq) with { Quantity = 70 };
        Unreadable = sourceUnreadable ? InventoryScope.Retainer : InventoryScope.PlayerBag;
        if (mismatch)
        {
            if (sourceUnreadable) Cells.Remove(BagHq);
            Cells.Add(unexpected);
        }
        this.service.Advance();
        var stopped = !this.service.IsRunning;
        Unreadable = null;
        if (mismatch)
        {
            Cells.Remove(unexpected);
            if (sourceUnreadable) Cells.Add(BagHq);
            this.Finish();
            this.AssertInvalidated(false, BagHq, retrieved: true);
            Assert.True(stopped);
            Assert.Equal(0, this.service.CompletedMoves);
        }
        else
        {
            Assert.False(stopped);
            Assert.Equal(0, this.service.CompletedMoves);
            this.AssertComplete(4, 1);
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
        }
    }

    private static readonly Cell YBag = new(Inventory1, 0, 5, true, 43);
    private static readonly Cell YTarget = new(RetainerPage1, 1, 10, false, 43) { RetainerId = 3 };
    private static readonly Cell YAfter = YTarget with { Quantity = 15 };
    private static readonly Cell XAfter = RetainerHq with { Hq = false, Quantity = 14 };
    private static readonly Cell VacatedX = new(RetainerPage1, 3, 0, false, 0);
    private static readonly Command DepositY = new("Move", YBag with { Hq = false }, YAfter, YTarget);

    private void StartCapacityCase(int free, bool secondTarget)
    {
        var fillers = Enumerable.Range(0, 175 - free).Where(i => i != 3)
            .Select(i => new Cell(RetainerPage1 + i / 25, i % 25, 999, false, 100));
        var requests = this.Requests([RetainerHq, BagNq, ..fillers, ..secondTarget ? new[] { YTarget, YBag } : Array.Empty<Cell>()]);
        Fill(InventoryScope.PlayerBag, leave: 1);
        Assert.Equal(139, Cells.Count(c => c.Scope == InventoryScope.PlayerBag));
        Assert.Equal(175 - free, Cells.Count(c => c.RetainerId == 2));
        this.inventory.ActiveRetainerId = Active = 2;
        var key = InventoryKeys.AnonymizeId(3);
        var b = new StackMergeTarget(InventoryScope.Retainer, $"ret:{key}", key, "乙");
        this.StartAll(requests.OrderBy(r => r.ItemId).Select(r => r with { Target = r.ItemId == 42 ? RetainerTarget : b }).ToArray());
    }

    [Fact]
    public void R3_VerifiedReleaseOfFullTargetPermitsExactlyOneDepositOnRevisit()
    {
        this.StartCapacityCase(0, true);
        this.AdvanceUntil(() => Active == 3);
        this.AssertActions(LowerCommand(YBag));
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        this.AdvanceUntil(() => this.service.CompletedMoves == 2);
        this.AssertActions(LowerCommand(YBag), DepositY, RetrieveFour);
        Assert.Equal(174, Cells.Count(c => c.RetainerId == 2));
        Assert.Contains(BagHq, Cells);
        Assert.DoesNotContain(RetainerHq, Cells);
        this.Finish();
        this.AssertActions(LowerCommand(YBag), DepositY, RetrieveFour, LowerCommand(BagHq), MergeNq(BagHq, 10),
            new("Move", BagNq with { Quantity = 14 }, XAfter, VacatedX));
        Assert.Equal(new ulong[] { 2, 3, 2 }, Visits);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        this.AssertCapacityCompleted();
    }

    [Fact]
    public void R3_InitiallyFreeTargetNeedsNoRevisit()
    {
        this.StartCapacityCase(1, true);
        this.Finish();
        var initial = new Cell(RetainerPage7, 24, 10, false);
        this.AssertActions(LowerCommand(YBag), new("Move", BagNq, initial, new(RetainerPage7, 24, 0, false, 0)),
            new("Move", RetainerHq, BagHq with { Slot = 1 }, EmptyBag with { Slot = 1 }),
            LowerCommand(BagHq with { Slot = 1 }),
            new("Move", BagHq with { Hq = false, Slot = 1 }, initial with { Quantity = 14 }, initial), DepositY);
        Assert.Equal(new ulong[] { 2, 3 }, Visits);
        Assert.Equal(174, Cells.Count(c => c.RetainerId == 2));
        this.AssertCapacityCompleted();
    }

    private void AssertCapacityCompleted()
    {
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Equal((9, 2, 4), (this.service.LoweredQuantity, this.service.LoweredStacksCount, this.service.CompletedMoves));
        Assert.Equal(14, Assert.Single(Cells, c => c.RetainerId == 2 && c.ItemId == 42 && !c.Hq).Quantity);
        Assert.Contains(YAfter, Cells);
        Assert.DoesNotContain(Cells, c => c.Scope == InventoryScope.PlayerBag && c.ItemId is 42 or 43);
        Assert.Empty(this.service.RemainingDetails);
        Assert.Empty(this.service.SkippedDetails);
        Assert.DoesNotContain("仓库已满", this.service.LastSummaryMessage);
        Assert.DoesNotContain(this.service.RecentLogs, line => line.Contains("仓库已满"));
        Assert.Contains("剩余未核实 0 件", this.service.LastSummaryMessage);
    }

    [Fact]
    public void R3_AnotherVerifiedMergeFreesRoomForEarlierItemWithoutRetryingLower()
    {
        var first = new Cell(RetainerPage1, 2, 3, false, 43);
        var second = new Cell(RetainerPage1, 4, 10, false, 43);
        var fillers = Enumerable.Range(0, 175).Where(i => i != 2 && i != 4)
            .Select(i => new Cell(RetainerPage1 + i / 25, i % 25, 999, false, 100));
        var requests = this.Requests([BagHq, BagNq, YBag with { Slot = 2 }, first, second, ..fillers]);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        this.StartAll(requests.OrderBy(r => r.ItemId).Select(r => r with { Target = RetainerTarget }).ToArray());
        this.AdvanceUntil(() => this.service.CompletedMoves == 2);
        Assert.Equal(174, Cells.Count(c => c.RetainerId == 2));
        this.Finish();
        var y = YBag with { Slot = 2 };
        var merged = second with { Quantity = 13 };
        this.AssertActions(LowerCommand(BagHq), MergeNq(BagHq, 10), LowerCommand(y), new("Move", first, merged, second),
            new("Move", y with { Hq = false }, second with { Quantity = 18 }, merged),
            new("Move", BagNq with { Quantity = 14 }, first with { ItemId = 42, Quantity = 14 }, first with { ItemId = 0, Quantity = 0 }));
        Assert.Equal(new ulong[] { 2, 2 }, Visits);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        Assert.Equal(14, Assert.Single(Cells, c => c.ItemId == 42).Quantity);
        Assert.Equal(18, Assert.Single(Cells, c => c.ItemId == 43).Quantity);
        Assert.Equal(9, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Empty(this.service.SkippedDetails);
        Assert.Empty(this.service.RemainingDetails);
    }

    [Fact]
    public void R3_OnlyActualRemainingAmountIsReportedAfterPartialDeposit()
    {
        var target = new Cell(RetainerPage1, 3, 997, false);
        var fillers = Enumerable.Range(0, 175).Where(i => i != 3)
            .Select(i => new Cell(RetainerPage1 + i / 25, i % 25, 999, false, 100));
        var request = this.Prepare([BagHq, BagNq, target, ..fillers]);
        this.Start(request with { Target = RetainerTarget });
        this.Finish();
        this.AssertActions(LowerCommand(BagHq), MergeNq(BagHq, 10),
            new("Move", BagNq with { Quantity = 14 }, target with { Quantity = 999 }, target));
        Assert.Equal(new ulong[] { 2 }, Visits);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        Assert.Contains(BagNq with { Quantity = 12 }, Cells);
        Assert.Contains(target with { Quantity = 999 }, Cells);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains("剩余 12 个", this.service.LastSummaryMessage);
        Assert.Contains("剩余 12 个", Assert.Single(this.service.SkippedDetails));
        Assert.Contains("背包第 1 页第 2 格 12 件", Assert.Single(this.service.RemainingDetails));
    }

    [Fact]
    public void R3_NoReleasedSpaceStopsAfterOneVisitWithFinalQuantities()
    {
        this.StartCapacityCase(0, false);
        this.Finish();
        this.AssertActions();
        Assert.Equal(new ulong[] { 2 }, Visits);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        Assert.Contains(RetainerHq, Cells);
        Assert.Contains(BagNq, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("甲") && d.Contains("第 1 页第 4 格：4 件"));
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("背包第 1 页第 2 格 10 件"));
        Assert.Contains(this.service.SkippedDetails, d => d.Contains("甲") && d.Contains("仓库已满") && d.Contains("10 个"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void R4_InspectionOnlyDeduplicatesItsOwnSource(bool intoHq, bool extra)
    {
        var b = new Cell(RetainerPage1, 4, 6, true) { RetainerId = 3 };
        var aNext = new Cell(RetainerPage2, 3, 8, true);
        var bNext = new Cell(RetainerPage7, 3, 9, true) { RetainerId = 3 };
        var held = BagHq with { Slot = 5, Quantity = 70 };
        var request = this.Prepare([RetainerHq, BagNq, b, ..intoHq ? new[] { held } : Array.Empty<Cell>(),
            ..extra ? new[] { aNext, bNext } : Array.Empty<Cell>()]);
        if (intoHq) AutoStack = held;
        else IntoNq = true;
        this.Start(request with { IncludePlayerBagPartials = false });
        this.Finish();
        this.AssertActions(intoHq ? [new("Move", RetainerHq, held with { Quantity = 74 }, EmptyBag)]
            : [RetrieveFour, LowerCommand(BagHq)]);
        Assert.Equal(new ulong[] { 2 }, Visits);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(extra ? 27 : 10, this.service.ConfirmedHqQuantity);
        Assert.Equal(intoHq ? 0 : 4, this.service.LoweredQuantity);
        Assert.Contains(intoHq ? held with { Quantity = 74 } : BagNq with { Quantity = 14 }, Cells);
        Assert.DoesNotContain(RetainerHq, Cells);
        var details = this.service.RemainingDetails;
        var expected = new List<string> { "雇员「乙」 第 1 页第 5 格：6 件" };
        Assert.Contains(b, Cells);
        if (extra)
        {
            expected.Add("雇员「甲」 第 2 页第 4 格：8 件");
            expected.Add("雇员「乙」 第 7 页第 4 格：9 件");
            Assert.Contains(aNext, Cells);
            Assert.Contains(bNext, Cells);
        }
        var remaining = details.Where(d => d.Contains("HQ 待核对")).ToArray();
        Assert.True(remaining.Length == expected.Count, $"应有 {expected.Count} 个未取回格位，实际：{string.Join("；", details)}");
        foreach (var location in expected) Assert.Single(remaining, d => d.Contains(location));
        Assert.DoesNotContain(remaining, d => d.Contains("雇员「甲」 第 1 页第 4 格"));
        Assert.Single(details, d => d.Contains("甲") && d.Contains("第 1 页第 4 格") && d.Contains("4 件")
            && d.Contains(intoHq ? "第 1 页第 6 格" : "第 1 页第 2 格") && d.Contains(intoHq ? "74 件" : "14 件"));
        Assert.DoesNotContain(details, d => d.Contains("背包第 1 页第 1 格"));
        Assert.Equal(expected.Count + 1, details.Count);
        Assert.Contains($"剩余未核实 {(extra ? 27 : 10) - (intoHq ? 0 : 4)} 件", this.service.LastSummaryMessage);
        Assert.Single(details, d => intoHq ? d.Contains("第 1 页第 6 格") && d.Contains("74 件")
            : d.Contains("自留堆") && d.Contains("第 1 页第 2 格"));
    }
}
