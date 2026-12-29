using StockMate.Knowledge;
using Xunit;

namespace StockMate.Tests.Knowledge;

public class BackgroundIndexTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ConcurrentStartsPublishOneCompleteValue()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var calls = 0;
        await using var index = new BackgroundIndex<List<int>>(token =>
        {
            Interlocked.Increment(ref calls);
            var values = new List<int> { 1 };
            entered.SetResult();
            release.Wait(token);
            values.Add(2);
            return values;
        }, Fail);

        Assert.Equal(IndexBuildStatus.NotStarted, index.Status);
        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(index.Start)).ToArray();
        await entered.Task.WaitAsync(Timeout);
        Assert.Equal(IndexBuildStatus.Building, index.Status);
        Assert.Null(index.Value);
        release.Set();
        await Task.WhenAll(tasks).WaitAsync(Timeout);
        await index.Start();
        Assert.Equal(1, calls);
        Assert.Equal(IndexBuildStatus.Ready, index.Status);
        Assert.Equal([1, 2], index.Value);
    }

    [Fact]
    public async Task FailureDoesNotExposeIntermediateResultOrRestartOnNextQuery()
    {
        var failures = new List<Exception>();
        await using var index = new BackgroundIndex<List<int>>(_ =>
        {
            var rows = new List<int>();
            foreach (var text in new[] { "1", "2", "bad" })
                rows.Add(int.Parse(text));
            return rows;
        }, failures.Add);

        await index.Start();
        await index.Start();
        Assert.Equal(IndexBuildStatus.Failed, index.Status);
        Assert.Null(index.Value);
        Assert.IsType<FormatException>(Assert.Single(failures));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisposalWaitsForWorkerAndRejectsLateResult(bool throwOnCancel)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var index = new BackgroundIndex<object>(token =>
        {
            entered.SetResult();
            token.WaitHandle.WaitOne(Timeout);
            canceled.SetResult();
            if (!release.Wait(Timeout)) throw new TimeoutException();
            if (throwOnCancel) token.ThrowIfCancellationRequested();
            return new object();
        }, Fail);

        var worker = index.Start();
        await entered.Task.WaitAsync(Timeout);
        var first = index.DisposeAsync().AsTask();
        var second = index.DisposeAsync().AsTask();
        await canceled.Task.WaitAsync(Timeout);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        Assert.Equal(IndexBuildStatus.Stopping, index.Status);
        release.Set();
        await Task.WhenAll(first, second).WaitAsync(Timeout);
        Assert.True(worker.IsCompletedSuccessfully);
        Assert.Null(index.Value);
        Assert.Equal(IndexBuildStatus.Disposed, index.Status);
        await index.DisposeAsync();
    }

    [Fact]
    public async Task DisposedBeforeUseNeverStarts()
    {
        var calls = 0;
        var index = new BackgroundIndex<string>(_ => (++calls).ToString(), Fail);
        await index.DisposeAsync();
        await index.Start();
        Assert.Equal(0, calls);
        Assert.Null(index.Value);
        Assert.Equal(IndexBuildStatus.Disposed, index.Status);
    }

    private static void Fail(Exception error) => throw new InvalidOperationException("意外的构建错误", error);
}
