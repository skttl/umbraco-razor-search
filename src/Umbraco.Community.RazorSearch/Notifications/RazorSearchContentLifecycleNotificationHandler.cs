using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Sync;
using Umbraco.Cms.Core.Web;
using Umbraco.Community.RazorSearch.Models;
using Umbraco.Community.RazorSearch.Persistence.Stores;
using Umbraco.Community.RazorSearch.Searching;
using Umbraco.Community.RazorSearch.Services;
using Umbraco.Extensions;

namespace Umbraco.Community.RazorSearch.Notifications;

internal sealed class RazorSearchContentLifecycleNotificationHandler(
    IServiceScopeFactory serviceScopeFactory,
    IServerRoleAccessor serverRoleAccessor,
    RazorSearchPublicationQueue publications,
    IBackgroundRazorSearchRenderQueue backgroundQueue,
    RazorSearchWorkCoordinator coordinator,
    ILogger<RazorSearchContentLifecycleNotificationHandler> logger)
    : INotificationAsyncHandler<ContentPublishedNotification>,
      INotificationAsyncHandler<ContentUnpublishedNotification>,
      INotificationAsyncHandler<ContentDeletedNotification>,
      INotificationAsyncHandler<ContentMovedNotification>,
      INotificationAsyncHandler<ContentMovedToRecycleBinNotification>
{
    public async Task HandleAsync(ContentPublishedNotification notification, CancellationToken cancellationToken)
    {
        if (serverRoleAccessor.CurrentServerRole is not (ServerRole.Single or ServerRole.SchedulingPublisher)) return;
        var keys = notification.PublishedEntities.Select(x => x.Key).Distinct().ToArray();
        foreach (var key in keys)
        {
            using (await coordinator.EnterAsync(key, cancellationToken)) backgroundQueue.Invalidate(key);
        }
        publications.Enqueue(keys);
    }
    public Task HandleAsync(ContentUnpublishedNotification notification, CancellationToken cancellationToken) =>
        SynchronizeAsync(notification.UnpublishedEntities, false, cancellationToken);
    public Task HandleAsync(ContentDeletedNotification notification, CancellationToken cancellationToken) =>
        SynchronizeAsync(notification.DeletedEntities, true, cancellationToken);
    public Task HandleAsync(ContentMovedNotification notification, CancellationToken cancellationToken) =>
        SynchronizeAsync(notification.MoveInfoCollection.Select(x => x.Entity), false, cancellationToken);
    public Task HandleAsync(ContentMovedToRecycleBinNotification notification, CancellationToken cancellationToken) =>
        SynchronizeAsync(notification.MoveInfoCollection.Select(x => x.Entity), true, cancellationToken);

    private async Task SynchronizeAsync(IEnumerable<IContent> roots, bool remove, CancellationToken cancellationToken)
    {
        if (serverRoleAccessor.CurrentServerRole is not (ServerRole.Single or ServerRole.SchedulingPublisher)) return;
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        await SynchronizeTreeAsync(scope.ServiceProvider, roots, remove, cancellationToken);
        logger.LogDebug("Synchronized RazorSearch snapshots and queued current published routes after a content lifecycle change.");
    }

    internal static async Task SynchronizeTreeAsync(IServiceProvider services, IEnumerable<IContent> roots, bool remove,
        CancellationToken cancellationToken, HashSet<Guid>? covered = null)
    {
        var contentService = services.GetRequiredService<IContentService>();
        var store = services.GetRequiredService<IRazorSearchSnapshotStore>();
        var queue = services.GetRequiredService<IRazorSearchRenderQueue>();
        var backgroundQueue = services.GetRequiredService<IBackgroundRazorSearchRenderQueue>();
        var coordinator = services.GetRequiredService<RazorSearchWorkCoordinator>();
        var contextFactory = services.GetRequiredService<IUmbracoContextFactory>();
        var filter = services.GetRequiredService<IRazorSearchContentFilter>();
        // Descendant routes can change when any ancestor is renamed or moved.
        covered ??= [];
        foreach (IContent item in RazorSearchRebuildQueue.Enumerate(contentService, roots, descendants: true))
        {
            if (!covered.Add(item.Key)) continue;
            using (await coordinator.EnterAsync(item.Key, cancellationToken)) backgroundQueue.Invalidate(item.Key);
            using var context = contextFactory.EnsureUmbracoContext();
            IPublishedContent? published = context.UmbracoContext.Content?.GetById(item.Key);
            if (remove || published is null || item.Trashed || !item.Published || filter.IsExcludedContentType(published.ContentType.Alias))
            { await store.DeleteByContentKeyAsync(item.Key, cancellationToken); continue; }
            var routes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<string?> cultures = RazorSearchPublishedCultures.Get(published);
            foreach (string? culture in cultures)
            {
                string route = published.Url(culture, UrlMode.Absolute);
                if (!filter.IsExcluded(published, culture) && !string.IsNullOrWhiteSpace(route) && !route.StartsWith('#'))
                    routes[culture ?? string.Empty] = route;
            }
            foreach (var snapshot in await store.ReadAsync([item.Key], SnapshotReadPurpose.Identity, null, cancellationToken))
                if (!routes.ContainsKey(snapshot.Culture ?? string.Empty)) await store.DeleteAsync(snapshot.Id, cancellationToken);
            foreach (var route in routes)
                await queue.EnqueueAsync(new RazorSearchRenderRequest { ContentKey = item.Key,
                    Culture = route.Key.Length == 0 ? null : route.Key, Route = route.Value }, cancellationToken);
        }
    }
}
