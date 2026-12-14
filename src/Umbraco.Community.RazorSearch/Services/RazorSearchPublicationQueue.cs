using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Sync;
using Umbraco.Community.RazorSearch.Notifications;

namespace Umbraco.Community.RazorSearch.Services;

internal sealed class RazorSearchPublicationQueue(
    IServiceScopeFactory scopeFactory,
    IServerRoleAccessor serverRole,
    ILogger<RazorSearchPublicationQueue> logger) : BackgroundService
{
    private readonly Lock _sync = new();
    private readonly HashSet<Guid> _pending = [];
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(1);

    // Keep only identifiers. A later publication during traversal must schedule a fresh pass.
    public void Enqueue(IEnumerable<Guid> keys)
    {
        lock (_sync)
        {
            _pending.UnionWith(keys);
            if (_pending.Count != 0) _signal.Writer.TryWrite(true);
        }
    }

    internal async ValueTask<Guid[]> ReadAsync(CancellationToken cancellationToken)
    {
        await _signal.Reader.ReadAsync(cancellationToken);
        lock (_sync)
        {
            _signal.Reader.TryRead(out _);
            Guid[] keys = _pending.ToArray();
            _pending.Clear();
            return keys;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Guid[] keys = await ReadAsync(stoppingToken);
            var covered = new HashSet<Guid>();
            foreach (var key in keys)
            {
                if (serverRole.CurrentServerRole is not (ServerRole.Single or ServerRole.SchedulingPublisher)) break;
                if (covered.Contains(key)) continue;
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<IContentService>();
                    if (service.GetById(key) is not IContent root) continue;
                    await RazorSearchContentLifecycleNotificationHandler.SynchronizeTreeAsync(scope.ServiceProvider, [root], false, stoppingToken, covered);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception exception)
                {
                    covered.Clear();
                    logger.LogError(exception, "RazorSearch failed to discover published content under {RootKey}.", key);
                }
            }
        }
    }
}
