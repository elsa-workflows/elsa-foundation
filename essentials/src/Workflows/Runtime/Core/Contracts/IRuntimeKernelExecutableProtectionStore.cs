using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// The release side of the executable protection rows (#6350): the activation switch opens and supersedes them, and the
/// release pass releases a superseded row once nothing can still need its executable.
/// </summary>
internal interface IRuntimeKernelExecutableProtectionStore
{
    /// <summary>
    /// Up to <paramref name="limit"/> rows of the scope superseded at or before <paramref name="supersededBefore"/> and not
    /// released, each with the revision it was read at, in key order after <paramref name="after"/>. <c>Next</c> continues
    /// the sweep; null when it reached the end.
    /// </summary>
    ValueTask<(IReadOnlyList<(string ArtifactId, long Revision)> Items, string? Next)> ListReleasableAsync(PersistenceScope scope,
        DateTimeOffset supersededBefore, string? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases the artifact's row when it is still at <paramref name="revision"/>, superseded and not released. False when
    /// it changed since it was read, for example when an activation reopened it.
    /// </summary>
    ValueTask<bool> TryReleaseAsync(PersistenceScope scope, string artifactId, long revision, DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
