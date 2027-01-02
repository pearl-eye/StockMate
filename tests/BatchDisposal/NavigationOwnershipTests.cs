using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;
using static StockMate.Automation.BatchDisposalAction;
using static StockMate.Automation.Game;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

public sealed unsafe partial class DisposalTests
{
    [Theory]
    [InlineData("before", "menu")]
    [InlineData("before", "list")]
    [InlineData("before", "warehouse")]
    [InlineData("down", "menu")]
    [InlineData("down", "list")]
    [InlineData("click", "menu")]
    [InlineData("click", "warehouse")]
    [InlineData("up", "menu")]
    public void D4_OverlapCannotTriggerAnotherActionEvenInOneCallback(string step, string overlap)
    {
        this.Start(Discard, R, SecondOwner);
        OnRequest = () => Remove(Commands.Last().Target);
        this.Until(() => Select->IsVisible);
        Select->IsVisible = false;
        Talk->IsVisible = true;
        void ShowOther()
        {
            if (overlap == "menu") Select->IsVisible = true;
            if (overlap == "list") Bell->IsVisible = true;
            if (overlap == "warehouse") Warehouse->IsVisible = true;
        }
        if (step == "before") ShowOther();
        OnTalk = evt =>
        {
            if (evt == (step switch { "down" => AtkEventType.MouseDown, "click" => AtkEventType.MouseClick, _ => AtkEventType.MouseUp }))
                ShowOther();
        };
        this.service.Advance();
        Select->IsVisible = Bell->IsVisible = Warehouse->IsVisible = false;
        OnTalk = null;
        this.Finish();
        this.Expect(Drop(R));
        var expected = new List<string> { "关闭1" };
        if (step != "before") expected.Add("MouseDown");
        if (step is "click" or "up") expected.Add("MouseClick");
        if (step == "up") expected.Add("MouseUp");
        Assert.Equal(expected, Navigation);
        this.AssertReceipt(1, 4, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
    }

    [Theory]
    [InlineData("missing-frame")]
    [InlineData("overlap")]
    [InlineData("overlap-reuse")]
    [InlineData("short-change")]
    [InlineData("hidden-on-up")]
    public void D4_CheckBoundTalkEveryFrameEvenWhenOtherWindowsAreVisible(string phase)
    {
        this.Start(Discard, R, SecondOwner);
        OnRequest = () => Remove(Commands.Last().Target);
        this.Until(() => Select->IsVisible);
        Select->IsVisible = false;
        Talk->IsVisible = true;
        if (phase == "hidden-on-up") OnTalk = type => { if (type == AtkEventType.MouseUp) Talk->IsVisible = false; };
        this.service.Advance();
        OnTalk = null;
        if (phase == "missing-frame") Talk->IsVisible = false;
        if (phase == "short-change") Talk->Id++;
        if (phase.StartsWith("overlap", StringComparison.Ordinal))
        {
            if (phase == "overlap-reuse") WindowChanged!(TalkAddon, false);
            else Talk->Id++;
            Select->IsVisible = true;
        }
        this.service.Advance(0.05);
        if (phase == "short-change") Talk->Id--;
        Talk->IsVisible = true;
        this.Finish();
        this.Expect(Drop(R));
        Assert.Equal(new[] { "关闭1", "MouseDown", "MouseClick", "MouseUp" }, Navigation);
        this.AssertReceipt(1, 4, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Equal((100u, 300u), (Gil, RetainerGil));
    }

    [Theory]
    [InlineData("整理仓库")]
    [InlineData("购买仓库扩充服务")]
    [InlineData("是否回购仓库中的道具？")]
    [InlineData("管理物品的价格")]
    [InlineData("在市场出售仓库物品")]
    [InlineData("道具管理（回购）")]
    [InlineData("duplicate")]
    [InlineData("ambiguous")]
    [InlineData("unreadable")]
    [InlineData("owner")]
    [InlineData("zero")]
    [InlineData("disabled")]
    [InlineData("empty")]
    public void D3_NoMenuCallbackForUnverifiedManagementEntry(string label)
    {
        Load(R);
        Warehouse->IsVisible = false;
        Select->IsVisible = true;
        switch (label)
        {
            case "duplicate": Choices("道具管理", "道具管理"); break;
            case "ambiguous": Choices("道具管理", "雇员仓库"); break;
            case "unreadable": Choices(null, "道具管理"); break;
            case "empty": Choices(); break;
            case "owner": WrongMenuOwner(); break;
            case "zero": Select->Id = 0; break;
            case "disabled": Disabled = true; break;
            default: Choices(label); break;
        }
        Assert.True(this.Begin(Discard, R));
        this.Finish();
        Assert.Empty(Navigation);
        this.Expect();
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
        Assert.True(Select->IsVisible);
        Assert.Contains("核对", this.service.LastSummaryMessage);
    }

    [Theory]
    [InlineData("道具管理")]
    [InlineData("  雇员仓库  ")]
    [InlineData("管理道具")]
    [InlineData("管理物品")]
    public void D3_OneExactEntryWinsOverDecoysAndSupportsReturn(string label)
    {
        Load(R);
        Warehouse->IsVisible = false;
        Select->IsVisible = true;
        Choices("购买仓库扩充服务", "在市场出售", label, "派遣");
        Assert.True(this.Begin(Discard, R));
        OnRequest = () => Remove(R);
        this.Finish();
        Assert.Equal(new[] { "菜单2:2", "关闭1", "返回" }, Navigation);
        this.Expect(Drop(R));
        this.AssertReceipt(1, 4, 0, 0, BatchDisposalStatus.Completed);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("owner")]
    [InlineData("other")]
    public void D3_ExitAlsoNeedsAnUnambiguousMainMenu(string fault)
    {
        this.Start(Discard, R);
        OnRequest = () => Remove(R);
        this.Until(() => Select->IsVisible);
        if (fault == "owner") WrongMenuOwner();
        else if (fault == "duplicate") Choices("道具管理", "道具管理");
        else Choices("整理仓库");
        this.Finish();
        this.Expect(Drop(R));
        Assert.Equal(new[] { "关闭1" }, Navigation);
        this.AssertReceipt(1, 4, 0, 0, BatchDisposalStatus.Aborted);
        Assert.True(Select->IsVisible);
    }

    [Fact]
    public void D3_RejectedManagementCallbackIsNotRepeated()
    {
        Load(R);
        Warehouse->IsVisible = false;
        Select->IsVisible = true;
        MenuIgnored = true;
        Assert.True(this.Begin(Discard, R));
        this.Finish();
        Assert.Equal(new[] { "菜单2:0" }, Navigation);
        this.Expect();
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
    }

    [Theory]
    [InlineData("id", AtkEventType.MouseDown)]
    [InlineData("between-no-notice", AtkEventType.MouseUp)]
    [InlineData("id", AtkEventType.MouseClick)]
    [InlineData("id", AtkEventType.MouseUp)]
    [InlineData("address", AtkEventType.MouseDown)]
    [InlineData("reuse", AtkEventType.MouseDown)]
    [InlineData("reuse", AtkEventType.MouseClick)]
    [InlineData("reuse", AtkEventType.MouseUp)]
    [InlineData("hide", AtkEventType.MouseDown)]
    [InlineData("hide", AtkEventType.MouseClick)]
    [InlineData("destroy", AtkEventType.MouseClick)]
    [InlineData("owner", AtkEventType.MouseDown)]
    [InlineData("new-prompt", AtkEventType.MouseDown)]
    [InlineData("between", AtkEventType.MouseUp)]
    public void D4_ReplacedTalkIsNotClickedOnLaterFrames(string fault, AtkEventType step)
    {
        this.Start(Discard, R, SecondOwner);
        OnRequest = () => Remove(Commands.Last().Target);
        this.Until(() => Select->IsVisible);
        Select->IsVisible = false;
        Talk->IsVisible = true;
        OnTalk = type =>
        {
            if (type != step) return;
            OnTalk = null;
            switch (fault)
            {
                case "id": Talk->Id++; break;
                case "address": AnotherTalk = true; break;
                case "reuse": WindowChanged!(TalkAddon, false); break;
                case "hide": Talk->IsVisible = false; break;
                case "destroy": this.service.OnWindowChanged(TalkAddon, false, closing: true); WindowChanged!(TalkAddon, false); break;
                case "owner": Active = 3; break;
                case "new-prompt": Show(Next); break;
            }
        };
        this.service.Advance();
        if (fault == "between") { Talk->Id++; WindowChanged!(TalkAddon, false); }
        if (fault == "between-no-notice") Talk->Id++;
        if (fault == "hide") Talk->IsVisible = true;
        if (fault == "owner") Active = 2;
        for (var i = 0; i < 5; i++) this.service.Advance(0.4);
        this.Finish();
        this.Expect(Drop(R));
        var expected = new List<string> { "关闭1", "MouseDown" };
        if (step != AtkEventType.MouseDown) expected.Add("MouseClick");
        if (step == AtkEventType.MouseUp) expected.Add("MouseUp");
        Assert.Equal(expected, Navigation);
        this.AssertReceipt(1, 4, 0, 0, BatchDisposalStatus.Aborted);
        Assert.Contains(SecondOwner, Cells);
        if (fault == "new-prompt") Assert.True(Prompt->IsVisible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void D4_OpeningTalkIsAlsoGuardedAcrossFrames(bool sameAddress)
    {
        Load(R);
        Warehouse->IsVisible = false;
        Select->IsVisible = true;
        Assert.True(this.Begin(Discard, R));
        Select->IsVisible = false;
        Talk->IsVisible = true;
        OnTalk = _ =>
        {
            OnTalk = null;
            if (!sameAddress) AnotherTalk = true;
            WindowChanged!(TalkAddon, false);
        };
        for (var i = 0; i < 6; i++) this.service.Advance(0.4);
        this.Finish();
        this.Expect();
        Assert.Equal(new[] { "MouseDown" }, Navigation);
        this.AssertReceipt(0, 0, 0, 0, BatchDisposalStatus.Aborted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D4_SameTalkCanAdvanceMultipleLinesAndNextRetainer(bool refresh)
    {
        this.Start(Discard, R, SecondOwner);
        OnRequest = () => Remove(Commands.Last().Target);
        var expected = new List<string>();
        for (var owner = 2; owner <= 3; owner++)
        {
            this.Until(() => Active == (ulong)owner && Select->IsVisible);
            Assert.Equal((ulong)owner, Active);
            Select->IsVisible = false;
            Talk->Id++;
            Talk->IsVisible = true;
            WindowChanged!(TalkAddon, false);
            var lines = 0;
            OnTalk = type =>
            {
                if (type != AtkEventType.MouseClick) return;
                if (++lines < 3) { if (refresh) WindowChanged!(TalkAddon, true); return; }
                Talk->IsVisible = false;
                this.service.OnWindowChanged(TalkAddon, false, closing: true);
                Select->IsVisible = true;
            };
            this.Until(() => lines >= 3);
            if (owner == 3) expected.Add("选择3");
            expected.Add("关闭1");
            for (var i = 0; i < 3; i++)
            {
                expected.AddRange(["MouseDown", "MouseClick"]);
                if (!refresh && i != 2) expected.Add("MouseUp");
            }
            expected.Add("返回");
        }
        this.Finish();
        this.Expect(Drop(R), Drop(SecondOwner, 2));
        Assert.Equal(expected, Navigation);
        this.AssertReceipt(2, 8, 0, 0, BatchDisposalStatus.Completed);
    }
}
