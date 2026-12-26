using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Removes the last rows of deleted workflows whose time has passed, in the open transaction of <paramref name="db"/>. Hosts may sweep at the same time.
/// </summary>
internal sealed class RetiredRowSweep(KernelDb db, ActorFoundationDbContext engine)
{
    /// <summary>How long a row that something still needs is left alone, so that such rows don't slow every sweep.</summary>
    private static readonly TimeSpan NeededRowDelay = TimeSpan.FromDays(1);

    internal async Task<int> DeleteAsync(int count, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        var now = await dialect.ReadTimeAsync(db, token);
        var expired = await dialect.HoldFree<StoredActor>(engine, "\"KeepUntil\" < {0}", nameof(StoredActor.KeepUntil), count, now)
            .Select(row => new { row.Id, row.Reference }).ToListAsync(token);
        if (expired.Count == 0) return 0;

        var ids = expired.Select(row => row.Id).ToArray();
        var needed = await Needed(ids).Select(row => row.Id).ToListAsync(token);
        if (needed.Count > 0)
        {
            var later = now + (long)NeededRowDelay.TotalMilliseconds;
            await engine.Set<StoredActor>().Where(row => needed.Contains(row.Id)).ExecuteUpdateAsync(set => set.SetProperty(row => row.KeepUntil, later), token);
            expired.RemoveAll(row => needed.Contains(row.Id));
            if (expired.Count == 0) return 0;
        }

        ids = [.. expired.Select(row => row.Id)];
        var references = expired.Select(row => row.Reference!).ToArray();
        await dialect.OfWorkflows<JournalEntryEntity>(engine, ids).ExecuteDeleteAsync(token);
        await engine.Set<RootResponseEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<ScheduleLineageEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<RootBirthEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<StoredActor>().Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync(token);
        return expired.Count;
    }

    /// <summary>
    /// The workflows that still have to delete their children, that a child names as its parent, whose schedule occurrence a workflow that came from it
    /// still holds, or that are a schedule themselves.
    /// </summary>
    private IQueryable<StoredActor> Needed(string[] ids) => engine.Set<StoredActor>().Where(run => ids.Contains(run.Id) && (
        engine.Set<ChildCascadeEntity>().Any(cascade => cascade.Reference == run.Reference) ||
        engine.Set<StoredActor>().Any(child => child.Parent == run.Id) ||
        engine.Set<ScheduleLineageEntity>().Any(member => member.Tenant == run.Tenant && member.RootReference == run.Reference && !member.Retired) ||
        engine.Set<ScheduleRootEntity>().Any(schedule => schedule.Reference == run.Reference)));
}
