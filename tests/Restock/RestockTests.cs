using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using StockMate.Inventory;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

internal sealed partial class RestockTests
{
    private readonly InventoryScanService inventory = new();
    private readonly IClientState client = new();
    private readonly ICondition condition = new();
    private readonly BellInteractService bell;
    private readonly RecipeRestockService service;
    private readonly Action<DateTime> tick;
    private DateTime now = DateTime.UtcNow;
    private bool busy;

    private RestockTests()
    {
        this.bell = new(this.condition);
        Pending = false;
        Actions.Clear();
        SlotTransferExecutor.Transfers.Clear();
        WarehouseId = 10;
        MenuId = 20;
        ListId = 30;
        Entries.Clear();
        Entries.AddRange([new(0, "其他雇员", true), new(1, "壹月夜色", true)]);
        TalkId = 19;
        Speaker = Entries[1].Name;
        Body = "能不能不要随便找我啊。";
        OnReadTalk = null;
        MainMenu = CallbackResult = true;
        this.service = new(new(), new(), this.condition, this.client, new(), new(), new(),
            this.inventory, () => this.busy, this.bell);
        this.tick = typeof(RecipeRestockService).GetMethod("Tick", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Action<DateTime>>(this.service);
    }

    private static int Main()
    {
        Action<RestockTests>[] cases =
        [
            t => t.ScanAndRelease(true), t => t.ScanAndRelease(false), t => t.ScanAndRelease(false, warehouse: true),
            t => t.ScanTimeout(false), t => t.ScanTimeout(true), t => t.ScanPending(), t => t.ScanStaleId(),
            t => t.ScanKeepOpen("manual"), t => t.ScanKeepOpen("existing"), t => t.ScanKeepOpen("searching"),
            t => t.ScanKeepOpen("replaced"), t => t.ScanKeepOpen("retainer"), t => t.ScanKeepOpen("venture"),
            t => t.ScanKeepOpen("stopped"), t => t.ScanKeepOpen("combat"), t => t.ScanKeepOpen("otherTask"),
            t => t.ScanKeepOpen("lost"), t => t.ScanKeepOpen("skipped"), t => t.ScanKeepOpen("noExit"),
            t => t.ScanKeepOpen("character"),
            t => t.ScanKeepOpen("duringExit"), t => t.ScanKeepOpen("menuReplaced"),
            t => t.BellReoccupied(), t => t.NewListBeforeMenu(), t => t.KeepForeignBell("duringExit"),
            t => t.ReleaseOwnBell(), t => t.BellReleaseTimeout(), t => t.KeepForeignBell("manual"),
            t => t.KeepForeignBell("replaced"), t => t.KeepForeignBell("retainer"),
            t => t.KeepForeignBell("venture"), t => t.KeepForeignBell("stopped"), t => t.TwoRetainers(),
            t => t.FalseCallbacksWithRealWindows(), t => t.FalseWarehouseCallback(), t => t.ForeignMenuAfterFalseCallback(),
            t => t.PreviousIdClearsWhileListVisible(), t => t.BackToListAfterTalk(), t => t.ManualMenuReplacedWhileWaiting(),
            t => t.PreviousIdDuringSelection(), t => t.TargetArrivesBeforeListCloses(),
            t => t.LongerRotation(450), t => t.LongerRotation(1000), t => t.RotationDeadline(),
            t => t.ManualMenuReplaced(), t => t.ManualWindowReplaced(true), t => t.ManualWindowReplaced(false), t => t.ManualWindowChangesType(),
            t => t.WarehouseReplacedAfterCloseSent(), t => t.VentureWindow("RetainerTaskAsk"), t => t.VentureWindow("RetainerTaskResult"),
            t => t.Rotation(), t => t.InterruptedOpen(), t => t.ForeignStart(), t => t.StaleId(),
            t => t.ListNeverLeaves(true), t => t.ListNeverLeaves(false), t => t.SessionEnds(),
            t => t.UnknownRow(), t => t.IdentityChangedBeforeMove(), t => t.OverlappingList(),
            t => t.ChangedDuringVerification(), t => t.ChangedDuringClose(), t => t.NormalVisit(),
            t => t.StopWaiting(), t => t.OtherTask(), t => t.Logout(), t => t.Zoning(),
            t => t.ListFades(), t => t.RejectedMenu(), t => t.TalkStays(), t => t.LostTarget(),
            t => t.RetryTalk(false), t => t.RetryTalk(true), t => t.NewTalkPage(), t => t.SlowTalkCompletesExternally(),
            t => t.TalkDeadline(false), t => t.TalkDeadline(true), t => t.TalkNotReady(),
            t => t.TalkChanged("retainer"), t => t.TalkChanged("speaker"), t => t.TalkChanged("window"),
            t => t.TalkChanged("list"), t => t.TalkChanged("menu"), t => t.TalkChanged("prompt"),
            t => t.TalkChanged("stopped"), t => t.TalkChanged("bell"), t => t.TalkChanged("venture"),
            t => t.TalkChanged("otherTask"), t => t.TalkChanged("closing"), t => t.TalkChanged("zoning"),
            t => t.ForeignGreeting(), t => t.GreetingChangesWhileReading(), t => t.ClosedMenuStillVisible(),
            t => t.ReturnGap(), t => t.CloseForeignMenu(), t => t.BellAlreadyOccupied(),
            t => t.BellSessionEnds(), t => t.PreselectedWarehouse(), t => t.PreselectedMenu(),
            t => t.OtherDialogue(), t => t.ListReturnsOverWarehouse(), t => t.VentureMenu(),
            t => t.CloseUnresponsive(), t => t.ExitUnresponsive(), t => t.ListRowChanges(),
            t => t.SessionReplaced(), t => t.StaleManualId(), t => t.ReplacedWarehouse(),
            t => t.OtherMenuBeforeClose(), t => t.LostBellDuringExit(), t => t.SessionReplacedDuringClose(),
        ];
        var failed = 0;
        foreach (var test in cases)
        {
            try { test(new()); }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine(ex.Message + " " + ex.StackTrace?.Split('\n').FirstOrDefault(s => s.Contains("Tests.") && !s.Contains("Check(")));
            }
        }
        Console.WriteLine($"通过 {cases.Length - failed}/{cases.Length}");
        return failed;
    }

