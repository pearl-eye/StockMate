using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

internal sealed partial class RestockTests
{
    private RetainerAutoScanService scan = null!;
    private readonly Dalamud.Plugin.Services.IPlayerState scanPlayer = new();

    private void CheckScan(bool ok)
    {
        if (!ok)
            throw new Exception($"{this.scan.Status} {this.scan.CurrentStepDescription} [{string.Join(", ", Actions)}]");
    }

    private void WaitScan(int ms)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var tickScan = typeof(RetainerAutoScanService).GetMethod("Tick", flags)!.CreateDelegate<Action<DateTime>>(this.scan);
        for (var i = 0; i < ms && (this.scan.IsRunning || this.scan.IsOpeningBell); i += 50)
        {
            this.now = this.now.AddMilliseconds(50);
            tickScan(this.now);
        }
    }

    private void StartScan(string change = "")
    {
        this.scan = new(new(), new(), this.condition, this.client, this.scanPlayer, new(), new(), this.inventory, this.bell)
        {
            IsOtherTaskRunning = () => this.busy,
        };
        var ready = change is "manual" or "existing";
        this.Show(0, ready ? ["list"] : []);
        if (!ready)
            this.condition.Flags.Clear();
        this.CheckScan(this.scan.TryStartFullScan(out _, forceAutoBell: change != "manual"));
        this.now = DateTime.UtcNow;
        if (!ready)
        {
            this.CheckScan(this.scan.IsOpeningBell);
            if (change != "searching")
                this.bell.Phase = BellPhase.Opening;
            this.WaitScan(150);
            this.bell.Phase = BellPhase.Engaged;
            this.condition.Flags.Add(ConditionFlag.OccupiedSummoningBell);
            this.Show(0, "list");
        }
        this.WaitScan(500);
        this.CheckScan(Actions.SequenceEqual(["select 1"]));
        this.Show(1, "menu");
        this.WaitScan(500);
        this.CheckScan(this.scan.CompletedCount == 1 && Actions.Last() == "exit");
        this.Show(0, "list");
        this.WaitScan(500);
        this.CheckScan(this.scan.IsRunning && Actions.Last() == "select 0" && !Actions.Contains("close list"));
    }

    private void ScanLast(string change = "")
    {
        this.StartScan(change);
        this.inventory.CaptureReady = change is not ("warehouse" or "skipped");
        this.Show(2, "menu");
        this.WaitScan(450);
        if (!this.inventory.CaptureReady)
        {
            this.WaitScan(1500);
            this.CheckScan(Actions.Last() == "open");
            this.Show(2, "warehouse");
            this.inventory.CaptureReady = change != "skipped";
            this.WaitScan(change == "skipped" ? 3700 : 200);
            this.CheckScan(Actions.Last() == "close warehouse");
            this.Show(2, "menu");
            this.WaitScan(300);
        }
        if (change == "noExit")
            this.Show(0, "list");
        if (change == "menuReplaced")
            MenuId++;
        this.WaitScan(50);
        if (change == "duringExit")
        {
            this.Show(1, "menu");
            this.WaitScan(150);
        }
        if (change == "lost")
        {
            this.Show(0);
            this.condition.Flags.Clear();
            this.WaitScan(150);
            this.condition.Flags.Add(ConditionFlag.OccupiedSummoningBell);
        }
        this.Show(change == "stale" ? 2ul : 0ul, "list");
        this.WaitScan(200);
    }

    private void ScanAndRelease(bool callback, bool warehouse = false)
    {
        CallbackResult = callback;
        this.ScanLast(warehouse ? "warehouse" : "");
        this.CheckScan(this.scan.IsRunning && this.scan.CompletedCount == 2 && this.inventory.Saves == 1
            && this.inventory.SuspendPassiveRetainerScan && Actions.Count(a => a == "exit") == 2);
        this.WaitScan(450);
        this.CheckScan(!Actions.Contains("close list"));
        this.WaitScan(300);
        this.CheckScan(this.scan.IsRunning && Actions.Last() == "close list");
        this.Show(0);
        this.WaitScan(800);
        this.CheckScan(this.scan.IsRunning);
        this.condition.Flags.Clear();
        this.WaitScan(100);
        this.CheckScan(this.scan.Status == AutoScanStatus.Completed && this.inventory.Saves == 1
            && !this.inventory.SuspendPassiveRetainerScan && Actions.Count(a => a == "close list") == 1);
    }

    private void ScanTimeout(bool pending)
    {
        this.ScanLast();
        Pending = pending;
        this.WaitScan(5000);
        this.CheckScan(this.scan.Status == AutoScanStatus.Completed && this.inventory.Saves == 1
            && this.scan.LastSummaryMessage.Contains("关闭传唤铃") && !this.inventory.SuspendPassiveRetainerScan
            && Actions.Count(a => a == "close list") == (pending ? 0 : 1));
    }

    private void ScanPending()
    {
        this.ScanLast();
        Pending = true;
        this.WaitScan(1000);
        this.CheckScan(this.scan.IsRunning && !Actions.Contains("close list"));
        Pending = false;
        this.WaitScan(200);
        this.CheckScan(Actions.Last() == "close list");
    }

    private void ScanStaleId()
    {
        this.ScanLast("stale");
        this.WaitScan(800);
        this.Show(0, "list");
        this.WaitScan(500);
        this.CheckScan(this.scan.IsRunning && !Actions.Contains("close list"));
        this.WaitScan(400);
        this.CheckScan(Actions.Last() == "close list");
    }

    private void ScanKeepOpen(string change)
    {
        this.ScanLast(change);
        switch (change)
        {
            case "replaced": ListId++; break;
            case "retainer": this.Show(2, "list"); break;
            case "venture": this.Show(0, "list", "RetainerTaskAsk"); break;
            case "stopped": this.scan.Stop(); break;
            case "combat": this.condition.Flags.Add(ConditionFlag.InCombat); break;
            case "otherTask": this.busy = true; break;
            case "character": this.scanPlayer.ContentId++; break;
        }
        this.WaitScan(500);
        this.Show(0, "list");
        this.WaitScan(5000);
        this.CheckScan(!this.scan.IsRunning && !Actions.Contains("close list") && !this.inventory.SuspendPassiveRetainerScan);
        if (change is "manual" or "existing" or "searching" or "skipped")
            this.CheckScan(this.scan.Status == AutoScanStatus.Completed && this.inventory.Saves == 1);
        if (change == "stopped")
            this.CheckScan(this.scan.Status == AutoScanStatus.Stopped && this.inventory.Saves == 1);
        if (change is "combat" or "otherTask" or "character")
            this.CheckScan(this.scan.Status == AutoScanStatus.Aborted && this.inventory.Saves == 1);
    }
}
