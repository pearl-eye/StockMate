using System;
using System.Collections.Generic;
using System.Linq;

namespace StockMate.Inventory;

public sealed partial class InventoryLifecycleCoordinator
{
    // 登录后游戏可能已分配全部格子，但物品还没有送达。两类鞍囊分开核实。
    private const double EmptyConfirmationSeconds = 1;
    private const double PassiveRetryWindowSeconds = 5;

    private bool VerifiedThisSession(InventoryScope scope) => scope switch
    {
        InventoryScope.SaddleBag => this.saddleBagFreshThisSession,
        InventoryScope.PremiumSaddleBag => this.premiumSaddleBagFreshThisSession,
        _ => true,
    };

    internal bool CanUseLiveScope(InventoryScope scope, bool firstPageHasItems, bool secondPageHasItems)
    {
        if (this.VerifiedThisSession(scope) || (firstPageHasItems && secondPageHasItems)) return true;
        if (!firstPageHasItems && !secondPageHasItems) return false;

        // 两页可能分批送达。原本有物品的页变空时，先保留整组记录。
        var emptyPage = firstPageHasItems ? 2 : 1;
        return this.currentSnapshot?.Containers.Any(page =>
            page.Scope == scope && page.Page == emptyPage && page.Items.Count > 0) != true;
    }

    internal bool CanReuseSaddleBagCache(bool includePremium) =>
        this.saddleBagFreshThisSession && (!includePremium || this.premiumSaddleBagFreshThisSession)
        && this.HasSaddleBagCache(includePremium);

    internal bool TryCommitSaddleBagRead(
        InventoryScope scope, IReadOnlyList<List<ItemStackSnapshot>> pages,
        DateTime nowUtc, nint readyWindow, bool? forceTimestampOverride = null)
    {
        if (this.currentSnapshot is null || scope is not (InventoryScope.SaddleBag or InventoryScope.PremiumSaddleBag))
        {
            return false;
        }

        if (pages.Count != 2)
        {
            this.RecordScopeRefreshFailed(scope, nowUtc);
            return false;
        }

        var count = pages[0].Count + pages[1].Count;
        var firstRead = !this.VerifiedThisSession(scope);
        if (!this.CanUseLiveScope(scope, pages[0].Count > 0, pages[1].Count > 0))
        {
            ref var state = ref (scope == InventoryScope.SaddleBag
                ? ref this.saddleBagState : ref this.premiumSaddleBagState);
            if (!state.WaitingForSaddleWindow)
            {
                this.logDebug?.Invoke($"[StockMate] {InventoryKeys.GetScopeTitle(scope)}首次读取发现空页，等待窗口就绪后核实。");
                state.EmptySinceUtc = nowUtc;
            }

            state.WaitingForSaddleWindow = true;
            state.Needed = true;
            state.LastAttemptUtc = nowUtc;
            var emptyPage = count == 0 ? 0 : pages[0].Count == 0 ? 1 : 2;
            var elapsed = (nowUtc - state.EmptySinceUtc).TotalSeconds;
            if (state.EmptyWindow != readyWindow || state.EmptyPage != emptyPage ||
                (readyWindow != 0 && elapsed is < 0 or > 2))
            {
                state.EmptyWindow = readyWindow;
                state.EmptyPage = emptyPage;
                state.EmptySinceUtc = nowUtc;
                return false;
            }

            if (readyWindow == 0 || elapsed < EmptyConfirmationSeconds)
            {
                return false;
            }
        }

        var committed = this.CommitAtomicPlayerScope(scope, pages, nowUtc, forceTimestampOverride);
        if (committed && firstRead)
        {
            this.logDebug?.Invoke($"[StockMate] {InventoryKeys.GetScopeTitle(scope)}已核实，两页共占用 {count} 格。");
        }

        return committed;
    }

    private static bool ShouldReadSaddleBag(ref ScopeRefreshState state, DateTime nowUtc, bool isOpen)
    {
        if (state.WaitingForSaddleWindow && !isOpen)
        {
            state.EmptyWindow = 0;
            // 登录后短时补读，覆盖游戏没有发出库存变更通知的情况。
            if ((nowUtc - state.EmptySinceUtc).TotalSeconds >= PassiveRetryWindowSeconds)
            {
                state.LastAttemptUtc = nowUtc;
                return false;
            }
        }

        return IsDue(state, nowUtc, isOpen || state.ForceTimestamp ? ActiveRetrySeconds : PassiveSaddlePollSeconds);
    }
}
