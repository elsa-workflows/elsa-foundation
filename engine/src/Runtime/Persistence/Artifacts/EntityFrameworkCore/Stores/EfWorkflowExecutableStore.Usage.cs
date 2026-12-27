using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

// Which executable runs which other one, and when each was last saved. The cleanup of unused executables
// (EfUnusedRuntimeData) relies on it.
public sealed partial class EfWorkflowExecutableStore
{
    // Publishes that share a child would otherwise keep changing the same row. The cleanup waits much longer than this after a save.
    private static readonly TimeSpan SaveTimePrecision = TimeSpan.FromMinutes(1);

    private long NowUtcTicks => (timeProvider ?? TimeProvider.System).GetUtcNow().UtcTicks;

    /// <summary>A save of an executable that is stored already comes before a publish, so it takes back a deletion that has begun.</summary>
    private void StageSavedAgain(WorkflowExecutableCoordinationEntity row, string scope, string artifactId)
    {
        var state = ReadCoordination(row, scope, artifactId, CreateId(scope, artifactId));
        var now = NowUtcTicks;
        if (state.Guard is null && now - row.SavedAtUtcTicks < SaveTimePrecision.Ticks) return;
        if (state.Guard is not null) row.ContentJson = RuntimeArtifactJson.Serialize(state with { Guard = null });
        row.SavedAtUtcTicks = now;
        row.SchemaVersion = RuntimeSchemaWriteVersion.Artifact(context, row.SchemaVersion);
        row.Revision++;
    }

    private async Task StageDependenciesAsync(string scope, string parentId, IEnumerable<string> childIds, CancellationToken cancellationToken)
    {
        foreach (var childId in childIds.Distinct(StringComparer.Ordinal))
        {
            context.WorkflowExecutableDependencies.Add(new()
            {
                ScopeKeyHash = Hash(scope), ParentArtifactIdHash = Hash(parentId), ChildArtifactIdHash = Hash(childId),
                SchemaVersion = RuntimeSchemaWriteVersion.Artifact(context)
            });
            // A child in the same batch is staged already. One that is not stored makes the publish fail, not the save.
            await StageNeededAsync(childId, cancellationToken);
        }
    }

    public async ValueTask<IReadOnlyList<string>> ListCallersAsync(string artifactId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        var scope = RequireScope();
        var (scopeHash, childHash) = (Hash(scope), Hash(artifactId));
        var callers = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(context, "listing callers", artifactId, () =>
            context.WorkflowExecutables.AsNoTracking().Where(row => row.ScopeKeyHash == scopeHash && context.WorkflowExecutableDependencies.Any(edge =>
                    edge.ScopeKeyHash == scopeHash && edge.ChildArtifactIdHash == childHash && edge.ParentArtifactIdHash == row.ArtifactIdHash))
                .Select(row => row.ArtifactId).ToArrayAsync(cancellationToken));
        return callers.Select(Decode).ToArray();
    }

    /// <summary>
    /// Stages in the caller's transaction that the executable is needed again: a deletion that has begun is taken back, or makes
    /// the save conflict. False when the executable is not stored.
    /// </summary>
    internal async Task<bool> StageNeededAsync(string artifactId, CancellationToken cancellationToken)
    {
        var scope = RequireScope();
        if (await FindCoordinationAsync(scope, artifactId, CreateId(scope, artifactId), cancellationToken) is not { } row) return false;
        if (context.Entry(row).State == EntityState.Unchanged) StageSavedAgain(row, scope, artifactId);
        return true;
    }

    /// <summary>Deletes the executable under its guard. <paramref name="tryDeleteUsers"/> runs in the same transaction and can still refuse.</summary>
    internal async Task<bool> DeleteAsync(WorkflowExecutableDeletionGuard guard, DateTimeOffset now, Func<Task<bool>> tryDeleteUsers,
        CancellationToken cancellationToken)
    {
        var scope = RequireScope();
        return await LoadPairAsync(scope, guard.ArtifactId, cancellationToken) is { } pair &&
            await DeletePairAsync(scope, guard.ArtifactId, guard, now, pair.Artifact.IncarnationId, cancellationToken, tryDeleteUsers);
    }
}
