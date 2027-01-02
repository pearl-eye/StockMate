using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using StockMate.Inventory;
using static StockMate.Automation.RetainerAddonHelper;

namespace StockMate.Automation;

internal readonly record struct DisposalWindow(nint Address, uint Id, long Revision);
internal readonly record struct DisposalCell(InventoryType Container, int Slot, uint Id, int Quantity, bool Hq, bool Collectable);
internal readonly record struct DisposalMoney(uint Player, uint Retainer);

public sealed partial class BatchDisposalService
{
    private readonly IGameInventory gameInventory;
    private readonly Func<uint, string> menuLabel;
    private DisposalWindow? boundSource;
    private Request? operation;
    private long sourceRevision;
    private long menuRevision;
    private int menuOpenCount;
    private bool openingMenu;
    private long promptRevision;
    private bool promptObserved;
    private long talkRevision;
    private long talkLifetime;
    private DisposalWindow? talkWindow;
    private bool talkEnded;
    private ulong returnOwner;
    private DisposalWindow? returnWindow;

    // 保留值和地址标识，不保存可解引用的指针。只有已发请求可以接收移除事件。
    private sealed record Request(long Task, int Sequence, DisposalConfirmation Ticket, PlannedSlot Slot,
        ulong Retainer, DisposalWindow Source, long PromptRevision, DisposalCell[] Before, DisposalMoney Money,
        DisposalWindow? Menu = null, bool Issued = false, bool Removed = false, bool Conflict = false,
        bool ObservedEmpty = false, DisposalMoney? ObservedPayment = null);

    private PlannedSlot? CurrentSlot
    {
        get
        {
            if (this.activeScope != InventoryScope.Retainer) return this.directSlots.ElementAtOrDefault(this.currentSlotIndex);
            return this.retainerGroups.ElementAtOrDefault(this.currentGroupIndex)?.Slots.ElementAtOrDefault(this.currentSlotIndex);
        }
    }

    private bool Closing => this.state == ExecState.ClosingRetainer ||
        this.state == ExecState.NavigatingToRetainer && this.navigation.IsClosingUnrelated;

    private static bool SourceWindow(InventoryScope scope, string name) => scope switch
    {
        InventoryScope.Retainer => name is InventoryRetainerAddon or InventoryRetainerLargeAddon,
        InventoryScope.PlayerBag => name is InventoryAddon or InventoryLargeAddon or InventoryExpansionAddon,
        _ => name is InventoryBuddyAddon or InventoryBuddy2Addon,
    };

    internal void OnWindowChanged(string name, bool refreshed, bool opening = false, bool closing = false)
    {
        if (this.preview is { IsOpen: true } pending && (name is SelectYesnoAddon or RetainerSellAddon or "RetainerSellList" or ContextMenuAddon
            || !refreshed && SourceWindow(pending.Scope, name))) pending.Cancel();
        if (!this.IsRunning) return;
        if (name is SelectYesnoAddon or RetainerSellAddon or "RetainerSellList")
        {
            this.promptRevision++;
            this.promptObserved |= name == SelectYesnoAddon;
            this.revoked ??= name == SelectYesnoAddon ? this.PromptWarning : "出现市场交易窗口，请核对游戏界面。";
        }
        else if (name == TalkAddon)
        {
            this.talkRevision++;
            if (!refreshed) this.talkLifetime++;
        }
        else if (name == ContextMenuAddon)
        {
            this.menuRevision++;
            if (this.openingMenu && (closing || opening && ++this.menuOpenCount > 1))
                this.revoked ??= "打开右键菜单时窗口已关闭或被替换。";
        }
        else if (!refreshed && SourceWindow(this.activeScope, name)) this.sourceRevision++;
    }

    private string PromptWarning => this.Closing
        ? "无法确认弹窗属于本次雇员返回，请自行核对游戏内确认窗口。"
        : $"无法确认弹窗属于本次{this.ActionDisplayName}，请自行核对游戏内确认窗口。";

