using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

internal enum ListSelectionPolicy
{
    ActiveOnly,
    PreferName,
    Swap,
}

internal enum NavOpenPhase { Idle, ClosingUnrelated, Selecting, WaitingMenu, OpeningWarehouse, Ready }
internal enum NavOpenOutcome { Running, Ready, Unavailable, Failed }

internal enum SelectionResult { Waiting, Selected, Unavailable }
internal enum WarehouseResult { Waiting, Sent, Ready, UnsafeMenu }
internal readonly record struct RestockWindow(ulong RetainerId, uint AddonId, bool IsWarehouse);

internal sealed unsafe class RetainerNavigationDriver(
    IGameGui gameGui, InventoryScanService inventory, IPluginLog log, ListSelectionPolicy policy)
{
    private const int MaxRestockSelections = 3;
    private const double ExternalVisitSettleSeconds = 0.75;
    private bool externalVisit;
    private bool selectRetainerSent;
    private bool openInventorySent;
    private bool closePrimarySent;
    private bool closeFallbackSent;
    private DateTime closingRetainerListSinceUtc;

    private DateTime listReadySinceUtc;
    private DateTime returnedToListAtUtc;
    private int restockSelections;
    private const int MaxRestockTalkAttempts = 3;
    private const double RestockTalkRetrySeconds = 2.5;
    private (nint Address, ushort Id, string Body)? restockTalk;
    private int restockTalkAttempts;
    private bool restockCloseSent;
    private int restockListIndex;
    private uint restockListId;
    private ulong restockListActiveId;
    private uint restockWarehouseId;
    private uint scanMenuId;
    private uint returnListId;
    private DateTime idleListSince;
    private bool closeBellSent;
    private const double BellListSettleSeconds = 0.75;
    private const double BellReleaseTimeoutSeconds = 3;

    private NavOpenPhase phase;
    private ulong targetId;
    private string targetName = string.Empty;
    private int sortOrder;
    private bool available;
    private bool openWarehouse;
    private string openPhaseLabel = string.Empty;

    internal DateTime LastActionAtUtc { get; set; }
    internal DateTime PhaseEnteredAtUtc { get; private set; }
    internal bool IsClosingUnrelated => this.phase == NavOpenPhase.ClosingUnrelated;
    internal bool RestockWarehouseRequested => this.openInventorySent;
    internal Func<DateTime, bool>? HandlePopup { get; init; }
    internal Func<ulong, bool>? GuardedWarehouseOpen { get; init; }
    internal Action? GuardedWarehouseClose { get; init; }
    private bool SingleExitAttempt => this.GuardedWarehouseClose != null;
    internal bool WarehouseCloseSent { get; private set; }
    internal Action? GuardedTalk { get; init; }

    private void EnterPhase(NavOpenPhase next, DateTime now)
    {
        this.ResetStep();
        this.phase = next;
        this.PhaseEnteredAtUtc = now;
    }

    internal bool IsListReady() =>
        RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.RetainerListAddon, out _);

    internal bool IsWarehouseReady(ulong id) => this.TryGetWarehouseAddonId(id, out _);

    internal bool TryGetWarehouseAddonId(ulong id, out uint addonId)
    {
        addonId = 0;
        if (inventory.ActiveRetainerId != id || !RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(gameGui, out var addon))
        {
            return false;
        }

        addonId = addon->Id;
        return true;
    }

    // 备料可以和其他雇员操作共用一次传唤铃会话，只操作本次选择的雇员。
    internal void BeginRestock(AutoScanRetainerTarget target, RestockWindow initial)
    {
        this.WaitForRestockList();
        this.targetId = target.RetainerId;
        this.targetName = target.Name;
        this.restockSelections = 0;
        this.externalVisit = false;
        this.selectRetainerSent = initial.RetainerId == this.targetId && this.targetId != 0;
        this.openInventorySent = this.selectRetainerSent && initial.IsWarehouse;
    }

    internal RestockWindow CurrentRestockWindow()
    {
        var id = inventory.ActiveRetainerId;
        if (id == 0 || this.RestockBlocked()
            || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.RetainerListAddon)
            || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.TalkAddon))
            return default;
        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui))
            return !RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon)
                && this.TryGetWarehouseAddonId(id, out var addonId) ? new(id, addonId, true) : default;
        return RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.SelectStringAddon, out var menu)
            && RetainerAddonHelper.FindManageItemsEntryIndex(menu) >= 0 ? new(id, menu->Id, false) : default;
    }

    internal void WaitForRestockList()
    {
        this.listReadySinceUtc = default;
        this.ResetStep();
    }

    private bool RestockBlocked() =>
        RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.ContextMenuAddon)
        || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectYesnoAddon)
        || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.RetainerSellAddon)
        || RetainerAddonHelper.IsAddonVisible(gameGui, "RetainerTaskAsk")
        || RetainerAddonHelper.IsAddonVisible(gameGui, "RetainerTaskResult");

    internal bool IsRestockWarehouseReady(ulong id) =>
        !this.RestockBlocked()
        && !RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.RetainerListAddon)
        && !RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon)
        && !RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.TalkAddon)
        && this.TryGetWarehouseAddonId(id, out var addonId) && addonId == this.restockWarehouseId;

    internal NavOpenOutcome TickRestockOpen(DateTime now, out string step, out string error)
    {
        step = $"正在等待雇员操作结束，准备选择 {this.targetName}";
        error = string.Empty;
        var active = inventory.ActiveRetainerId;
        var listVisible = RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.RetainerListAddon);
        var menu = RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon);
        var talk = RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.TalkAddon);
        var warehouse = RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui);
        var otherRetainer = active != 0 && active != this.targetId;
        var hasWindow = menu || talk || warehouse;
        if (this.RestockBlocked() || (hasWindow && (otherRetainer || !this.selectRetainerSent)))
        {
            // 其他操作已经进入雇员界面。只累计列表未响应的连续尝试，访问期限仍由备料服务控制。
            this.externalVisit = true;
            this.restockSelections = 0;
            this.WaitForRestockList();
            return NavOpenOutcome.Running;
        }

        // 列表消失后，上一名雇员的编号可能比菜单多保留一帧。
        var previousId = this.selectRetainerSent && !this.openInventorySent && !this.restockTalk.HasValue
            && active == this.restockListActiveId && !hasWindow;
        if ((otherRetainer && !listVisible && !previousId)
            || (listVisible && this.openInventorySent)
            || (active == 0 && (this.openInventorySent || this.restockTalk.HasValue)))
        {
            this.WaitForRestockList();
            return NavOpenOutcome.Running;
        }

        if (listVisible)
        {
            // 选中后列表可能与新菜单短暂重叠，此时等待窗口切换。
            if (hasWindow)
            {
                if (this.selectRetainerSent && RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.RetainerListAddon, out var list)
                    && list->Id != this.restockListId)
                    this.ResetStep();
                this.listReadySinceUtc = default;
                return NavOpenOutcome.Running;
            }
            return this.SelectRestockTarget(now, active, ref step, out error);
        }

        this.listReadySinceUtc = default;
        if (!this.selectRetainerSent || active != this.targetId)
            return NavOpenOutcome.Running;

        step = $"正在打开雇员仓库：{this.targetName}";
        if (warehouse && !menu && !talk && this.openInventorySent
            && this.TryGetWarehouseAddonId(this.targetId, out this.restockWarehouseId))
            return NavOpenOutcome.Ready;

        if (warehouse || this.openInventorySent || !this.CanFireAction(now))
            return NavOpenOutcome.Running;
        if (talk)
        {
            if (!menu)
            {
                step = "正在等待雇员问候结束";
                this.AdvanceRestockTalk(now);
            }
            return NavOpenOutcome.Running;
        }

        var result = this.OpenWarehouse(now, this.targetId, this.targetName, out _, waitForList: true);
        if (result == WarehouseResult.UnsafeMenu)
            this.ResetStep();
        return NavOpenOutcome.Running;
    }

    private NavOpenOutcome SelectRestockTarget(DateTime now, ulong active, ref string step, out string error)
    {
        error = string.Empty;
        if (!RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.RetainerListAddon, out var list))
        {
            this.listReadySinceUtc = default;
            return NavOpenOutcome.Running;
        }

        // 列表恢复时 ID 可能残留。核对当前行的名称，列表或活跃雇员变化后重新计时。
        var sameList = this.listReadySinceUtc != default && list->Id == this.restockListId;
        if (sameList && this.selectRetainerSent && active == this.targetId && active != this.restockListActiveId)
            return NavOpenOutcome.Running;
        var rows = RetainerAddonHelper.ReadRetainerListEntries(list);
        var match = rows.FindIndex(row => row.Name == this.targetName);
        var index = match < 0 ? -1 : rows[match].ListIndex;
        if (!sameList || index != this.restockListIndex || active != this.restockListActiveId)
        {
            // 列表关闭前可能先清空旧编号。保留已发送的选择，直到列表重新出现或换成其他雇员。
            if (!sameList || index != this.restockListIndex || active != 0)
                this.ResetStep();
            this.restockListId = list->Id;
            this.restockListIndex = index;
            this.restockListActiveId = active;
            this.listReadySinceUtc = now;
        }

        var delay = this.externalVisit ? ExternalVisitSettleSeconds : InterRetainerDelaySeconds;
        if (index < 0 || (now - this.listReadySinceUtc).TotalSeconds < delay
            || (now - this.LastActionAtUtc).TotalSeconds < MenuActionRetrySeconds)
            return NavOpenOutcome.Running;

        if (this.restockSelections >= MaxRestockSelections)
        {
            error = $"雇员操作冲突，无法进入 {this.targetName} 的仓库，请在其他操作结束后重试。";
            return NavOpenOutcome.Failed;
        }

        this.restockSelections++;
        // 回调返回 False 时窗口也可能正常切换，后续核对雇员编号和实际仓库窗口。
        var fired = RetainerAddonHelper.SelectRetainerInList(list, index);
        this.selectRetainerSent = true;
        this.LastActionAtUtc = now;
        step = $"正在选择雇员 {this.targetName}（第 {this.restockSelections} 次）";
        log.Debug($"[StockMate] {step}，列表位置 {index}，回调返回 {fired}。");
        return NavOpenOutcome.Running;
    }

    // 只允许关闭本次退出雇员菜单后返回的列表，其他操作接手时保留界面。
    private uint ReturnListId()
    {
        if (!this.closePrimarySent || this.RestockBlocked()
            || (inventory.ActiveRetainerId != 0 && inventory.ActiveRetainerId != this.targetId)
            || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui)
            || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon)
            || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.TalkAddon))
            return 0;
        return RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.RetainerListAddon, out var list)
            ? list->Id : 0u;
    }

    internal bool BeginBellRelease(DateTime now, bool afterScan = false)
    {
        if ((!afterScan && !this.restockCloseSent) || (this.returnListId = this.ReturnListId()) == 0)
            return false;
        this.idleListSince = inventory.ActiveRetainerId == 0 ? now : default;
        this.closeBellSent = false;
        return true;
    }

    internal bool TickBellRelease(DateTime now, DateTime entered, bool engaged, out string step)
    {
        step = this.closeBellSent ? "等待传唤铃关闭" : "等待雇员列表稳定后关闭传唤铃";
        if (!engaged || (now - entered).TotalSeconds >= BellReleaseTimeoutSeconds)
            return true;
        if (this.closeBellSent)
            return false;
        var active = inventory.ActiveRetainerId != 0;
        if (this.ReturnListId() != this.returnListId || (active && this.idleListSince != default))
            return true;
        if (active)
            return false;
        if (this.idleListSince == default)
            this.idleListSince = now;
        if ((now - this.idleListSince).TotalSeconds < BellListSettleSeconds || RetainerAddonHelper.HasPendingInventoryOperations())
            return false;
        this.closeBellSent = true;
        RetainerAddonHelper.TryCloseAddon(gameGui, RetainerAddonHelper.RetainerListAddon);
        step = "等待传唤铃关闭";
        return false;
    }

    // 自动扫描通常只打开雇员主菜单。需要打开仓库时沿用取料的窗口校验。
    internal bool BeginScanClose(ulong id, string name, DateTime now)
    {
        var window = this.CurrentRestockWindow();
        if (window.RetainerId != id || window.AddonId == 0)
            return false;
        this.BeginClose(name, now);
        this.targetId = id;
        this.scanMenuId = window.IsWarehouse ? 0 : window.AddonId;
        this.restockWarehouseId = window.IsWarehouse ? window.AddonId : 0;
        return true;
    }

    internal bool TickRestockClose(DateTime now, out bool conflict)
    {
        var active = inventory.ActiveRetainerId;
        conflict = (active != 0 && active != this.targetId) || this.RestockBlocked()
            || (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(gameGui, out var warehouse)
                && warehouse->Id != this.restockWarehouseId);
        if (conflict)
            return false;
        if (RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.RetainerListAddon))
            return this.IsListReady() && !RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui)
                && !RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon)
                && !RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.TalkAddon);

        if (active == 0 || !this.CanFireAction(now))
            return false;

        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui))
        {
            if (!this.restockCloseSent && this.IsRestockWarehouseReady(this.targetId))
            {
                this.restockCloseSent = true;
                RetainerAddonHelper.TryCloseRetainerInventory(gameGui);
                this.LastActionAtUtc = now;
            }
        }
        else if (RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.TalkAddon))
        {
            if (this.closePrimarySent)
                this.AdvanceRestockTalk(now);
        }
        else if (RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.SelectStringAddon, out var menu))
        {
            conflict = (!this.restockCloseSent && (this.scanMenuId == 0 || this.scanMenuId != menu->Id))
                || RetainerAddonHelper.FindManageItemsEntryIndex(menu) < 0;
            if (!conflict && !this.closePrimarySent)
            {
                this.closePrimarySent = true;
                RetainerAddonHelper.TryExitRetainerSelectString(menu, useLastEntryFallback: false);
                this.LastActionAtUtc = now;
            }
        }
        return false;
    }

    internal void BeginOpen(ulong targetId, string targetName, int sortOrder, bool available,
        bool openWarehouse, string openPhaseLabel, DateTime now)
    {
        this.targetId = targetId;
        this.targetName = targetName;
        this.sortOrder = sortOrder;
        this.available = available;
        this.openWarehouse = openWarehouse;
        this.openPhaseLabel = openPhaseLabel;

        // 列表恢复后，上一名雇员的 ID 可能短暂残留。
        var justClosed = this.returnedToListAtUtc != default
            && now - this.returnedToListAtUtc < TimeSpan.FromSeconds(InterRetainerDelaySeconds);
        this.returnedToListAtUtc = default;
        if (justClosed && this.IsListReady())
        {
            this.EnterPhase(NavOpenPhase.Selecting, now);
        }
        else if (inventory.ActiveRetainerId == targetId)
        {
            var ready = this.IsWarehouseReady(targetId)
                || (!openWarehouse && RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.SelectStringAddon, out _));
            var pending = openWarehouse ? NavOpenPhase.OpeningWarehouse : NavOpenPhase.WaitingMenu;
            this.EnterPhase(ready ? NavOpenPhase.Ready : pending, now);
        }
        else if (inventory.ActiveRetainerId != 0 || !this.IsListReady())
        {
            this.EnterPhase(NavOpenPhase.ClosingUnrelated, now);
        }
        else
        {
            this.listReadySinceUtc = policy == ListSelectionPolicy.ActiveOnly ? now : now.AddSeconds(-InterRetainerDelaySeconds);
            this.EnterPhase(NavOpenPhase.Selecting, now);
        }
    }

    internal NavOpenOutcome TickOpen(DateTime now, out string stepDescription, out string failureReason)
    {
        failureReason = string.Empty;
        switch (this.phase)
        {
            case NavOpenPhase.ClosingUnrelated:
                stepDescription = "正在返回雇员列表……";
                if (this.DriveCloseRetainerToList(now, this.HandlePopup))
                {
                    this.listReadySinceUtc = now;
                    this.EnterPhase(NavOpenPhase.Selecting, now);
                }

                break;

            case NavOpenPhase.Selecting:
                stepDescription = $"{this.openPhaseLabel}：{this.targetName}";
                var selection = this.SelectRetainer(now, this.targetId, this.targetName, this.sortOrder, this.available);
                if (selection == SelectionResult.Unavailable)
                {
                    failureReason = $"无法在列表中选择雇员“{this.targetName}”，任务已停止。";
                    return NavOpenOutcome.Unavailable;
                }

                if (selection == SelectionResult.Selected)
                {
                    this.EnterPhase(NavOpenPhase.WaitingMenu, now);
                }

                break;

            case NavOpenPhase.WaitingMenu:
                stepDescription = $"正在进入雇员菜单：{this.targetName}";
                if (this.MenuReady(now, this.targetId))
                {
                    this.EnterPhase(this.openWarehouse && !this.IsWarehouseReady(this.targetId)
                        ? NavOpenPhase.OpeningWarehouse : NavOpenPhase.Ready, now);
                }

                break;

            case NavOpenPhase.OpeningWarehouse:
                stepDescription = $"正在打开雇员仓库：{this.targetName}";
                var result = this.OpenWarehouse(now, this.targetId, this.targetName, out failureReason);
                if (result == WarehouseResult.UnsafeMenu)
                {
                    return NavOpenOutcome.Failed;
                }

                if (result == WarehouseResult.Ready)
                {
                    this.EnterPhase(NavOpenPhase.Ready, now);
                }

                break;

            case NavOpenPhase.Ready:
                stepDescription = $"已选中雇员：{this.targetName}";
                if (this.openWarehouse ? !this.IsWarehouseReady(this.targetId) : !this.MenuReady(now, this.targetId))
                {
                    return NavOpenOutcome.Running;
                }

                break;

            default:
                stepDescription = failureReason = "尚未开始选择雇员。";
                return NavOpenOutcome.Failed;
        }

        return this.phase == NavOpenPhase.Ready ? NavOpenOutcome.Ready : NavOpenOutcome.Running;
    }

    internal void BeginClose(string targetName, DateTime now)
    {
        this.targetName = targetName;
        this.EnterPhase(NavOpenPhase.Idle, now);
    }

    internal bool TickClose(DateTime now, out string stepDescription, Func<DateTime, bool>? handlePopup = null)
    {
        stepDescription = $"正在让雇员 {this.targetName} 返回……";
        if (!this.DriveCloseRetainerToList(now, handlePopup))
        {
            return false;
        }

        this.returnedToListAtUtc = now;
        this.listReadySinceUtc = now;
        return true;
    }

    private void ResetStep()
    {
        this.scanMenuId = 0;
        this.restockCloseSent = false;
        this.restockTalk = null;
        this.restockTalkAttempts = 0;
        this.selectRetainerSent = false;
        this.openInventorySent = false;
        this.WarehouseCloseSent = false;
        this.closePrimarySent = false;
        this.closeFallbackSent = false;
        this.closingRetainerListSinceUtc = default;
    }

    internal bool CanFireAction(DateTime now) => (now - this.LastActionAtUtc).TotalSeconds >= ActionThrottleSeconds;

    internal bool IsBellInterfaceAvailable() =>
        this.IsListReady()
        || (inventory.ActiveRetainerId != 0
            && (RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon)
                || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui)));

    private int ResolveRetainerListIndex(List<RetainerListUiEntry> entries, string name, int sortOrder, bool available)
    {
        var match = entries.FindIndex(e => (policy == ListSelectionPolicy.PreferName || e.IsActive)
            && string.Equals(e.Name, name, StringComparison.Ordinal));
        if (match < 0 && policy == ListSelectionPolicy.Swap)
        {
            match = entries.FindIndex(e => string.Equals(e.Name, name, StringComparison.Ordinal));
        }

        if (match < 0 && policy != ListSelectionPolicy.PreferName)
        {
            match = entries.FindIndex(e => e.ListIndex == sortOrder && e.IsActive);
        }

        if (match >= 0)
        {
            return entries[match].ListIndex;
        }

        return available && (entries.Count == 0 || policy != ListSelectionPolicy.ActiveOnly) ? sortOrder : -1;
    }

    // Talk 刚显示时，第一次操作可能只让正文显示完整。只在本次雇员仍停留原页时重试。
    private void AdvanceRestockTalk(DateTime now)
    {
        if (!RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.TalkAddon, out var talk))
            return;
        var id = talk->Id;
        var page = RetainerAddonHelper.ReadRetainerTalk(talk);
        if (id == 0 || page.Body.Length == 0 || page.Speaker.Length == 0 || page.Speaker != this.targetName)
            return;

        var attempt = 1;
        if (this.restockTalk is { } previous)
        {
            if (previous.Address != (nint)talk || previous.Id != id)
                return;
            if (previous.Body == page.Body)
            {
                if (this.restockTalkAttempts >= MaxRestockTalkAttempts
                    || (now - this.LastActionAtUtc).TotalSeconds < RestockTalkRetrySeconds)
                    return;
                attempt = this.restockTalkAttempts + 1;
            }
        }

        if (this.RestockBlocked() || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.RetainerListAddon)
            || RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon)
            || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui)
            || !RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.TalkAddon, out var current)
            || current != talk || current->Id != id || RetainerAddonHelper.ReadRetainerTalk(current) != page
            || this.targetId == 0 || inventory.ActiveRetainerId != this.targetId)
            return;

        this.restockTalk = ((nint)talk, id, page.Body);
        this.restockTalkAttempts = attempt;
        this.LastActionAtUtc = now;
        var sent = RetainerAddonHelper.ClickTalk(current);
        log.Debug($"[StockMate] 推进雇员对话，窗口 {id}，本页第 {attempt} 次，已发送 {sent}。");
    }

    private bool AdvanceTalk(DateTime now)
    {
        if (!RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            return false;
        }

        if (this.CanFireAction(now))
        {
            if (this.GuardedTalk is { } guarded) guarded();
            else RetainerAddonHelper.ClickTalk(talk);
            this.LastActionAtUtc = now;
        }

        return true;
    }

    private SelectionResult SelectRetainer(DateTime now, ulong id, string name, int sortOrder, bool available)
    {
        var menuVisible = RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.SelectStringAddon);
        if (inventory.ActiveRetainerId == id && (menuVisible || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui)))
        {
            return SelectionResult.Selected;
        }

        if (this.AdvanceTalk(now))
        {
            return this.selectRetainerSent ? SelectionResult.Selected : SelectionResult.Waiting;
        }

        if (!RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.RetainerListAddon, out var list))
        {
            this.listReadySinceUtc = default;
            return this.selectRetainerSent || menuVisible ? SelectionResult.Selected : SelectionResult.Waiting;
        }

        if (this.listReadySinceUtc == default)
        {
            this.listReadySinceUtc = now;
        }

        if ((now - this.listReadySinceUtc).TotalSeconds < InterRetainerDelaySeconds || !this.CanFireAction(now)
            || (this.selectRetainerSent && (policy == ListSelectionPolicy.PreferName
                || (now - this.LastActionAtUtc).TotalSeconds < MenuActionRetrySeconds)))
        {
            return SelectionResult.Waiting;
        }

        var entries = RetainerAddonHelper.ReadRetainerListEntries(list);
        var index = this.ResolveRetainerListIndex(entries, name, sortOrder, available);
        if (index < 0)
        {
            return SelectionResult.Unavailable;
        }

        var fired = RetainerAddonHelper.SelectRetainerInList(list, index);
        this.selectRetainerSent = fired || policy == ListSelectionPolicy.Swap;
        this.LastActionAtUtc = now;
        log.Debug($"[StockMate] 选择雇员：{name}，排序 {sortOrder}，列表 {entries.Count} 行，选中 {index}，回调返回 {fired}。");
        return SelectionResult.Waiting;
    }

    private bool MenuReady(DateTime now, ulong id) =>
        !this.AdvanceTalk(now) && inventory.ActiveRetainerId == id
        && (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(gameGui, out _)
            || RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.SelectStringAddon, out _));

    private WarehouseResult OpenWarehouse(DateTime now, ulong id, string name, out string error, bool waitForList = false)
    {
        error = string.Empty;
        if (inventory.ActiveRetainerId != id)
        {
            return WarehouseResult.Waiting;
        }

        if (RetainerAddonHelper.TryGetReadyRetainerInventoryAddon(gameGui, out _))
        {
            return WarehouseResult.Ready;
        }

        if (this.AdvanceTalk(now) || !this.CanFireAction(now)
            || (this.openInventorySent && (policy == ListSelectionPolicy.PreferName
                || (now - this.LastActionAtUtc).TotalSeconds < MenuActionRetrySeconds))
            || !RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.SelectStringAddon, out var menu))
        {
            return WarehouseResult.Waiting;
        }

        if (this.GuardedWarehouseOpen is { } open)
        {
            if (this.openInventorySent) return WarehouseResult.Waiting;
            this.openInventorySent = true;
            this.LastActionAtUtc = now;
            if (open(id)) return WarehouseResult.Sent;
            error = $"无法核实雇员“{name}”的道具管理入口或打开结果，请核对游戏菜单。";
            return WarehouseResult.UnsafeMenu;
        }

        var index = RetainerAddonHelper.FindManageItemsEntryIndex(menu, out var text);
        if (index < 0 || text.Contains("出售", StringComparison.Ordinal) || text.Contains("市场", StringComparison.Ordinal))
        {
            if (waitForList)
                return WarehouseResult.UnsafeMenu;
            error = $"无法在雇员“{name}”的菜单中选择“道具管理”，任务已停止。";
            log.Warning($"[StockMate] {error} 索引 {index}，文本「{text}」。");
            return WarehouseResult.UnsafeMenu;
        }

        var fired = RetainerAddonHelper.SelectStringIndex(menu, index);
        this.openInventorySent = waitForList || fired || policy == ListSelectionPolicy.Swap;
        this.LastActionAtUtc = now;
        log.Debug($"[StockMate] 打开 {name} 仓库：索引 {index}，文本「{text}」，回调返回 {fired}。");
        return this.openInventorySent ? WarehouseResult.Sent : WarehouseResult.Waiting;
    }

    private bool DriveCloseRetainerToList(DateTime now, Func<DateTime, bool>? handlePopup = null)
    {
        if (RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.ContextMenuAddon))
        {
            if (!this.SingleExitAttempt && this.CanFireAction(now))
            {
                RetainerAddonHelper.TryCloseAddon(gameGui, RetainerAddonHelper.ContextMenuAddon);
                this.LastActionAtUtc = now;
            }

            return false;
        }

        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui))
        {
            if (!this.WarehouseCloseSent && this.CanFireAction(now))
            {
                this.WarehouseCloseSent = this.SingleExitAttempt;
                if (this.GuardedWarehouseClose is { } close) close();
                else RetainerAddonHelper.TryCloseRetainerInventory(gameGui);
                this.LastActionAtUtc = now;
            }

            return false;
        }

        if (handlePopup?.Invoke(now) == true)
        {
            return false;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.SelectStringAddon, out var selectString))
        {
            if (!this.closePrimarySent && this.CanFireAction(now))
            {
                this.closePrimarySent = this.SingleExitAttempt;
                if (RetainerAddonHelper.TryExitRetainerSelectString(selectString, useLastEntryFallback: false) || policy == ListSelectionPolicy.Swap)
                {
                    this.closePrimarySent = true;
                    this.LastActionAtUtc = now;
                }
            }
            else if (!this.SingleExitAttempt && this.closePrimarySent
                && !this.closeFallbackSent
                && (now - this.LastActionAtUtc).TotalSeconds >= CloseFallbackTriggerSeconds)
            {
                if (RetainerAddonHelper.TryExitRetainerSelectString(selectString, useLastEntryFallback: true) || policy == ListSelectionPolicy.Swap)
                {
                    this.closeFallbackSent = true;
                    this.LastActionAtUtc = now;
                }
            }

            return false;
        }

        if (this.AdvanceTalk(now))
        {
            return false;
        }

        if (RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.RetainerListAddon, out _))
        {
            if (this.closingRetainerListSinceUtc == default)
            {
                this.closingRetainerListSinceUtc = now;
            }

            if (inventory.ActiveRetainerId == 0
                || (now - this.closingRetainerListSinceUtc).TotalSeconds >= 0.6d)
            {
                return true;
            }
        }
        else
        {
            this.closingRetainerListSinceUtc = default;
        }

        return false;
    }
}
