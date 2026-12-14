using Umbraco.Community.RazorSearch.Models;

namespace Umbraco.Community.RazorSearch.Services;

internal sealed record RazorSearchQueueSummary(int Pending, int Running, int Completed, int Failed, int Cancelled,
    DateTimeOffset UpdatedAt, RazorSearchRenderJobStatus? Current)
{
    public int Finished => Completed + Failed + Cancelled;
    public int Total => Pending + Running + Finished;

    public static RazorSearchQueueSummary Create(IEnumerable<RazorSearchRenderJobStatus> statuses, long batchId)
    {
        int pending = 0, running = 0, completed = 0, failed = 0, cancelled = 0;
        DateTimeOffset updatedAt = default;
        RazorSearchRenderJobStatus? current = null;
        foreach (var status in statuses)
        {
            if (status.BatchId != batchId) continue;
            if (status.UpdatedAtUtc > updatedAt) updatedAt = status.UpdatedAtUtc;
            switch (status.State)
            {
                case RazorSearchRenderJobState.Queued:
                    pending++;
                    if (current is null || (current.State == RazorSearchRenderJobState.Queued && status.EnqueuedAtUtc < current.EnqueuedAtUtc))
                        current = status;
                    break;
                case RazorSearchRenderJobState.Running:
                    running++;
                    if (current?.State != RazorSearchRenderJobState.Running ||
                        (status.StartedAtUtc ?? status.EnqueuedAtUtc) < (current.StartedAtUtc ?? current.EnqueuedAtUtc))
                        current = status;
                    break;
                case RazorSearchRenderJobState.Succeeded: completed++; break;
                case RazorSearchRenderJobState.Failed: failed++; break;
                case RazorSearchRenderJobState.Cancelled: cancelled++; break;
            }
        }
        return new(pending, running, completed, failed, cancelled, updatedAt, current);
    }
}
