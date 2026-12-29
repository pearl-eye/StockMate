using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Ui;

/// <summary>
/// 同步/异步清理步骤定义，用于按确定顺序执行容错释放与构造失败回滚。
/// </summary>
internal readonly record struct LifecycleCleanupStep(string Name, Func<ValueTask> Execute)
{
    public static LifecycleCleanupStep Sync(string name, Action action)
        => new(name, () =>
        {
            action();
            return ValueTask.CompletedTask;
        });

    public static LifecycleCleanupStep Async(string name, Func<ValueTask> action)
        => new(name, action);
}

/// <summary>
/// 构造函数局部初始化追踪器：任一服务创建失败时按逆序清理已经创建并注册的资源，避免事件和后台任务残留。
/// </summary>
internal sealed class ConstructionRollbackScope
{
    private readonly List<LifecycleCleanupStep> rollbacks = [];
    private bool committed;

    public void Register(string name, Action cleanup)
        => this.rollbacks.Add(LifecycleCleanupStep.Sync(name, cleanup));

    public void Commit() => this.committed = true;

    public void RollbackIfUncommitted(Action<string, Exception> logError)
    {
        if (this.committed)
        {
            return;
        }

        for (var i = this.rollbacks.Count - 1; i >= 0; i--)
        {
            var step = this.rollbacks[i];
            try
            {
                step.Execute().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                logError(step.Name, ex);
            }
        }

        this.rollbacks.Clear();
    }
}

/// <summary>
/// 插件卸载编排器（纯 C#）：
/// - 保证 DisposeAsync 并发安全且只执行一次；
/// - 立即进入停机态并取消外部 LoadAsync；
/// - 逐项容错执行清理步骤，任一组件异常时记录日志并继续清理剩余资源。
/// </summary>
internal sealed class PluginShutdownCoordinator
{
    private readonly object gate = new();
    private readonly CancellationTokenSource shutdownCts = new();
    private readonly Action<string, Exception> logStepError;

    private volatile bool isShuttingDown;
    private Task? trackedLoadTask;
    private Task? shutdownTask;

    public PluginShutdownCoordinator(Action<string, Exception> logStepError)
    {
        this.logStepError = logStepError;
    }

    public bool IsShuttingDown => this.isShuttingDown;

    public CancellationToken ShutdownToken => this.shutdownCts.Token;

    public bool TryBeginLoad(Func<CancellationToken, Task> loadCore, CancellationToken externalToken, out Task loadTask)
    {
        lock (this.gate)
        {
            if (this.isShuttingDown)
            {
                loadTask = Task.CompletedTask;
                return false;
            }

            loadTask = this.RunTrackedLoadAsync(loadCore, externalToken);
            this.trackedLoadTask = loadTask;
            return true;
        }
    }

    public ValueTask DisposeAsync(
        IReadOnlyList<LifecycleCleanupStep> stopEntryPointSteps,
        IReadOnlyList<LifecycleCleanupStep> teardownSteps,
        TimeSpan? loadWaitTimeout = null)
    {
        Task task;
        lock (this.gate)
        {
            if (this.shutdownTask is not null)
            {
                task = this.shutdownTask;
            }
            else
            {
                this.isShuttingDown = true;
                task = this.ExecuteShutdownAsync(stopEntryPointSteps, teardownSteps, loadWaitTimeout ?? TimeSpan.FromSeconds(3));
                this.shutdownTask = task;
            }
        }

        return new ValueTask(task);
    }

    private async Task RunTrackedLoadAsync(Func<CancellationToken, Task> loadCore, CancellationToken externalToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalToken, this.shutdownCts.Token);
        await loadCore(linked.Token).ConfigureAwait(false);
    }

    private async Task ExecuteShutdownAsync(
        IReadOnlyList<LifecycleCleanupStep> stopEntryPointSteps,
        IReadOnlyList<LifecycleCleanupStep> teardownSteps,
        TimeSpan loadWaitTimeout)
    {
        try
        {
            await this.RunStepsAsync(stopEntryPointSteps).ConfigureAwait(false);

            try
            {
                await this.shutdownCts.CancelAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logStepError("CancelShutdownToken", ex);
            }

            Task? inFlightLoad;
            lock (this.gate)
            {
                inFlightLoad = this.trackedLoadTask;
            }

            if (inFlightLoad is { IsCompleted: false })
            {
                try
                {
                    await inFlightLoad.WaitAsync(loadWaitTimeout).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (TimeoutException ex)
                {
                    this.logStepError("WaitLoadAsyncTimeout", ex);
                }
                catch (Exception ex)
                {
                    this.logStepError("WaitLoadAsync", ex);
                }
            }

            await this.RunStepsAsync(teardownSteps).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                this.shutdownCts.Dispose();
            }
            catch (Exception ex)
            {
                this.logStepError("DisposeShutdownToken", ex);
            }
        }
    }

    private async Task RunStepsAsync(IReadOnlyList<LifecycleCleanupStep> steps)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            try
            {
                await step.Execute().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logStepError(step.Name, ex);
            }
        }
    }
}
