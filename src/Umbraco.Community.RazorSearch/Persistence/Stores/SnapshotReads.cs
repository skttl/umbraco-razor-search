using Umbraco.Community.RazorSearch.Persistence.Models;

namespace Umbraco.Community.RazorSearch.Persistence.Stores;

internal enum SnapshotReadPurpose { Search, Index, Identity }

internal interface IProjectedSnapshotReader
{
    Task<IReadOnlyCollection<RazorSearchSnapshot>> ReadAsync(
        Guid[] keys, SnapshotReadPurpose purpose, string? culture, CancellationToken cancellationToken);
}

internal static class SnapshotReads
{
    // Custom stores retain the public API and the existing in-memory culture and status checks.
    internal static Task<IReadOnlyCollection<RazorSearchSnapshot>> ReadAsync(
        this IRazorSearchSnapshotStore store, Guid[] keys, SnapshotReadPurpose purpose, string? culture, CancellationToken cancellationToken)
        => store is IProjectedSnapshotReader projected
            ? projected.ReadAsync(keys, purpose, culture, cancellationToken)
            : keys.Length == 1 && purpose != SnapshotReadPurpose.Search
                ? store.GetByContentKeyAsync(keys[0], cancellationToken)
                : store.GetByContentKeysAsync(keys, cancellationToken);
}
