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

internal sealed unsafe class RetainerNavigationDriver(
    IGameGui gameGui, InventoryScanService inventory, IPluginLog log, ListSelectionPolicy policy)
{
    private bool selectRetainerSent;
    private bool openInventorySent;
    private bool closePrimarySent;
    private bool closeFallbackSent;
    private DateTime closingRetainerListSinceUtc;

    private DateTime listReadySinceUtc;
    private DateTime returnedToListAtUtc;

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
    internal Func<DateTime, bool>? HandlePopup { get; init; }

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
                stepDescription = "正在退出当前雇员并返回传唤铃列表……";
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
                    failureReason = $"无法在传唤铃列表中选择雇员“{this.targetName}”，已中止任务。";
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
                stepDescription = $"雇员已就绪：{this.targetName}";
                if (this.openWarehouse ? !this.IsWarehouseReady(this.targetId) : !this.MenuReady(now, this.targetId))
                {
                    return NavOpenOutcome.Running;
                }

                break;

            default:
                stepDescription = failureReason = "尚未开始雇员导航。";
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
        stepDescription = $"正在关闭雇员并返回传唤铃：{this.targetName}";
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
        this.selectRetainerSent = false;
        this.openInventorySent = false;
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

    private bool AdvanceTalk(DateTime now)
    {
        if (!RetainerAddonHelper.TryGetReadyAddon(gameGui, RetainerAddonHelper.TalkAddon, out var talk))
        {
            return false;
        }

        if (this.CanFireAction(now))
        {
            RetainerAddonHelper.ClickTalk(talk);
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

    private WarehouseResult OpenWarehouse(DateTime now, ulong id, string name, out string error)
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

        var index = RetainerAddonHelper.FindManageItemsEntryIndex(menu, out var text);
        if (index < 0 || text.Contains("出售", StringComparison.Ordinal) || text.Contains("市场", StringComparison.Ordinal))
        {
            error = $"雇员“{name}”的 SelectString 中未找到安全的道具管理项，未点击菜单，已中止任务。";
            log.Warning($"[StockMate] {error} 索引 {index}，文本「{text}」。");
            return WarehouseResult.UnsafeMenu;
        }

        var fired = RetainerAddonHelper.SelectStringIndex(menu, index);
        this.openInventorySent = fired || policy == ListSelectionPolicy.Swap;
        this.LastActionAtUtc = now;
        log.Debug($"[StockMate] 打开 {name} 仓库：索引 {index}，文本「{text}」，回调返回 {fired}。");
        return this.openInventorySent ? WarehouseResult.Sent : WarehouseResult.Waiting;
    }

    private bool DriveCloseRetainerToList(DateTime now, Func<DateTime, bool>? handlePopup = null)
    {
        if (RetainerAddonHelper.IsAddonVisible(gameGui, RetainerAddonHelper.ContextMenuAddon))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.TryCloseAddon(gameGui, RetainerAddonHelper.ContextMenuAddon);
                this.LastActionAtUtc = now;
            }

            return false;
        }

        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(gameGui))
        {
            if (this.CanFireAction(now))
            {
                RetainerAddonHelper.TryCloseRetainerInventory(gameGui);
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
                if (RetainerAddonHelper.TryExitRetainerSelectString(selectString, useLastEntryFallback: false) || policy == ListSelectionPolicy.Swap)
                {
                    this.closePrimarySent = true;
                    this.LastActionAtUtc = now;
                }
            }
            else if (this.closePrimarySent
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
