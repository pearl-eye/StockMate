namespace StockMate.Automation;

internal readonly record struct SaddleBagWindow(nint Address, ushort Id);

internal enum LocalInventoryAction
{
    Wait,
    Hide,
    Ready,
    Failed,
}

// 只在确认窗口和 Agent 均未打开、且本次请求已调用 Show 后创建。
internal sealed class LocalInventoryRequest(ulong ownerId, uint territory, long startedMs)
{
    private const int OpenTimeoutMs = 8000;
    private const int CloseTimeoutMs = 2000;
    private SaddleBagWindow ownedWindow;
    private long? cancelMs;
    private long? hideMs;

    internal bool Capturing => !this.cancelMs.HasValue && !this.hideMs.HasValue;

    internal bool CancelledByCaller { get; private set; }

    internal void Cancel(long nowMs)
    {
        this.CancelledByCaller = true;
        this.cancelMs ??= nowMs;
    }

    internal LocalInventoryAction Step(
        long nowMs,
        ulong currentOwner,
        uint currentTerritory,
        SaddleBagWindow window,
        bool agentActive,
        bool captured,
        bool canHide)
    {
        if (currentOwner != ownerId || currentTerritory != territory
            || (this.ownedWindow != default && window != default && window != this.ownedWindow))
        {
            return LocalInventoryAction.Failed;
        }

        if (this.hideMs is { } sent)
        {
            if (window == default && !agentActive)
            {
                return this.cancelMs.HasValue ? LocalInventoryAction.Failed : LocalInventoryAction.Ready;
            }

            return nowMs - sent >= CloseTimeoutMs ? LocalInventoryAction.Failed : LocalInventoryAction.Wait;
        }

        if (nowMs - startedMs >= OpenTimeoutMs)
        {
            this.cancelMs ??= nowMs;
        }

        if (window == default && this.ownedWindow != default)
        {
            return LocalInventoryAction.Failed;
        }

        this.ownedWindow = window;
        if (this.cancelMs is { } cancelled && nowMs - cancelled >= CloseTimeoutMs)
        {
            return LocalInventoryAction.Failed;
        }

        // 取消可能早于 Show 生效。等待本次窗口出现后再收尾，避免重复开关。
        if (canHide && ((captured && window != default)
            || (this.cancelMs.HasValue && (agentActive || window != default))))
        {
            this.hideMs = nowMs;
            return LocalInventoryAction.Hide;
        }

        return LocalInventoryAction.Wait;
    }
}
