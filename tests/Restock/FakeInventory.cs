namespace StockMate.Inventory;

public enum InventoryScope { PlayerBag, Retainer }

public sealed class InventoryScanService
{
    public object CurrentSnapshot { get; } = new();
    public ulong ActiveRetainerId { get; set; }
    public bool SuspendPassiveRetainerScan { get; set; }
    public string? ActiveRetainerName => this.GetRetainerTargetsForAutoScan()
        .FirstOrDefault(target => target.RetainerId == this.ActiveRetainerId)?.Name;
    public int Saves { get; private set; }
    public bool CaptureReady { get; set; } = true;
    public void FlushSaveNow() => this.Saves++;
    public void RequestImmediateRefresh() { }
    internal bool TryCaptureActiveRetainerForAutoScan(ulong id, int expected, bool fallback,
        out int capturedStacks, out bool usedFallback)
    {
        capturedStacks = expected;
        usedFallback = false;
        return this.CaptureReady && id == this.ActiveRetainerId;
    }
    public bool TryRefreshActiveRetainerAfterMutation(ulong id) => id == this.ActiveRetainerId;
    internal IReadOnlyList<AutoScanRetainerTarget> GetRetainerTargetsForAutoScan() =>
        [new(0, 1, "A", "壹月夜色", true, 1), new(1, 2, "B", "其他雇员", true, 1)];
}
