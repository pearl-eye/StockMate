using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockMate.Inventory;
using StockMate.Knowledge;

namespace StockMate.Automation;

public sealed partial class StackMergeService
{
    private readonly Func<uint, UsageExpansionBand?> getExpansion;
    private readonly CancellationToken shutdownToken;
    private StackMergeConfirmation? preview;
    private StackMergePlan? plan;
    private bool stopping;
    private bool disposed;
    private bool updating;

    public int ConfirmedHqQuantity { get; private set; }
    public int LoweredQuantity { get; private set; }
    public IReadOnlyList<string> RemainingDetails { get => this.OwnsResult ? field : []; private set; } = [];

    private bool Unloading => this.disposed || this.shutdownToken.IsCancellationRequested || this.framework.IsFrameworkUnloading;
    private OrganizationSession CurrentSession => new(this.inventory.IsCurrentCharacterReady
        && this.playerState.ContentId != 0 && this.inventory.ActiveCharacterKey == InventoryKeys.AnonymizeId(this.playerState.ContentId)
        ? this.inventory.ActiveCharacterKey : null, this.inventory.SessionStartedAtUtc);

    private StackMergePolicy Policy(uint id) => new(this.inventory.GetItemMetadata(id), this.getExpansion(id), this.isItemProtected(id));

    private bool TryBuildPlan(StackMergeMode mode, IReadOnlyList<StackMergeItemRequest> requests,
        LowerQualityExpansionScope scope, out StackMergePlan? next, out string reason)
    {
        next = null;
        if (!this.CanStart(requests, out reason)) return false;
        if (mode == StackMergeMode.FullConsolidate && (this.bellInteract == null || !this.isAutoBellEnabled())
            && requests.Any(r => r.LowerQualityToNq && r.Target.Scope == InventoryScope.Retainer
                && r.KnownLocations.Any(l => l.Scope is InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag
                    && l.PartialSlotCount > 0)))
        {
            reason = "从鞍囊取回后需要重新打开传唤铃。请开启自动交互，或选择仅取回背包。";
            return false;
        }
        if (RetainerAddonHelper.HasPendingInventoryOperations() || this.HasDialog())
        {
            reason = "请等待当前库存操作结束，并关闭确认窗口。";
            return false;
        }

        return StackMergePlan.TryCreate(this.CurrentSession, this.inventory.SnapshotRevision, mode, scope, requests,
            this.inventory.CurrentSnapshot, this.inventory.GetLiveContext(forceRefresh: true), this.Policy,
            this.inventory.HasVerifiedRetainerScan, this.inventory.HasVerifiedLocalScan, out next, out reason);
    }

    internal bool TryPreviewLowerQuality(StackMergeMode mode, IReadOnlyList<StackMergeItemRequest> requests,
        LowerQualityExpansionScope scope, out StackMergeConfirmation? confirmation, out string reason)
    {
        this.preview?.Cancel();
        confirmation = this.preview = null;
        if (!this.TryBuildPlan(mode, requests, scope, out var next, out reason)) return false;
        confirmation = this.preview = new(next!, this.clientState.TerritoryType);
        return true;
    }

    internal bool IsPreviewCurrent(StackMergeConfirmation confirmation, out string reason)
    {
        var ticket = confirmation.Plan;
        reason = "库存、保护条件或登录状态已变化，请刷新后重新核对。";
        if (this.Unloading || !ReferenceEquals(confirmation, this.preview) || !confirmation.IsOpen
            || confirmation.Territory != this.clientState.TerritoryType || AutomationGuards.IsZoningOrInCombat(this.condition)
            || !this.inventory.HasVerifiedLocalScan(InventoryScope.PlayerBag)
            || this.inventory.SnapshotRevision != ticket.Revision || !ticket.Session.Matches(this.CurrentSession)
            || RetainerAddonHelper.HasPendingInventoryOperations() || this.HasDialog()) return false;
        foreach (var (id, line) in ticket.Lines)
        {
            if (this.Policy(id) != line.Policy) return false;
            foreach (var source in line.Request.KnownLocations)
            {
                if (source.Scope == InventoryScope.Retainer
                    ? !this.inventory.HasVerifiedRetainerScan(source.RetainerKey!)
                    : !this.inventory.HasVerifiedLocalScan(source.Scope)) return false;
            }
        }
        reason = string.Empty;
        return true;
    }

    internal bool TryStartConfirmed(StackMergeConfirmation confirmation, bool openTargetRetainerAfterRetrieve, out string message)
    {
        var approved = confirmation.Plan;
        if (!this.IsPreviewCurrent(confirmation, out message)
            || !this.TryBuildPlan(approved.Mode, approved.Requests, approved.Scope, out var current, out message)
            || !this.CheckVisibleStock(approved, out var initial, out message)
            || !confirmation.TryConsume(current!))
        {
            confirmation.Cancel();
            if (message.Length == 0) message = "清单已变化，请重新核对并确认。";
            return false;
        }
        return this.Start(approved.Mode, approved.Requests, openTargetRetainerAfterRetrieve, approved, out message, initial);
    }