    private void Check(bool ok)
    {
        if (!ok)
            throw new Exception($"{this.service.Status} {this.service.CurrentStepDescription} [{string.Join(", ", Actions)}]");
    }

    private void Show(ulong id, params string[] windows)
    {
        this.inventory.ActiveRetainerId = id;
        Visible.Clear();
        Visible.UnionWith(windows);
    }

    // 使用虚拟时间，所有窗口变化均发生在两次框架更新之间。
    private void Wait(int ms)
    {
        for (var i = 0; i < ms && (this.service.IsRunning || this.service.IsOpeningBell); i += 50)
        {
            this.now = this.now.AddMilliseconds(50);
            this.tick(this.now);
        }
    }

    private void Start(ulong id = 0, string window = "list", bool automatic = true)
    {
        this.Show(id, window);
        this.Check(this.service.TryStart("学者", [new("A", "壹月夜色", 2201, "博学治愈巫书", 1, 1)],
            out _, forceAutoBell: automatic));
        this.now = DateTime.UtcNow;
        this.Wait(50);
    }

    private void Select()
    {
        this.Start();
        this.Wait(1000);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void Open()
    {
        this.Select();
        this.Show(1, "menu");
        this.Wait(900);
        this.Check(Actions.SequenceEqual(["select 1", "open"]));
    }

    private void Conflict() => this.Check(this.service.Status == RecipeRestockStatus.Aborted
        && this.service.CurrentStepDescription.StartsWith("雇员操作冲突", StringComparison.Ordinal)
        && !this.inventory.SuspendPassiveRetainerScan);

    private void FalseCallbacksWithRealWindows()
    {
        CallbackResult = false;
        this.NormalVisit();
    }

    private void FalseWarehouseCallback()
    {
        this.Select();
        CallbackResult = false;
        this.Show(1, "menu");
        this.Wait(900);
        this.Show(1, "warehouse");
        this.Wait(400);
        this.Check(this.service.CompletedMoves == 1 && Actions.SequenceEqual(["select 1", "open", "move", "verify"]));
    }

    private void ForeignMenuAfterFalseCallback()
    {
        CallbackResult = false;
        this.Select();
        this.Show(2, "menu");
        this.Wait(500);
        this.Show(1, "menu");
        this.Wait(500);
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void PreviousIdDuringSelection()
    {
        this.Start(2);
        this.Wait(1000);
        this.Show(2);
        this.Wait(50);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1", "open"]));
    }

    private void TargetArrivesBeforeListCloses()
    {
        this.Select();
        this.Show(1, "list");
        this.Wait(2000);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1", "open"]));
    }

    private void LongerRotation(int listMs)
    {
        CallbackResult = false;
        this.Start(2, "menu");
        for (ulong id = 2; id <= 11; id++)
        {
            this.Show(id, "menu");
            this.Wait(1200);
            this.Show(id, "list");
            this.Wait(listMs);
        }
        this.Check(this.service.IsRunning && (listMs > 450 || Actions.Count == 0));
        this.Wait(1000);
        this.Show(1, "menu");
        this.Wait(900);
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(this.service.CompletedMoves == 1 && Actions.Count(a => a == "open") == 1);
    }

    private void RotationDeadline()
    {
        this.Start(2, "menu");
        for (ulong id = 2; id <= 19; id++)
        {
            this.Show(id, "menu");
            this.Wait(1000);
            this.Show(id, "list");
            this.Wait(1000);
        }
        this.Check(Actions.All(a => a == "select 1"));
        this.Conflict();
    }

    private void ManualWindowReplaced(bool beforePreparation)
    {
        this.Show(1, "warehouse");
        this.Check(this.service.TryStart("学者", [new("A", "壹月夜色", 2201, "博学治愈巫书", 1, 1)], out _));
        this.now = DateTime.UtcNow;
        if (!beforePreparation)
            this.Wait(50);
        WarehouseId++;
        this.Wait(400);
        this.Check(Actions.Count == 0);
        this.Conflict();
    }

    private void ManualMenuReplaced()
    {
        this.Start(1, "menu", automatic: false);
        MenuId++;
        this.Wait(500);
        this.Check(Actions.Count == 0);
        this.Conflict();
    }

    private void ManualWindowChangesType()
    {
        this.Show(1, "menu");
        this.Check(this.service.TryStart("学者", [new("A", "壹月夜色", 2201, "博学治愈巫书", 1, 1)], out _));
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(Actions.Count == 0);
        this.Conflict();
    }

    private void WarehouseReplacedAfterCloseSent()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.Check(Actions.Last() == "close warehouse");
        WarehouseId++;
        this.Wait(50);
        this.Show(1, "menu");
        this.Wait(600);
        this.Check(!Actions.Contains("exit"));
        this.Conflict();
    }

    private void VentureWindow(string window)
    {
        this.Select();
        this.Show(1, "menu", window);
        this.Wait(500);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void PreviousIdClearsWhileListVisible()
    {
        CallbackResult = false;
        this.Start(2);
        this.Wait(1000);
        this.Show(0, "list");
        this.Wait(50);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1", "open"]));
    }

    private void BackToListAfterTalk()
    {
        this.Select();
        this.Show(1, "talk");
        this.Wait(500);
        this.Show(1, "list");
        this.Wait(2000);
        this.Check(Actions.SequenceEqual(["select 1", "talk", "select 1"]));
    }

    private void ManualMenuReplacedWhileWaiting()
    {
        this.Select();
        this.service.Stop();
        this.Start(1, "menu", automatic: false);
        this.Wait(100);
        MenuId++;
        this.Wait(2400);
        this.Check(Actions.SequenceEqual(["select 1"]));
        this.Conflict();
    }

    private void NewListBeforeMenu()
    {
        this.Select();
        ListId++;
        this.Show(1, "list");
        this.Wait(50);
        this.Show(1, "menu");
        this.Wait(500);
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void Rotation()
    {
        this.Start(1, "menu");
        for (ulong id = 1; id <= 10; id++)
        {
            this.Show(id, "menu");
            this.Wait(1050);
            this.Show(id, "talk");
            this.Wait(250);
            this.Show(id, "list");
            this.Wait(50);
        }
        this.Check(this.service.IsRunning && Actions.Count == 0);
        this.Wait(950);
        this.Check(Actions.SequenceEqual(["select 1"]));
        this.Show(1, "menu");
        this.Wait(900);
        this.Show(1, "warehouse");
        this.Wait(400);
        this.Check(this.service.CompletedMoves == 1);
    }

    private void InterruptedOpen()
    {
        this.Open();
        this.Show(0, "list");
        this.Wait(100);
        this.Show(2, "warehouse");
        this.Wait(1500);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.Count == 2);
        this.Show(0, "list");
        this.Wait(1000);
        this.Show(1, "menu");
        this.Wait(900);
        this.Check(Actions.SequenceEqual(["select 1", "open", "select 1", "open"]));
    }

    private void ForeignStart()
    {
        this.Start(2, "warehouse");
        this.Wait(1000);
        this.Show(2, "menu");
        this.Wait(1000);
        this.Show(2, "talk");
        this.Wait(40000);
        this.Check(Actions.Count == 0);
        this.Conflict();
    }

    private void StaleId()
    {
        this.Start(1);
        this.Wait(100);
        this.Check(Actions.Count == 0);
        this.Wait(900);
        this.Check(Actions.SequenceEqual(["select 1"]));
    }

    private void ListNeverLeaves(bool fired)
    {
        CallbackResult = fired;
        this.Start();
        this.Wait(1300);
        this.Check(Actions.Count == 1);
        this.Wait(40000);
        this.Check(Actions.Count is >= 2 and <= 3 && Actions.All(a => a == "select 1"));
        this.Conflict();
    }

    private void SessionEnds()
    {
        this.Select();
        this.Show(0);
        this.condition.Flags.Clear();
        this.Wait(2500);
        this.Conflict();
    }

    private void UnknownRow()
    {
        Entries.RemoveAt(1);
        this.Start();
        this.Wait(1500);
        this.Check(Actions.Count == 0);
    }

    private void IdentityChangedBeforeMove()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(50);
        this.Show(2, "warehouse");
        this.Wait(500);
        this.Check(Actions.Count == 2);
        this.Conflict();
    }

    private void OverlappingList()
    {
        this.Open();
        this.Show(1, "warehouse", "list");
        this.Wait(1200);
        this.Check(Actions.Count == 2);
    }

    private void ChangedDuringVerification()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(100);
        this.Check(Actions.Last() == "move");
        this.Show(2, "warehouse");
        this.Wait(500);
        this.Check(Actions.Last() == "move");
        this.Conflict();
    }

