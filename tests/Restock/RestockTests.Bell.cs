using Dalamud.Game.ClientState.Conditions;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

internal sealed partial class RestockTests
{
    private void BellReoccupied()
    {
        this.AutoBellVisit();
        this.Show(1, "list");
        this.Wait(600);
        this.Show(0, "list");
        this.Wait(3000);
        this.Check(!this.service.IsRunning && Actions.Last() == "exit");
    }

    private void AutoBellVisit(bool interacted = true, bool foreignDuringExit = false)
    {
        this.condition.Flags.Clear();
        this.Start(0, "");
        this.Check(this.service.IsOpeningBell);
        if (interacted)
        {
            this.bell.Phase = BellPhase.Opening;
            this.Wait(200);
        }
        this.bell.Phase = BellPhase.Engaged;
        this.condition.Flags.Add(ConditionFlag.OccupiedSummoningBell);
        this.Show(0, "list");
        this.Wait(1000);
        this.Show(1, "menu");
        this.Wait(900);
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.Show(1, "menu");
        this.Wait(300);
        if (foreignDuringExit)
        {
            this.Show(2, "list", "menu");
            this.Wait(100);
        }
        this.Show(0, "list");
        this.Wait(300);
        this.Check(this.service.CompletedMoves == 1 && Actions.Last() == "exit");
    }

    private void ReleaseOwnBell()
    {
        this.AutoBellVisit();
        this.Wait(1000);
        this.Check(this.service.IsRunning && Actions.Last() == "close list");
        this.Show(0);
        this.condition.Flags.Clear();
        this.bell.Phase = BellPhase.Idle;
        this.Wait(100);
        this.Check(this.service.Status == RecipeRestockStatus.Completed && !this.inventory.SuspendPassiveRetainerScan);
    }

    private void BellReleaseTimeout()
    {
        this.AutoBellVisit();
        this.Wait(5000);
        this.Check(this.service.Status == RecipeRestockStatus.Completed && Actions.Count(a => a == "close list") == 1
            && this.service.LastSummaryMessage.Contains("关闭传唤铃"));
    }

    private void KeepForeignBell(string change)
    {
        this.AutoBellVisit(change != "manual", change == "duringExit");
        if (change == "replaced")
            ListId++;
        if (change == "retainer")
            this.Show(2, "menu");
        if (change == "venture")
            this.Show(0, "list", "RetainerTaskAsk");
        if (change == "stopped")
            this.service.Stop();
        this.Wait(5000);
        this.Check(!this.service.IsRunning && Actions.Last() == "exit");
    }

    private void TwoRetainers()
    {
        this.Show(0, "list");
        this.Check(this.service.TryStart("学者", [new("A", "壹月夜色", 2201, "博学治愈巫书", 1, 1, true),
            new("B", "其他雇员", 5721, "咏唱魔晶石叁型", 999, 1)], out _, forceAutoBell: true));
        this.now = DateTime.UtcNow;
        CallbackResult = false;
        for (ulong id = 1; id <= 2; id++)
        {
            this.Wait(2000);
            this.Check(Actions.Last() == (id == 1 ? "select 1" : "select 0"));
            this.Show(id, "menu");
            this.Wait(900);
            this.Show(id, "warehouse");
            this.Wait(1000);
            this.Check(this.service.CompletedMoves == (int)id);
            this.Show(id, "menu");
            this.Wait(300);
            this.Show(0, "list");
        }
        this.Wait(1000);
        this.Check(this.service.Status == RecipeRestockStatus.Completed && this.service.SkippedDetails.Count == 0
            && SlotTransferExecutor.Transfers.SequenceEqual([("壹月夜色", 2201u, true), ("其他雇员", 5721u, false)]));
    }
}
