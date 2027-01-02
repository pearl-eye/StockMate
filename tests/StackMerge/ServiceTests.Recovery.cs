using StockMate.Inventory;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    [Theory]
    [InlineData(Inventory1)]
    [InlineData(SaddleBag2)]
    [InlineData(RetainerPage1)]
    public void ActiveSourceChangedDuringHold_InvalidatesTicketBeforeStart(FFXIVClientStructs.FFXIV.Client.Game.InventoryType type)
    {
        var stack = new Cell(type, 3, 4, true);
        var request = this.Prepare(stack, BagNq);
        if (type == RetainerPage1) Active = this.inventory.ActiveRetainerId = 2;
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var ticket, out var reason), reason);
        Cells[Cells.IndexOf(stack)] = stack with { Quantity = 70 };
        Assert.False(this.service.TryStartConfirmed(ticket!, false, out reason));
        Assert.False(ticket!.IsOpen);
        Assert.NotEmpty(reason);
        Assert.False(this.service.IsRunning);
        Assert.Empty(Commands);
    }

    [Fact]
    public void StopDuringNativeMove_VerifiesReceiptAndIdentifiesSlot()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        DuringMove = this.service.Stop;
        this.Finish();
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Equal(StackMergeStatus.Stopped, this.service.Status);
        Assert.Equal(1, this.service.CompletedMoves);
        Assert.Contains(this.service.RemainingDetails, row => row.Contains("背包第 1 页第 1 格") && row.Contains("甲"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedNativeActionIsNeverRepeated(bool confirm)
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = confirm;
        RejectAction = true;
        this.Finish();
        Assert.Equal(confirm ? new[] { "Lower", "Confirm" } : new[] { "Lower" }, Commands.Select(c => c.Kind));
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains(BagHq, Cells);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void ProtectedWhilePromptPending_NoConfirmationAfterProtectionIsRemoved()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        this.isProtected = Pending = true;
        this.service.Advance();
        this.isProtected = Pending = false;
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Contains(BagHq, Cells);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("unload")]
    [InlineData("protected")]
    [InlineData("replaced")]
    [InlineData("address")]
    [InlineData("changed")]
    public void ChangedWhileGameCheckboxIsBeingSet_NoYesCallback(string change)
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        BeforeConfirm = () =>
        {
            switch (change)
            {
                case "stop": this.service.Stop(); break;
                case "unload": this.shutdown.Cancel(); break;
                case "protected": this.isProtected = true; break;
                case "replaced": this.service.OnLowerPromptChanged(); break;
                case "address": PromptAddress++; break;
                case "changed": Cells[0] = BagHq with { Quantity = 70 }; break;
            }
        };
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(change == "changed" ? 70 : 4, Assert.Single(Cells, c => c.Hq).Quantity);
    }

    [Theory]
    [InlineData("warehouse")]
    [InlineData("removed")]
    [InlineData("unknown")]
    public void RetainerIdentityMustRemainAvailableAfterTransfer(string change)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        if (change == "warehouse") this.inventory.WarehouseId++;
        if (change == "removed") this.inventory.Available = false;
        if (change == "unknown") this.inventory.Identified = false;
        this.Finish();
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains(BagHq, Cells);
    }

    [Theory]
    [InlineData("historical")]
    [InlineData("missing")]
    [InlineData("fallback")]
    [InlineData("unknown")]
    [InlineData("metadata")]
    [InlineData("knowledge")]
    public void UnverifiedSourceProducesNoExecutableTicket(string defect)
    {
        var request = this.Prepare(RetainerHq, BagNq);
        var page = this.inventory.CurrentSnapshot.Containers.First(p => p.Scope == InventoryScope.Retainer);
        if (defect == "historical") page.LastScannedAtUtc = this.inventory.SessionStartedAtUtc.AddMinutes(-1);
        if (defect == "missing") this.inventory.CurrentSnapshot.Containers.Remove(page);
        if (defect == "fallback") this.inventory.RetainerVerified = false;
        if (defect == "unknown") this.inventory.Identified = false;
        if (defect == "metadata") page.HasCollectableMetadata = false;
        if (defect == "knowledge") this.expansion = null;
        Assert.False(this.service.TryPreviewLowerQuality(Full, [request], LowerQualityExpansionScope.AllExpansions, out var ticket, out var reason));
        Assert.Null(ticket);
        Assert.NotEmpty(reason);
        Assert.Empty(Commands);
    }

    [Fact]
    public void SaddleToRetainerRequiresWayBackForAutoDeposit()
    {
        var target = new Cell(RetainerPage1, 0, 10, false);
        var request = this.Prepare(new Cell(SaddleBag1, 0, 4, true), target) with { Target = RetainerTarget };
        this.autoBell = false;
        Assert.False(this.service.TryPreviewLowerQuality(Full, [request], Policy, out _, out var why));
        Assert.Contains("传唤铃", why);
        Assert.Empty(Commands);
        this.Start(request, StackMergeMode.RetrieveToBagOnly);
        this.AssertComplete(4, 1);
        Assert.Contains(BagHq with { Hq = false }, Cells);
    }

    [Fact]
    public void ZoneChangeWhileReviewingRequiresNewPreview()
    {
        var request = this.Prepare(BagHq, BagNq);
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var ticket, out _));
        this.client.TerritoryType++;
        Assert.False(this.service.TryStartConfirmed(ticket!, false, out _));
        Assert.False(ticket!.IsOpen);
        Assert.Empty(Commands);
    }

    [Fact]
    public void ConfirmedRetainerWithIncompleteContentDoesNotReleaseHq()
    {
        var other = RetainerHq with { ItemId = 99, Slot = 2 };
        this.Start(this.Prepare(RetainerHq, other, BagNq));
        Cells.Remove(other);
        this.Finish();
        Assert.Empty(Commands);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitlyExcludedBagStockNeverBecomesASourceWhileOnlyRetrieving(bool hq)
    {
        var personal = new Cell(Inventory2, 3, 70, hq);
        var request = this.Prepare(RetainerHq, personal, new(RetainerPage2, 1, 10, false));
        this.Start(request with { IncludePlayerBagPartials = false, Target = RetainerTarget }, StackMergeMode.RetrieveToBagOnly);
        this.AssertComplete(4, 1);
        Assert.Contains(personal, Cells);
        Assert.Equal(BagHq, Assert.Single(Commands, c => c.Kind == "Lower").Source);
        Assert.DoesNotContain(Commands, c => c.Source == personal || c.RequestedTarget == personal);
    }

    [Fact]
    public void NewUnauthorizedStackInOpenSaddleStopsBeforeBagLower()
    {
        var source = new Cell(SaddleBag1, 2, 9, true);
        this.Start(this.Prepare(BagHq, source, BagNq));
        Cells.Add(source with { Slot = 3 });
        this.Finish();
        Assert.Empty(Commands);
        Assert.Contains(BagHq, Cells);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CurrentKnowledgeAndExpansionStillRequiredBeforeEachAction(bool ready)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        this.expansion = ready ? StockMate.Knowledge.UsageExpansionBand.Dt7x : null;
        this.Finish();
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Contains(BagHq, Cells);
        Assert.Contains(this.service.RemainingDetails, r => r.Contains("甲") && r.Contains("4 件"));
    }

    [Fact]
    public void StopAfterSendCreditsOnlyVerifiedResult()
    {
        this.Start(this.Prepare(BagHq, BagHq with { Slot = 2, Quantity = 6 }, BagNq));
        this.AdvanceUntil(() => Commands.Count == 1);
        this.service.Stop();
        this.Finish();
        Assert.Equal(StackMergeStatus.Stopped, this.service.Status);
        Assert.Equal(4, this.service.LoweredQuantity);
        Assert.Equal(1, this.service.LoweredStacksCount);
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Contains(this.service.RemainingDetails, s => s.Contains("6 件"));
    }

    [Fact]
    public void SameTaskMixesOrdinaryAndApprovedRowsAcrossTheSameRetainer()
    {
        var ordinary = RetainerHq with { ItemId = 43, Slot = 7, Quantity = 2 };
        var nq = BagNq with { ItemId = 43, Slot = 3, Hq = true };
        var approved = this.Prepare(ordinary, nq, RetainerHq, BagNq);
        var group = StackFragmentationAnalyzer.Analyze(this.inventory.CurrentSnapshot,
            this.inventory.GetItemMetadata, liveContext: this.inventory.GetLiveContext()).MergeableGroups.Single();
        StackMergeItemRequest direct = new(43, "普通合并", true, 999, Bag, group.Locations, 1);
        this.StartAll([direct, approved]);
        this.AssertComplete(4, 1);
        Assert.Equal(42u, Assert.Single(Commands, c => c.Kind == "Lower").Source.ItemId);
        Assert.Contains(nq with { Quantity = 12 }, Cells);
        Assert.Equal(2, Commands.Count(c => c.Source.Scope == InventoryScope.Retainer));
    }

    [Fact]
    public void FullRetainerAtOpeningWithExtraInventory_NoRetrievalOfHq()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        Cells.Add(RetainerHq with { ItemId = 12345, Slot = 6 });
        this.Finish();
        Assert.Empty(Commands);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void TwoSaddleLoadsCanShareOneTransitSlotByReturningToTheBell()
    {
        var first = new Cell(SaddleBag1, 3, 4, true);
        var second = new Cell(PremiumSaddleBag1, 3, 6, true, 43);
        var target = new Cell(RetainerPage1, 0, 10, false);
        var requests = this.Requests(first, second, target, target with { ItemId = 43, Slot = 1 });
        Fill(InventoryScope.PlayerBag, leave: 2);
        this.StartAll(requests.Select(r => r with { Target = RetainerTarget }).ToArray());
        this.AssertComplete(10, 2);
        Assert.Equal(2, Commands.Count(c => c.Destination.RetainerId == 2));
        Assert.Equal(new[] { 14, 16 }, Cells.Where(c => c.RetainerId == 2).OrderBy(c => c.ItemId).Select(c => c.Quantity));
    }

    [Fact]
    public void TwoRetainerLoadsCanShareOneTransitSlotByDepositingInSaddle()
    {
        var second = RetainerHq with { ItemId = 43, Quantity = 6, Slot = 7 };
        var target = new Cell(SaddleBag1, 0, 10, false);
        var requests = this.Requests(RetainerHq, second, target, target with { ItemId = 43, Slot = 1 });
        Fill(InventoryScope.PlayerBag, leave: 2);
        StackMergeTarget saddle = new(InventoryScope.SaddleBag, "saddle", null, "陆行鸟鞍囊");
        this.StartAll(requests.Select(r => r with { Target = saddle }).ToArray());
        this.AssertComplete(10, 2);
        Assert.Equal(2, Commands.Count(c => c.Destination.Scope == InventoryScope.SaddleBag));
        Assert.Equal(new[] { 14, 16 }, Cells.Where(c => c.Scope == InventoryScope.SaddleBag).OrderBy(c => c.ItemId).Select(c => c.Quantity));
    }

    [Fact]
    public void MissingRetainerAfterSaddleDoesNotAlternateWindowsForever()
    {
        var first = new Cell(SaddleBag1, 3, 4, true);
        var second = new Cell(PremiumSaddleBag1, 3, 6, true, 43);
        var target = new Cell(RetainerPage1, 0, 10, false);
        var requests = this.Requests(first, second, target, target with { ItemId = 43, Slot = 1 });
        Fill(InventoryScope.PlayerBag, leave: 2);
        this.StartAll(requests.Select(r => r with { Target = RetainerTarget }).ToArray());
        this.AdvanceUntil(() => this.service.LoweredQuantity > 0);
        this.inventory.Available = false;
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Single(Commands, c => c.Kind == "Lower");
        Assert.Contains(this.service.RemainingDetails, s => s.Contains("背包"));
    }

    [Fact]
    public void LostPromptCannotBeAcceptedIfTheSameNumberReappears()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        Prompt = null;
        this.service.Advance();
        Prompt = BagHq;
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
    }

    [Fact]
    public void UnverifiedMoveDoesNotSendSecondCommandWhenCancelledByTheServer()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => Commands.Count == 1);
        Cells = [RetainerHq, BagNq];
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.CompletedMoves);
        Assert.Contains(this.service.RemainingDetails, s => s.Contains("移动结果未确认"));
    }

    [Fact]
    public void NoNewSelectionMayReuseAWithdrawnAuthorizationAfterStopping()
    {
        var request = this.Prepare(RetainerHq, BagNq);
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var ticket, out _));
        Assert.True(this.service.TryStartConfirmed(ticket!, false, out _));
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        this.service.Stop();
        this.Finish();
        Assert.False(this.service.TryStartConfirmed(ticket!, false, out _));
        Assert.False(this.service.TryStart(Full, [request], false, out _));
        Assert.Equal("Move", Assert.Single(Commands).Kind);
        Assert.Contains(BagHq, Cells);
        this.inventory.SessionStartedAtUtc = DateTime.UtcNow;
        Assert.Empty(this.service.RemainingDetails);
        Assert.Empty(this.service.RecentLogs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpiredReceiptCannotStartAnotherIrreversibleStep(bool duringRetrieval)
    {
        var next = BagHq with { Quantity = 6, Slot = 2 };
        var request = duringRetrieval ? this.Prepare(RetainerHq, BagNq) : this.Prepare(BagHq, next, BagNq);
        this.Start(request);
        this.AdvanceUntil(() => Commands.Count == 1);
        this.service.ExpireReceipt();
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(duringRetrieval ? "Move" : "Lower", Assert.Single(Commands).Kind);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameOwnerSwitchingToOtherSessionBeforeNativePrompt_NoMoreActions(bool changeCharacter)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        if (changeCharacter) this.player.ContentId++;
        else this.inventory.SessionStartedAtUtc = DateTime.UtcNow;
        this.Finish();
        Assert.Equal(new[] { "Move", "Lower" }, Commands.Select(c => c.Kind));
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains(BagHq, Cells);
        Assert.Empty(this.service.RecentLogs);
    }

    [Fact]
    public void SameIdAndSlotAtDifferentAddressBeforeNextTick_IsNotTheOriginalPrompt()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        PromptAddress++;
        this.Finish();
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Contains(BagHq, Cells);
    }

    [Fact]
    public void SecondTargetFreesTransitSlot_RevisitFirstTarget()
    {
        var first = new Cell(RetainerPage1, 1, 1, false);
        var second = new Cell(RetainerPage1, 1, 10, false, 43) { RetainerId = 3 };
        var bag = new Cell(Inventory1, 0, 5, true, 43);
        var requests = this.Requests(first, RetainerHq, second, bag);
        var key = InventoryKeys.AnonymizeId(3);
        var target = new StackMergeTarget(InventoryScope.Retainer, $"ret:{key}", key, "乙");
        Fill(InventoryScope.PlayerBag, leave: 1);
        this.inventory.ActiveRetainerId = Active = 2;
        this.StartAll([
            requests.Single(r => r.ItemId == 42) with { Target = RetainerTarget },
            requests.Single(r => r.ItemId == 43) with { Target = target },
        ]);
        this.AdvanceUntil(() => Active == 3);
        Assert.Contains(RetainerHq, Cells);
        Assert.Equal(5, this.service.LoweredQuantity);
        Assert.Equal(new ulong[] { 2, 3 }, Visits);
        this.Finish();
        Assert.True(this.service.LoweredQuantity == 9, this.service.LastSummaryMessage + "\n" + string.Join("\n", Commands));
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
        Assert.Equal(new[] { "Lower", "Move", "Move", "Lower", "Move" }, Commands.Select(c => c.Kind));
        Assert.Equal(new ulong[] { 2, 3, 2 }, Visits);
        Assert.Equal(second with { Quantity = 15 }, Commands[1].Destination);
        Assert.Equal(RetainerHq, Commands[2].Source);
        Assert.Equal(first with { Quantity = 5 }, Commands[4].Destination);
        Assert.Empty(this.service.RemainingDetails);
    }

    [Fact]
    public void TwoSaddlesCannotRetrieveNq_ReportsBothRemainders()
    {
        var bag = BagHq with { Quantity = 998 };
        var normal = new Cell(SaddleBag1, 0, 500, false);
        var premium = new Cell(PremiumSaddleBag1, 0, 500, false);
        var request = this.Prepare(bag, normal, premium);
        Fill(InventoryScope.PlayerBag, leave: 1);
        this.Start(request);
        this.Finish();
        Assert.Equal(998, this.service.LoweredQuantity);
        Assert.Contains(bag with { Hq = false, Quantity = 999 }, Cells);
        Assert.Contains(normal with { Quantity = 499 }, Cells);
        Assert.Contains(premium, Cells);
        Assert.Equal(new[] { "Lower", "Move" }, Commands.Select(c => c.Kind));
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("鞍囊") && d.Contains("NQ") && d.Contains("499"));
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("高级") && d.Contains("NQ") && d.Contains("500"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PersistentRuntimeException_EndsTaskAndRestoresScanning(bool identity)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        this.AdvanceUntil(() => Active == 2);
        Assert.True(this.inventory.SuspendPassiveRetainerScan);
        this.player.ThrowOnContentId = identity;
        ThrowOnRetainerRead = !identity;
        this.Finish();
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Empty(Commands);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Fact]
    public void RecreatedPromptWithSameId_CannotReusePreviousOwnership()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        var id = DialogId;
        Prompt = null;
        this.service.OnLowerPromptChanged();
        Prompt = BagHq;
        this.Finish();
        Assert.Equal(id, DialogId);
        Assert.Equal(BagHq, Prompt);
        Assert.Equal("Lower", Assert.Single(Commands).Kind);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetainerSourceRefilledAfterVerifiedTransfer_NoFurtherIrreversibleAction(bool waitingForPrompt)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        Assert.Equal(RetainerHq, Assert.Single(Commands).Source);
        Assert.Contains(BagHq, Cells);
        Assert.DoesNotContain(RetainerHq, Cells);
        if (waitingForPrompt)
        {
            this.AdvanceUntil(() => Prompt != null);
            Assert.Equal(BagHq, Prompt);
            Assert.Equal(BagHq, Assert.Single(Commands, c => c.Kind == "Lower").Source);
        }
        Assert.Equal(2ul, this.inventory.ActiveRetainerId);
        Cells.Add(RetainerHq);
        this.Finish();
        Assert.Equal(waitingForPrompt ? new[] { "Move", "Lower" } : new[] { "Move" }, Commands.Select(c => c.Kind));
        Assert.Contains(RetainerHq, Cells);
        Assert.Contains(BagHq, Cells);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.NotEmpty(this.service.RemainingDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaddleSourceRefilledAfterTransfer_NoFurtherAction(bool waitingForPrompt)
    {
        var origin = new Cell(PremiumSaddleBag2, 4, 4, true);
        this.Start(this.Prepare(origin, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        if (waitingForPrompt) this.AdvanceUntil(() => Prompt != null);
        Cells.Add(origin);
        this.Finish();
        Assert.Equal(waitingForPrompt ? new[] { "Move", "Lower" } : new[] { "Move" }, Commands.Select(c => c.Kind));
        Assert.Contains(BagHq, Cells);
        Assert.Contains(origin, Cells);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
    }

    [Fact]
    public void LostBagProvenanceAfterVerifiedTransit_NoConfirmation()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Prompt != null);
        Cells.Add(BagHq with { Slot = 6, Quantity = 70 });
        this.Finish();
        Assert.Equal(new[] { "Move", "Lower" }, Commands.Select(c => c.Kind));
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.Equal(74, Cells.Where(c => c.Hq).Sum(c => c.Quantity));
    }

    [Theory]
    [InlineData(RetainerPage1)]
    [InlineData(SaddleBag1)]
    [InlineData(PremiumSaddleBag2)]
    public void SharedWithdrawExecutorPreservesQualityAndDoesNotRequestDowngrade(FFXIVClientStructs.FFXIV.Client.Game.InventoryType type)
    {
        var origin = new Cell(type, 7, 4, true);
        Reset([origin, BagNq]);
        if (type == RetainerPage1) Active = 2;
        Assert.True(SlotTransferExecutor.TryLaunch(42u, "提取", 42, true, 999, "材料", origin.Scope, "来源",
            InventoryScope.PlayerBag, "背包", false, 4, 1, null, null, out var move, out var shortage));
        Assert.False(shortage);
        Assert.NotNull(move);
        Assert.True(SlotTransferExecutor.TryVerifyActiveMove(move, 42, TimeSpan.Zero, true, out var expired,
            out var empty, out var moved));
        Assert.False(expired);
        Assert.True(empty);
        Assert.Equal(4, moved);
        var sent = Assert.Single(Commands);
        Assert.Equal(("Move", origin, BagHq), (sent.Kind, sent.Source, sent.Destination));
        Assert.Contains(BagNq, Cells);
    }
}