    // 当前 SDK 没有把这些 SelectYesno 实例绑定到处置或返回请求的凭据。任何文本都不授予点击权限。
    private bool BlockedByWindow(out string reason)
    {
        reason = string.Empty;
        if (IsAddonVisible(this.gameGui, RetainerSellAddon) || IsAddonVisible(this.gameGui, "RetainerSellList"))
            reason = "出现市场交易窗口，请核对游戏界面。";
        else if (HasDisposalPrompt(this.gameGui))
        {
            reason = this.PromptWarning;
            this.promptObserved |= this.IsRunning;
            if (this.operation is { Issued: true })
            {
                this.revoked ??= reason;
                this.CurrentStepDescription = reason + "已停止后续操作，仅等待本笔结果。";
                return false;
            }
        }
        else if (this.state != ExecState.RetainerSelectSellMenu && (IsAddonVisible(this.gameGui, ContextMenuAddon)
            || this.operation is not { Issued: true } && InventoryContextActive()))
            reason = "存在其他右键菜单，请自行核对游戏窗口。";
        return reason.Length != 0;
    }

    private bool OpenDisposalWarehouse(ulong owner) => this.IsRunning && !this.Unloading && !this.stopping
        && this.revoked == null && this.authorization is { } ticket && this.SameSession(ticket)
        && this.CanUseSourceUi(this.activeScope) && !this.BlockedByWindow(out _)
        && owner != 0 && this.inventory.ActiveRetainerId == owner && TryOpenDisposalWarehouse(this.gameGui);

    private void CloseDisposalWarehouse()
    {
        if (this.returnWindow is not { } source || this.Unloading || this.stopping || this.revoked != null
            || !this.ValidReturn() || this.BlockedByWindow(out _) || !TryCloseBoundWarehouse(this.gameGui, source))
            this.revoked ??= "无法核实雇员仓库是否关闭，请自行核对游戏窗口。";
    }

    private bool ValidReturn()
    {
        var active = this.inventory.ActiveRetainerId;
        if (active != 0 && active != this.returnOwner) return false;
        var warehouse = IsAnyRetainerInventoryOpen(this.gameGui);
        if (warehouse)
            return active != 0 && this.returnWindow is { } original
                && TryGetDisposalWindow(this.gameGui, InventoryScope.Retainer, this.sourceRevision, out var current)
                && current == original;
        if (this.returnWindow != null && !this.navigation.WarehouseCloseSent) return false;
        if (IsAddonVisible(this.gameGui, SelectStringAddon))
            return active != 0 && IsRetainerMainMenu(this.gameGui);
        return active != 0 || !IsAddonVisible(this.gameGui, TalkAddon);
    }

    private void CaptureReturn(ulong owner, DisposalWindow? warehouse)
    {
        this.ResetTalk();
        this.returnWindow = warehouse;
        this.returnOwner = owner;
        this.boundSource = null;
    }

    private void ResetTalk()
    {
        this.talkWindow = null;
        this.talkEnded = false;
    }

    // 同一导航段允许原实例刷新正文。消失后可以回到菜单或列表，不能将授权交给另一个 Talk。
    private bool CheckTalk(ulong owner)
    {
        if (!this.IsRunning || this.Unloading || this.stopping || this.revoked != null) return false;
        if (!IsAddonVisible(this.gameGui, TalkAddon))
        {
            this.talkEnded = this.talkWindow != null;
            return false;
        }
        if (IsAddonVisible(this.gameGui, SelectStringAddon) || IsAddonVisible(this.gameGui, RetainerListAddon)
            || IsAnyRetainerInventoryOpen(this.gameGui))
        {
            this.revoked = "雇员对话与其他窗口重叠，请核对游戏界面。";
            return false;
        }
        if (this.talkEnded || owner == 0 || owner != this.inventory.ActiveRetainerId || !this.CanUseSourceUi(this.activeScope)
            || !TryReadDisposalTalk(this.gameGui, this.talkLifetime, out var current)
            || this.talkWindow is { } original && current != original)
        {
            this.revoked = "雇员对话窗口或雇员身份已变化，请核对游戏界面。";
            return false;
        }
        this.talkWindow = current;
        return true;
    }

    private ulong TalkOwner => this.Closing ? this.returnOwner : this.retainerGroups[this.currentGroupIndex].RetainerId;


