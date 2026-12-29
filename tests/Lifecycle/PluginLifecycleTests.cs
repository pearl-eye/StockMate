using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockMate.Ui;
using Xunit;

namespace StockMate.Lifecycle.Tests;

public sealed class PluginLifecycleTests
{
    [Fact]
    public void ConstructionRollbackDisposesAlreadyCreatedStepsInReverseOrderDespiteSecondaryFailure()
    {
        var executed = new List<string>();
        var errors = new List<string>();
        var scope = new ConstructionRollbackScope();

        scope.Register("Market", () => executed.Add("Market"));
        scope.Register("Inventory", () =>
        {
            executed.Add("Inventory");
            throw new InvalidOperationException("secondary failure");
        });
        scope.Register("BellInteract", () => executed.Add("BellInteract"));

        // 模拟第 4 步失败，未调用 Commit
        scope.RollbackIfUncommitted((step, _) => errors.Add(step));

        Assert.Equal(["BellInteract", "Inventory", "Market"], executed);
        Assert.Equal(["Inventory"], errors);
    }

    [Fact]
    public void CommittedConstructionRollbackIsNoOp()
    {
        var executed = new List<string>();
        var scope = new ConstructionRollbackScope();
        scope.Register("Market", () => executed.Add("Market"));
        scope.Commit();

        scope.RollbackIfUncommitted((_, _) => { });
        Assert.Empty(executed);
    }

    [Fact]
    public async Task ShutdownCancelsInFlightLoadWaitsAndContinuesThroughStepExceptions()
    {
        var order = new List<string>();
        var loggedErrors = new List<string>();
        var loadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new PluginShutdownCoordinator((step, _) => loggedErrors.Add(step));

        var started = coordinator.TryBeginLoad(async token =>
        {
            loadEntered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                order.Add("LoadCancelled");
                loadCancelled.TrySetResult();
                throw;
            }
        }, CancellationToken.None, out var loadTask);

        Assert.True(started);
        await loadEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        LifecycleCleanupStep[] stopEntry =
        [
            LifecycleCleanupStep.Sync("UnsubscribeDraw", () => order.Add("UnsubscribeDraw")),
            LifecycleCleanupStep.Sync("UnregisterIpc", () =>
            {
                order.Add("UnregisterIpc");
                throw new InvalidOperationException("ipc fail");
            }),
        ];

        LifecycleCleanupStep[] teardown =
        [
            LifecycleCleanupStep.Async("UiHost", async () =>
            {
                await Task.Yield();
                order.Add("UiHost");
                throw new InvalidOperationException("ui fail");
            }),
            LifecycleCleanupStep.Sync("Automation", () => order.Add("Automation")),
            LifecycleCleanupStep.Sync("SaveConfig", () => order.Add("SaveConfig")),
            LifecycleCleanupStep.Sync("Inventory", () => order.Add("Inventory")),
            LifecycleCleanupStep.Async("Knowledge", () =>
            {
                order.Add("Knowledge");
                return ValueTask.CompletedTask;
            }),
        ];

        // 并发重复卸载应只执行一次，且所有调用方等待完整结束
        var d1 = coordinator.DisposeAsync(stopEntry, teardown).AsTask();
        var d2 = coordinator.DisposeAsync(stopEntry, teardown).AsTask();
        await Task.WhenAll(d1, d2).WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loadTask);

        Assert.True(coordinator.IsShuttingDown);
        Assert.Equal(
            ["UnsubscribeDraw", "UnregisterIpc", "LoadCancelled", "UiHost", "Automation", "SaveConfig", "Inventory", "Knowledge"],
            order);
        Assert.Equal(["UnregisterIpc", "UiHost"], loggedErrors);

        // 卸载后再次尝试 LoadAsync 直接被拒绝
        Assert.False(coordinator.TryBeginLoad(_ => Task.CompletedTask, CancellationToken.None, out _));
    }

    [Fact]
    public async Task ShutdownProceedsWhenInFlightLoadIgnoresCancellationTimeout()
    {
        var order = new List<string>();
        var loggedErrors = new List<string>();
        var loadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new PluginShutdownCoordinator((step, _) => loggedErrors.Add(step));

        coordinator.TryBeginLoad(async _ =>
        {
            loadEntered.TrySetResult();
            await new TaskCompletionSource().Task.ConfigureAwait(false);
        }, CancellationToken.None, out var _);

        await loadEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await coordinator.DisposeAsync(
            [LifecycleCleanupStep.Sync("Entry", () => order.Add("Entry"))],
            [LifecycleCleanupStep.Sync("Inventory", () => order.Add("Inventory"))],
            loadWaitTimeout: TimeSpan.FromMilliseconds(80)).AsTask().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(["Entry", "Inventory"], order);
        Assert.Contains("WaitLoadAsyncTimeout", loggedErrors);
    }
}
