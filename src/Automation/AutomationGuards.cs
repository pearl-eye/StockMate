using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using StockMate.Inventory;
using static StockMate.Automation.AutomationTimings;

namespace StockMate.Automation;

internal static class AutomationTimings
{
    internal const double InterRetainerDelaySeconds = 0.35d;
    internal const double ActionThrottleSeconds = 0.25d;
    internal const double MenuActionRetrySeconds = 1.5d;
    internal const double CloseFallbackTriggerSeconds = 0.75d;
    internal const double RetainerMutationSettleSeconds = 0.40d;
    internal const double RetainerRefreshTimeoutSeconds = 2.5d;
    internal const double StepTimeoutSeconds = 12.0d;
    internal const double BellLostGraceSeconds = 1.8d;
    internal const double MoveVerifyTimeoutSeconds = 3.5d;
    internal const double MoveCooldownSeconds = 0.30d;
}

internal static class AutomationGuards
{
    internal static int GetLivePlayerBagEmptySlots(IClientState client, IPlayerState player) =>
        client.IsLoggedIn && player.IsLoaded
            ? RetainerAddonHelper.CountEmptySlotsInScope(InventoryScope.PlayerBag, out _)
            : 0;

    private static bool IsZoning(ICondition condition) =>
        condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];

    internal static bool IsZoningOrInCombat(ICondition condition) => IsZoning(condition) || condition[ConditionFlag.InCombat];

    internal static bool CheckCommonStartPreconditions(
        IClientState client, IPlayerState player, InventoryScanService inventory, ICondition condition,
        bool running, Func<bool>? otherRunning, out string reason)
    {
        reason = running ? "这项任务正在进行。"
            : otherRunning?.Invoke() == true ? "请等待其他自动任务完成，或手动停止任务。"
            : !client.IsLoggedIn || !player.IsLoaded || inventory.CurrentSnapshot is null ? "请登录角色并等待库存加载完成。"
            : IsZoning(condition) ? "正在切换地图或退出游戏，请稍后重试。"
            : condition[ConditionFlag.InCombat] ? "请在战斗结束后启动任务。"
            : string.Empty;
        return reason.Length == 0;
    }

    internal static bool CheckCommonRuntimeSafety(
        IClientState client, IPlayerState player, ICondition condition, IGameGui gui,
        ulong startContentId, DateTime now, DateTime entered, ref DateTime bellLostSince,
        bool requireBell, bool checkTimeout, string step, out string reason, bool activeRetainerPresent = false,
        bool allowDialogueOnly = true)
    {
        if (!client.IsLoggedIn || !player.IsLoaded || player.ContentId != startContentId || IsZoningOrInCombat(condition))
        {
            reason = condition[ConditionFlag.InCombat] ? "已进入战斗，任务已停止。" : IsZoning(condition) ? "正在切换地图或退出游戏，任务已停止。" : "角色已切换或离线，任务已停止。";
            return false;
        }

        if (requireBell)
        {
            if (activeRetainerPresent || condition[ConditionFlag.OccupiedSummoningBell]
                || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.RetainerListAddon)
                || (allowDialogueOnly && (RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.SelectStringAddon)
                    || RetainerAddonHelper.IsAddonVisible(gui, RetainerAddonHelper.TalkAddon)))
                || RetainerAddonHelper.IsAnyRetainerInventoryOpen(gui))
            {
                bellLostSince = default;
            }
            else if (bellLostSince == default)
            {
                bellLostSince = now;
            }
            else if ((now - bellLostSince).TotalSeconds >= BellLostGraceSeconds)
            {
                reason = allowDialogueOnly ? "雇员界面已关闭，任务已停止。"
                    : "雇员操作冲突，传唤铃已关闭，请在其他操作结束后重试。";
                return false;
            }
        }

        if (checkTimeout && (now - entered).TotalSeconds >= StepTimeoutSeconds)
        {
            reason = $"操作超时，任务已停止（{step}）。";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    internal static bool CanCloseAfterMutation(
        InventoryScanService inventory, ulong id, string name, TimeSpan elapsed,
        AutomationTaskLog taskLog, IPluginLog log, bool ready = true)
    {
        if (elapsed.TotalSeconds < RetainerMutationSettleSeconds)
        {
            return false;
        }

        if (ready && inventory.ActiveRetainerId == id && inventory.TryRefreshActiveRetainerAfterMutation(id))
        {
            return true;
        }

        if (elapsed.TotalSeconds < RetainerRefreshTimeoutSeconds)
        {
            return false;
        }

        var warning = $"雇员“{name}”的库存更新超时，正在关闭仓库。请稍后重新扫描。";
        taskLog.AppendLog(warning);
        log.Warning($"[StockMate] {warning}");
        return true;
    }
}