    private void AdvanceDisposalTalk()
    {
        var owner = this.TalkOwner;
        var revision = this.talkRevision;
        bool MayContinue() => this.CheckTalk(owner) && revision == this.talkRevision
            && this.authorization is { } ticket && this.SameSession(ticket) && this.clientState.IsLoggedIn
            && !AutomationGuards.IsZoningOrInCombat(this.condition) && !this.BlockedByWindow(out _);
        if (!MayContinue() || this.talkWindow is not { } window) return;
        AdvanceTalkSafely(this.gameGui, window, MayContinue);
        this.CheckTalk(owner);
    }

    private bool SameSource(out DisposalWindow source)
    {
        source = default;
        if (this.activeScope == InventoryScope.Retainer)
        {
            var group = this.retainerGroups[this.currentGroupIndex];
            if (group.RetainerId == 0 || InventoryKeys.AnonymizeId(group.RetainerId) != group.RetainerKey
                || !this.navigation.TryGetWarehouseAddonId(group.RetainerId, out var id) || id == 0) return false;
            var context = this.inventory.GetLiveContext(forceRefresh: true);
            if (!context.RetainerListComplete || InventoryValidityEvaluator.EvaluateAvailability(this.activeScope,
                    group.RetainerKey, context) != InventoryContainerAvailability.Available) return false;
        }
        if (this.activeScope == InventoryScope.PremiumSaddleBag && this.inventory.GetLiveContext(true).PremiumSaddleBagAvailable != true)
            return false;
        if (!TryGetDisposalWindow(this.gameGui, this.activeScope, this.sourceRevision, out source)) return false;
        return this.boundSource == null || this.boundSource == source;
    }

    private bool ReadyToSend(PlannedSlot slot, out DisposalWindow source, out DisposalCell[] contents, out DisposalMoney money)
    {
        source = default;
        contents = [];
        money = default;
        this.CheckProtection();
        if (this.Unloading || this.stopping || this.revoked != null || !this.IsRunning || !ReferenceEquals(this.CurrentSlot, slot)
            || this.authorization is not { } ticket || !this.SameSession(ticket) || !this.clientState.IsLoggedIn
            || !this.playerState.IsLoaded || this.isAutoScanRunning() || !this.CanUseSourceUi(this.activeScope)
            || AutomationGuards.IsZoningOrInCombat(this.condition))
            return this.Interrupt(this.revoked ?? "任务或运行条件已变化。");
        if (this.BlockedByWindow(out var reason)) return this.Interrupt(reason);
        if (!this.SameSource(out source)) return this.Interrupt("来源窗口、雇员或可用状态已变化。");
        this.boundSource ??= source;
        var metadata = this.inventory.GetItemMetadata(slot.ItemId);
        var sale = this.activeAction == BatchDisposalAction.SellToNpcForGil;
        if (metadata.ItemId != slot.ItemId || string.IsNullOrWhiteSpace(metadata.Name) || slot.ExpectedQuantity > metadata.StackSize
            || (sale ? !metadata.CanSellToNpc || metadata.NpcSellPrice != slot.NpcSellPrice : metadata.IsIndisposable || slot.IsIndisposable))
            return this.Interrupt("物品信息、处置资格或回收价已变化。");
        var loaded = TryReadDisposalStock(slot.Scope, out contents);
        if (this.ChangedSelection(contents)) return this.Interrupt("原格物品、品质、数量或收藏状态已变化。");
        var knownBalance = !sale || TryReadSaleBalance(out money);
        if (this.operation is { Menu: not null } opened &&
            (!DisposalReceipt.Unchanged(opened.Before, contents) || knownBalance && money != opened.Money))
            return this.Interrupt("打开右键菜单后库存或金币已变化。");
        if (!loaded || !knownBalance)
        {
            this.CurrentStepDescription = $"正在等待库存或交易就绪：{Describe(slot)}";
            return false;
        }
        return this.SameSource(out _) || this.Interrupt("来源窗口或雇员已变化。");
    }

    private static DisposalCell Expected(PlannedSlot slot) => new(slot.InventoryType, slot.Slot, slot.ItemId,
        slot.ExpectedQuantity, slot.IsHq, slot.ExpectedIsCollectable);

    // 雇员共用同一组容器编号。导航观察只认当前可核实的雇员，不能把该窗口用作实际处置授权。
    private bool VisibleWarehouse(out ulong owner, out DisposalWindow window)
    {
        owner = this.inventory.ActiveRetainerId;
        window = default;
        return owner != 0 && TryGetDisposalWindow(this.gameGui, InventoryScope.Retainer, this.sourceRevision, out window)
            && owner == this.inventory.ActiveRetainerId;
    }

