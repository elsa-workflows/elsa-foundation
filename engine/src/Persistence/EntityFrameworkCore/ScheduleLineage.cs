using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>A scheduled run stays in use until its last descendant retires.</summary>
internal static class ScheduleLineage
{
    // Stage the children alongside their births. Only the provider saves them.
    internal static async Task StageChildrenAsync(DbContext engine, string tenant, string parent, IEnumerable<string> children, CancellationToken token)
    {
        var root = await engine.Set<ScheduleLineageEntity>().Where(row => row.Tenant == tenant && row.Reference == parent)
            .Select(row => row.RootReference).SingleOrDefaultAsync(token);
        if (root is not null)
            engine.AddRange(children.Select(reference => new ScheduleLineageEntity { Tenant = tenant, Reference = reference, RootReference = root }));
    }

    internal static Task RetireAsync(DbContext engine, string[] references, CancellationToken token) =>
        engine.Set<ScheduleLineageEntity>().Where(row => references.Contains(row.Reference))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Retired, true), token);

    // Keep both queries composable so the sweep can check a whole page in the same read as the child holds.
    internal static IQueryable<Occurrence> LiveOccurrences(DbContext engine) =>
        engine.Set<ScheduleLineageEntity>().Where(row => !row.Retired)
            .Select(row => new Occurrence { Tenant = row.Tenant, Reference = row.RootReference });

    internal static IQueryable<string> ScheduleReferences(DbContext engine) =>
        engine.Set<ScheduleRootEntity>().Select(row => row.Reference);

    internal sealed class Occurrence
    {
        internal required string Tenant { get; init; }
        internal required string Reference { get; init; }
    }
}
