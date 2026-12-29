using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using StockMate.Inventory;

namespace StockMate.Automation;

internal sealed class LocalInventoryRuntime(
    IFramework framework,
    IClientState client,
    IPlayerState player,
    ICondition condition,
    IGameGui gui,
    IPluginLog log,
    InventoryScanService inventory,
    Func<bool> otherRunning) : ILocalInventoryRuntime
{
    // 任务 #66698「可靠的搭档」的 REWARD0，同时解锁陆行鸟鞍囊。
    private const uint CompanionUnlockLink = 18;
    private Action? update;

    public long Now => Environment.TickCount64;

    public LocalInventorySession Session => inventory.IsCurrentCharacterReady
        ? new(player.ContentId, client.TerritoryType, inventory.SessionStartedAtUtc) : default;

    public bool OtherRunning => otherRunning();

    public bool ChangingArea => condition.Any(ConditionFlag.LoggingOut, ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);

    public string BlockReason
    {
        get
        {
            if (this.ChangingArea || client.TerritoryType == 0)
            {
                return "正在切换地图或退出游戏。";
            }

            if (condition[ConditionFlag.InCombat])
            {
                return "请在战斗结束后刷新库存。";
            }

            if (condition.Any(ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56, ConditionFlag.BoundByDuty95))
            {
                return "请在离开副本后刷新库存。";
            }

            if (condition.Any(ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78, ConditionFlag.OccupiedInCutSceneEvent))
            {
                return "请等待过场动画结束。";
            }

            if (condition[ConditionFlag.OccupiedSummoningBell] || inventory.IsRetainerListOpen
                || inventory.ActiveRetainerId != 0 || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gui))
            {
                return "请先结束雇员操作。";
            }

            if (client.IsGPosing || client.IsPvP || gui.GameUiHidden
                || condition.Any(ConditionFlag.Unconscious, ConditionFlag.Occupied, ConditionFlag.Occupied30,
                    ConditionFlag.Occupied33, ConditionFlag.Occupied38, ConditionFlag.Occupied39,
                    ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent, ConditionFlag.TradeOpen,
                    ConditionFlag.Casting, ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.Fishing,
                    ConditionFlag.MountOrOrnamentTransition, ConditionFlag.Performing, ConditionFlag.MeldingMateria)
                || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.SelectYesnoAddon)
                || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.SelectStringAddon)
                || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.ContextMenuAddon)
                || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.TalkAddon))
            {
                return "当前无法操作库存，请结束其他操作后重试。";
            }

            return string.Empty;
        }
    }

    public bool PendingOperations => InventoryScanService.HasPendingInventoryOperations();
    public bool? Premium => InventoryScanService.TryGetPremiumSaddleBagAvailability();

    public bool? Unlocked => IsSaddleBagUnlocked();

    internal static unsafe bool? IsSaddleBagUnlocked()
    {
        var ui = UIState.Instance();
        var state = PlayerState.Instance();
        return ui == null || state == null || !state->IsLoaded ? null : ui->IsUnlockLinkUnlocked(CompanionUnlockLink);
    }

    public InventoryRefreshScopes PendingScopes => inventory.PendingLocalScopes;

    public bool IsCurrent(bool unlocked, bool premium) => inventory.IsLocalInventoryCurrent(unlocked, premium);

    public bool TryCapture(InventoryScope scope, out string reason) => scope switch
    {
        InventoryScope.PlayerBag => inventory.TryCapturePlayerBag(out reason),
        InventoryScope.SaddleBag => inventory.TryCaptureSaddleBag(false, out reason),
        InventoryScope.PremiumSaddleBag => inventory.TryCaptureSaddleBag(true, out reason),
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    public bool TryEnsureSaddleBags(bool premium) => inventory.TryCaptureSaddleBags(premium, allowCache: true);

    public InventoryWindowState GetWindow(bool saddleBag) => RetainerAddonHelper.GetInventoryWindow(gui, saddleBag);

    public bool Show(bool saddleBag) => saddleBag
        ? RetainerAddonHelper.CanShowSaddleBag() && RetainerAddonHelper.TryShowSaddleBag()
        : RetainerAddonHelper.TryShowPlayerBag(gui, log);

    public bool Hide(bool saddleBag) => saddleBag
        ? RetainerAddonHelper.TryHideSaddleBag()
        : RetainerAddonHelper.TryHidePlayerBag();

    public bool RestoreTab(InventoryWindow original, InventoryWindow current) =>
        RetainerAddonHelper.TryRestorePlayerBagTab(gui, original, current);

    public void Watch(Action? callback, bool suspendPassiveScan)
    {
        if (this.update != null)
        {
            framework.Update -= this.OnUpdate;
        }

        this.update = callback;
        inventory.SuspendPassiveLocalScan = suspendPassiveScan;
        if (callback != null)
        {
            framework.Update += this.OnUpdate;
        }
    }

    public async Task RunCleanup(Func<bool> step)
    {
        // 卸载同样等待已发送的窗口请求。游戏退出或 Framework 停止更新时结束等待。
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
        var token = timeout.Token;
        try
        {
            if (!framework.IsFrameworkUnloading && framework.IsInFrameworkUpdateThread && step())
            {
                return;
            }

            while (!framework.IsFrameworkUnloading && !token.IsCancellationRequested)
            {
                if (await framework.RunOnTick(step, delayTicks: 1, cancellationToken: token).WaitAsync(token).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || framework.IsFrameworkUnloading)
        {
        }
    }

    private void OnUpdate(IFramework _) => this.update?.Invoke();
}
