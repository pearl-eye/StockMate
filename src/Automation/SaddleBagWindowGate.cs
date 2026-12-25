namespace StockMate.Automation;

public enum SaddleBagTarget
{
    OpenSaddleBag = 0,
    CloseSaddleBag = 1,
}

public enum SaddleBagGateAction
{
    Wait = 0,
    ShowSaddleBag = 1,
    HideSaddleBag = 2,
    Ready = 3,
}

public sealed class SaddleBagWindowGate(
    SaddleBagTarget target, ulong ownerContentId, uint zoneTerritoryId, long startedMs, long timeoutMs = 15000)
{
    private bool requested;

    public SaddleBagTarget Target { get; } = target;
    public ulong OwnerContentId { get; } = ownerContentId;
    public uint ZoneTerritoryId { get; } = zoneTerritoryId;
    public bool IsOpenTarget => this.Target == SaddleBagTarget.OpenSaddleBag;
    public string StatusDescription => this.IsOpenTarget
        ? "正在打开陆行鸟鞍囊窗口并核对库存……"
        : "正在关闭陆行鸟鞍囊窗口……";

    public SaddleBagGateAction Step(
        long nowMs, ulong currentContentId, uint currentZone, bool bellOpen,
        bool saddleVisible, bool agentActive, bool containersLoaded, bool blocked, out string error)
    {
        error = string.Empty;
        if (currentContentId != this.OwnerContentId || currentZone != this.ZoneTerritoryId)
        {
            error = "切换陆行鸟鞍囊时角色或场景改变。";
        }
        else if (nowMs - startedMs >= timeoutMs)
        {
            error = $"{this.StatusDescription}超时。";
        }
        else if (bellOpen)
        {
            error = "雇员界面仍在使用中，无法切换陆行鸟鞍囊。";
        }

        if (error.Length != 0 || blocked)
        {
            return SaddleBagGateAction.Wait;
        }

        var windowReady = this.IsOpenTarget ? saddleVisible && agentActive : !saddleVisible && !agentActive;
        if (windowReady)
        {
            return !this.IsOpenTarget || containersLoaded ? SaddleBagGateAction.Ready : SaddleBagGateAction.Wait;
        }

        if (this.requested)
        {
            return SaddleBagGateAction.Wait;
        }

        this.requested = true;
        return this.IsOpenTarget ? SaddleBagGateAction.ShowSaddleBag : SaddleBagGateAction.HideSaddleBag;
    }
}
