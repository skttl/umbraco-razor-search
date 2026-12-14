using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Umbraco.Cms.Core.Sync;
using Umbraco.Community.RazorSearch.Configuration;
using Umbraco.Community.RazorSearch.Models;
using Umbraco.Community.RazorSearch.Services;

namespace Umbraco.Community.RazorSearch.Tests;

public sealed class RenderQueueSchedulingTests
{
    [Fact]
    public async Task Publications_coalesce_pending_keys_but_preserve_a_followup_during_discovery()
    {
        using var publications = new RazorSearchPublicationQueue(Mock.Of<IServiceScopeFactory>(),
            Mock.Of<IServerRoleAccessor>(), NullLogger<RazorSearchPublicationQueue>.Instance);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        publications.Enqueue([first, second]);
        publications.Enqueue([second]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var batch = await publications.ReadAsync(timeout.Token);
        Assert.Equal(2, batch.Length);
        Assert.Contains(first, batch);
        Assert.Contains(second, batch);
        publications.Enqueue([first]);
        Assert.Equal(first, Assert.Single(await publications.ReadAsync(timeout.Token)));
    }

    [Fact]
    public async Task Retry_keeps_job_identity_and_runs_after_other_pending_work()
    {
        var queue = Create();
        var retry = await StartAsync(queue);
        var other = await queue.EnqueueAsync(Request(Guid.NewGuid()));
        await queue.RequeueRetryAsync(retry, default);
        Assert.Equal(other.Job.Id, (await queue.DequeueAsync(default)).Id);
        var next = await queue.DequeueAsync(default);
        Assert.Equal(retry.Id, next.Id);
        Assert.Equal(2, next.AttemptCount);
    }

    [Fact]
    public async Task Superseded_retry_cannot_replace_newer_generation()
    {
        var queue = Create();
        var retry = await StartAsync(queue);
        var newer = await queue.EnqueueAsync(Request(retry.ContentKey) with { Route = "/latest" });
        await queue.RequeueRetryAsync(retry, default);
        Assert.True(queue.TryGetStatus(retry.Id, out var old));
        Assert.Equal(RazorSearchRenderJobState.Cancelled, old!.State);
        Assert.True(queue.IsCurrent(newer.Job));
        Assert.Equal(newer.Job, await queue.DequeueAsync(default));
    }

    [Fact]
    public async Task Cached_summary_tracks_transitions_and_excludes_previous_batch()
    {
        var queue = Create();
        var running = await StartAsync(queue);
        var waiting = await queue.EnqueueAsync(Request(Guid.NewGuid()));
        var summary = queue.GetSummary();
        Assert.Same(summary, queue.GetSummary());
        Assert.Equal(1, summary.Running);
        Assert.Equal(1, summary.Pending);
        Assert.Equal(running.Id, summary.Current!.JobId);
        queue.MarkFailed(running, "Unavailable");
        Assert.Equal(waiting.Job.Id, queue.GetSummary().Current!.JobId);
        queue.Invalidate(waiting.Job.ContentKey);
        Assert.Equal(2, queue.GetSummary().Finished);
        Assert.Null(queue.GetSummary().Current);
        await StartAsync(queue);
        Assert.Equal(1, queue.GetSummary().Total);
        Assert.Equal(0, queue.GetSummary().Finished);
    }

    [Fact]
    public async Task Late_completion_cannot_replace_cancellation_or_evict_another_job()
    {
        var queue = Create(retention: 2);
        var first = await StartAsync(queue);
        queue.MarkFailed(first, "Unavailable");
        var second = await StartAsync(queue);
        queue.Invalidate(second.ContentKey);
        queue.MarkFailed(second, "Stale failure");

        Assert.True(queue.TryGetStatus(second.Id, out var status));
        Assert.Equal(RazorSearchRenderJobState.Cancelled, status!.State);
        Assert.True(queue.TryGetStatus(first.Id, out _));
        var third = await StartAsync(queue);
        queue.MarkFailed(third, "Unavailable");
        Assert.False(queue.TryGetStatus(first.Id, out _));
        Assert.True(queue.TryGetStatus(second.Id, out _));
    }

    [Fact]
    public async Task Zero_retention_removes_cancelled_job_while_other_work_stays_in_current_batch()
    {
        var queue = Create(retention: 0);
        var first = await StartAsync(queue);
        var second = await StartAsync(queue);
        queue.Invalidate(first.ContentKey);
        queue.MarkCancelled(first);
        Assert.False(queue.TryGetStatus(first.Id, out _));
        var third = await queue.EnqueueAsync(Request(Guid.NewGuid()));
        Assert.True(queue.TryGetStatus(second.Id, out var running));
        Assert.Equal(running!.BatchId, third.Status.BatchId);
        queue.MarkFailed(second, "Unavailable");
        queue.Invalidate(third.Job.ContentKey);
        Assert.Empty(queue.GetAllStatuses());
        var next = await queue.EnqueueAsync(Request(Guid.NewGuid()));
        Assert.Equal(third.Status.BatchId + 1, next.Status.BatchId);
    }

    private static async Task<RazorSearchRenderJob> StartAsync(InMemoryRazorSearchRenderQueue queue)
    {
        await queue.EnqueueAsync(Request(Guid.NewGuid()));
        return await queue.DequeueAsync(default);
    }

    private static RazorSearchRenderRequest Request(Guid key) => new() { ContentKey = key, Route = "/" };

    private static InMemoryRazorSearchRenderQueue Create(int retention = 10)
    {
        var monitor = Mock.Of<IOptionsMonitor<RazorSearchOptions>>(options =>
            options.CurrentValue == new RazorSearchOptions { RenderQueue = new() { CompletedJobRetention = retention } });
        return new(monitor, new RazorSearchQueueActivityNotifier(), new RazorSearchWorkCoordinator());
    }
}
