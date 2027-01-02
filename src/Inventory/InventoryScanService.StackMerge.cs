using System;
using System.Collections.Generic;
using StockMate.Automation;

namespace StockMate.Inventory;

public sealed partial class InventoryScanService
{
    // 只在当前插件和登录会话中有效，不写入缓存。兼容性回退读取即使未改变快照也会撤销证明。
    private readonly Dictionary<string, DateTime> verifiedRetainerScans = new(StringComparer.Ordinal);

    internal bool HasVerifiedRetainerScan(string key) =>
        this.verifiedRetainerScans.TryGetValue(key, out var started) && started == this.SessionStartedAtUtc
        && !(this.lifecycle.RetainerRefreshRequested && this.ActiveRetainerKey == key);

    internal bool HasVerifiedLocalScan(InventoryScope scope) => scope switch
    {
        InventoryScope.PlayerBag => (this.PendingLocalScopes & InventoryRefreshScopes.PlayerBag) == 0,
        InventoryScope.SaddleBag => (this.PendingLocalScopes & InventoryRefreshScopes.SaddleBag) == 0
            && LocalInventoryRuntime.IsSaddleBagUnlocked() is true,
        InventoryScope.PremiumSaddleBag => (this.PendingLocalScopes & InventoryRefreshScopes.PremiumSaddleBag) == 0
            && LocalInventoryRuntime.IsSaddleBagUnlocked() is true && TryGetPremiumSaddleBagAvailability() is true,
        _ => false,
    };

    private void VerifyRetainerScan(string key, bool loaded, bool identified, int expected, List<ItemStackSnapshot>[] pages)
    {
        if (loaded && identified && this.GetLiveContext(forceRefresh: true).LiveRetainers is { } roster
            && roster.TryGetValue(key, out var retainer) && retainer.IsAvailable
            && (expected == 0 || expected == retainer.ExpectedItemCount) && !RetainerAddonHelper.IsActiveRetainerSorting()
            && RetainerAddonHelper.TryReadCompleteScope(InventoryScope.Retainer, out var slots)
            && this.ActiveRetainerKey == key && !HasPendingInventoryOperations()
            && StackMergeScan.Matches(loaded, identified, retainer.ExpectedItemCount, pages, slots))
            this.verifiedRetainerScans[key] = this.SessionStartedAtUtc;
    }
}