    private IEnumerable<PlannedSlot> UnsentSlots()
    {
        var skip = this.currentSlotIndex + (this.operation is { Issued: true } ? 1 : 0);
        if (this.activeScope != InventoryScope.Retainer) return this.directSlots.Skip(skip);
        if (this.boundSource != null) return this.retainerGroups[this.currentGroupIndex].Slots.Skip(skip);
        if (!this.VisibleWarehouse(out var owner, out var window)) return [];
        if (this.Closing && (this.returnOwner != owner || this.returnWindow is not { } original
            || window.Address != original.Address || window.Id != original.Id))
        {
            this.revoked ??= "库存变化时返回中的雇员或仓库窗口已更换。";
            return [];
        }
        for (var i = this.currentGroupIndex; i < this.retainerGroups.Count; i++)
        {
            var group = this.retainerGroups[i];
            if (group.RetainerId == owner && InventoryKeys.AnonymizeId(owner) == group.RetainerKey)
                return i == this.currentGroupIndex ? group.Slots.Skip(skip) : group.Slots;
        }
        return [];
    }

    private bool ChangedSelection(DisposalCell[] contents) => ChangedSlot(contents, this.UnsentSlots()) != null;

    private static PlannedSlot? ChangedSlot(DisposalCell[] contents, IEnumerable<PlannedSlot> slots)
    {
        if (contents.Length == 0) return null;
        var observed = contents.ToDictionary(cell => (cell.Container, cell.Slot));
        return slots.FirstOrDefault(slot => observed.TryGetValue((slot.InventoryType, slot.Slot), out var cell)
            && cell != Expected(slot));
    }

    private void ObserveNavigationStock()
    {
        var slots = this.UnsentSlots().ToArray();
        if (slots.Length == 0) return;
        TryReadDisposalStock(InventoryScope.Retainer, out var observed);
        if (ChangedSlot(observed, slots) is { } changed) this.RevokeSlot(changed);
    }

    private void RevokeSlot(PlannedSlot changed) => this.revoked ??= $"待处置的原始格位已变化：{Describe(changed)}。";

