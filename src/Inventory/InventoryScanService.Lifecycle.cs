using System;
using System.Collections.Generic;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;

namespace StockMate.Inventory;

public sealed partial class InventoryScanService
{
    public void Dispose()
    {
        if (this.disposed) return;
        this.disposed = true;
        this.framework.Update -= this.OnFrameworkUpdate;
        this.gameInventory.InventoryChanged -= this.OnInventoryChanged;
        this.clientState.TerritoryChanged -= this.OnTerritoryChanged;
        try
        {
            if (!this.framework.IsFrameworkUnloading && this.lifecycle.HasPendingContainerCapture)
            {
                if (this.framework.IsInFrameworkUpdateThread)
                {
                    this.TryCapturePendingBeforeSave(DateTime.UtcNow);
                }
                else
                {
                    InventoryLifecycleCoordinator.RunFinalCapture(
                        () => this.TryCapturePendingBeforeSave(DateTime.UtcNow),
                        action => this.framework.Run(action),
                        TimeSpan.FromMilliseconds(250));
                }
            }
        }
        catch (Exception ex)
        {
            this.log.Debug(ex, "[StockMate] 卸载前采集库存失败，将保存最后一次有效快照。");
        }
        finally
        {
            this.lifecycle.FlushSaveNow(DateTime.UtcNow);
        }

        this.verifiedRetainerScans.Clear();
        this.liveContextCache.Reset();
        this.wardrobeCoordinator.ResetForCharacter(null);
        this.cachedRetainers = null;
        this.cachedAuditReport = StackFragmentationReport.Empty;
        this.cachedOwnedQtyByItem = [];
        this.armoryScratchSet.Clear();
    }