    // 按下确认时复查所有当前可见的来源。尚未打开的库在进入对应窗口后再复查。
    private bool CheckVisibleStock(StackMergePlan approved, out OpenWarehouse? initial, out string reason)
    {
        initial = null;
        var active = this.inventory.ActiveRetainerId;
        if (RetainerAddonHelper.IsAnyRetainerInventoryOpen(this.gameGui))
        {
            if (active == 0)
            {
                reason = "无法确认当前雇员，请重新打开仓库后核对。";
                return false;
            }
            var key = InventoryKeys.AnonymizeId(active);
            if (approved.Storages.Contains(key))
            {
                if (!this.navigation.TryGetWarehouseAddonId(active, out var window) || window == 0)
                {
                    reason = "当前雇员仓库尚未就绪，请重新核对。";
                    return false;
                }
                initial = new(key, active, window);
            }
        }
        var open = RetainerAddonHelper.IsAnySaddleBagOpen(this.gameGui);
        var guards = approved.Lines.Values.Select(line => new StackMergeGuard(line)).ToArray();
        foreach (var key in approved.Storages)
        {
            var scope = key.Length == 0 ? InventoryScope.PlayerBag : OrganizationStorageKeys.ResolveScope(key);
            if (scope == InventoryScope.Retainer && initial?.Key != key) continue;
            if (OrganizationStorageKeys.IsAnySaddleBagKey(key) && !open) continue;
            if (!this.ReadWarehouse(key, out var slots, initial) || active != this.inventory.ActiveRetainerId
                || (initial != null && !this.SameWindow(initial)))
            {
                reason = $"{InventoryKeys.GetScopeTitle(scope)}未完整加载，请刷新库存后重新确认。";
                return false;
            }
            foreach (var guard in guards)
            {
                if (guard.Matches(key, slots)) continue;
                reason = $"{guard.Line.Request.ItemName} 的{InventoryKeys.GetScopeTitle(scope)}格位或数量已变化，请刷新或重新扫描后核对。";
                return false;
            }
        }
        reason = string.Empty;
        return true;
    }

    private bool CheckLowerRoute(IReadOnlyList<StackMergeItemRequest> requests, bool bell, bool needsRetainers,
        bool hasSaddleBag, out string reason)
    {
        reason = string.Empty;
        if (!requests.Any(r => r.LowerQualityToNq)) return true;
        if (needsRetainers && !bell) reason = "降质清单涉及雇员，请从传唤铃开始合并。";
        else if (needsRetainers && hasSaddleBag && !this.isAutoSaddleBagEnabled())
            reason = "降质清单涉及雇员和鞍囊，请开启自动切换鞍囊窗口后重试。";
        return reason.Length == 0;
    }

    private bool AvailableRetainer(string? key) => key != null && this.liveRetainerMap.TryGetValue(key, out var retainer)
        && retainer.IsAvailable && retainer.RetainerId != 0 && InventoryKeys.AnonymizeId(retainer.RetainerId) == key;

    private bool HasDialog() => RetainerAddonHelper.IsAddonVisible(this.gameGui, RetainerAddonHelper.SelectYesnoAddon);

    private bool ValidRuntime() => !this.Unloading && this.plan is { } active && this.IsRunning
        && active.Session.Matches(this.CurrentSession) && this.clientState.TerritoryType == this.startZone
        && this.clientState.IsLoggedIn && this.playerState.IsLoaded && this.startContentId == this.playerState.ContentId
        && !AutomationGuards.IsZoningOrInCombat(this.condition);

    // 两次框架更新之间也可能先加入再移出白名单。回调只撤销授权，已发操作交给框架核实。
    internal void OnProtectionChanged()
    {
        if (this.disposed) return;
        if (this.preview is { IsOpen: true } pending && pending.Plan.Lines.Keys.Any(this.isItemProtected))
            pending.Cancel();
        if (this.plan != null && this.IsRunning) this.CheckPendingProtection();
    }

    // 保护独立于库存加载。只要清单内仍待降质的任一物品受到保护，本次确认就永久失效。
    private void CheckPendingProtection()
    {
        if (this.revokedReason != null) return;
        foreach (var item in this.items)
        {
            if (item.Guard is not { } guard || guard.Lowered >= guard.Line.PlannedQuantity) continue;
            if (!this.isItemProtected(item.Request.ItemId)) continue;
            this.revokedReason = $"“{item.Request.ItemName}”已受保护，本次降质确认已失效。";
            return;
        }
    }

    private bool CanDispatch(MergeItemState item, out string reason)
    {
        reason = "角色、场景或任务状态已变化。";
        if (!this.ValidRuntime() || this.stopping || this.isOtherTaskRunning()
            || this.activeMove != null || item.Guard is not { } guard) return false;
        this.CheckPendingProtection();
        if (this.revokedReason != null)
        {
            reason = this.revokedReason;
            return false;
        }
        var request = item.Request;
        var policy = this.Policy(request.ItemId);
        if (!policy.Allows(request.ItemId, request.StackSize, this.plan!.Scope, out reason)) return false;
        if (policy != guard.Line.Policy || !ReferenceEquals(guard.Line.Request, request)
            || RetainerAddonHelper.HasPendingInventoryOperations())
        {
            reason = "物品保护条件或库存操作状态已变化。";
            return false;
        }
        return true;
    }
}
