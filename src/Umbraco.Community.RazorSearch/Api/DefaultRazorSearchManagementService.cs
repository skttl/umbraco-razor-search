using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Community.RazorSearch.Api.Models;
using Umbraco.Community.RazorSearch.Indexing;
using Umbraco.Community.RazorSearch.Models;
using Umbraco.Community.RazorSearch.Persistence.Models;
using Umbraco.Community.RazorSearch.Persistence.Stores;
using Umbraco.Community.RazorSearch.Services;
using Umbraco.Extensions;

namespace Umbraco.Community.RazorSearch.Api;

internal sealed class DefaultRazorSearchManagementService(
    TimeProvider timeProvider,
    IRazorSearchRenderQueue renderQueue,
    IRazorSearchSnapshotStore snapshotStore,
    IContentService contentService,
    RazorSearchRebuildQueue rebuildQueue) : IRazorSearchManagementService
{
    public Task<QueueRazorSearchDocumentResponse> QueueDocumentAsync(Guid documentId, bool includeDescendants,
        Guid userKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (contentService.GetById(documentId) is null) throw new InvalidOperationException("The document does not exist.");
        Guid operationId = rebuildQueue.Enqueue(documentId, includeDescendants, userKey);
        DateTimeOffset now = timeProvider.GetUtcNow();
        return Task.FromResult(new QueueRazorSearchDocumentResponse {
            OperationId = operationId, DocumentId = documentId, IncludeDescendants = includeDescendants,
            Scope = includeDescendants ? "documentTree" : "document", State = "accepted", QueuedAt = now,
            Message = "Rebuild accepted. Published documents are discovered in the background without a document limit.",
            Status = new() { DocumentId = documentId, State = "queued", UpdatedAt = now }
        });
    }

    public Task<QueueRazorSearchPublishedContentResponse> QueuePublishedContentAsync(
        Guid userKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Guid operationId = rebuildQueue.Enqueue(null, true, userKey);
        return Task.FromResult(new QueueRazorSearchPublishedContentResponse {
            OperationId = operationId, State = "accepted", QueuedAt = timeProvider.GetUtcNow(),
            Message = "Full rebuild accepted. All published documents are discovered in the background."
        });
    }

    public async Task<RazorSearchDocumentStatusResponse> GetDocumentStatusAsync(Guid documentId, CancellationToken cancellationToken)
    {
        DateTimeOffset updatedAt = timeProvider.GetUtcNow();
        IReadOnlyCollection<RazorSearchRenderJobStatus> queueStatuses = renderQueue.GetStatuses(documentId);
        IReadOnlyCollection<Umbraco.Community.RazorSearch.Persistence.Models.RazorSearchSnapshot> snapshots =
            await snapshotStore.GetByContentKeyAsync(documentId, cancellationToken);
        string? documentName = contentService.GetById(documentId)?.Name;

        RazorSearchRenderJobStatus? latestQueueStatus = queueStatuses
            .OrderByDescending(x => x.UpdatedAtUtc)
            .FirstOrDefault();

        if (latestQueueStatus is not null)
        {
            updatedAt = latestQueueStatus.UpdatedAtUtc;
        }
        else if (snapshots.Count > 0)
        {
            updatedAt = snapshots.Max(x => x.UpdatedAtUtc);
        }

        RazorSearchQueueJobResponse[] jobs = queueStatuses
            .OrderByDescending(x => x.State == RazorSearchRenderJobState.Running)
            .ThenByDescending(x => x.UpdatedAtUtc)
            .Select(MapQueueJobResponse)
            .ToArray();

        RazorSearchDocumentSnapshotResponse[] snapshotResponses = snapshots
            .OrderByDescending(x => x.UpdatedAtUtc)
            .Select(MapSnapshotResponse)
            .ToArray();

        RazorSearchDocumentIndexEntryResponse[] indexedEntries = RazorSearchSnapshotIndexProjection
            .ProjectSuccessfulVariants(snapshots)
            .Select(MapIndexEntryResponse)
            .ToArray();

        return new RazorSearchDocumentStatusResponse
        {
            DocumentId = documentId,
            DocumentName = documentName,
            State = latestQueueStatus?.State.ToString().ToLowerInvariant()
                ?? ResolveSnapshotState(snapshots),
            PendingDocumentCount = queueStatuses.Count(x => x.State is RazorSearchRenderJobState.Queued or RazorSearchRenderJobState.Running),
            CompletedDocumentCount = snapshots.Count(x => x.RenderStatus == RazorSearchSnapshotStatuses.Success),
            FailedDocumentCount = queueStatuses.Count(x => x.State == RazorSearchRenderJobState.Failed)
                + snapshots.Count(x => x.RenderStatus == RazorSearchSnapshotStatuses.Failed),
            UpdatedAt = updatedAt,
            Message = latestQueueStatus is null && snapshots.Count == 0
                ? "No queued job or stored snapshot exists for this document yet."
                : null,
            Jobs = jobs,
            Snapshots = snapshotResponses,
            ExpectedIndexEntries = indexedEntries,
        };
    }

    public Task<RazorSearchQueueStatusResponse> GetQueueStatusAsync(CancellationToken cancellationToken)
    {
        var summary = renderQueue is FilteredRazorSearchRenderQueue builtIn
            ? builtIn.GetSummary()
            : GetCustomQueueSummary(renderQueue.GetAllStatuses());
        var idle = summary.Current is null;
        return Task.FromResult(new RazorSearchQueueStatusResponse
        {
            RebuildOperations = rebuildQueue.GetStatuses(),
            State = idle ? "idle" : summary.Running > 0 ? "running" : "queued",
            TotalJobCount = summary.Total,
            PendingJobCount = summary.Pending,
            RunningJobCount = summary.Running,
            CompletedJobCount = summary.Completed,
            FailedJobCount = summary.Failed,
            CancelledJobCount = summary.Cancelled,
            ProgressPercent = summary.Total == 0 ? 0 : (int)Math.Round((double)summary.Finished / summary.Total * 100, MidpointRounding.AwayFromZero),
            UpdatedAt = idle && summary.Total != 0 ? summary.UpdatedAt : timeProvider.GetUtcNow(),
            Message = summary.Total == 0
                ? "No RazorSearch jobs have been queued since the application started."
                : idle
                    ? BuildIdleQueueStatusMessage(summary.Total, summary.Completed, summary.Failed, summary.Cancelled)
                    : BuildQueueStatusMessage(summary.Total, summary.Pending, summary.Running, summary.Finished),
            CurrentJob = summary.Current is { } job ? MapQueueJobResponse(job) : null,
        });
    }

    private static RazorSearchQueueSummary GetCustomQueueSummary(IReadOnlyCollection<RazorSearchRenderJobStatus> statuses)
    {
        if (statuses.Count == 0) return RazorSearchQueueSummary.Create(statuses, 0);
        var batch = BuildQueueBatchSnapshot(statuses);
        return RazorSearchQueueSummary.Create(batch.BatchStatuses, batch.BatchStatuses.FirstOrDefault()?.BatchId ?? 0);
    }

    public Task<RazorSearchQueueBatchDetailsResponse> GetQueueBatchDetailsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyCollection<RazorSearchRenderJobStatus> allStatuses = renderQueue.GetAllStatuses();
        DateTimeOffset now = timeProvider.GetUtcNow();

        if (allStatuses.Count == 0)
        {
            return Task.FromResult(new RazorSearchQueueBatchDetailsResponse
            {
                RebuildOperations = rebuildQueue.GetStatuses(),
                State = "idle",
                UpdatedAt = now,
                Message = "No RazorSearch jobs have been queued since the application started.",
            });
        }

        QueueBatchSnapshot batchSnapshot = BuildQueueBatchSnapshot(allStatuses);
        RazorSearchQueueJobResponse[] jobs = batchSnapshot.BatchStatuses
            .OrderBy(GetQueueStatusDisplayOrder)
            .ThenByDescending(x => x.UpdatedAtUtc)
            .Select(MapQueueJobResponse)
            .ToArray();

        int pendingCount = batchSnapshot.BatchStatuses.Count(x => x.State == RazorSearchRenderJobState.Queued);
        int runningCount = batchSnapshot.BatchStatuses.Count(x => x.State == RazorSearchRenderJobState.Running);
        int completedCount = batchSnapshot.BatchStatuses.Count(x => x.State == RazorSearchRenderJobState.Succeeded);
        int failedCount = batchSnapshot.BatchStatuses.Count(x => x.State == RazorSearchRenderJobState.Failed);
        int cancelledCount = batchSnapshot.BatchStatuses.Count(x => x.State == RazorSearchRenderJobState.Cancelled);
        int totalJobCount = batchSnapshot.BatchStatuses.Length;
        int finishedCount = completedCount + failedCount + cancelledCount;
        int progressPercent = totalJobCount == 0
            ? 0
            : (int)Math.Round((double)finishedCount / totalJobCount * 100, MidpointRounding.AwayFromZero);

        return Task.FromResult(new RazorSearchQueueBatchDetailsResponse
        {
            RebuildOperations = rebuildQueue.GetStatuses(),
            State = batchSnapshot.ActiveStatuses.Length > 0
                ? (runningCount > 0 ? "running" : "queued")
                : "idle",
            TotalJobCount = totalJobCount,
            PendingJobCount = pendingCount,
            RunningJobCount = runningCount,
            CompletedJobCount = completedCount,
            FailedJobCount = failedCount,
            CancelledJobCount = cancelledCount,
            ProgressPercent = progressPercent,
            UpdatedAt = batchSnapshot.BatchStatuses.Max(x => x.UpdatedAtUtc),
            Message = batchSnapshot.ActiveStatuses.Length > 0
                ? BuildQueueStatusMessage(totalJobCount, pendingCount, runningCount, finishedCount)
                : BuildIdleQueueStatusMessage(totalJobCount, completedCount, failedCount, cancelledCount),
            Jobs = jobs,
        });
    }

    private static string ResolveSnapshotState(IReadOnlyCollection<RazorSearchSnapshot> snapshots)
    {
        if (snapshots.Count == 0)
        {
            return "unknown";
        }

        return snapshots.Any(x => x.RenderStatus == RazorSearchSnapshotStatuses.Success)
            ? "completed"
            : "failed";
    }

    private static string BuildQueueStatusMessage(
        int totalJobCount,
        int pendingCount,
        int runningCount,
        int finishedCount)
    {
        if (runningCount > 0)
        {
            return $"{finishedCount} of {totalJobCount} queued RazorSearch job(s) have finished. {runningCount} job(s) are running and {pendingCount} are waiting.";
        }

        return $"{finishedCount} of {totalJobCount} queued RazorSearch job(s) have finished. {pendingCount} job(s) are waiting to start.";
    }

    private static string BuildIdleQueueStatusMessage(
        int totalJobCount,
        int completedCount,
        int failedCount,
        int cancelledCount)
    {
        if (totalJobCount == 0)
        {
            return "The RazorSearch queue is idle. Queue a document or run a published content rebuild to start new work.";
        }

        return $"The RazorSearch queue is idle. The last batch finished with {completedCount} completed, {failedCount} failed, and {cancelledCount} cancelled job(s).";
    }

    private static QueueBatchSnapshot BuildQueueBatchSnapshot(IReadOnlyCollection<RazorSearchRenderJobStatus> allStatuses)
    {
        RazorSearchRenderJobStatus[] activeStatuses = allStatuses
            .Where(x => x.State is RazorSearchRenderJobState.Queued or RazorSearchRenderJobState.Running)
            .ToArray();

        long currentBatchId = activeStatuses.Length > 0
            ? activeStatuses.Max(x => x.BatchId)
            : allStatuses.Max(x => x.BatchId);

        RazorSearchRenderJobStatus[] currentBatchStatuses = allStatuses
            .Where(x => x.BatchId == currentBatchId)
            .ToArray();

        return new QueueBatchSnapshot(activeStatuses, currentBatchStatuses);
    }

    private static int GetQueueStatusDisplayOrder(RazorSearchRenderJobStatus status)
        => status.State switch
        {
            RazorSearchRenderJobState.Running => 0,
            RazorSearchRenderJobState.Queued => 1,
            RazorSearchRenderJobState.Failed => 2,
            RazorSearchRenderJobState.Cancelled => 3,
            RazorSearchRenderJobState.Succeeded => 4,
            _ => 5,
        };

    private RazorSearchQueueJobResponse MapQueueJobResponse(RazorSearchRenderJobStatus currentStatus)
    {
        string? documentName = contentService.GetById(currentStatus.ContentKey)?.Name;

        return new RazorSearchQueueJobResponse
        {
            DocumentId = currentStatus.ContentKey,
            DocumentName = documentName,
            State = currentStatus.State.ToString().ToLowerInvariant(),
            Route = currentStatus.Route,
            Renderer = currentStatus.Renderer,
            Culture = currentStatus.Culture,

            EnqueuedAt = currentStatus.EnqueuedAtUtc,
            UpdatedAt = currentStatus.UpdatedAtUtc,
            StartedAt = currentStatus.StartedAtUtc,
            CompletedAt = currentStatus.CompletedAtUtc,
            ErrorMessage = currentStatus.ErrorMessage,
        };
    }

    private static RazorSearchDocumentSnapshotResponse MapSnapshotResponse(RazorSearchSnapshot snapshot)
        => new()
        {
            Route = snapshot.Route,
            FinalUrl = snapshot.FinalUrl,
            Renderer = snapshot.Renderer,
            Culture = snapshot.Culture,

            State = snapshot.RenderStatus.ToLowerInvariant(),
            Snapshot = snapshot.Snapshot,
            SnapshotHtml = snapshot.SnapshotHtml,
            TitleText = snapshot.TitleText,
            SummaryText = snapshot.SummaryText,
            HeadingText = snapshot.HeadingText,
            BodyText = snapshot.BodyText,
            ErrorMessage = snapshot.LastRenderError,
            RenderedAt = snapshot.RenderedAtUtc,
            LastAttemptAt = snapshot.LastAttemptAtUtc,
            UpdatedAt = snapshot.UpdatedAtUtc,
        };

    private static RazorSearchDocumentIndexEntryResponse MapIndexEntryResponse(RazorSearchIndexedVariant variant)
        => new()
        {
            Culture = variant.Culture,

            Titles = variant.Titles,
            Headings = variant.Headings,
            Content = variant.Bodies,
        };

    private sealed record QueueBatchSnapshot(
        RazorSearchRenderJobStatus[] ActiveStatuses,
        RazorSearchRenderJobStatus[] BatchStatuses);
}
