using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

// What a cleanup of unused executables (#7306) has to know: which executable runs which other one, and when each was last
// saved. A save comes before the publish that refers to it.
public sealed partial class EfWorkflowExecutableStore
{
    // Publishes that share a child would otherwise keep changing the same row. A cleanup has to wait much longer than this after a save.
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
            if (await FindCoordinationAsync(scope, childId, CreateId(scope, childId), cancellationToken) is { } child &&
                context.Entry(child).State == EntityState.Unchanged)
                StageSavedAgain(child, scope, childId);
        }
    }
}
