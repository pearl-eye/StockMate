using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Knowledge;

internal enum IndexBuildStatus
{
    NotStarted,
    Building,
    Ready,
    Failed,
    Stopping,
    Disposed,
}

/// <summary>
/// 一个服务实例只构建一次。状态和完整结果一起发布，查询无需等待构建线程。
/// </summary>
internal sealed class BackgroundIndex<T>(Func<CancellationToken, T> build, Action<Exception> reportFailure)
    : IAsyncDisposable where T : class
{
    private sealed record Snapshot(IndexBuildStatus Status, T? Value = null);

    private readonly object gate = new();
    private readonly CancellationTokenSource cancellation = new();
    private volatile Snapshot snapshot = new(IndexBuildStatus.NotStarted);
    private Task worker = Task.CompletedTask;
    private Task? disposal;

    public IndexBuildStatus Status => this.snapshot.Status;
    public T? Value => this.snapshot.Value;

    public Task Start()
    {
        lock (this.gate)
        {
            if (this.Status == IndexBuildStatus.NotStarted)
            {
                this.snapshot = new(IndexBuildStatus.Building);
                this.worker = Task.Run(this.Run);
            }

            return this.worker;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (this.gate)
        {
            return new(this.disposal ??= this.StopAsync());
        }
    }

    private void Run()
    {
        var token = this.cancellation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var value = build(token) ?? throw new InvalidOperationException("索引构建未返回结果。");
            lock (this.gate)
            {
                if (this.Status == IndexBuildStatus.Building)
                {
                    this.snapshot = new(IndexBuildStatus.Ready, value);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 卸载已经接管状态，等待工作线程结束。
        }
        catch (Exception ex)
        {
            lock (this.gate)
            {
                if (this.Status != IndexBuildStatus.Building)
                {
                    return;
                }

                this.snapshot = new(IndexBuildStatus.Failed);
            }

            reportFailure(ex);
        }
    }

    private async Task StopAsync()
    {
        this.snapshot = new(IndexBuildStatus.Stopping);
        try
        {
            await Task.WhenAll(this.cancellation.CancelAsync(), this.worker).ConfigureAwait(false);
        }
        finally
        {
            this.cancellation.Dispose();
            this.snapshot = new(IndexBuildStatus.Disposed);
        }
    }
}
