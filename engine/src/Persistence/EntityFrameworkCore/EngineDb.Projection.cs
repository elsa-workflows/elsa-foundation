using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public partial class EngineDb
{
    protected override (byte[]? First, byte[]? Second) ListKeys(KeyValuePair<string, string>[] labels) => WorkflowSearchKeys.Project(labels);

    protected override Task StageChildrenAsync(DbContext context, string tenant, string parent, IEnumerable<string> children,
        CancellationToken token) => ScheduleLineage.StageChildrenAsync(context, tenant, parent, children, token);

    // Playback uses internal actor IDs. The provider deletes the corresponding journal entries next.
    protected override async Task DeleteJournalProjectionAsync(DbContext context, string[] ids, CancellationToken token)
    {
        await JournalProjectionRows<PlaybackScopeEntity>(context, ids).ExecuteDeleteAsync(token);
        await JournalProjectionRows<PlaybackActivityEntity>(context, ids).ExecuteDeleteAsync(token);
        await JournalProjectionRows<PlaybackGapEntity>(context, ids).ExecuteDeleteAsync(token);
    }

    protected override Task DeleteContributionsAsync(DbContext context, string tenant, string[] references, CancellationToken token) =>
        WorkflowProjectionCleanup.DeleteValuesAsync(context, tenant, references, token);

    protected override Task RetireReferencesAsync(DbContext context, string[] references, CancellationToken token) =>
        ScheduleLineage.RetireAsync(context, references, token);

    protected override Task DeleteExpiredAsync(DbContext context, string[] references, CancellationToken token) =>
        WorkflowProjectionCleanup.DeleteExpiredAsync(context, references, token);

    protected override IQueryable<RetentionHold> RetentionHolds(DbContext context) =>
        ScheduleLineage.LiveOccurrences(context).Select(row => new RetentionHold { Tenant = row.Tenant, Reference = row.Reference });

    protected override IQueryable<string> RetainedReferences(DbContext context) => ScheduleLineage.ScheduleReferences(context);
}
