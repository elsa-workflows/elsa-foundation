using System.Numerics;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredWait = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.SubscriptionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Finds the workflows that wait for an event. The caller holds the lock of the event's key.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class EventWaits
{
    // SQL Server takes 2,100 parameters in a statement.
    private const int HeldAtOnce = 1_000;

    public static Task<bool> IsSkippedAsync(DbContext engine, EventWait wait, string key, string eventId, CancellationToken token)
    {
        var digest = FoundationRootCreator.OperationDigest(eventId);
        return engine.Set<ParkSkippedEventEntity>()
            .AnyAsync(row => row.Reference == wait.Reference && row.Key == key && row.Wait == wait.Wait && row.Event == digest, token);
    }

    /// <summary>
    /// Holds the first waits for this key, excluding those an operator resumed without the event.
    /// Their actors stay as they are until the transaction ends.
    /// </summary>
    /// <param name="after">The wait to begin after, or null.</param>
    public static async Task<IReadOnlyList<EventWait>> HoldAsync(ActorDb db, DbContext engine, string tenant, string key, string eventId,
        (string Instance, string Wait)? after, int limit, CancellationToken token)
    {
        var digest = FoundationRootCreator.OperationDigest(eventId);
        var skipped = engine.Set<ParkSkippedEventEntity>().Where(row => row.Key == key && row.Event == digest);
        var candidates = engine.Set<StoredWait>().Where(wait => wait.Key == key);
        if (after is { } last)
            candidates = candidates.Where(wait => string.Compare(wait.Actor, last.Instance) >= 0 &&
                (wait.Actor != last.Instance || string.Compare(wait.Wait, last.Wait) > 0));
        var waits = candidates.Join(engine.Set<StoredActor>(), wait => wait.Actor, workflow => workflow.Id, (wait, workflow) => new { wait, workflow })
            .Where(row => row.workflow.Tenant == tenant && row.workflow.Status == (int)InstanceStatus.Running && !row.workflow.Retired &&
                row.workflow.ParkAt == null && row.workflow.Reference != null &&
                !skipped.Any(skip => skip.Reference == row.workflow.Reference && skip.Wait == row.wait.Wait))
            .OrderBy(row => row.wait.Actor).ThenBy(row => row.wait.Wait).Take(limit)
            .Select(row => new { Wait = new EventWait(row.wait.Actor, row.wait.Wait, row.workflow.Partition, row.workflow.Reference!), row.workflow.Revision });
        while (true)
        {
            var found = await waits.ToListAsync(token);
            var held = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var actors in found.Select(row => row.Wait.Actor).Distinct(StringComparer.Ordinal).Chunk(HeldAtOnce))
            {
                // Repeating the last one gives a statement with one of a few lengths, which the database and EF can reuse.
                var ids = new object[BitOperations.RoundUpToPowerOf2((uint)actors.Length)];
                Array.Fill(ids, actors[^1]);
                actors.CopyTo(ids, 0);
                var names = string.Join(", ", ids.Select((_, index) => $"{{{index}}}"));
                foreach (var workflow in await EngineDialect.For(db).HoldShared<StoredActor>(engine, $"\"Id\" IN ({names})", ids)
                             .Select(row => new { row.Id, row.Revision }).ToListAsync(token))
                    held.Add(workflow.Id, workflow.Revision);
            }
            // A workflow that changed before it was held may have ended or stopped waiting. So look again.
            if (found.All(row => held.TryGetValue(row.Wait.Actor, out var revision) && revision == row.Revision)) return found.ConvertAll(row => row.Wait);
        }
    }
}
