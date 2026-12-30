using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Removes the last rows of deleted workflows whose time has passed, in the open transaction of <paramref name="db"/>. Hosts may sweep at the same time.
/// </summary>
internal sealed class RetiredRowSweep(ActorDb db, DbContext engine)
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
        await db.DeleteExpiredAsync(engine, references, token);
        await engine.Set<RootBirthEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<StoredActor>().Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync(token);
        return expired.Count;
    }

    /// <summary>
    /// The workflows that still have to delete their children, that a child names as its parent, whose schedule occurrence a workflow that came from it
    /// still holds, or that are a schedule themselves.
    /// </summary>
    private IQueryable<StoredActor> Needed(string[] ids)
    {
        var occurrences = db.RetentionHolds(engine);
        var schedules = db.RetainedReferences(engine);
        if (occurrences is null && schedules is null)
            return engine.Set<StoredActor>().Where(run => ids.Contains(run.Id) && (
                engine.Set<ChildCascadeEntity>().Any(cascade => cascade.Reference == run.Reference) ||
                engine.Set<StoredActor>().Any(child => child.Parent == run.Id)));
        if (occurrences is null || schedules is null) throw new InvalidOperationException("Incomplete retention binding.");
        return engine.Set<StoredActor>().Where(run => ids.Contains(run.Id) && (
            engine.Set<ChildCascadeEntity>().Any(cascade => cascade.Reference == run.Reference) ||
            engine.Set<StoredActor>().Any(child => child.Parent == run.Id) ||
            occurrences.Any(occurrence => occurrence.Tenant == run.Tenant && occurrence.Reference == run.Reference) ||
            schedules.Any(reference => reference == run.Reference)));
    }
}
