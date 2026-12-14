using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Persistence.Querying;
using Umbraco.Cms.Search.Core.Services;
using Umbraco.Cms.Search.Core.Models.Indexing;
using Umbraco.Cms.Search.Core.Services.ContentIndexing;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.RazorSearch.Indexing;
using Umbraco.Community.RazorSearch.Persistence.Models;
using Umbraco.Community.RazorSearch.Persistence.Stores;
using Umbraco.Community.RazorSearch.Searching;

namespace Umbraco.Community.RazorSearch.Tests;

public sealed class SnapshotReadTests
{
    [Fact]
    public void IdentityReadIncludesFailedVariantsForCleanupAndOmitsPayload()
    {
        var row = new RazorSearchSnapshotEntity
        {
            Id = Guid.NewGuid(), ContentKey = Guid.NewGuid(), Culture = "en-us",
            RenderStatus = RazorSearchSnapshotStatuses.Failed, BodyText = "text", SnapshotHtml = "<p>text</p>",
        };
        var match = Assert.Single(EfCoreRazorSearchSnapshotStore.Project(
            new[] { row }.AsQueryable(), SnapshotReadPurpose.Identity, null));
        Assert.Equal(row.Id, match.Id);
        Assert.Equal(row.ContentKey, match.ContentKey);
        Assert.Equal(row.Culture, match.Culture);
        Assert.Null(match.SnapshotHtml);
        Assert.Null(match.BodyText);
    }

    [Fact]
    public void SearchReadsSuccessfulRequestedAndInvariantRowsWithoutHtml()
    {
        RazorSearchSnapshotEntity[] rows = [
            new() { Culture = "da-DK", BodyText = "body", Snapshot = "combined", SnapshotHtml = "<p>text</p>" },
            new() { Culture = "", Snapshot = "fallback" },
            new() { Culture = "en-us" },
            new() { Culture = "da-dk", RenderStatus = RazorSearchSnapshotStatuses.Failed },
        ];
        var matches = EfCoreRazorSearchSnapshotStore.Project(rows.AsQueryable(), SnapshotReadPurpose.Search, "da-DK").ToArray();
        Assert.Equal(2, matches.Length);
        Assert.Equal("body", RazorSearchService.SelectSnapshot(matches, "da-DK")?.Snapshot);
        Assert.Equal("fallback", RazorSearchService.SelectSnapshot(matches, null)?.Snapshot);
        Assert.All(matches, x => Assert.Null(x.SnapshotHtml));
        var invariant = Assert.Single(EfCoreRazorSearchSnapshotStore.Project(rows.AsQueryable(), SnapshotReadPurpose.Search, null));
        Assert.Null(invariant.Culture);
    }

    [Fact]
    public void IndexReadsSearchableFieldsWithoutHtmlOrCombinedText()
    {
        RazorSearchSnapshotEntity[] rows = [
            new() { TitleText = "title", HeadingText = "heading", BodyText = "text", Snapshot = "combined", SnapshotHtml = "<p>text</p>" },
            new() { RenderStatus = RazorSearchSnapshotStatuses.Failed, TitleText = "excluded" },
        ];
        var snapshots = EfCoreRazorSearchSnapshotStore.Project(rows.AsQueryable(), SnapshotReadPurpose.Index, null).ToArray();
        Assert.All(snapshots, x => { Assert.Null(x.SnapshotHtml); Assert.Empty(x.Snapshot); });
        var variant = Assert.Single(RazorSearchSnapshotIndexProjection.ProjectSuccessfulVariants(snapshots));
        Assert.Equal("title", Assert.Single(variant.Titles));
        Assert.Equal("heading", Assert.Single(variant.Headings));
        Assert.Equal("text", Assert.Single(variant.Bodies));
    }

    [Fact]
    public async Task RebuildReadsSnapshotsOncePerPageAndReusesParentStatusOnlyWithinOperation()
    {
        var type = Mock.Of<ISimpleContentType>(x => x.Variations == ContentVariation.Nothing);
        IContent Document(int id, string path)
        {
            Guid key = Guid.NewGuid();
            return Mock.Of<IContent>(x => x.Id == id && x.Key == key && x.Path == path && x.ContentType == type && x.Published);
        }

        IContent root = Document(1, "-1,1");
        IContent[] children = Enumerable.Range(2, 129).Select(i => Document(i, $"-1,1,{i}")).ToArray();
        long total = children.Length;
        var content = new Mock<IContentService>();
        content.Setup(x => x.GetRootContent()).Returns([root]);
        content.Setup(x => x.GetById(1)).Returns(root);
        content.Setup(x => x.GetPagedDescendants(1, It.IsAny<long>(), 128, out total, null, It.IsAny<Ordering>()))
            .Returns((int id, long page, int size, long count, IQuery<IContent>? filter, Ordering order) =>
                children.Skip((int)page * size).Take(size));

        var batches = new List<Guid[]>();
        var store = new Mock<IRazorSearchSnapshotStore>();
        store.Setup(x => x.GetByContentKeyAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((key, _) => batches.Add([key]))
            .ReturnsAsync([]);
        store.Setup(x => x.GetByContentKeysAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<Guid>, CancellationToken>((keys, _) => batches.Add(keys.ToArray()))
            .ReturnsAsync([]);
        var fields = new Mock<ISystemFieldsContentIndexer>();
        fields.Setup(x => x.GetIndexFieldsAsync(It.IsAny<IContent>(), It.IsAny<string?[]>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        using var provider = new ServiceCollection()
            .AddSingleton(content.Object)
            .AddSingleton(store.Object)
            .AddSingleton(Mock.Of<IContentProtectionProvider>())
            .AddSingleton(Mock.Of<IEventAggregator>())
            .AddSingleton(fields.Object)
            .AddSingleton(Mock.Of<IRazorSearchContentFilter>())
            .BuildServiceProvider();
        var strategy = new RazorSearchContentIndexChangeStrategy(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<RazorSearchContentIndexChangeStrategy>.Instance);
        var index = new ContentIndexInfo("test", [UmbracoObjectTypes.Document], Mock.Of<IIndexer>());

        for (int pass = 1; pass <= 2; pass++)
        {
            batches.Clear();
            await strategy.RebuildAsync(index, default);
            Assert.Equal([1, 128, 1], batches.Select(keys => keys.Length));
            Assert.Equal(children.Prepend(root).Select(x => x.Key), batches.SelectMany(keys => keys));
            content.Verify(x => x.GetById(1), Times.Exactly(pass));
        }
    }
}
