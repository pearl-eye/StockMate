using StockMate.Automation;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class LocalInventoryRequestTests
{
    private static readonly SaddleBagWindow Window = new(10, 20);

    [Fact]
    public void Capture_WaitsForBothWindowAndAgentToClose()
    {
        var request = new LocalInventoryRequest(1, 2, 0);
        Assert.Equal(LocalInventoryAction.Wait, request.Step(100, 1, 2, default, true, true, true));
        Assert.Equal(LocalInventoryAction.Wait, request.Step(300, 1, 2, Window, true, false, true));
        Assert.Equal(LocalInventoryAction.Wait, request.Step(400, 1, 2, Window, true, true, false));
        Assert.Equal(LocalInventoryAction.Hide, request.Step(500, 1, 2, Window, true, true, true));
        Assert.False(request.Capturing);
        Assert.Equal(LocalInventoryAction.Wait, request.Step(600, 1, 2, Window, true, true, true));
        Assert.Equal(LocalInventoryAction.Wait, request.Step(700, 1, 2, default, true, false, true));
        Assert.Equal(LocalInventoryAction.Ready, request.Step(800, 1, 2, default, false, false, true));
    }

    [Fact]
    public void Interrupted_CleansUpEvenIfWindowAppearsAfterCancel()
    {
        var request = new LocalInventoryRequest(1, 2, 0);
        request.Cancel(50);
        Assert.False(request.Capturing);
        Assert.True(request.CancelledByCaller);
        Assert.Equal(LocalInventoryAction.Wait, request.Step(100, 1, 2, default, false, false, true));
        Assert.Equal(LocalInventoryAction.Hide, request.Step(200, 1, 2, Window, true, false, true));
        Assert.Equal(LocalInventoryAction.Failed, request.Step(300, 1, 2, default, false, false, true));
    }

    [Fact]
    public void Timeout_ClosesWithoutReportingSuccessAndStopsWaitingForMissingWindow()
    {
        var request = new LocalInventoryRequest(1, 2, 0);
        Assert.Equal(LocalInventoryAction.Hide, request.Step(8000, 1, 2, Window, true, false, true));
        Assert.Equal(LocalInventoryAction.Failed, request.Step(8100, 1, 2, default, false, false, true));
        Assert.False(request.CancelledByCaller);

        var missing = new LocalInventoryRequest(1, 2, 0);
        Assert.Equal(LocalInventoryAction.Wait, missing.Step(8000, 1, 2, default, false, false, true));
        Assert.Equal(LocalInventoryAction.Failed, missing.Step(10000, 1, 2, default, false, false, true));
    }

    [Theory]
    [InlineData(3, 2, 10, 20)]
    [InlineData(1, 3, 10, 20)]
    [InlineData(1, 2, 11, 20)]
    [InlineData(1, 2, 10, 21)]
    [InlineData(1, 2, 0, 0)]
    public void ChangedOwnerMapOrWindow_DoesNotSendHide(int owner, int zone, int address, int id)
    {
        var request = new LocalInventoryRequest(1, 2, 0);
        Assert.Equal(LocalInventoryAction.Wait, request.Step(100, 1, 2, Window, true, false, true));
        var current = new SaddleBagWindow(address, (ushort)id);
        Assert.Equal(LocalInventoryAction.Failed, request.Step(200, (ulong)owner, (uint)zone, current, true, true, true));
    }
}
