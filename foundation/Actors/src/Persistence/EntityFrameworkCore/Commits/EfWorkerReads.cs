using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// What a worker reads between its commits: the messages that are due in the partitions it owns, and the workflows that they are for.
/// </summary>
/// <param name="create">Opens the store.</param>
/// <param name="issuer">
/// Proves the messages that a workflow sent to itself. A store that no owner was prepared for has none: a poll that meets such a message fails,
/// and a recover command gets the facts of its park without the park's timers and its failed start.
/// </param>
internal sealed class EfWorkerReads(Func<ActorDb> create, FoundationSelfIssuer? issuer)
{
    internal async ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken)
    {
        StoreBatchRules.RequireDistinct(owned);
        if (owned.Count == 0) return new([], 0);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken, keepPlans: true);
        return await PollAsync(snapshot, owned, horizon, limit, cancellationToken);
    }

    /// <summary>
    /// One page of the inbox, and in the same snapshot the workflows that <paramref name="selectLookups"/> picks from it. The rows are null when
    /// there is nothing to pick from, when it picks none or more than <see cref="IOwnerPollLookups.MaximumActors"/>, or when reading them fails
    /// for another reason than cancellation: the worker's own load then reads them.
    /// </summary>
    internal async ValueTask<(Polled Poll, IReadOnlyList<InstanceRow>? Rows)> PollLookupsAsync(
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups,
        CancellationToken token)
    {
        StoreBatchRules.RequireDistinct(fences);
        if (fences.Count == 0) return (new([], 0), null);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token, keepPlans: true);
        var poll = await PollAsync(snapshot, fences, horizon, limit, token);
        var ids = selectLookups(poll);
        if (ids.Length is 0 or > IOwnerPollLookups.MaximumActors) return (poll, null);
        try
        {
            return (poll, await LoadRowsAsync(snapshot.Engine, ids, token));
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A speculative lookup cannot discard the inbox page or decide a malformed lookup. The normal
            // load still runs if the worker needs it, under its usual error and retry handling.
            return (poll, null);
        }
    }

    internal async ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken, keepPlans: true);
        return await LoadRowsAsync(snapshot.Engine, ids, cancellationToken);
    }

    /// <summary>
    /// The workflows <paramref name="ids"/> as a worker holds them. One that is deleted or has not run yet is left out. The whole read fails when
    /// the worker could not run from the row of one of them.
    /// </summary>
    private static async Task<IReadOnlyList<InstanceRow>> LoadRowsAsync(DbContext engine, IReadOnlyCollection<string> ids, CancellationToken token)
    {
        var loaded = await OwnedWorkflows.LoadAsync(engine, [.. ids.Distinct(StringComparer.Ordinal)], token);
        return [.. loaded.Select(row =>
        {
            row.Root.RequireHome();
            return WorkerRow(row.Root, row.Image);
        })];
    }

    private static InstanceRow WorkerRow(WorkerRoot root, EfStore.RootImage image)
    {
        var jobs = JobRegistry.Read(image.Jobs);
        var parked = image is { Status: InstanceStatus.Faulted, ParkAt: > 0, TerminalAt: null, TerminalRevision: null };
        if (image.NextJobGeneration is not { } generation || generation < 0 || jobs.Count != 0 && image.Status != InstanceStatus.Running && !parked)
            throw new RootShapeRefusal();
        {
            var lastGeneration = -1L;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var job in jobs)
            {
                if (job.Generation <= lastGeneration || job.Generation >= generation || !keys.Add(job.Key))
                    throw new RootShapeRefusal();
                lastGeneration = job.Generation;
            }
        }
        return new InstanceRow(image.Actor.Id, image.Model, image.Definition, image.Status, "null", image.Revision, image.Parent,
            Fault: image.Fault, History: image.History, Suspended: image.Suspended, StateVersion: image.StateVersion, Creation: image.Actor.Creation,
            StartIntent: root.Fingerprint, Jobs: image.Jobs, Children: image.Children,
            ParentCreation: image.Parent is not null ? 1 : 0).WithFoundationState(image.State)
            with
            {
                NextJobGeneration = generation,
                FoundationDispatchHeader = new(root.Tenant, root.Reference, new(image.TypeData, image.Labels))
                {
                    Terminal = image.TerminalRevision is { } revision && image.TerminalAt is { } at ? new(revision, at) : null
                }
            };
    }

    private async Task<Polled> PollAsync(StoreSnapshot snapshot, IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken token)
    {
        var page = await new InboxPoll(snapshot, checked(snapshot.Now + (long)horizon.TotalMilliseconds), limit)
            .ReadAsync([.. owned.Select(fence => fence.Partition)], token);
        // Another worker can have taken a partition over. Its messages are harmless here, because this owner can't commit anything for it.
        return await ParkReader.WithParkFactsAsync(snapshot.Db, new([.. page.Select(read => Decode(snapshot.Db, read))], snapshot.Now), issuer, token);
    }

    private Stored Decode(ActorDb db, PolledMessage read)
    {
        var row = WorkflowInbox.ToEngine(read.Message);
        if (RootPublicEventTicket.IsStored(row.InboxScope, row.Kind)) return Read(RootPublicEventTicket.Decode(row).ToMessage());
        if (read.Birth is not { } birth || new InstanceRef(row.Target).Partition != birth.Partition) throw new RootShapeRefusal();
        var root = new WorkerRoot(birth.Tenant, birth.Reference, birth.Actor, birth.Partition, birth.Fingerprint);
        var message = row.InboxScope != 0 ? InboxRows.Decode(db, row, root.Reference, issuer, timed: true)
            : CreatorRows.Decode(row)
                with { FoundationRootBinding = (root.Actor, root.Tenant, root.Reference) };
        if (!root.Owns(message.InboxKey)) throw new RootShapeRefusal();
        return Read(message) with
        {
            ReplyTenant = message.ReplyTo is null ? null : root.Tenant
        };

        Stored Read(Message message) => new(message, row.Seq, row.Seen, row.Attempts, row.Trial);
    }
}
