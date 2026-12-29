using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Removes workflow rows in the provider's retirement transaction, for both operator deletion and retention.</summary>
internal static class WorkflowProjectionCleanup
{
    // Playback uses internal actor IDs. The provider deletes the corresponding journal entries next.
    internal static async Task DeletePlaybackAsync(EngineDialect dialect, EngineDbContext engine, string[] ids, CancellationToken token)
    {
        await dialect.OfWorkflows<PlaybackScopeEntity>(engine, ids).ExecuteDeleteAsync(token);
        await dialect.OfWorkflows<PlaybackActivityEntity>(engine, ids).ExecuteDeleteAsync(token);
        await dialect.OfWorkflows<PlaybackGapEntity>(engine, ids).ExecuteDeleteAsync(token);
    }

    // Outputs, values and their audit records are addressed by tenant and public reference.
    internal static async Task DeleteValuesAsync(EngineDbContext engine, string tenant, string[] references, CancellationToken token)
    {
        await engine.Set<TerminalOutputEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<RecordedValueEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<RecordedValueReadEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
    }

    // A caller can still replay a retained response after retirement, up to the final sweep.
    internal static async Task DeleteExpiredAsync(DbContext engine, string[] references, CancellationToken token)
    {
        await engine.Set<RootResponseEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<ScheduleLineageEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
    }
}
