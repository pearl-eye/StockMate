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
        ? "正在打开陆行鸟鞍囊并核对库存"
        : "正在关闭陆行鸟鞍囊";

    public SaddleBagGateAction Step(
        long nowMs, ulong currentContentId, uint currentZone, bool bellOpen,
        bool saddleVisible, bool agentActive, bool containersLoaded, bool blocked, out string error)
    {
        error = string.Empty;
        if (currentContentId != this.OwnerContentId || currentZone != this.ZoneTerritoryId)
        {
            error = "角色或场景已切换，请稍后重试。";
        }
        else if (nowMs - startedMs >= timeoutMs)
        {
            error = this.IsOpenTarget ? "打开陆行鸟鞍囊或核对库存超时，请稍后重试。" : "关闭陆行鸟鞍囊超时，请手动关闭后重试。";
        }
        else if (bellOpen)
        {
            error = "请关闭雇员界面后再操作陆行鸟鞍囊。";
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
