using Dalamud.Game.Inventory.InventoryEventArgTypes;
using StockMate.Inventory;
using StockMate.Rules;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static StockMate.Automation.RetainerAddonHelper;
using static FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData("number")]
    [InlineData("address")]
    [InlineData("generation")]
    [InlineData("refresh")]
    [InlineData("cancel")]
    [InlineData("not-ready")]
    [InlineData("unknown")]
    [InlineData("wrong-agent")]
    [InlineData("wrong-slot")]
    [InlineData("reappears")]
    [InlineData("same-text")]
    [InlineData("other-retainer")]
    [InlineData("manual")]
    [InlineData("other-window")]
    public void NoDialogCanBorrowThisRequestsIdentity(string variant)
    {
        this.Start(Discard, R, Next);
        this.Until(() => Commands.Count == 1);
        Show(R);
        var initial = (Prompt->Id, Instance, Generation);
        switch (variant)
        {
            case "number": Show(Next, id: 91); break;
            case "address": Show(Next, instance: 2); break;
            case "generation": Show(Next); break;
            case "refresh": WindowChanged!(SelectYesnoAddon, true); Prompt->IsVisible = false; break;
            case "cancel": Prompt->IsVisible = false; break;
            case "not-ready": Prompt->NotReady = true; break;
            case "unknown": Agent->BlockingAddonId = 0; Text[1] = ""; break;
            case "wrong-agent": Agent->DialogType = 2; Agent->BlockingAddonId = Prompt->Id; break;
            case "wrong-slot": Agent->TargetInventorySlotId = Next.Slot; break;
            case "reappears": Prompt->IsVisible = false; this.framework.Tick(); Show(Next); break;
            case "same-text": Show(R with { Slot = Next.Slot }); break;
            case "other-retainer": Show(R with { Owner = 3 }); break;
            case "manual": Prompt->IsVisible = false; Remove(R); break;
            case "other-window": Game.Market->IsVisible = true; break;
        }
        this.Finish();
        this.Expect(Drop(R));
        Assert.Equal((27, 1, 1), initial);
        Assert.Equal(BatchDisposalStatus.Aborted, this.service.Status);
        Assert.Equal(variant == "manual" ? 1 : 0, this.service.CompletedSlots);
        Assert.Equal(variant == "manual" ? 0 : 4, this.service.UnconfirmedQuantity);
        Assert.Equal(0, this.service.EstimatedGilGained);
        Assert.Contains(Next, Cells);
        Assert.DoesNotContain(Navigation, s => s.StartsWith("关闭"));
    }

    [Theory]
    [InlineData("A-to-B")]
    [InlineData("destroy")]
    [InlineData("item")]
    [InlineData("owner")]
    [InlineData("stop")]
    [InlineData("unload")]
    [InlineData("protection")]
    [InlineData("disabled")]
    [InlineData("expired")]
    [InlineData("reenter")]
    public void UnknownOwnershipNeverEntersCheckboxOrYesCallback(string trap)
    {
        this.Start(Discard, R, Next);
        this.Until(() => Commands.Count == 1);
        Show(R);
        var called = false;
        OnChecked = () =>
        {
            called = true;
            switch (trap)
            {
                case "A-to-B": Show(Next); break;
                case "destroy": Prompt->IsVisible = false; break;
                case "item": Cells[0] = Next; break;
                case "owner": Active = 3; break;
                case "stop": this.service.Stop(); break;
                case "unload": this.shutdown.Cancel(); break;
                case "protection": this.rules.SetProtected(42, true); this.rules.SetProtected(42, false); break;
                case "disabled": Disabled = true; break;
                case "expired": this.service.Advance(4); break;
                case "reenter": this.framework.Tick(); break;
            }
        };
        OnYes = () => { called = true; this.framework.Tick(); };
        this.NoSuccess(Drop(R));
        Assert.False(called);
        Assert.Contains(R, Cells);
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("是否丢弃材料？")]
    [InlineData("是否降低品质？")]
    [InlineData("是否调整售价？")]
    [InlineData("是否上架市场板？")]
    [InlineData("购买材料")]
    [InlineData("仅需 5 金币")]
    [InlineData("出售材料，预计获得 20 金币")]
    public void SaleNeverConfirmsAnUnboundDialog(string text)
    {
        this.Start(SellToNpcForGil, R, Next);
        OnRequest = () => Show(R, text, box: false);
        this.NoSuccess(Menu(R), Sell(R));
        Assert.Equal(4, this.service.UnconfirmedQuantity);
        Assert.Contains("确认窗口", this.service.LastSummaryMessage);
        Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData("无法回购")]
    [InlineData("确认返回雇员列表？")]
    [InlineData("是否买回此物品？")]
    [InlineData("是否购买？")]
    [InlineData("replace")]
    public void ExitWarningIsIndependentAndNeverUsesSaleApproval(string text)
    {
        this.Start(SellToNpcForGil, R, Next with { Owner = 3 });
        OnRequest = () => Remove(R, true);
        OnExit = () => Show(R, text);
        this.Until(() => PromptTarget != null);
        if (text == "replace") Show(Next, "是否回购？");
        this.service.Advance(1.6);
        this.Finish();
        this.Expect(Menu(R), Sell(R));
        Assert.Equal((1, 4L, 20L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
        Assert.Equal(new[] { "关闭1", "返回" }, Navigation);
        Assert.True(Prompt->IsVisible);
        Assert.Equal(BatchDisposalStatus.Aborted, this.service.Status);
    }

    [Theory]
    [InlineData("bag-gap")]
    [InlineData("sorting")]
    [InlineData("menu-gap")]
    [InlineData("transfer")]
    [InlineData("after-request")]
    [InlineData("during-menu")]
    [InlineData("no-notification")]
    public void ProtectionAlwaysRevokesRemainingSlots(string phase)
    {
        var sell = phase is "menu-gap" or "during-menu";
        this.Start(sell ? SellToNpcForGil : Discard, sell ? R : A, sell ? Next : B);
        void ChangeProtection() { this.rules.SetProtected(43, true); this.rules.SetProtected(43, false); }
        if (phase == "during-menu") OnMenu = ChangeProtection;
        if (sell || phase is "transfer" or "after-request") this.Until(() => Commands.Count > 0);
        if (phase == "transfer") { Remove(A); this.service.Advance(); }
        if (phase is "menu-gap" or "bag-gap") Unreadable = true;
        Sorting = phase == "sorting";
        if (phase == "no-notification")
        {
            this.rules.Changed -= this.service.OnProtectionChanged;
            this.rules.SetProtected(43, true);
            Unreadable = true;
            this.framework.Tick();
            this.rules.SetProtected(43, false);
        }
        else if (phase != "during-menu") ChangeProtection();
        this.framework.Tick();
        Sorting = Unreadable = false;
        if (phase == "after-request") Remove(A);
        this.Finish();
        if (sell) this.Expect(Menu(R));
        else this.Expect(phase is "transfer" or "after-request" ? [Drop(A)] : []);
        Assert.Equal(phase is "transfer" or "after-request" ? 1 : 0, this.service.CompletedSlots);
        Assert.Equal(BatchDisposalStatus.Aborted, this.service.Status);
        Assert.Contains("保护", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("note")]
    [InlineData("other-note")]
    [InlineData("other-id")]
    [InlineData("group")]
    [InlineData("automatic")]
    [InlineData("finished")]
    public void UnrelatedChangesDoNotCancelValidWork(string change)
    {
        this.Start(Discard, A, B);
        OnRequest = () => Remove(Commands.Last().Target);
        this.Until(() => this.service.CompletedSlots == 1);
        switch (change)
        {
            case "note": this.rules.SetNote(43, "仅备注"); break;
            case "other-note": this.rules.SetNote(99, "备注"); break;
            case "other-id": this.rules.SetProtected(99, true); this.rules.SetProtected(99, false); break;
            case "group": var g = this.rules.CreateGroup("测试"); this.rules.RenameGroup(g.GroupId, "改名"); break;
            case "automatic": this.special = 95; this.config.AutoProtectSpecialWeapons = true; break;
            case "finished": this.rules.SetProtected(42, true); break;
        }
        this.Finish();
        this.Expect(Drop(A), Drop(B, 2));
        Assert.Equal((2, 8L, 0L), (this.service.CompletedSlots, this.service.CompletedQuantity, this.service.EstimatedGilGained));
        Assert.Equal(BatchDisposalStatus.Completed, this.service.Status);
    }
}