    internal void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events)
    {
        if (this.Unloading) return;
        try
        {
            if (this.preview is { IsOpen: true } ticket && this.PreviewChanged(ticket, events)) ticket.Cancel();
            if (!this.IsRunning) return;
            if (this.boundSource != null && this.activeScope == InventoryScope.Retainer && !this.SameSource(out _))
            {
                this.revoked ??= "库存变化时雇员或来源窗口与本次任务不符。";
                if (this.operation is { Issued: true } issued) this.operation = issued with { Conflict = true };
                return;
            }
            var loading = this.activeScope == InventoryScope.Retainer && this.operation == null && this.currentSlotIndex == 0
                && !this.Closing && this.state is ExecState.NavigatingToRetainer or ExecState.RetainerExecuteSlot;
            var unloading = this.Closing && this.navigation.WarehouseCloseSent;
            if (this.UnsentSlots().FirstOrDefault(s => ChangedByEvent(events, Expected(s), loading, unloading)) is { } changed)
                this.RevokeSlot(changed);
            if (this.operation is not { Issued: true } pending) return;
            if (!this.RequestMatches(pending)) this.operation = pending with { Conflict = true };
            else this.ObserveChanges(pending, events);
        }
        catch (Exception ex)
        {
            this.preview?.Cancel();
            if (this.IsRunning) this.revoked ??= "无法核实处置期间的库存变化。";
            if (this.operation is { Issued: true } pending) this.operation = pending with { Conflict = true };
            this.log.Error(ex, "[StockMate] 无法核实处置事件。");
        }
    }

    private bool PreviewChanged(DisposalConfirmation ticket, IReadOnlyCollection<InventoryEventArgs> events)
    {
        string? key = null;
        if (ticket.Scope == InventoryScope.Retainer)
        {
            if (!this.VisibleWarehouse(out var owner, out var current)) return false;
            if (ticket.Window != current) return true;
            key = InventoryKeys.AnonymizeId(owner);
        }
        return ticket.Slots.Any(s => (key == null || key == s.RetainerKey) && TryMapInventoryType(s.Scope, s.Page, out var type)
            && ChangedByEvent(events, new(type, s.Slot, s.ItemId, s.ExpectedQuantity, s.IsHq, s.ExpectedIsCollectable), key != null));
    }

    private static bool AtSlot(in GameInventoryItem item, DisposalCell cell) =>
        (InventoryType)item.ContainerType == cell.Container && item.InventorySlot == cell.Slot;

    private static bool Matches(in GameInventoryItem item, DisposalCell cell) => AtSlot(item, cell)
        && item.BaseItemId == cell.Id && item.Quantity == cell.Quantity && item.IsHq == cell.Hq && item.IsCollectable == cell.Collectable;

    private static bool ChangedByEvent(IReadOnlyCollection<InventoryEventArgs> events, DisposalCell cell,
        bool loading, bool unloading = false)
    {
        foreach (var change in events)
        {
            if (change is InventoryComplexEventArgs pair && AtSlot(pair.SourceEvent.Item, cell)) return true;
            if (!AtSlot(change.Item, cell)) continue;
            // Close 返回时仓库可能仍可见。仅实际卸载了来源页的移除事件可忽略。
            if (unloading && change is InventoryItemRemovedArgs && !DisposalPageLoaded(cell.Container)) continue;
            if (!loading) return true;
            // 换仓时旧值可能属于上一雇员。首次加载出预期物品本身不证明发生替换。
            if (change is InventoryItemAddedArgs && Matches(change.Item, cell)) continue;
            if (change is InventoryItemChangedArgs diff && Matches(change.Item, cell) && !Matches(diff.OldItemState, cell)) continue;
            if (change is InventoryItemRemovedArgs && !Matches(change.Item, cell)) continue;
            return true;
        }
        return false;
    }

    private void ObserveChanges(Request pending, IReadOnlyCollection<InventoryEventArgs> events)
    {
        var slot = pending.Slot;
        var removed = pending.Removed;
        foreach (var change in events)
        {
            ref readonly var item = ref change.Item;
            if (change is InventoryItemRemovedArgs && !removed && Matches(item, Expected(slot)))
            {
                removed = true;
                continue;
            }
            if (item.BaseItemId == slot.ItemId || (InventoryType)item.ContainerType == slot.InventoryType && item.InventorySlot == slot.Slot
                || change is InventoryComplexEventArgs pair && pair.SourceEvent.Item.BaseItemId == slot.ItemId
                || change is InventoryItemChangedArgs changed && changed.OldItemState.BaseItemId == slot.ItemId)
            {
                this.operation = pending with { Conflict = true };
                return;
            }
        }
        if (removed != pending.Removed) this.operation = pending with { Removed = true };
    }

    private static string Describe(PlannedSlot slot)
    {
        var owner = slot.Scope == InventoryScope.Retainer ? $"雇员「{slot.RetainerName}」" : InventoryKeys.GetScopeTitle(slot.Scope);
        return $"{owner}第 {slot.Page} 页第 {slot.Slot + 1} 格 {slot.ItemName}[{(slot.IsHq ? "HQ" : "NQ")}] ×{slot.ExpectedQuantity}";
    }

    private bool Interrupt(string reason, PlannedSlot? completed = null)
    {
        if (!this.IsRunning) return false;
        if (this.promptObserved && !reason.Contains("确认窗口", StringComparison.Ordinal))
            reason += "请自行核对游戏内确认窗口。";
        var detail = completed != null ? $"已核实：{Describe(completed)}。"
            : this.CurrentSlot is { } current ? $"尚未处理：{Describe(current)}。" : string.Empty;
        if (this.operation is { Issued: true } pending)
        {
            this.UnconfirmedQuantity = pending.Slot.ExpectedQuantity;
            detail = $"{Describe(pending.Slot)}，结果未确认。";
        }
        var sale = this.activeAction == BatchDisposalAction.SellToNpcForGil ? $"已核实部分预计 {this.EstimatedGilGained:N0} 金币。" : "";
        this.Finish(this.stopping ? BatchDisposalStatus.Stopped : BatchDisposalStatus.Aborted,
            $"【{this.ActionDisplayName}】已停止。{reason}{detail}{sale}请核对实际库存，刷新后重新确认。", true);
        return false;
    }
}
