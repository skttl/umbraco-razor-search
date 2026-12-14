using Moq;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Search.Core.Services.ContentIndexing;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.RazorSearch.Indexing;
using Umbraco.Community.RazorSearch.Persistence.Models;
using Umbraco.Community.RazorSearch.Persistence.Stores;
using Umbraco.Community.RazorSearch.Services;

namespace Umbraco.Community.RazorSearch.Tests;

public sealed class SnapshotRefreshTests
{
    [Fact]
    public async Task RetryRecordsEveryAttemptButTerminalWriteStillRefreshesUnchangedContent()
    {
        Guid key = Guid.NewGuid();
        var snapshot = new RazorSearchSnapshot
        {
            ContentKey = key, Route = "/", Renderer = "http", Snapshot = "visible", LastRenderError = "503",
        };
        var inner = new Mock<IRazorSearchSnapshotStore>();
        inner.Setup(x => x.UpsertAsync(snapshot, default)).ReturnsAsync(snapshot);
        var content = new Mock<IContentService>();
        content.Setup(x => x.GetById(key)).Returns(Mock.Of<IContent>());
        var refresher = new Mock<IDistributedContentIndexRefresher>();
        var store = new RefreshingRazorSearchSnapshotStore(inner.Object, content.Object,
            new RazorSearchWorkCoordinator(), null!, refresher.Object);

        await store.RecordRetryAsync(snapshot, default);
        await store.RecordRetryAsync(snapshot, default);
        Assert.Empty(refresher.Invocations);
        content.Verify(x => x.GetById(key), Times.Never);
        await store.UpsertAsync(snapshot);
        inner.Verify(x => x.UpsertAsync(snapshot, default), Times.Exactly(3));
        Assert.Single(refresher.Invocations);
    }
}
