using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockMate.Inventory;

namespace StockMate.Automation;

internal sealed class DisposalConfirmation(BatchDisposalAction action, InventoryScope scope,
    IReadOnlyList<BatchDisposalSlotRequest> selected, string? character, DateTime session, uint territory, DisposalWindow? window)
{
    private int consumed;
    internal BatchDisposalAction Action { get; } = action;
    internal InventoryScope Scope { get; } = scope;
    internal IReadOnlyList<BatchDisposalSlotRequest> Slots { get; } = Array.AsReadOnly(selected.ToArray());
    internal string? Character { get; } = character;
    internal DateTime Session { get; } = session;
    internal uint Territory { get; } = territory;
    internal DisposalWindow? Window { get; } = window;
    internal bool IsOpen => Volatile.Read(ref this.consumed) == 0;
    internal void Cancel() => Interlocked.Exchange(ref this.consumed, 1);
    internal bool Consume() => Interlocked.Exchange(ref this.consumed, 1) == 0;
}

public sealed partial class BatchDisposalService
{
    private readonly CancellationToken shutdownToken;
    private DisposalConfirmation? preview;
    private DisposalConfirmation? authorization;
    private string? revoked;
    private bool stopping;
    private bool disposed;
    private bool updating;
    private long taskNumber;
    private int operationNumber;
    private (string? Character, DateTime Session)? resultOwner;
    private bool Unloading => this.disposed || this.shutdownToken.IsCancellationRequested || this.framework.IsFrameworkUnloading;
    private bool OwnsResult => this.resultOwner is not { } owner || (this.inventory.IsCurrentCharacterReady
        && owner == (this.inventory.ActiveCharacterKey, this.inventory.SessionStartedAtUtc));

    private bool ValidCharacter => this.inventory.IsCurrentCharacterReady && this.playerState.ContentId != 0
        && this.inventory.SessionStartedAtUtc != default
        && this.inventory.ActiveCharacterKey == InventoryKeys.AnonymizeId(this.playerState.ContentId)
        && this.inventory.CurrentSnapshot?.CharacterKey == this.inventory.ActiveCharacterKey;

    private bool SameSession(DisposalConfirmation ticket) => this.ValidCharacter
        && ticket.Character == this.inventory.ActiveCharacterKey && ticket.Session == this.inventory.SessionStartedAtUtc
        && ticket.Territory == this.clientState.TerritoryType;

    internal DisposalConfirmation Preview(BatchDisposalAction action, InventoryScope scope,
        IReadOnlyList<BatchDisposalSlotRequest> selected)
    {
        this.preview?.Cancel();
        var bind = scope != InventoryScope.Retainer || RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui);
        DisposalWindow? window = bind && RetainerAddonHelper.TryGetDisposalWindow(this.gameGui, scope, this.sourceRevision, out var source)
            ? source : null;
        var next = new DisposalConfirmation(action, scope, selected, this.inventory.ActiveCharacterKey,
            this.inventory.SessionStartedAtUtc, this.clientState.TerritoryType, window);
        if (bind && window == null) next.Cancel();
        if (this.Unloading || this.IsRunning || !this.ValidCharacter || next.Slots.Any(s => this.isItemProtected(s.ItemId)))
            next.Cancel();
        return this.preview = next;
    }

    internal bool TryStartConfirmed(DisposalConfirmation ticket, out string message)
    {
        message = "清单或保护条件已变化，请刷新库存后重新确认。";
        if (!ReferenceEquals(ticket, this.preview) || !ticket.Consume()) return false;
        this.preview = null;
        if (this.Unloading || !this.SameSession(ticket) || ticket.Slots.Any(s => this.isItemProtected(s.ItemId))) return false;
        if (!this.CanStart(ticket.Action, ticket.Scope, out message)) return false;
        var positions = new HashSet<(string?, int, int)>();
        foreach (var slot in ticket.Slots)
        {
            var retainer = slot.Scope == InventoryScope.Retainer;
            var size = retainer ? OrganizationStorageKeys.RetainerMaxSlots / InventoryValidityEvaluator.RetainerPageCount
                : InventoryValidityEvaluator.LocalPageSize;
            if (slot.Scope != ticket.Scope || retainer != !string.IsNullOrEmpty(slot.RetainerKey)
                || slot.ItemId == 0 || slot.ExpectedQuantity <= 0 || slot.Slot < 0 || slot.Slot >= size
                || !RetainerAddonHelper.TryMapInventoryType(slot.Scope, slot.Page, out _)
                || !positions.Add((retainer ? slot.RetainerKey : null, slot.Page, slot.Slot)))
            {
                message = "处置清单的物品或来源格位无效、重复，请刷新后重新确认。";
                return false;
            }
        }
        this.revoked = null;
        this.stopping = false;
        this.promptObserved = false;
        this.operationNumber = 0;
        this.taskNumber++;
        this.boundSource = null;
        if (ticket.Window is { } expected)
        {
            if (!RetainerAddonHelper.TryGetDisposalWindow(this.gameGui, ticket.Scope, this.sourceRevision, out var source)
                || source != expected)
            {
                message = "来源窗口尚未就绪，请重新核对。";
                return false;
            }
            if (ticket.Scope != InventoryScope.Retainer) this.boundSource = source;
        }
        this.authorization = ticket;
        this.LastSummaryMessage = NoResult;
        this.Status = BatchDisposalStatus.Idle;
        this.CurrentStepDescription = "空闲";
        this.TotalPlannedSlots = 0;
        this.taskLog.SkippedDetails.Clear();
        this.resultOwner = (ticket.Character, ticket.Session);
        this.taskLog.RecentLogs.Clear();
        this.CompletedQuantity = 0;
        this.UnconfirmedQuantity = 0;
        try
        {
            if (this.Start(ticket.Action, ticket.Scope, ticket.Slots, out message)) return true;
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate] 无法建立处置清单。");
            message = "未能核实处置清单，请刷新库存后重新确认。";
            if (this.IsRunning) this.Finish(BatchDisposalStatus.Aborted, message, false);
        }
        this.authorization = null;
        return false;
    }

    // 保护变更可以发生在两次更新之间，回调只撤销，不清除已发请求。
    internal void OnProtectionChanged()
    {
        if (this.disposed) return;
        if (this.preview is { IsOpen: true } pending && pending.Slots.Any(s => this.isItemProtected(s.ItemId))) pending.Cancel();
        if (this.IsRunning) this.CheckProtection();
    }

    private void CheckProtection()
    {
        if (this.revoked != null) return;
        var groups = this.activeScope == InventoryScope.Retainer ? this.retainerGroups.Count : 1;
        for (var i = this.currentGroupIndex; i < groups; i++)
        {
            var slots = this.activeScope == InventoryScope.Retainer ? this.retainerGroups[i].Slots : this.directSlots;
            for (var j = i == this.currentGroupIndex ? this.currentSlotIndex : 0; j < slots.Count; j++)
            {
                if (!this.isItemProtected(slots[j].ItemId)) continue;
                this.revoked = $"“{slots[j].ItemName}”已受保护，本次确认已失效。";
                return;
            }
        }
    }
}
