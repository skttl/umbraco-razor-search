using Microsoft.EntityFrameworkCore;
using Umbraco.Cms.Core.Scoping;
using Umbraco.Cms.Persistence.EFCore.Scoping;
using Umbraco.Community.RazorSearch.Persistence.Models;

namespace Umbraco.Community.RazorSearch.Persistence.Stores;

public sealed class EfCoreRazorSearchSnapshotStore(IEFCoreScopeProvider<RazorSearchDbContext> scopeProvider)
    : IRazorSearchSnapshotStore, IProjectedSnapshotReader
{
    async Task<IReadOnlyCollection<RazorSearchSnapshot>> IProjectedSnapshotReader.ReadAsync(
        Guid[] keys, SnapshotReadPurpose purpose, string? culture, CancellationToken cancellationToken)
    {
        if (keys.Length == 0) return [];
        using var scope = scopeProvider.CreateScope(RepositoryCacheMode.Unspecified, scopeFileSystems: false);
        var snapshots = await scope.ExecuteWithContextAsync(async dbContext =>
            await Project(dbContext.RazorSearchSnapshots.AsNoTracking().Where(x => keys.Contains(x.ContentKey)), purpose, culture)
                .ToArrayAsync(cancellationToken));
        scope.Complete();
        return snapshots;
    }

    internal static IQueryable<RazorSearchSnapshot> Project(
        IQueryable<RazorSearchSnapshotEntity> rows, SnapshotReadPurpose purpose, string? culture)
    {
        if (purpose == SnapshotReadPurpose.Identity)
        {
            return rows.Select(x => new RazorSearchSnapshot
            {
                Id = x.Id, ContentKey = x.ContentKey, Culture = x.Culture == "" ? null : x.Culture,
                Snapshot = "", Route = "", Renderer = "",
            });
        }

        if (purpose == SnapshotReadPurpose.Index)
        {
            return rows.Select(x => new RazorSearchSnapshot
            {
                ContentKey = x.ContentKey, Culture = x.Culture == "" ? null : x.Culture,
                RenderStatus = x.RenderStatus, TitleText = x.TitleText, HeadingText = x.HeadingText, BodyText = x.BodyText,
                Snapshot = "", Route = "", Renderer = "",
            });
        }

        string normalized = NormalizeNullable(culture);
        return rows.Where(x => x.RenderStatus == RazorSearchSnapshotStatuses.Success
                && (x.Culture == "" || x.Culture.ToLower() == normalized))
            .Select(x => new RazorSearchSnapshot
            {
                ContentKey = x.ContentKey, Culture = x.Culture == "" ? null : x.Culture,
                RenderStatus = x.RenderStatus, UpdatedAtUtc = x.UpdatedAtUtc, TitleText = x.TitleText, SummaryText = x.SummaryText,
                Snapshot = x.BodyText ?? x.Snapshot, Route = "", Renderer = "",
            });
    }

    internal async Task<RazorSearchSnapshot?> GetIdentityAsync(Guid id, CancellationToken cancellationToken)
    {
        using var scope = scopeProvider.CreateScope(RepositoryCacheMode.Unspecified, scopeFileSystems: false);
        var identity = await scope.ExecuteWithContextAsync(async dbContext =>
            await Project(dbContext.RazorSearchSnapshots.Where(x => x.Id == id), SnapshotReadPurpose.Identity, null)
                .FirstOrDefaultAsync(cancellationToken));
        scope.Complete();
        return identity;
    }

    public async Task<RazorSearchSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var scope = scopeProvider.CreateScope(RepositoryCacheMode.Unspecified, scopeFileSystems: false);

        RazorSearchSnapshot? snapshot = await scope.ExecuteWithContextAsync(async dbContext =>
            (await dbContext.RazorSearchSnapshots
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, cancellationToken))
            ?.ToModel());

        scope.Complete();
        return snapshot;
    }

    public async Task<IReadOnlyCollection<RazorSearchSnapshot>> GetManyAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        Guid[] normalizedIds = ids.Distinct().ToArray();
        if (normalizedIds.Length == 0)
        {
            return [];
        }

        using var scope = scopeProvider.CreateScope(RepositoryCacheMode.Unspecified, scopeFileSystems: false);

        IReadOnlyCollection<RazorSearchSnapshot> snapshots = await scope.ExecuteWithContextAsync(async dbContext =>
            await dbContext.RazorSearchSnapshots
                .AsNoTracking()
                .Where(x => normalizedIds.Contains(x.Id))
                .Select(x => x.ToModel())
                .ToArrayAsync(cancellationToken));

        scope.Complete();
        return snapshots.OrderBy(x => x.UpdatedAtUtc).ToArray();
    }

    public Task<IReadOnlyCollection<RazorSearchSnapshot>> GetByContentKeyAsync(Guid contentKey, CancellationToken cancellationToken = default)
        => GetByContentKeysAsync([contentKey], cancellationToken);

    public async Task<IReadOnlyCollection<RazorSearchSnapshot>> GetByContentKeysAsync(IEnumerable<Guid> contentKeys, CancellationToken cancellationToken = default)
    {
        Guid[] normalizedKeys = contentKeys.Distinct().ToArray();
        if (normalizedKeys.Length == 0)
        {
            return [];
        }

        using var scope = scopeProvider.CreateScope(RepositoryCacheMode.Unspecified, scopeFileSystems: false);

        IReadOnlyCollection<RazorSearchSnapshot> snapshots = await scope.ExecuteWithContextAsync(async dbContext =>
            await dbContext.RazorSearchSnapshots
                .AsNoTracking()
                .Where(x => normalizedKeys.Contains(x.ContentKey))
                .OrderBy(x => x.ContentKey)
                .ThenBy(x => x.Route)
                .ThenBy(x => x.Culture)
                .Select(x => x.ToModel())
                .ToArrayAsync(cancellationToken));

        scope.Complete();
        return snapshots;
    }

    public async Task<IReadOnlyCollection<RazorSearchSnapshot>> SearchAsync(IEnumerable<string> terms, CancellationToken cancellationToken = default)
    {
        string[] normalizedTerms = terms
            .Select(x => x.Trim())
            .Where(x => string.IsNullOrWhiteSpace(x) is false)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedTerms.Length == 0)
        {
            return [];
        }

        using var scope = scopeProvider.CreateScope(RepositoryCacheMode.Unspecified, scopeFileSystems: false);

        IReadOnlyCollection<RazorSearchSnapshot> snapshots = await scope.ExecuteWithContextAsync(async dbContext =>
        {
            IQueryable<RazorSearchSnapshotEntity> query = dbContext.RazorSearchSnapshots.AsNoTracking();
            query = query.Where(x => x.RenderStatus == RazorSearchSnapshotStatuses.Success);

            foreach (string term in normalizedTerms)
            {
                string currentTerm = term;
                query = query.Where(x =>
                    x.Snapshot.Contains(currentTerm)
                    || (x.TitleText != null && x.TitleText.Contains(currentTerm))
                    || (x.SummaryText != null && x.SummaryText.Contains(currentTerm))
                    || (x.HeadingText != null && x.HeadingText.Contains(currentTerm))
                    || (x.BodyText != null && x.BodyText.Contains(currentTerm))
                    || (x.FinalUrl != null && x.FinalUrl.Contains(currentTerm))
                    || x.Route.Contains(currentTerm));
            }

            return await query
                .Select(x => x.ToModel())
                .ToArrayAsync(cancellationToken);
        });

        scope.Complete();
        return snapshots.OrderByDescending(x => x.UpdatedAtUtc).ToArray();
    }

    public async Task<RazorSearchSnapshot> UpsertAsync(RazorSearchSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<RazorSearchSnapshot> snapshots = await UpsertManyAsync([snapshot], cancellationToken);
        return snapshots.Single();
    }

    public async Task<IReadOnlyCollection<RazorSearchSnapshot>> UpsertManyAsync(IEnumerable<RazorSearchSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        RazorSearchSnapshot[] normalizedSnapshots = snapshots
            .GroupBy(x => (x.ContentKey, Culture: NormalizeNullable(x.Culture)))
            .Select(x => x.Last())
            .ToArray();
        if (normalizedSnapshots.Length == 0)
        {
            return [];
        }

        using var scope = scopeProvider.CreateScope(scopeFileSystems: false);

        IReadOnlyCollection<RazorSearchSnapshot> upsertedSnapshots = await scope.ExecuteWithContextAsync(async dbContext =>
        {
            var persistedSnapshots = new List<RazorSearchSnapshot>(normalizedSnapshots.Length);
            var existing = new Dictionary<(Guid, string), RazorSearchSnapshotEntity>();
            foreach (var batch in normalizedSnapshots.Chunk(256))
            {
                Guid[] keys = batch.Select(x => x.ContentKey).Distinct().ToArray();
                string[] cultures = batch.Select(x => NormalizeNullable(x.Culture)).Distinct().ToArray();
                var rows = await dbContext.RazorSearchSnapshots
                    .Where(x => keys.Contains(x.ContentKey) && cultures.Contains(x.Culture.Trim().ToLower()))
                    .ToArrayAsync(cancellationToken);
                foreach (var row in rows)
                {
                    existing[(row.ContentKey, NormalizeNullable(row.Culture))] = row;
                }
            }

            foreach (RazorSearchSnapshot snapshot in normalizedSnapshots)
            {
                existing.TryGetValue((snapshot.ContentKey, NormalizeNullable(snapshot.Culture)), out var existingEntity);

                DateTimeOffset createdAtUtc = existingEntity?.CreatedAtUtc
                    ?? (snapshot.CreatedAtUtc == default ? snapshot.UpdatedAtUtc : snapshot.CreatedAtUtc);

                RazorSearchSnapshotEntity entity = existingEntity ?? new RazorSearchSnapshotEntity
                {
                    Id = snapshot.Id == Guid.Empty ? Guid.NewGuid() : snapshot.Id,
                    CreatedAtUtc = createdAtUtc == default ? DateTimeOffset.UtcNow : createdAtUtc,
                };

                entity.ContentKey = snapshot.ContentKey;
                entity.Route = snapshot.Route;
                entity.Culture = NormalizeNullable(snapshot.Culture);
                entity.Renderer = snapshot.Renderer;
                entity.Snapshot = snapshot.Snapshot;
                entity.SnapshotHtml = snapshot.SnapshotHtml;
                entity.Checksum = snapshot.Checksum;
                entity.FinalUrl = snapshot.FinalUrl;
                entity.TitleText = snapshot.TitleText;
                entity.SummaryText = snapshot.SummaryText;
                entity.HeadingText = snapshot.HeadingText;
                entity.BodyText = snapshot.BodyText;
                entity.ContentHash = snapshot.ContentHash;
                entity.RenderStatus = string.IsNullOrWhiteSpace(snapshot.RenderStatus)
                    ? RazorSearchSnapshotStatuses.Success
                    : snapshot.RenderStatus;
                entity.LastRenderError = snapshot.LastRenderError;
                entity.RenderedAtUtc = snapshot.RenderedAtUtc;
                entity.LastAttemptAtUtc = snapshot.LastAttemptAtUtc;
                entity.UpdatedAtUtc = snapshot.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : snapshot.UpdatedAtUtc;

                if (existingEntity is null)
                {
                    if (entity.CreatedAtUtc == default)
                    {
                        entity.CreatedAtUtc = entity.UpdatedAtUtc;
                    }

                    await dbContext.RazorSearchSnapshots.AddAsync(entity, cancellationToken);
                }

                persistedSnapshots.Add(entity.ToModel());
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return persistedSnapshots;
        });

        scope.Complete();
        return upsertedSnapshots;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var scope = scopeProvider.CreateScope(scopeFileSystems: false);

        bool deleted = await scope.ExecuteWithContextAsync(async dbContext =>
            await dbContext.RazorSearchSnapshots.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken) > 0);

        if (deleted)
        {
            scope.Complete();
        }

        return deleted;
    }

    public async Task<int> DeleteByContentKeyAsync(Guid contentKey, CancellationToken cancellationToken = default)
    {
        using var scope = scopeProvider.CreateScope(scopeFileSystems: false);

        int deletedCount = await scope.ExecuteWithContextAsync(async dbContext =>
            await dbContext.RazorSearchSnapshots.Where(x => x.ContentKey == contentKey).ExecuteDeleteAsync(cancellationToken));

        if (deletedCount > 0)
        {
            scope.Complete();
        }

        return deletedCount;
    }

    private static string NormalizeNullable(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();
}

internal static class RazorSearchSnapshotStoreMappings
{
    public static RazorSearchSnapshot ToModel(this RazorSearchSnapshotEntity entity) => new()
    {
        Id = entity.Id,
        ContentKey = entity.ContentKey,
        Route = entity.Route,
        Culture = DenormalizeNullable(entity.Culture),
        Renderer = entity.Renderer,
        Snapshot = entity.Snapshot,
        SnapshotHtml = entity.SnapshotHtml,
        Checksum = entity.Checksum,
        FinalUrl = entity.FinalUrl,
        TitleText = entity.TitleText,
        SummaryText = entity.SummaryText,
        HeadingText = entity.HeadingText,
        BodyText = entity.BodyText,
        ContentHash = entity.ContentHash,
        RenderStatus = entity.RenderStatus,
        LastRenderError = entity.LastRenderError,
        RenderedAtUtc = entity.RenderedAtUtc,
        LastAttemptAtUtc = entity.LastAttemptAtUtc,
        CreatedAtUtc = entity.CreatedAtUtc,
        UpdatedAtUtc = entity.UpdatedAtUtc,
    };

    private static string? DenormalizeNullable(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
