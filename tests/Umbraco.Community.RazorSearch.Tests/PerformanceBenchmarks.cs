using System.Diagnostics;
using Microsoft.Extensions.Options;
using Moq;
using Umbraco.Community.RazorSearch.Configuration;
using Umbraco.Community.RazorSearch.Models;
using Umbraco.Community.RazorSearch.Searching;
using Umbraco.Community.RazorSearch.Services;
using Xunit.Abstractions;

namespace Umbraco.Community.RazorSearch.Tests;

public sealed class PerformanceBenchmarks(ITestOutputHelper output)
{
    [Benchmark]
    public async Task MeasureInMemoryWorkloads()
    {
        string body = string.Concat(Enumerable.Repeat("Published article with searchable text. ", 2500));
        string[] terms = ["article", "searchable", "absent"];
        string html = "<html><head><title>Article</title></head><body>" +
            string.Concat(Enumerable.Repeat($"<section><p>{body[..1000]}</p><aside>omit</aside></section>", 100)) +
            "</body></html>";
        var extraction = new RazorSearchSnapshotExtractionOptions { RemoveSelectors = ["aside", "nav", "footer"] };
        var monitor = Mock.Of<IOptionsMonitor<RazorSearchOptions>>(x => x.CurrentValue == new RazorSearchOptions());
        var queue = new InMemoryRazorSearchRenderQueue(monitor, new RazorSearchQueueActivityNotifier(), new RazorSearchWorkCoordinator());
        var request = new RazorSearchRenderRequest { ContentKey = Guid.NewGuid(), Route = "https://example.test/article" };

        await Measure("20 summaries", () =>
        {
            string summary = "";
            for (int i = 0; i < 20; i++)
                summary = RazorSearchSummaryBuilder.Build(body, terms, "<mark>{0}</mark>");
            Assert.Contains("<mark>article</mark>", summary);
            return Task.CompletedTask;
        });

        await Measure("10 HTML extractions", () =>
        {
            for (int i = 0; i < 10; i++)
            {
                var result = RazorSearchSnapshotTextSanitizer.ExtractSnapshotContent(
                    html, request.Route, null, extractionOptions: extraction);
                Assert.Equal("Article", result.TitleText);
                Assert.DoesNotContain("omit", result.BodyText);
            }
            return Task.CompletedTask;
        });

        await Measure("1000 queue cycles", async () =>
        {
            for (int i = 0; i < 1000; i++)
            {
                await queue.EnqueueAsync(request);
                var job = await queue.DequeueAsync(CancellationToken.None);
                queue.MarkRunning(job);
                queue.MarkCompleted(job, new RazorSearchRenderResult
                {
                    JobId = job.Id, Content = html, Success = true, CompletedAtUtc = DateTimeOffset.UtcNow
                });
            }
        });
        Assert.Equal(1000, queue.GetAllStatuses().Count);
    }

    private async Task Measure(string label, Func<Task> workload)
    {
        for (int i = 0; i < 3; i++)
            await workload();
        double[] timings = new double[9];
        long[] allocations = new long[timings.Length];
        for (int i = 0; i < timings.Length; i++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            await workload();
            timings[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocations[i] = GC.GetTotalAllocatedBytes(precise: true) - before;
        }
        Array.Sort(timings);
        Array.Sort(allocations);
        output.WriteLine($"{label} median {timings[4]:F2} ms, {allocations[4]} bytes (range {timings[0]:F2}–{timings[^1]:F2} ms)");
    }

    private sealed class BenchmarkAttribute : FactAttribute
    {
        public BenchmarkAttribute()
        {
            if (Environment.GetEnvironmentVariable("RAZORSEARCH_BENCHMARKS") != "1")
                Skip = "Opt in with RAZORSEARCH_BENCHMARKS=1 and run in isolation.";
        }
    }
}
