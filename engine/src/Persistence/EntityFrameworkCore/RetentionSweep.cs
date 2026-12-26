using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.EntityFrameworkCore;
using IActorType = Elsa.Workflows.Engine.Contracts.IActorType;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Deletes a tenant's ended workflows whose window has passed, in the open transaction of <paramref name="db"/>. An owner works on an ended
/// workflow only when a message waits for it, and such a workflow is kept, so no owner is needed. Hosts may sweep at the same time.
/// </summary>
internal sealed class RetentionSweep(KernelDb db, ActorFoundationDbContext engine, string tenant, string actorType, IActorType actor)
{
    private sealed record Candidate(string Reference, long EndedAt, string Actor);

    internal async Task<ActorRetentionPage> DeletePageAsync(int limit, ActorRetentionCursor? from, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        var policy = await new RetentionPolicyStore(db, engine, tenant, actorType).HoldAsync(token);
        var now = await dialect.ReadTimeAsync(db, token);
        var page = await ReadPageAsync(policy.Windows, now, limit, from, token);
        var (free, unreadable) = await ReadUnprotectedAsync(page, now, token);
        var deleted = free.Count == 0 ? 0 : await DeleteAsync(dialect, free, now, token);
        return new(deleted, unreadable, page.Length == limit ? new(page[^1].EndedAt, page[^1].Reference) : null);
    }

    private async Task<Candidate[]> ReadPageAsync(ActorRetentionWindows windows, long now, int limit, ActorRetentionCursor? from, CancellationToken token)
    {
        var expired = new List<Candidate>();
        foreach (var (status, window) in RetentionPolicyStore.ByStatus(windows))
        {
            if (window is null) continue;
            var runs = RetentionPolicyStore.Expired(engine, tenant, status, RetentionPolicyStore.Cutoff(window.Value, now));
            if (from is not null)
                runs = runs.Where(run => run.SortAt >= from.EndedAt && (run.SortAt > from.EndedAt || run.Reference.CompareTo(from.Reference) > 0));
            expired.AddRange(await runs.OrderBy(run => run.SortAt).ThenBy(run => run.Reference).Take(limit)
                .Join(engine.Set<RootBirthEntity>(), run => run.Reference, birth => birth.Reference, (run, birth) => new Candidate(run.Reference, run.SortAt, birth.Actor))
                .ToListAsync(token));
        }
        return [.. expired.OrderBy(run => run.EndedAt).ThenBy(run => run.Reference, StringComparer.Ordinal).Take(limit)];
    }

    /// <summary>Which of these have nothing left to do and are not protected by their type, with the revision at which that was so.</summary>
    private async Task<(Dictionary<string, long> Free, int Unreadable)> ReadUnprotectedAsync(Candidate[] page, long now, CancellationToken token)
    {
        var (free, unreadable) = (new Dictionary<string, long>(), 0);
        // A state can be large, so hold one at a time.
        await foreach (var row in WithNothingLeftToDo(page.Select(run => run.Actor)).AsNoTracking().AsAsyncEnumerable().WithCancellation(token))
            try
            {
                if (!await IsProtectedAsync(row, now, token)) free.Add(row.Id, row.Revision);
            }
            // A workflow whose protection cannot be read is kept, and does not stop the sweep.
            catch (Exception) when (!token.IsCancellationRequested)
            {
                unreadable++;
            }
        return (free, unreadable);
    }

    private async ValueTask<bool> IsProtectedAsync(StoredActor row, long now, CancellationToken token)
    {
        var run = EfStore.DecodeRoot(row);
        if (run.Model != actorType) return true;
        var header = new ActorHeader(new(row.Reference!), run.Model, tenant, (ActorStatus)run.Status, run.Fault, null, run.TerminalAt, run.TypeData, run.Labels);
        var state = run.State ?? "null";
        return actor is IActorTerminalDeletionGuard { HasExternalDeletionGuard: true } guard
            ? await guard.ProtectsTerminalDeletionAsync(header, state, now, token)
            : actor.ProtectsDeletion(header, state, now);
    }

    private async Task<int> DeleteAsync(EngineDialect dialect, Dictionary<string, long> free, long now, CancellationToken token)
    {
        // A sender shares the workflow's row until it commits its message. Hold the rows first, so that the next query sees that message.
        var names = string.Join(", ", free.Select((_, i) => $"{{{i}}}"));
        var held = await dialect.HoldFree<StoredActor>(engine, $"\"Id\" IN ({names})", nameof(StoredActor.Id), free.Count, [.. free.Keys])
            .Select(row => row.Id).ToListAsync(token);
        var idle = await WithNothingLeftToDo(held).Select(row => new { row.Id, row.Reference, row.Revision }).ToListAsync(token);
        var expired = idle.Where(row => row.Revision == free[row.Id]).ToArray();
        if (expired.Length == 0) return 0;
        await DeletionWriter.RetireAsync(dialect, engine, tenant, [.. expired.Select(row => row.Id)], [.. expired.Select(row => row.Reference!)], now,
            token);
        return expired.Length;
    }

    /// <summary>Those of <paramref name="ids"/> that no owner, parent or sender still has work with.</summary>
    private IQueryable<StoredActor> WithNothingLeftToDo(IEnumerable<string> ids) => engine.Set<StoredActor>().Where(run => ids.Contains(run.Id) && !run.Retired &&
        run.Jobs == null && run.Children == null && run.CustomHandles == null && (run.Parent == null || run.TerminalRevision == run.Revision) &&
        !engine.Set<StoredWait>().Any(wait => wait.Actor == run.Id) &&
        !engine.Set<StoredMessage>().Any(message => message.Partition == run.Partition && message.Target == run.Id && !message.Done));
}
