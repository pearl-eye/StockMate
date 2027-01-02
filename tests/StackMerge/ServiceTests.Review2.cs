using StockMate.Inventory;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    private static readonly Cell EightInBag = new(Inventory1, 2, 8, true);
    private static readonly Cell XNq = BagNq with { Quantity = 12 };
    private static readonly Cell YNq = new(Inventory1, 3, 10, false, 43);
    private static readonly Cell YTransit = new(Inventory1, 0, 4, true, 43);
    private static readonly Cell YNormal = new(SaddleBag1, 4, 4, true, 43);
    private static readonly Cell YPremium = new(PremiumSaddleBag1, 4, 4, true, 43);

    private void OpenPromptAfterRetrieval()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        this.AssertActions(RetrieveFour, LowerCommand(BagHq));
        Assert.Equal(BagHq, Prompt);
        Assert.Equal(2ul, Active);
        Assert.False(Pending);
    }

    [Theory]
    [InlineData("unreadable", 0)]
    [InlineData("sorting", 70)]
    [InlineData("unreadable", 70)]
    [InlineData("sorting", 0)]
    [InlineData("ready", 70)]
    [InlineData("ready", 0)]
    public void S1_RestoringBagAfterOneFrameNeverRestoresConfirmation(string retainer, int quantity)
    {
        this.OpenPromptAfterRetrieval();
        this.inventory.Throttled = true;
        if (retainer == "unreadable") Unreadable = InventoryScope.Retainer;
        Sorting = retainer == "sorting";
        Assert.True(Cells.Remove(BagHq));
        var changed = BagHq with { Quantity = quantity };
        if (quantity > 0) Cells.Add(changed);
        this.service.Advance();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq));
        Unreadable = null;
        Sorting = this.inventory.Throttled = false;
        Cells.Remove(changed);
        Cells.Add(BagHq);
        this.Finish();
        this.AssertInvalidated(true, BagHq, retrieved: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S1_LateExactNqReceiptMayBeCreditedWithoutConfirmingOldPrompt(bool sorting)
    {
        this.OpenPromptAfterRetrieval();
        this.inventory.Throttled = true;
        Sorting = sorting;
        if (!sorting) Unreadable = InventoryScope.Retainer;
        Assert.True(Cells.Remove(BagHq));
        this.service.Advance();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq));
        Assert.Equal(0, this.service.LoweredQuantity);
        Sorting = this.inventory.Throttled = false;
        Unreadable = null;
        Prompt = null;
        Cells[Cells.IndexOf(BagNq)] = BagNq with { Quantity = 14 };
        this.Finish();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq));
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Equal(1, this.service.LoweredStacksCount);
        Assert.Equal(14, Assert.Single(Cells).Quantity);
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("sorting")]
    [InlineData("bag")]
    [InlineData("ready")]
    public void S1_OnlyUnavailabilityAllowsRecoveryWithoutDuplicateCommands(string reason)
    {
        this.OpenPromptAfterRetrieval();
        this.inventory.Throttled = true;
        Sorting = reason == "sorting";
        if (reason == "unreadable") Unreadable = InventoryScope.Retainer;
        if (reason == "bag") Unreadable = InventoryScope.PlayerBag;
        this.service.Advance();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq));
        Sorting = this.inventory.Throttled = false;
        Unreadable = null;
        this.AssertComplete(4, 1);
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S1_RetainerSortingDoesNotHideChangedBagBeforeLower(bool cooldown)
    {
        this.StartWithWarehouseOpen();
        Sorting = true;
        var changed = SixInBag with { Quantity = 70 };
        Cells[Cells.IndexOf(SixInBag)] = changed;
        if (cooldown) this.service.TickDuringCooldown(); else this.service.Advance();
        Sorting = false;
        Cells[Cells.IndexOf(changed)] = SixInBag;
        this.Finish();
        this.AssertInvalidated(false, SixInBag, retrieved: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S1_VisibleWarehouseTemporarilyNotReadyDoesNotBlockBagReceipt(bool changed)
    {
        this.OpenPromptAfterRetrieval();
        this.service.Advance();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq));
        Assert.Null(Prompt);
        this.inventory.WarehouseId = 0;
        this.service.Advance();
        Assert.Equal(4, this.service.LoweredQuantity);
        this.inventory.WarehouseId = changed ? 21u : 20u;
        this.Finish();
        if (changed)
        {
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq));
            Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        }
        else
        {
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
            Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S1_RetainerSortingCannotMaskOneReadableMoveEndpoint(bool changed)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => Commands.Count == 1);
        Sorting = true;
        var other = BagHq with { Quantity = 70 };
        if (changed) Cells[Cells.IndexOf(BagHq)] = other;
        this.service.Advance();
        this.AssertActions(RetrieveFour);
        Assert.Equal(0, this.service.CompletedMoves);
        Sorting = false;
        if (changed)
        {
            Cells[Cells.IndexOf(other)] = BagHq;
            this.Finish();
            this.AssertInvalidated(false, BagHq, retrieved: true);
        }
        else
        {
            this.AssertComplete(4, 1);
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), MergeNq(BagHq, 10));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S2A_VisibleSaddleIsCheckedDuringBellPhase(bool callback)
    {
        var requests = this.Requests(SixInBag, XNq, RetainerHq, YNormal, YNq);
        this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
        ShowPrompt = Owned = true;
        if (callback) this.AdvanceUntil(() => Prompt == SixInBag);
        var changed = YNormal with { Quantity = 70 };
        void ShowChangedSaddle()
        {
            SaddleOpen = true;
            Cells[Cells.IndexOf(YNormal)] = changed;
        }
        if (callback) BeforeConfirm = ShowChangedSaddle; else ShowChangedSaddle();
        this.service.Advance();
        Assert.True(SaddleOpen);
        BeforeConfirm = null;
        Cells[Cells.IndexOf(changed)] = YNormal;
        SaddleOpen = false;
        this.Finish();
        this.AssertInvalidated(callback, SixInBag, retrieved: false);
        Assert.Empty(Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S2A_RelatedRetainerOpenedAfterStartCannotBeIgnored(bool callback)
    {
        var request = this.Prepare(SixInBag, XNq, RetainerHq);
        this.Start(request);
        ShowPrompt = Owned = true;
        if (callback) this.AdvanceUntil(() => Prompt == SixInBag);
        var changed = RetainerHq with { Quantity = 70 };
        void ShowChangedWarehouse()
        {
            this.inventory.ActiveRetainerId = Active = 2;
            Cells[Cells.IndexOf(RetainerHq)] = changed;
        }
        if (callback) BeforeConfirm = ShowChangedWarehouse; else ShowChangedWarehouse();
        this.service.Advance();
        Assert.Equal(2ul, Active);
        BeforeConfirm = null;
        Cells[Cells.IndexOf(changed)] = RetainerHq;
        this.Finish();
        this.AssertInvalidated(callback, SixInBag, retrieved: false);
        Assert.Empty(Visits);
    }

    private void StartTwoRows(Cell ySource, params Cell[] extra)
    {
        var requests = this.Requests([SixInBag, XNq, YNq, ySource, ..extra]);
        Assert.Equal(2, requests.Length);
        this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
        ShowPrompt = Owned = true;
        Assert.True(SaddleOpen);
    }

    [Theory]
    [InlineData(false, "before")]
    [InlineData(true, "before")]
    [InlineData(false, "prompt")]
    [InlineData(true, "prompt")]
    [InlineData(false, "callback")]
    [InlineData(true, "callback")]
    [InlineData(false, "persistent")]
    [InlineData(true, "persistent")]
    [InlineData(false, "receipt")]
    [InlineData(true, "receipt")]
    [InlineData(false, "cooldown")]
    [InlineData(true, "cooldown")]
    [InlineData(false, "move")]
    [InlineData(true, "move")]
    public void S2A_OtherRowsSaddleIsCheckedAtEveryDispatchAndReceipt(bool premium, string when)
    {
        var original = premium ? YPremium : YNormal;
        this.StartTwoRows(original);
        var afterConfirm = when is "receipt" or "cooldown" or "move";
        var sent = when is not ("before" or "persistent");
        if (sent) this.AdvanceUntil(() => Prompt == SixInBag);
        if (afterConfirm) this.AdvanceUntil(() => Commands.Count == 2);
        if (when == "cooldown") this.AdvanceUntil(() => this.service.LoweredQuantity == 6);
        if (when == "move") this.AdvanceUntil(() => Commands.Count == 3);
        var changed = original with { Quantity = 70 };
        var callback = false;
        if (when == "callback") BeforeConfirm = () => { callback = true; Cells[Cells.IndexOf(original)] = changed; };
        else Cells[Cells.IndexOf(original)] = changed;
        if (when == "cooldown") this.service.TickDuringCooldown(); else this.service.Advance();
        Assert.Equal(when == "callback", callback);
        BeforeConfirm = null;
        if (when != "persistent") Cells[Cells.IndexOf(changed)] = original;
        this.Finish();
        var expected = new List<Command>();
        if (sent) expected.Add(LowerCommand(SixInBag));
        if (afterConfirm) expected.Add(ConfirmCommand(SixInBag));
        if (when == "move") expected.Add(MergeNq(SixInBag, 12));
        this.AssertActions(expected.ToArray());
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(afterConfirm ? 6 : 0, this.service.LoweredQuantity);
        Assert.Equal(when == "move" ? 1 : 0, this.service.CompletedMoves);
        Assert.Contains(when == "persistent" ? changed : original, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("鞍囊") && d.Contains("第 1 页第 5 格：4 件"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void S2A_OneUnavailableSaddleCannotMaskOtherSaddle(bool premiumChanged, bool prompt)
    {
        var changedSource = premiumChanged ? YPremium : YNormal;
        var other = new Cell(premiumChanged ? SaddleBag2 : PremiumSaddleBag2, 7, 2, true);
        this.StartTwoRows(changedSource, other);
        if (prompt) this.AdvanceUntil(() => Prompt == SixInBag);
        Unreadable = other.Scope;
        var changed = changedSource with { Quantity = 70 };
        Cells[Cells.IndexOf(changedSource)] = changed;
        this.service.Advance();
        Unreadable = null;
        Cells[Cells.IndexOf(changed)] = changedSource;
        this.Finish();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
        Assert.Contains(other, Cells);
        Assert.Contains(changedSource, Cells);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void S2A_UnchangedCrossRowSaddleCompletesAfterRecovery(bool premium, bool temporarilyUnreadable)
    {
        var source = premium ? YPremium : YNormal;
        this.StartTwoRows(source);
        if (temporarilyUnreadable)
        {
            Unreadable = source.Scope;
            this.service.Advance();
            this.AssertActions();
            Unreadable = null;
        }
        this.AssertComplete(10, 2);
        this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), MergeNq(SixInBag, 12),
            new("Move", source, YTransit, EmptyBag), LowerCommand(YTransit), ConfirmCommand(YTransit),
            new("Move", YTransit with { Hq = false }, YNq with { Quantity = 14 }, YNq));
        Assert.Contains(XNq with { Quantity = 18 }, Cells);
        Assert.Contains(YNq with { Quantity = 14 }, Cells);
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("persistent")]
    [InlineData("delayed")]
    [InlineData("unreadable-bag")]
    [InlineData("no-dialog")]
    [InlineData("clean")]
    public void S2B_ResultAndAuthorizationHaveIndependentOutcomes(string when)
    {
        var request = this.Prepare(SixInBag, EightInBag, BagNq, RetainerHq);
        this.inventory.ActiveRetainerId = Active = 2;
        this.Start(request);
        IgnoreLower = when == "delayed";
        ShowPrompt = Owned = when != "no-dialog";
        this.AdvanceUntil(() => Commands.Count == (ShowPrompt ? 2 : 1));
        Assert.Equal(0, this.service.LoweredQuantity);
        var changed = RetainerHq with { Quantity = 70 };
        if (when != "clean") Cells[Cells.IndexOf(RetainerHq)] = changed;
        if (when == "unreadable-bag") Unreadable = InventoryScope.PlayerBag;
        this.service.Advance();
        Unreadable = null;
        if (when is not ("persistent" or "clean")) Cells[Cells.IndexOf(changed)] = RetainerHq;
        if (when == "delayed")
        {
            Assert.Equal(0, this.service.LoweredQuantity);
            Prompt = null;
            IgnoreLower = false;
            Cells[Cells.IndexOf(SixInBag)] = SixInBag with { Hq = false };
        }
        this.Finish();
        if (when == "clean")
        {
            this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), LowerCommand(EightInBag),
                ConfirmCommand(EightInBag), MergeNq(SixInBag, 10), MergeNq(EightInBag, 16), RetrieveFour,
                LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 24));
            Assert.Equal(18, this.service.LoweredQuantity);
            Assert.Equal(StackMergeStatus.Completed, this.service.Status);
            return;
        }
        this.AssertActions(ShowPrompt ? [LowerCommand(SixInBag), ConfirmCommand(SixInBag)] : [LowerCommand(SixInBag)]);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal((18, 6, 1), (this.service.ConfirmedHqQuantity, this.service.LoweredQuantity, this.service.LoweredStacksCount));
        Assert.Contains("剩余未核实 12 件", this.service.LastSummaryMessage);
        Assert.Contains(EightInBag, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("第 1 页第 3 格 8 件"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S2A_ChecksFirstReadableSaddleFrameDuringWindowSwitch(bool premium)
    {
        var source = premium ? YPremium : YNormal;
        var requests = this.Requests(RetainerHq, BagNq, source, YNq);
        this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
        Assert.False(SaddleOpen);
        this.AdvanceUntil(() => SaddleOpen);
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), MergeNq(BagHq, 10));
        var changed = source with { Quantity = 70 };
        Cells[Cells.IndexOf(source)] = changed;
        this.service.Advance();
        Cells[Cells.IndexOf(changed)] = source;
        this.Finish();
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), MergeNq(BagHq, 10));
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains(source, Cells);
        Assert.Equal(new ulong[] { 2 }, Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S2A_ChecksNewWarehouseAndBagOnNavigationFrame(bool bag)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => Active == 2);
        this.AssertActions();
        var source = bag ? BagNq : RetainerHq;
        var changed = source with { Quantity = 70 };
        Cells[Cells.IndexOf(source)] = changed;
        this.service.Advance();
        Cells[Cells.IndexOf(changed)] = source;
        this.Finish();
        this.AssertActions();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(new ulong[] { 2 }, Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S2A_ThirdSourceChangesOnlyDuringCrossContainerMoveReceipt(bool premium)
    {
        var x = new Cell(premium ? SaddleBag2 : PremiumSaddleBag2, 6, 4, true);
        var y = premium ? YPremium : YNormal;
        this.StartAll(this.Requests(x, BagNq, y, YNq).OrderBy(r => r.ItemId).ToArray());
        this.AdvanceUntil(() => Commands.Count == 1);
        var retrieve = new Command("Move", x, BagHq, EmptyBag);
        this.AssertActions(retrieve);
        Assert.Equal(0, this.service.CompletedMoves);
        var changed = y with { Quantity = 70 };
        Cells[Cells.IndexOf(y)] = changed;
        this.service.Advance();
        Cells[Cells.IndexOf(changed)] = y;
        this.Finish();
        this.AssertActions(retrieve);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(1, this.service.CompletedMoves);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains(BagHq, Cells);
        Assert.Contains(y, Cells);
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("once")]
    [InlineData("several")]
    [InlineData("sorting")]
    [InlineData("persistent")]
    [InlineData("reoccupied")]
    [InlineData("shifted")]
    [InlineData("stop")]
    [InlineData("bag-changed")]
    public void S3_OrdinaryMoveRequiresVerifiedCapacityBeforeRevisit(string reading)
    {
        var first = new Cell(RetainerPage1, 2, 3, false, 43);
        var second = new Cell(RetainerPage1, 4, 10, false, 43);
        var full = new Cell(RetainerPage1, 0, 999, false);
        var fillers = Enumerable.Range(0, 175).Where(i => i is not (0 or 2 or 4))
            .Select(i => new Cell(RetainerPage1 + i / 25, i % 25, 999, false, 100));
        var request = this.Prepare([BagHq, BagNq, full, first, second, ..fillers]);
        var group = StackFragmentationAnalyzer.Analyze(this.inventory.CurrentSnapshot, this.inventory.GetItemMetadata,
            liveContext: this.inventory.GetLiveContext()).MergeableGroups.Single(g => g.ItemId == 43);
        StackMergeItemRequest ordinary = new(43, "同品质", false, 999, RetainerTarget, group.Locations, 1);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        this.StartAll([request with { Target = RetainerTarget }, ordinary]);
        this.AdvanceUntil(() => Commands.Count == 3);
        var merged = second with { Quantity = 13 };
        Command[] before = [LowerCommand(BagHq), MergeNq(BagHq, 10), new("Move", first, merged, second)];
        this.AssertActions(before);
        Assert.Equal(1, this.service.CompletedMoves);
        Assert.Equal(2ul, Active);
        if (reading is not ("clean" or "sorting")) Unreadable = InventoryScope.Retainer;
        Sorting = reading == "sorting";
        this.service.Advance();
        Sorting = false;
        if (reading == "several") this.service.Advance();
        if (reading != "persistent") Unreadable = null;
        if (reading != "sorting") Assert.Equal(2, this.service.CompletedMoves);
        Assert.Equal(174, Cells.Count(c => c.RetainerId == 2));
        var replacement = first with { ItemId = 101, Quantity = 1 };
        if (reading is "reoccupied" or "shifted") Cells.Add(replacement);
        if (reading == "shifted") Assert.True(Cells.Remove(new Cell(RetainerPage7, 24, 999, false, 100)));
        if (reading == "bag-changed")
        {
            var current = BagNq with { Quantity = 14 };
            var changed = current with { Quantity = 70 };
            Unreadable = InventoryScope.Retainer;
            Cells[Cells.IndexOf(current)] = changed;
            this.service.Advance();
            Cells[Cells.IndexOf(changed)] = current;
            Unreadable = null;
        }
        if (reading == "stop") this.service.Stop();
        this.Finish();
        Assert.Contains(full, Cells);
        Assert.Equal(merged, Assert.Single(Cells, c => c.ItemId == 43));
        Assert.Equal(4, this.service.LoweredQuantity);
        var pending = BagNq with { Quantity = 14 };
        if (reading is "persistent" or "reoccupied" or "shifted" or "stop" or "bag-changed")
        {
            this.AssertActions(before);
            Assert.Equal(new ulong[] { 2 }, Visits);
            Assert.Equal(2, this.service.CompletedMoves);
            Assert.Equal(reading == "stop" ? StackMergeStatus.Stopped : StackMergeStatus.Aborted, this.service.Status);
            Assert.Contains(pending, Cells);
            Assert.Equal(reading == "reoccupied" ? 175 : 174, Cells.Count(c => c.RetainerId == 2));
            if (reading is "reoccupied" or "shifted") Assert.Contains(replacement, Cells);
            if (reading == "reoccupied")
            {
                Assert.Contains("仓库已满", this.service.LastSummaryMessage);
                Assert.Contains("剩余 14 个", Assert.Single(this.service.SkippedDetails));
            }
            else if (reading is "persistent" or "shifted")
            {
                Assert.Contains("容量未核实", this.service.LastSummaryMessage);
                Assert.Contains(this.service.RemainingDetails, d => d.Contains("容量未核实") && d.Contains("14"));
                this.AssertNoFullWarning();
            }
            else this.AssertNoFullWarning();
            Assert.Contains(this.service.RemainingDetails, d => d.Contains("背包第 1 页第 2 格 14 件"));
            return;
        }
        var stored = first with { ItemId = 42, Quantity = 14 };
        this.AssertActions([..before, new("Move", pending, stored, first with { ItemId = 0, Quantity = 0 })]);
        Assert.Equal(new ulong[] { 2, 2 }, Visits);
        Assert.Equal(3, this.service.CompletedMoves);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        Assert.Contains(stored, Cells);
        Assert.DoesNotContain(Cells, c => c.Scope == InventoryScope.PlayerBag && c.ItemId == 42);
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Empty(this.service.SkippedDetails);
        Assert.Empty(this.service.RemainingDetails);
        this.AssertNoFullWarning();
    }

    [Theory]
    [InlineData("window")]
    [InlineData("owner")]
    [InlineData("closed")]
    [InlineData("delayed")]
    [InlineData("no-dialog")]
    public void S1_WindowLossInvalidatesDispatchButNotAnExactBagReceipt(string loss)
    {
        this.StartWithWarehouseOpen();
        ShowPrompt = Owned = loss != "no-dialog";
        IgnoreLower = loss == "delayed";
        this.AdvanceUntil(() => Commands.Count == (ShowPrompt ? 2 : 1));
        if (loss == "owner") this.inventory.ActiveRetainerId = Active = 3;
        else if (loss == "closed") this.inventory.ActiveRetainerId = Active = 0;
        else this.inventory.WarehouseId++;
        this.service.Advance();
        this.inventory.ActiveRetainerId = Active = 2;
        this.inventory.WarehouseId = 20;
        if (loss == "delayed")
        {
            Assert.Equal(0, this.service.LoweredQuantity);
            Prompt = null;
            IgnoreLower = false;
            Cells[Cells.IndexOf(SixInBag)] = SixInBag with { Hq = false };
        }
        this.Finish();
        this.AssertActions(ShowPrompt ? [LowerCommand(SixInBag), ConfirmCommand(SixInBag)] : [LowerCommand(SixInBag)]);
        Assert.Equal((10, 6, 1), (this.service.ConfirmedHqQuantity, this.service.LoweredQuantity, this.service.LoweredStacksCount));
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Empty(Visits);
        Assert.Contains(RetainerHq, Cells);
        Assert.Contains("剩余未核实 4 件", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("prompt")]
    [InlineData("callback")]
    [InlineData("receipt")]
    [InlineData("cooldown")]
    public void S2A_ClosingAndReopeningRequiredSaddleNeverRestoresAuthorization(string timing)
    {
        this.StartTwoRows(YPremium);
        var confirmed = timing is "receipt" or "cooldown";
        if (timing != "before") this.AdvanceUntil(() => Prompt == SixInBag);
        if (confirmed) this.AdvanceUntil(() => Commands.Count == 2);
        if (timing == "cooldown") this.AdvanceUntil(() => this.service.LoweredQuantity == 6);
        if (timing == "callback") BeforeConfirm = () => SaddleOpen = false;
        else SaddleOpen = false;
        if (timing == "cooldown") this.service.TickDuringCooldown(); else this.service.Advance();
        Assert.False(SaddleOpen);
        SaddleOpen = true;
        BeforeConfirm = null;
        this.Finish();
        if (confirmed) this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag));
        else this.AssertActions(timing == "before" ? [] : [LowerCommand(SixInBag)]);
        Assert.Equal(confirmed ? 6 : 0, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains(YPremium, Cells);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("prompt")]
    [InlineData("callback")]
    [InlineData("recovery")]
    public void S2A_VisibleWarehouseNeedsIdentityBeforeIrreversibleAction(string timing)
    {
        this.Start(this.Prepare(SixInBag, BagNq, RetainerHq));
        ShowPrompt = Owned = true;
        var prompt = timing is "prompt" or "callback";
        if (prompt) this.AdvanceUntil(() => Prompt == SixInBag);
        // 仓库界面已可见，扫描服务还没有对应雇员编号。
        Assert.Equal(0ul, this.inventory.ActiveRetainerId);
        if (timing == "callback") BeforeConfirm = () => Active = 2;
        else Active = 2;
        this.service.Advance();
        Assert.Equal(2ul, Active);
        this.AssertActions(prompt ? [LowerCommand(SixInBag)] : []);
        BeforeConfirm = null;
        this.inventory.ActiveRetainerId = 2;
        if (timing == "recovery")
        {
            this.AssertComplete(10, 2);
            this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), MergeNq(SixInBag, 10), RetrieveFour,
                LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 16));
            return;
        }
        Cells[Cells.IndexOf(RetainerHq)] = RetainerHq with { Quantity = 70 };
        this.Finish();
        this.AssertInvalidated(prompt, SixInBag, retrieved: false);
    }

    [Fact]
    public void S3_ReoccupiedSlotStillAllowsMergingAnotherItemIntoExistingStack()
    {
        var first = new Cell(RetainerPage1, 2, 3, false, 43);
        var second = new Cell(RetainerPage1, 4, 10, false, 43);
        var z = new Cell(Inventory1, 3, 5, true, 44);
        var target = new Cell(RetainerPage1, 5, 10, false, 44);
        var fillers = Enumerable.Range(0, 175).Where(i => i is not (2 or 4 or 5))
            .Select(i => new Cell(RetainerPage1 + i / 25, i % 25, 999, false, 100));
        var requests = this.Requests([BagHq, BagNq, first, second, z, target, ..fillers]);
        var group = StackFragmentationAnalyzer.Analyze(this.inventory.CurrentSnapshot, this.inventory.GetItemMetadata,
            liveContext: this.inventory.GetLiveContext()).MergeableGroups.Single(g => g.ItemId == 43);
        StackMergeItemRequest ordinary = new(43, "同品质", false, 999, RetainerTarget, group.Locations, 1);
        var x = requests.Single(r => r.ItemId == 42) with { Target = RetainerTarget };
        var last = requests.Single(r => r.ItemId == 44) with { Target = RetainerTarget };
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        this.StartAll([x, ordinary, last]);
        this.AdvanceUntil(() => Commands.Count == 4);
        Command[] before = [LowerCommand(BagHq), MergeNq(BagHq, 10), LowerCommand(z),
            new("Move", first, second with { Quantity = 13 }, second)];
        this.AssertActions(before);
        Unreadable = InventoryScope.Retainer;
        this.service.Advance();
        Unreadable = null;
        Assert.Equal(174, Cells.Count(c => c.RetainerId == 2));
        var replacement = first with { ItemId = 101, Quantity = 1 };
        Cells.Add(replacement);
        this.Finish();
        this.AssertActions([..before, new("Move", z with { Hq = false }, target with { Quantity = 15 }, target)]);
        Assert.Equal(9, this.service.LoweredQuantity);
        Assert.Equal(new ulong[] { 2 }, Visits);
        Assert.Equal(175, Cells.Count(c => c.RetainerId == 2));
        Assert.Contains(replacement, Cells);
        Assert.Contains(target with { Quantity = 15 }, Cells);
        Assert.Contains(BagNq with { Quantity = 14 }, Cells);
        Assert.Contains("剩余 14 个", Assert.Single(this.service.SkippedDetails));
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
    }

    [Theory]
    [InlineData("address")]
    [InlineData("id")]
    [InlineData("ownership")]
    public void S1_ReadFailureCannotHideAReplacedPrompt(string change)
    {
        this.OpenPromptAfterRetrieval();
        var address = PromptAddress;
        var id = DialogId;
        Unreadable = InventoryScope.Retainer;
        if (change == "address") PromptAddress++;
        if (change == "id") DialogId++;
        if (change == "ownership") Owned = false;
        this.service.Advance();
        PromptAddress = address;
        DialogId = id;
        Owned = true;
        Unreadable = null;
        this.Finish();
        this.AssertInvalidated(true, BagHq, retrieved: true);
        Assert.Contains("弹窗归属", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void S2A_BagMergeReceiptIsIndependentOfSaddleClosure(bool premium)
    {
        var source = premium ? YPremium : YNormal;
        this.StartTwoRows(source);
        this.AdvanceUntil(() => Commands.Count == 3);
        SaddleOpen = false;
        this.service.Advance();
        SaddleOpen = true;
        this.Finish();
        this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), MergeNq(SixInBag, 12));
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal((6, 1), (this.service.LoweredQuantity, this.service.CompletedMoves));
        Assert.Contains(source, Cells);
        Assert.Contains(XNq with { Quantity = 18 }, Cells);
    }

    private void AssertNoFullWarning()
    {
        Assert.DoesNotContain("仓库已满", this.service.LastSummaryMessage);
        Assert.DoesNotContain(this.service.SkippedDetails.Concat(this.service.RemainingDetails), d => d.Contains("仓库已满"));
    }
}
