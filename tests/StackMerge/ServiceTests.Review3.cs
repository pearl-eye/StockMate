using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed partial class ServiceTests
{
    private void StartProtectedTransitCase()
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => this.service.CompletedMoves == 1);
        this.AssertActions(RetrieveFour);
        Assert.Equal(2ul, Active);
        Assert.Contains(BagHq, Cells);
        Assert.Null(Prompt);
        Assert.False(Pending);
    }

    private void ProtectThenRemove(uint id, int frames = 1)
    {
        Assert.True(this.overrides.SetProtected(id, true));
        Assert.True(ManualOverrideEvaluator.IsProtected(this.overrides.Get(id), false));
        for (var i = 0; i < frames; i++) this.framework.Tick();
        Assert.True(this.overrides.SetProtected(id, false));
        Assert.False(ManualOverrideEvaluator.IsProtected(this.overrides.Get(id), false));
    }

    private void AssertProtectionStopped(int confirmed, int lowered = 0)
    {
        Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
        Assert.Equal(confirmed, this.service.ConfirmedHqQuantity);
        Assert.Equal(lowered, this.service.LoweredQuantity);
        Assert.Equal(lowered == 0 ? 0 : 1, this.service.LoweredStacksCount);
        Assert.Contains("保护", this.service.LastSummaryMessage);
        Assert.Contains("重新确认", this.service.LastSummaryMessage);
        Assert.Contains($"剩余未核实 {confirmed - lowered} 件", this.service.LastSummaryMessage);
    }

    private void AssertTransitRetained()
    {
        this.AssertActions(RetrieveFour);
        this.AssertProtectionStopped(4);
        Assert.Equal(1, this.service.CompletedMoves);
        Assert.Contains(BagHq, Cells);
        Assert.Contains(BagNq, Cells);
        Assert.DoesNotContain(RetainerHq, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("背包第 1 页第 1 格 4 件")
            && d.Contains("雇员「甲」 第 1 页第 4 格：4 件"));
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 120)]
    public void T1_ProtectionDuringUnreadableTransitRevokesTheOriginalGrant(bool bag, int frames)
    {
        this.StartProtectedTransitCase();
        Unreadable = bag ? InventoryScope.PlayerBag : InventoryScope.Retainer;
        this.service.Advance();
        Assert.True(this.service.IsRunning);
        this.ProtectThenRemove(42, frames);
        this.AssertActions(RetrieveFour);
        this.service.Advance();
        Unreadable = null;
        this.Finish();
        this.AssertTransitRetained();
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 120)]
    public void T1_ProtectionWhileWaitingBeforeFirstActionRevokesAllTen(bool bag, int frames)
    {
        this.StartWithWarehouseOpen();
        Unreadable = bag ? InventoryScope.PlayerBag : InventoryScope.Retainer;
        this.service.Advance();
        Assert.True(this.service.IsRunning);
        this.ProtectThenRemove(42, frames);
        this.AssertActions();
        this.service.Advance();
        Unreadable = null;
        this.Finish();
        this.AssertActions();
        this.AssertProtectionStopped(10);
        Assert.Empty(Visits);
        Assert.Contains(SixInBag, Cells);
        Assert.Contains(RetainerHq, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("背包第 1 页第 1 格 6 件"));
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("雇员「甲」 第 1 页第 4 格：4 件"));
    }

    [Theory]
    [InlineData("no-change")]
    [InlineData("other-whitelist")]
    [InlineData("other-note")]
    [InlineData("same-note")]
    [InlineData("other-auto")]
    public void T1_NoEffectiveProtectionChangeAllowsNormalRecovery(string change)
    {
        this.StartProtectedTransitCase();
        Unreadable = InventoryScope.Retainer;
        this.service.Advance();
        var revision = this.overrides.Revision;
        switch (change)
        {
            case "other-whitelist": this.ProtectThenRemove(99, 4); break;
            case "other-note": Assert.True(this.overrides.SetNote(99, "仅备注")); break;
            case "same-note": Assert.True(this.overrides.SetNote(42, "待整理")); break;
            case "other-auto": this.autoProtected = 99; break;
        }
        if (change is "other-whitelist" or "other-note" or "same-note") Assert.True(this.overrides.Revision > revision);
        this.service.Advance();
        Assert.True(this.service.IsRunning);
        this.AssertActions(RetrieveFour);
        Unreadable = null;
        this.AssertComplete(4, 1);
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
        Assert.Equal(BagNq with { Quantity = 14 }, Assert.Single(Cells));
    }

    [Theory]
    [InlineData("readable")]
    [InlineData("persistent")]
    [InlineData("auto")]
    [InlineData("pending")]
    [InlineData("sorting")]
    [InlineData("cooldown")]
    public void T1_ProtectionCheckDoesNotDependOnDispatchReadiness(string state)
    {
        this.StartProtectedTransitCase();
        if (state is "persistent" or "auto") Unreadable = InventoryScope.Retainer;
        Sorting = state == "sorting";
        Pending = state == "pending";
        if (state == "auto") this.autoProtected = 42;
        else Assert.True(this.overrides.SetProtected(42, true));
        if (state == "cooldown") this.service.TickDuringCooldown(); else this.service.Advance();
        var stopped = !this.service.IsRunning;
        this.autoProtected = null;
        if (state is not ("persistent" or "auto")) Assert.True(this.overrides.SetProtected(42, false));
        Sorting = Pending = false;
        Unreadable = null;
        this.Finish();
        this.AssertTransitRetained();
        Assert.True(stopped);
    }

    [Theory]
    [InlineData("navigation")]
    [InlineData("warehouse-open")]
    [InlineData("saddle-switch")]
    public void T1_ProtectionDuringNavigationPreventsAnyLaterDispatch(string phase)
    {
        if (phase == "saddle-switch")
        {
            var requests = this.Requests(RetainerHq, BagNq, YNormal, YNq);
            this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
            this.AdvanceUntil(() => SaddleOpen);
            this.ProtectThenRemove(43);
            this.Finish();
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), MergeNq(BagHq, 10));
            this.AssertProtectionStopped(8, 4);
            Assert.Contains(YNormal, Cells);
        }
        else
        {
            this.Start(this.Prepare(RetainerHq, BagNq));
            this.AdvanceUntil(() => Active == 2);
            if (phase == "warehouse-open") this.service.Advance();
            this.ProtectThenRemove(42);
            this.Finish();
            this.AssertActions();
            this.AssertProtectionStopped(4);
            Assert.Contains(RetainerHq, Cells);
        }
        Assert.Equal(new ulong[] { 2 }, Visits);
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("delayed")]
    [InlineData("bag")]
    [InlineData("no-prompt")]
    [InlineData("pending")]
    [InlineData("into-nq")]
    [InlineData("no-receipt")]
    public void T1_ProtectionAllowsOnlyTheFirstExactLowerReceipt(string timing)
    {
        this.StartWithWarehouseOpen();
        ShowPrompt = Owned = timing != "no-prompt";
        IgnoreLower = timing is "delayed" or "no-receipt";
        IntoNq = timing == "into-nq";
        this.AdvanceUntil(() => Commands.Count == (ShowPrompt ? 2 : 1));
        Assert.Equal(0, this.service.LoweredQuantity);
        if (timing == "bag") Unreadable = InventoryScope.PlayerBag;
        Pending = timing == "pending";
        this.ProtectThenRemove(42);
        if (timing is "bag" or "pending" or "delayed")
        {
            Assert.True(this.service.IsRunning);
            Assert.Equal(0, this.service.LoweredQuantity);
        }
        Unreadable = null;
        Pending = false;
        if (timing == "delayed")
        {
            Prompt = null;
            Cells[Cells.IndexOf(SixInBag)] = SixInBag with { Hq = false };
        }
        this.Finish();
        this.AssertActions(ShowPrompt ? [LowerCommand(SixInBag), ConfirmCommand(SixInBag)] : [LowerCommand(SixInBag)]);
        Assert.Empty(Visits);
        Assert.Contains(RetainerHq, Cells);
        Assert.Equal(0, this.service.CompletedMoves);
        if (timing == "no-receipt")
        {
            Assert.Equal(0, this.service.LoweredQuantity);
            Assert.Equal(0, this.service.LoweredStacksCount);
            Assert.Contains("超时", this.service.LastSummaryMessage);
            Assert.Contains("保护", this.service.LastSummaryMessage);
            Assert.Contains(this.service.RemainingDetails, d => d.Contains("降质结果未确认"));
            Assert.Contains(SixInBag, Cells);
            return;
        }
        this.AssertProtectionStopped(10, 6);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("雇员「甲」 第 1 页第 4 格：4 件"));
        Assert.Contains(IntoNq ? BagNq with { Quantity = 16 } : SixInBag with { Hq = false }, Cells);
    }

    [Theory]
    [InlineData("immediate")]
    [InlineData("bag")]
    [InlineData("retainer")]
    [InlineData("pending")]
    [InlineData("missing")]
    public void T1_ProtectionDuringRetrievalStillVerifiesOnlyTheIssuedMove(string timing)
    {
        this.Start(this.Prepare(RetainerHq, BagNq));
        ShowPrompt = Owned = true;
        this.AdvanceUntil(() => Commands.Count == 1);
        Assert.Equal(0, this.service.CompletedMoves);
        if (timing == "bag") Unreadable = InventoryScope.PlayerBag;
        if (timing == "retainer") Unreadable = InventoryScope.Retainer;
        Pending = timing == "pending";
        if (timing == "missing") Cells = [RetainerHq, BagNq];
        this.ProtectThenRemove(42);
        if (timing != "immediate") Assert.Equal(0, this.service.CompletedMoves);
        Unreadable = null;
        Pending = false;
        this.Finish();
        if (timing != "missing") this.AssertTransitRetained();
        else
        {
            this.AssertActions(RetrieveFour);
            Assert.Equal(StackMergeStatus.Aborted, this.service.Status);
            Assert.Equal((0, 0), (this.service.CompletedMoves, this.service.LoweredQuantity));
            Assert.Contains("超时", this.service.LastSummaryMessage);
            Assert.Contains("保护", this.service.LastSummaryMessage);
            Assert.Contains(this.service.RemainingDetails, d => d.Contains("移动结果未确认"));
            Assert.Contains(RetainerHq, Cells);
        }
    }

    [Theory]
    [InlineData("before")]
    [InlineData("unreadable")]
    [InlineData("prompt")]
    [InlineData("callback")]
    [InlineData("lower-receipt")]
    [InlineData("move-receipt")]
    public void T1_ProtectingOnlyTheSecondItemRevokesTheWholeConfirmation(string timing)
    {
        var second = new Cell(Inventory2, 1, 9, true, 43);
        var requests = this.Requests(SixInBag, BagNq, RetainerHq, second, YNq);
        this.inventory.ActiveRetainerId = Active = 2;
        this.StartAll(requests.OrderBy(r => r.ItemId).ToArray());
        ShowPrompt = Owned = true;
        var sent = timing is not ("before" or "unreadable");
        var confirmed = timing is "lower-receipt" or "move-receipt";
        if (sent) this.AdvanceUntil(() => Prompt == SixInBag);
        if (confirmed) this.AdvanceUntil(() => Commands.Count == (timing == "move-receipt" ? 3 : 2));
        if (timing == "unreadable") Unreadable = InventoryScope.Retainer;
        if (timing == "callback")
        {
            BeforeConfirm = () => this.overrides.SetProtected(43, true);
            this.service.Advance();
            BeforeConfirm = null;
            Assert.True(this.overrides.SetProtected(43, false));
        }
        else this.ProtectThenRemove(43, timing == "unreadable" ? 4 : 1);
        Unreadable = null;
        this.Finish();
        var expected = new List<Command>();
        if (sent) expected.Add(LowerCommand(SixInBag));
        if (confirmed) expected.Add(ConfirmCommand(SixInBag));
        if (timing == "move-receipt") expected.Add(MergeNq(SixInBag, 10));
        this.AssertActions(expected.ToArray());
        this.AssertProtectionStopped(19, confirmed ? 6 : 0);
        Assert.Equal(timing == "move-receipt" ? 1 : 0, this.service.CompletedMoves);
        Assert.Contains(second, Cells);
        Assert.Contains(RetainerHq, Cells);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("背包第 2 页第 2 格 9 件"));
        if (sent && !confirmed) Assert.Equal(SixInBag, Prompt);
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("suspended")]
    [InlineData("callback")]
    public void T1_ProtectedPromptNeverConfirmsAndIdentifiesTheTransitSlot(string timing)
    {
        this.OpenPromptAfterRetrieval();
        if (timing == "callback")
        {
            BeforeConfirm = () => this.overrides.SetProtected(42, true);
            this.service.Advance();
            BeforeConfirm = null;
            Assert.True(this.overrides.SetProtected(42, false));
        }
        else
        {
            if (timing == "suspended") Unreadable = InventoryScope.Retainer;
            this.ProtectThenRemove(42);
            Unreadable = null;
        }
        this.Finish();
        this.AssertInvalidated(true, BagHq, retrieved: true);
        this.AssertProtectionStopped(4);
        Assert.Contains(this.service.RemainingDetails, d => d.Contains("甲") && d.Contains("背包第 1 页第 1 格 4 件"));
    }

    [Fact]
    public void T1_FinishedHqLineDoesNotRevokeAnUnrelatedPendingLine()
    {
        this.StartTwoRows(YNormal);
        this.AdvanceUntil(() => this.service.LoweredQuantity == 6);
        this.ProtectThenRemove(42);
        this.AssertComplete(10, 2);
        this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), MergeNq(SixInBag, 12),
            new("Move", YNormal, YTransit, EmptyBag), LowerCommand(YTransit), ConfirmCommand(YTransit),
            new("Move", YTransit with { Hq = false }, YNq with { Quantity = 14 }, YNq));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T1_DismissedPromptMayStillHaveADelayedBagReceipt(bool protectNextItem)
    {
        if (protectNextItem) this.StartTwoRows(YNormal);
        else this.StartWithWarehouseOpen();
        this.AdvanceUntil(() => Prompt == SixInBag);
        this.AssertActions(LowerCommand(SixInBag));
        Prompt = null;
        Unreadable = InventoryScope.PlayerBag;
        this.ProtectThenRemove(protectNextItem ? 43u : 42u);
        Assert.Equal(0, this.service.LoweredQuantity);
        Assert.True(Cells.Remove(SixInBag));
        var original = protectNextItem ? XNq : BagNq;
        var merged = original with { Quantity = original.Quantity + 6 };
        Cells[Cells.IndexOf(original)] = merged;
        Unreadable = null;
        this.Finish();
        this.AssertActions(LowerCommand(SixInBag));
        this.AssertProtectionStopped(10, 6);
        Assert.Contains(merged, Cells);
        Assert.Contains(protectNextItem ? YNormal : RetainerHq, Cells);
    }

    [Fact]
    public void T1_FreshConfirmationAfterRevocationIsIndependent()
    {
        this.Start(this.Prepare(BagHq, BagNq));
        Unreadable = InventoryScope.PlayerBag;
        this.ProtectThenRemove(42);
        Unreadable = null;
        this.Finish();
        this.AssertActions();
        this.AssertProtectionStopped(4);
        this.Start(this.Prepare(BagHq, BagNq));
        ShowPrompt = Owned = true;
        this.AssertComplete(4, 1);
        this.AssertActions(LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T1_UnrelatedChangeInFinalCallbackDoesNotCancelConfirmation(bool note)
    {
        this.OpenPromptAfterRetrieval();
        var revision = this.overrides.Revision;
        BeforeConfirm = () =>
        {
            if (note) this.overrides.SetNote(99, "备注");
            else this.overrides.SetProtected(99, true);
        };
        this.AssertComplete(4, 1);
        Assert.True(this.overrides.Revision > revision);
        this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
    }

    [Theory]
    [InlineData("transit")]
    [InlineData("prompt")]
    [InlineData("callback")]
    [InlineData("group")]
    [InlineData("batch")]
    [InlineData("receipt")]
    [InlineData("verdict")]
    public void T1_ProtectionBetweenUpdatesCannotRestoreApproval(string timing)
    {
        this.StartProtectedTransitCase();
        var prompt = timing is "prompt" or "callback" or "receipt";
        if (prompt) this.AdvanceUntil(() => Prompt == BagHq);
        if (timing == "receipt") this.AdvanceUntil(() => Commands.Count == 3);
        switch (timing)
        {
            case "callback":
                BeforeConfirm = () => this.ProtectThenRemove(42, 0);
                this.service.Advance();
                BeforeConfirm = null;
                break;
            case "batch":
                Assert.Equal(2, this.overrides.AddRangeToGroup([99, 42]).NewlyProtectedCount);
                Assert.Equal(2, this.overrides.ClearRange([42, 99]));
                break;
            case "group":
                Assert.True(this.overrides.SetItemGroups(42, [this.overrides.DefaultGroup.GroupId]));
                Assert.True(this.overrides.SetItemGroups(42, []));
                break;
            case "verdict":
                Assert.True(this.overrides.SetVerdictOverride(42, ManualVerdictOverride.ForceLowDifficulty));
                this.autoProtected = 42;
                Assert.True(this.overrides.Clear(42));
                Assert.True(ManualOverrideEvaluator.IsProtected(this.overrides.Get(42), true));
                Assert.True(this.overrides.SetVerdictOverride(42, ManualVerdictOverride.ForceLowDifficulty));
                break;
            default: this.ProtectThenRemove(42, 0); break;
        }
        this.Finish();
        if (timing == "receipt")
        {
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq));
            this.AssertProtectionStopped(4, 4);
            Assert.Equal(1, this.service.CompletedMoves);
            Assert.Contains(BagHq with { Hq = false }, Cells);
        }
        else if (prompt)
        {
            this.AssertInvalidated(true, BagHq, retrieved: true);
            this.AssertProtectionStopped(4);
        }
        else this.AssertTransitRetained();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T1_AnotherRowChangedInsideCheckboxCannotBeHiddenByImmediateRemoval(bool relevant)
    {
        this.StartTwoRows(YNormal);
        this.AdvanceUntil(() => Prompt == SixInBag);
        BeforeConfirm = () => this.ProtectThenRemove(relevant ? 43u : 99u, 0);
        this.service.Advance();
        BeforeConfirm = null;
        this.Finish();
        if (relevant)
        {
            this.AssertInvalidated(true, SixInBag, retrieved: false);
            this.AssertProtectionStopped(10);
            Assert.Contains(YNormal, Cells);
            return;
        }
        this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag), MergeNq(SixInBag, 12),
            new("Move", YNormal, YTransit, EmptyBag), LowerCommand(YTransit), ConfirmCommand(YTransit),
            new("Move", YTransit with { Hq = false }, YNq with { Quantity = 14 }, YNq));
        Assert.Equal(10, this.service.LoweredQuantity);
        Assert.Equal(StackMergeStatus.Completed, this.service.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T1_OnlyRelevantProtectionCancelsThePendingPreview(bool relevant)
    {
        var request = this.Prepare(BagHq, BagNq);
        Assert.True(this.service.TryPreviewLowerQuality(Full, [request], Policy, out var preview, out var reason), reason);
        this.ProtectThenRemove(relevant ? 42u : 99u, 0);
        Assert.Equal(!relevant, this.service.TryStartConfirmed(preview!, false, out _));
        if (relevant)
        {
            Assert.False(this.service.IsRunning);
            this.AssertActions();
        }
        else
        {
            this.AssertComplete(4, 1);
            this.AssertActions(LowerCommand(BagHq), MergeNq(BagHq, 10));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T1_AutoProtectionCanChangeTwiceBeforeNextUpdate(bool relevant)
    {
        this.StartProtectedTransitCase();
        this.autoProtected = relevant ? 42u : 99u;
        this.service.OnProtectionChanged();
        this.autoProtected = null;
        this.service.OnProtectionChanged();
        this.Finish();
        if (relevant) this.AssertTransitRetained();
        else
        {
            this.AssertActions(RetrieveFour, LowerCommand(BagHq), ConfirmCommand(BagHq), MergeNq(BagHq, 10));
            Assert.Equal(StackMergeStatus.Completed, this.service.Status);
            Assert.Equal(4, this.service.LoweredQuantity);
        }
    }

    [Theory]
    [InlineData("transit")]
    [InlineData("second")]
    [InlineData("receipt")]
    public void T1_FrameCheckIsIndependentOfChangeNotifications(string timing)
    {
        if (timing == "transit") this.StartProtectedTransitCase();
        else if (timing == "second") this.StartTwoRows(YNormal);
        else
        {
            this.StartWithWarehouseOpen();
            this.AdvanceUntil(() => Commands.Count == 2);
        }
        Unreadable = timing == "second" ? InventoryScope.SaddleBag : InventoryScope.Retainer;
        this.isProtected = true;
        this.framework.Tick();
        this.isProtected = false;
        Unreadable = null;
        this.Finish();
        if (timing == "transit") this.AssertTransitRetained();
        else if (timing == "second")
        {
            this.AssertActions();
            this.AssertProtectionStopped(10);
        }
        else
        {
            this.AssertActions(LowerCommand(SixInBag), ConfirmCommand(SixInBag));
            this.AssertProtectionStopped(10, 6);
        }
    }
}
