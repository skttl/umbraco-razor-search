using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Umbraco.Cms.Core.Sync;
using Umbraco.Community.RazorSearch.Configuration;
using Umbraco.Community.RazorSearch.Models;
using Umbraco.Community.RazorSearch.Services;

namespace Umbraco.Community.RazorSearch.Tests;

public sealed class WorkerConcurrencyTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task ConfiguredReadersWaitIndependentlyAndStopOnShutdown(int workerCount)
    {
        var queue = new WaitingQueue(workerCount);
        var monitor = Mock.Of<IOptionsMonitor<RazorSearchOptions>>(x =>
            x.CurrentValue == new RazorSearchOptions { RenderQueue = new() { WorkerCount = workerCount } });
        var role = Mock.Of<IServerRoleAccessor>(x => x.CurrentServerRole == ServerRole.Single);
        using var service = new RazorSearchRenderQueueHostedService(queue, null!, null!, null!,
            new RazorSearchWorkCoordinator(), null!, role, monitor, NullLogger<RazorSearchRenderQueueHostedService>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await service.StartAsync(timeout.Token);
        try
        {
            await queue.Ready.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await service.StopAsync(timeout.Token);
        }
        Assert.Equal(workerCount, queue.Readers);
        Assert.Equal(workerCount, queue.Stopped);
    }

    private sealed class WaitingQueue(int workerCount) : IBackgroundRazorSearchRenderQueue
    {
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Readers;
        public int Stopped;

        public async ValueTask<RazorSearchRenderJob> DequeueAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref Readers) == workerCount) Ready.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            finally { Interlocked.Increment(ref Stopped); }
            throw new InvalidOperationException();
        }

        public ValueTask RequeueRetryAsync(RazorSearchRenderJob job, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public bool IsCurrent(RazorSearchRenderJob job) => throw new InvalidOperationException();
        public void Invalidate(Guid key, string? culture, bool allCultures) => throw new InvalidOperationException();
        public void MarkRunning(RazorSearchRenderJob job) => throw new InvalidOperationException();
        public void MarkCompleted(RazorSearchRenderJob job, RazorSearchRenderResult result) => throw new InvalidOperationException();
        public void MarkFailed(RazorSearchRenderJob job, string errorMessage) => throw new InvalidOperationException();
        public void MarkCancelled(RazorSearchRenderJob job, string? errorMessage) => throw new InvalidOperationException();
    }
}