    private void ChangedDuringClose()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(900);
        this.Show(2, "warehouse");
        this.Wait(900);
        this.Check(!Actions.Contains("close warehouse"));
        this.Conflict();
    }

    private void NormalVisit()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.Show(1, "menu");
        this.Wait(300);
        this.Show(0, "list");
        this.Wait(1000);
        this.Check(this.service.Status == RecipeRestockStatus.Completed && this.service.CompletedMoves == 1
            && Actions.SequenceEqual(["select 1", "open", "move", "verify", "close warehouse", "exit"]));
    }

    private void StopWaiting()
    {
        this.Start(2, "menu");
        this.service.Stop();
        this.Check(this.service.Status == RecipeRestockStatus.Stopped && Actions.Count == 0
            && !this.inventory.SuspendPassiveRetainerScan);
    }

    private void ListFades()
    {
        this.Select();
        this.Show(1, "list");
        this.Wait(50);
        this.Show(1, "list", "menu");
        this.Wait(50);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 1", "open"]));
    }

    private void RejectedMenu()
    {
        this.Select();
        CallbackResult = false;
        this.Show(1, "menu");
        this.Wait(2000);
        this.Check(Actions.SequenceEqual(["select 1", "open"]));
    }

    private void TalkStays()
    {
        this.Select();
        this.Show(1, "talk");
        this.Wait(2000);
        this.Check(Actions.SequenceEqual(["select 1", "talk"]));
    }

    private void LostTarget()
    {
        this.Open();
        this.Show(0);
        this.Wait(200);
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(Actions.Count == 2);
    }

    private void ReturnGap()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.Show(1, "menu");
        this.Wait(300);
        this.Show(0);
        this.Wait(300);
        this.Show(0, "list");
        this.Wait(900);
        this.Check(this.service.Status == RecipeRestockStatus.Completed);
    }

    private void CloseForeignMenu()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.Show(1, "menu");
        MainMenu = false;
        this.Wait(600);
        this.Check(!Actions.Contains("exit"));
        this.Conflict();
    }

    private void BellAlreadyOccupied()
    {
        this.bell.Phase = BellPhase.Engaged;
        this.Start(2, "talk");
        this.Wait(500);
        this.Check(this.service.IsRunning && Actions.Count == 0 && this.bell.IsBellEngaged);
    }

    private void BellSessionEnds()
    {
        this.condition.Flags.Clear();
        this.Start(0, "");
        this.Check(this.service.IsOpeningBell);
        this.bell.Phase = BellPhase.Engaged;
        this.condition.Flags.Add(ConditionFlag.OccupiedSummoningBell);
        this.Wait(300);
        this.condition.Flags.Clear();
        this.bell.Phase = BellPhase.Idle;
        this.Wait(2200);
        this.Conflict();
    }

    private void PreselectedWarehouse()
    {
        this.Start(1, "warehouse");
        this.Wait(700);
        this.Check(Actions.Count == 0);
    }

    private void PreselectedMenu()
    {
        this.Start(1, "menu", automatic: false);
        this.Wait(400);
        this.Check(Actions.SequenceEqual(["open"]));
    }

    private void OtherDialogue()
    {
        this.Select();
        this.condition.Flags.Clear();
        this.Show(1, "talk");
        this.Wait(2400);
        this.Check(Actions.Count == 1);
        this.Conflict();
    }

    private void ListReturnsOverWarehouse()
    {
        this.Open();
        this.Show(1, "list", "warehouse");
        this.Wait(100);
        this.Show(1, "warehouse");
        this.Wait(400);
        this.Check(Actions.Count == 2);
    }

    private void VentureMenu()
    {
        this.Select();
        MainMenu = false;
        this.Show(1, "menu");
        this.Wait(1500);
        this.Show(0, "list");
        this.Wait(900);
        this.Check(Actions.SequenceEqual(["select 1", "select 1"]));
    }

    private void CloseUnresponsive()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(3000);
        this.Check(Actions.Count(a => a == "close warehouse") == 1);
    }

    private void ExitUnresponsive()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        CallbackResult = false;
        this.Show(1, "menu");
        this.Wait(1600);
        this.Check(Actions.Count(a => a == "exit") == 1);
    }

    private void ListRowChanges()
    {
        this.Start();
        this.Wait(300);
        Entries[1] = new(3, "壹月夜色", true);
        this.Wait(200);
        this.Check(Actions.Count == 0);
        this.Wait(500);
        this.Check(Actions.SequenceEqual(["select 3"]));
    }

    private void SessionReplaced()
    {
        this.Open();
        this.condition.Flags.Clear();
        this.Show(0);
        this.Wait(500);
        this.condition.Flags.Add(ConditionFlag.OccupiedSummoningBell);
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(Actions.Count == 2);
        this.Show(0, "list");
        this.Wait(900);
        this.Check(Actions.SequenceEqual(["select 1", "open", "select 1"]));
    }

    private void StaleManualId()
    {
        this.Show(1, "list");
        this.Check(this.service.TryStart("学者", [new("A", "壹月夜色", 2201, "博学治愈巫书", 1, 1)], out _));
        this.Show(1, "menu");
        this.Wait(600);
        this.Check(Actions.Count == 0);
    }

    private void ReplacedWarehouse()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(50);
        WarehouseId++;
        this.Wait(100);
        this.Check(Actions.Count == 2);
        this.Conflict();
    }

    private void OtherMenuBeforeClose()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(900);
        this.Show(1, "menu");
        this.Wait(500);
        this.Check(!Actions.Contains("exit"));
    }

    private void LostBellDuringExit()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.condition.Flags.Clear();
        this.Show(1, "menu");
        this.Wait(2400);
        this.Check(!Actions.Contains("exit"));
        this.Conflict();
    }

    private void SessionReplacedDuringClose()
    {
        this.Open();
        this.Show(1, "warehouse");
        this.Wait(1000);
        this.condition.Flags.Clear();
        this.Show(0);
        this.Wait(500);
        this.condition.Flags.Add(ConditionFlag.OccupiedSummoningBell);
        this.Show(1, "warehouse");
        this.Wait(500);
        this.Check(Actions.Count(a => a == "close warehouse") == 1);
        this.Conflict();
    }

    private void OtherTask() { this.Start(); this.busy = true; this.CheckGuard(); }
    private void Logout() { this.Start(); this.client.IsLoggedIn = false; this.CheckGuard(); }
    private void Zoning() { this.Start(); this.condition.Flags.Add(ConditionFlag.BetweenAreas); this.CheckGuard(); }
    private void CheckGuard()
    {
        this.Wait(100);
        this.Check(this.service.Status == RecipeRestockStatus.Aborted && Actions.Count == 0
            && !this.service.CurrentStepDescription.StartsWith("雇员操作冲突", StringComparison.Ordinal));
    }
}
