using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    bool IOwnerPollLookups.CanPollLookups => postgres && _ordinaryRoots is { Discover: true, KeepsParkInputs: true };

    async ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> IOwnerPollLookups.PollLookupsAsync(
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups,
        CancellationToken token)
    {
        if (fences.Count == 0) return (new([], 0), null);
        StoreBatchRules.RequireDistinct(fences);
        var scope = _ordinaryRoots!;
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, token, genericPlans: PostgresSetPoll(db));
        var poll = fences.Count == 1 || scope.FixedPartition is not null
            ? await PollOneAsync(db, fences.Single().Partition, fences.Single().Epoch, horizon, limit, token)
            : await PollOwnedAsync(db, fences, horizon, limit, token);
        var ids = selectLookups(poll);
        if (ids.Length is 0 or > IOwnerPollLookups.MaximumActors) return (poll, null);
        try
        {
            var rows = await LoadPinnedPostgresWorkerRootsAsync(db, scope, ids, token);
            return (poll, ActorLookup.Ordinal(ids, rows));
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A speculative lookup cannot discard the inbox page or decide a malformed/missing lookup. The normal
            // load still runs if the worker needs it, under its usual error and retry handling.
            return (poll, null);
        }
    }

    private async Task<IReadOnlyList<InstanceRow>> LoadPostgresWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        IReadOnlyCollection<string> ids, CancellationToken token)
    {
        var actors = ids.Distinct(StringComparer.Ordinal).ToArray();
        if (actors.Length == 0) return [];
        // The load is this transaction's only statement. It takes the actors as an array and seeks each birth and
        // checkpoint by key.
        await using var pinned = await BeginPinnedRootOperationAsync(db, token, genericPlans: true);
        return await LoadPinnedPostgresWorkerRootsAsync(db, scope, actors, token);
    }

    internal async Task<IReadOnlyList<InstanceRow>> LoadPinnedPostgresWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        string[] actors, CancellationToken token)
    {
        // A SQLite store reads roots only through the SQLite root runtime.
        RefuseSqliteShippedRuntime(db);
        if (db.Database.IsSqlite() && !db.UsesSqliteRootRuntime)
            throw new NotSupportedException("Root reads require the SQLite root runtime.");
        var rows = await RootWorkerStatements.For(db).LoadRootsAsync(db, scope.FixedPartition, actors, token);
        return MaterializeWorkerRoots(db, scope, rows, actors.Length);
    }
}