    private void TryCapturePendingBeforeSave(DateTime now)
    {
        if (!this.framework.IsInFrameworkUpdateThread || this.framework.IsFrameworkUnloading || this.SuspendPassiveLocalScan) return;
        this.lifecycle.TryCapturePendingBeforeExit(
            () => this.IsCurrentCharacterReady && !HasPendingInventoryOperations(),
            scope => scope switch
            {
                InventoryScope.PlayerBag => this.TryRefreshPlayerScopeAtomic(InventoryScope.PlayerBag, PlayerBagTypes, now),
                InventoryScope.SaddleBag => this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now),
                InventoryScope.PremiumSaddleBag => TryGetPremiumSaddleBagAvailability() is true && this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now),
                _ => false,
            },
            () =>
            {
                if (this.SuspendPassiveRetainerScan || this.ActiveRetainerKey is null || !AreRetainerPagesLoaded())
                {
                    return false;
                }

                this.CheckRetainer(now);
                return !this.lifecycle.RetainerRefreshRequested;
            });
    }

    private void OnTerritoryChanged(uint _)
    {
        if (this.disposed) return;
        this.liveContextCache.Invalidate();
        this.cachedRetainers = null;
        this.wardrobeCoordinator.OnTerritoryChanged();
    }

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events)
    {
        if (this.disposed || this.CurrentSnapshot is null)
        {
            return;
        }

        var scopes = ClassifyChangedScopes(events);
        if (scopes == InventoryRefreshScopes.None)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (this.activeRetainerId != 0 && (scopes & InventoryRefreshScopes.Retainer) == 0)
        {
            // 在打开雇员窗口期间发生背包变更，若事件未显式列出雇员页也补充刷新一次雇员状态。
            scopes |= InventoryRefreshScopes.Retainer;
        }

        if ((scopes & InventoryRefreshScopes.Armory) != 0)
        {
            this.armoryChangeVersion++;
        }

        if ((scopes & InventoryRefreshScopes.Retainer) != 0)
        {
            this.retainerEquippedChangeVersion++;
            this.liveContextCache.Invalidate();
            this.cachedRetainers = null;
        }

        if ((scopes & (InventoryRefreshScopes.PlayerBag | InventoryRefreshScopes.Armory)) != 0)
        {
            // 存入或取出收藏柜/投影台装备时必然涉及背包或兵装库变动，及时触发增量核对。
            this.wardrobeCoordinator.NotifyInventoryChanged(now);
        }

        this.lifecycle.NotifyScopesChanged(scopes, now);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (this.disposed) return;
        var now = DateTime.UtcNow;
        this.liveContextFrameSequence++;
        this.liveContextCache.BeginFrame();

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            this.cachedCurrentCharacterReady = false;
            this.cachedHomeWorldId = 0u;
            if (this.ActiveCharacterKey is not null || this.activeContentId != 0)
            {
                this.LeaveCharacter(now);
            }

            this.lifecycle.FlushSaveIfDue(now);
            return;
        }

        var contentId = this.playerState.ContentId;
        if (contentId == 0)
        {
            this.cachedCurrentCharacterReady = false;
            this.cachedHomeWorldId = 0u;
            this.lifecycle.FlushSaveIfDue(now);
            return;
        }

        if (contentId != this.activeContentId || this.ActiveCharacterKey is null)
        {
            var characterKey = InventoryKeys.AnonymizeId(contentId);
            if (!string.Equals(characterKey, this.ActiveCharacterKey, StringComparison.Ordinal))
            {
                this.SwitchCharacter(contentId, characterKey, this.playerState.CharacterName, now);
            }
            else
            {
                this.activeContentId = contentId;
            }
        }
        else if (this.CurrentSnapshot is { CharacterName.Length: 0 })
        {
            this.lifecycle.UpdateCharacterName(this.playerState.CharacterName, now);
        }

        this.cachedCurrentCharacterReady = this.CurrentSnapshot is not null && contentId == this.activeContentId;
        try
        {
            this.cachedHomeWorldId = this.playerState.HomeWorld.RowId;
        }
        catch (InvalidOperationException)
        {
            // 切换阶段保留上次已知服务器编号。
        }

        if (!this.SuspendPassiveLocalScan)
        {
            var premiumAvailable = TryGetPremiumSaddleBagAvailability();
            if (this.lifecycle.HasLocalRefreshWork(now, premiumAvailable, out var checkBag, out var checkSaddle, out var checkPremium)
                && !HasPendingInventoryOperations())
            {
                if (checkBag && this.lifecycle.ShouldAttemptPlayerBagRefresh(now))
                {
                    this.TryRefreshPlayerScopeAtomic(InventoryScope.PlayerBag, PlayerBagTypes, now);
                }

                if (checkSaddle || checkPremium)
                {
                    var isSaddleOpen = this.SampleSaddleBagWindowOpen(now);
                    if (checkSaddle && this.lifecycle.ShouldAttemptSaddleBagRefresh(now, isSaddleOpen))
                    {
                        this.TryRefreshPlayerScopeAtomic(InventoryScope.SaddleBag, SaddleBagTypes, now);
                    }

                    if (checkPremium && this.lifecycle.ShouldAttemptPremiumSaddleBagRefresh(now, premiumAvailable, isSaddleOpen))
                    {
                        this.TryRefreshPlayerScopeAtomic(InventoryScope.PremiumSaddleBag, PremiumSaddleBagTypes, now);
                    }
                }
            }
        }

        if (!this.SuspendPassiveLocalScan && !this.SuspendPassiveRetainerScan
            && (this.lifecycle.ShouldAttemptRetainerRefresh(now) || (now - this.lastRetainerCheckUtc).TotalSeconds >= RetainerCheckIntervalSeconds))
        {
            this.lastRetainerCheckUtc = now;
            this.lifecycle.RecordRetainerRefreshAttempt(now);
            this.CheckRetainer(now);
        }

        if (this.wardrobeCoordinator.ShouldPoll(now, this.CurrentSnapshot, this.SessionStartedAtUtc, IsPrismBoxLoaded()))
        {
            this.TrySyncArmoireAndGlamourDresser(now);
            if (this.lifecycle.ArmoryRefreshRequested || this.CurrentSnapshot?.ArmoryScannedAtUtc < this.SessionStartedAtUtc)
            {
                this.lastArmoryCheckUtc = now;
                this.TrySyncArmoryAndEquipped(now, forceTimestampUpdate: false);
            }
        }
        else if (this.lifecycle.ArmoryRefreshRequested
            && (now - this.lastArmoryCheckUtc).TotalSeconds >= InventoryLifecycleCoordinator.InventoryDebounceSeconds)
        {
            // 装备栏/兵装库变更后按防抖间隔同步兵装库缓存，避免容器未加载时逐帧轮询。
            this.lastArmoryCheckUtc = now;
            this.TrySyncArmoryAndEquipped(now, forceTimestampUpdate: false);
        }

        this.lifecycle.FlushSaveIfDue(now);
    }

    private void SwitchCharacter(ulong contentId, string characterKey, string characterName, DateTime now)
    {
        this.lifecycle.SwitchCharacter(characterKey, characterName, now);
        this.activeContentId = contentId;
        this.cachedCurrentCharacterReady = contentId != 0 && this.CurrentSnapshot is not null;
        try
        {
            this.cachedHomeWorldId = this.IsLoggedIn ? this.playerState.HomeWorld.RowId : 0u;
        }
        catch (InvalidOperationException)
        {
            this.cachedHomeWorldId = 0u;
        }
        this.activeRetainerId = 0;
        this.lastScannedRetainerId = 0;
        this.activeRetainerDetectedAtUtc = default;
        this.ActiveRetainerName = null;
        this.armoryChangeVersion++;
        this.retainerEquippedChangeVersion++;
        this.verifiedRetainerScans.Clear();
        this.liveContextCache.Reset();
        this.wardrobeCoordinator.ResetForCharacter(characterKey);
        this.cachedRetainers = null;
        this.lastRetainerCheckUtc = DateTime.MinValue;
        this.lastSaddleWindowCheckUtc = DateTime.MinValue;
        this.lastArmoryCheckUtc = DateTime.MinValue;
        this.cachedSaddleWindowOpen = false;
    }

    private void LeaveCharacter(DateTime now)
    {
        this.lifecycle.LeaveCharacter(now);
        this.activeContentId = 0;
        this.cachedCurrentCharacterReady = false;
        this.cachedHomeWorldId = 0u;
        this.activeRetainerId = 0;
        this.lastScannedRetainerId = 0;
        this.activeRetainerDetectedAtUtc = default;
        this.ActiveRetainerName = null;
        this.armoryChangeVersion++;
        this.retainerEquippedChangeVersion++;
        this.verifiedRetainerScans.Clear();
        this.liveContextCache.Reset();
        this.wardrobeCoordinator.ResetForCharacter(null);
        this.cachedRetainers = null;
        this.lastSaddleWindowCheckUtc = DateTime.MinValue;
        this.lastArmoryCheckUtc = DateTime.MinValue;
        this.cachedSaddleWindowOpen = false;
    }

    private nint GetEmptySaddleBagWindow(InventoryScope scope, bool firstPageHasItems, bool secondPageHasItems)
    {
        if (this.lifecycle.CanUseLiveScope(scope, firstPageHasItems, secondPageHasItems))
        {
            return 0;
        }

        var state = Automation.RetainerAddonHelper.GetInventoryWindow(this.gameGui, true);
        return state.Ready ? state.Window.Address : 0;
    }

    private bool SampleSaddleBagWindowOpen(DateTime now)
    {
        if (this.lastSaddleWindowCheckUtc == DateTime.MinValue
            || (now - this.lastSaddleWindowCheckUtc).TotalSeconds >= SaddleWindowCheckIntervalSeconds)
        {
            this.lastSaddleWindowCheckUtc = now;
            this.cachedSaddleWindowOpen = Automation.RetainerAddonHelper.GetInventoryWindow(this.gameGui, true).Ready;
        }

        return this.cachedSaddleWindowOpen;
    }

    private static InventoryRefreshScopes ClassifyChangedScopes(IReadOnlyCollection<InventoryEventArgs> events)
    {
        if (events.Count == 0)
        {
            return InventoryRefreshScopes.AllContainers;
        }

        var scopes = InventoryRefreshScopes.None;
        foreach (var ev in events)
        {
            switch (ev)
            {
                case InventoryItemAddedArgs added:
                    scopes |= MapInventoryTypeToScope(added.Inventory);
                    break;
                case InventoryItemChangedArgs changed:
                    scopes |= MapInventoryTypeToScope(changed.Inventory);
                    break;
                case InventoryItemRemovedArgs removed:
                    scopes |= MapInventoryTypeToScope(removed.Inventory);
                    break;
                case InventoryComplexEventArgs complex:
                    scopes |= MapInventoryTypeToScope(complex.SourceInventory);
                    scopes |= MapInventoryTypeToScope(complex.TargetInventory);
                    break;
                default:
                    scopes |= InventoryRefreshScopes.AllContainers;
                    break;
            }
        }

        return scopes;
    }

    private static InventoryRefreshScopes MapInventoryTypeToScope(GameInventoryType type) => type switch
    {
        GameInventoryType.Inventory1 or GameInventoryType.Inventory2 or GameInventoryType.Inventory3 or GameInventoryType.Inventory4 =>
            InventoryRefreshScopes.PlayerBag,
        GameInventoryType.SaddleBag1 or GameInventoryType.SaddleBag2 =>
            InventoryRefreshScopes.SaddleBag,
        GameInventoryType.PremiumSaddleBag1 or GameInventoryType.PremiumSaddleBag2 =>
            InventoryRefreshScopes.PremiumSaddleBag,
        GameInventoryType.RetainerPage1 or GameInventoryType.RetainerPage2 or GameInventoryType.RetainerPage3
            or GameInventoryType.RetainerPage4 or GameInventoryType.RetainerPage5 or GameInventoryType.RetainerPage6
            or GameInventoryType.RetainerPage7 or GameInventoryType.RetainerEquippedItems =>
            InventoryRefreshScopes.Retainer,
        GameInventoryType.EquippedItems or GameInventoryType.ArmoryMainHand or GameInventoryType.ArmoryOffHand
            or GameInventoryType.ArmoryHead or GameInventoryType.ArmoryBody or GameInventoryType.ArmoryHands
            or GameInventoryType.ArmoryWaist or GameInventoryType.ArmoryLegs or GameInventoryType.ArmoryFeets
            or GameInventoryType.ArmoryEar or GameInventoryType.ArmoryNeck or GameInventoryType.ArmoryWrist
            or GameInventoryType.ArmoryRings or GameInventoryType.ArmorySoulCrystal =>
            InventoryRefreshScopes.Armory,
        _ => InventoryRefreshScopes.None,
    };
}
