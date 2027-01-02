using Dalamud.Game.ClientState.Conditions;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

internal sealed partial class RestockTests
{
    private void BeginTalk(bool leaving)
    {
        if (leaving)
        {
            this.Open();
            this.Show(1, "warehouse");
            this.Wait(1000);
            this.Show(1, "menu");
            this.Wait(500);
            this.Check(Actions.Last() == "exit");
            Body = "下次再来吧。";
        }
        else
            this.Select();
        this.Show(1, "talk");
    }

    private void RetryTalk(bool leaving)
    {
        CallbackResult = false;
        this.BeginTalk(leaving);
        this.Wait(2000);
        this.Check(Actions.Count(a => a == "talk") == 1);
        this.Wait(1200);
        this.Check(Actions.Count(a => a == "talk") == 2);
        if (!leaving)
        {
            this.Show(1, "menu");
            this.Wait(500);
            this.Show(1, "warehouse");
            this.Wait(1000);
            this.Show(1, "menu");
            this.Wait(500);
        }
        this.Show(0, "list");
        this.Wait(1000);
        this.Check(this.service.Status == RecipeRestockStatus.Completed && this.service.CompletedMoves == 1);
        this.Check(Actions.Where(a => a != "talk").SequenceEqual(["select 1", "open", "move", "verify", "close warehouse", "exit"]));
    }

    private void NewTalkPage()
    {
        this.BeginTalk(false);
        this.Wait(450);
        Body = "还有什么需要我做的吗？";
        this.Wait(450);
        this.Check(Actions.SequenceEqual(["select 1", "talk", "talk"]));
    }

    private void SlowTalkCompletesExternally()
    {
        this.BeginTalk(false);
        this.Wait(1800);
        this.Show(1, "menu");
        this.Wait(3500);
        this.Check(Actions.SequenceEqual(["select 1", "talk", "open"]));
    }

    private void TalkDeadline(bool leaving)
    {
        this.BeginTalk(leaving);
        this.Wait(32000);
        this.Check(this.service.Status == RecipeRestockStatus.Aborted);
        this.Check(Actions.Count(a => a == "talk") == 3);
        this.Check(Actions.Count(a => a == "move") == (leaving ? 1 : 0));
    }

    private void TalkNotReady()
    {
        Body = "";
        this.BeginTalk(false);
        this.Wait(1000);
        this.Check(Actions.SequenceEqual(["select 1"]));
        Body = "您好。";
        this.Wait(350);
        this.Check(Actions.SequenceEqual(["select 1", "talk"]));
    }

    private void TalkChanged(string change)
    {
        this.BeginTalk(change == "closing");
        this.Wait(600);
        this.Check(Actions.Last() == "talk");
        var count = Actions.Count;
        switch (change)
        {
            case "retainer": this.Show(2, "talk"); break;
            case "speaker": Speaker = Entries[0].Name; break;
            case "window": TalkId++; break;
            case "list": this.Show(1, "talk", "list"); break;
            case "menu": this.Show(1, "talk", "menu"); break;
            case "prompt": this.Show(1, "talk", "yesno"); break;
            case "stopped": this.service.Stop(); break;
            case "bell": this.condition.Flags.Clear(); break;
            case "venture": this.Show(1, "talk", "RetainerTaskAsk"); break;
            case "otherTask": this.busy = true; break;
            case "closing": this.Show(2, "talk"); break;
            case "zoning": this.condition.Flags.Add(ConditionFlag.BetweenAreas); break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        this.Wait(4500);
        this.Check(Actions.Count == count);
    }

    private void ForeignGreeting()
    {
        Speaker = Entries[0].Name;
        this.BeginTalk(false);
        this.Wait(3800);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void GreetingChangesWhileReading()
    {
        this.BeginTalk(false);
        OnReadTalk = () => Speaker = Entries[0].Name;
        this.Wait(4100);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void ClosedMenuStillVisible()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.Show(1, "menu", "talk");
        this.Wait(800);
        this.Check(Actions.Last() == "close warehouse");
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.Last() == "exit");
    }
}
