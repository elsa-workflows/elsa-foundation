using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        PollAsync([new(partition, epoch, 0)], horizon, limit, cancellationToken);

    public async ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default)
    {
        StoreBatchRules.RequireDistinct(owned);
        if (owned.Count == 0) return new([], 0);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken, keepPlans: true);
        return await PollAsync(snapshot, owned, horizon, limit, cancellationToken);
    }

    bool IOwnerPollLookups.CanPollLookups => Database.IsServer && _owner is not null;

    async ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> IOwnerPollLookups.PollLookupsAsync(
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
            return (poll, ActorLookup.Ordinal(ids, await LoadWorkerRootsAsync(snapshot.Engine, ids, token)));
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A speculative lookup cannot discard the inbox page or decide a malformed lookup. The normal
            // load still runs if the worker needs it, under its usual error and retry handling.
            return (poll, null);
        }
    }

    private async Task<Polled> PollAsync(StoreSnapshot snapshot, IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken token)
    {
        var page = await new InboxPoll(snapshot, checked(snapshot.Now + (long)horizon.TotalMilliseconds), limit)
            .ReadAsync([.. owned.Select(fence => fence.Partition)], token);
        // Another worker can have taken a partition over. Its messages are harmless here, because this owner can't commit anything for it.
        return await ParkReader.WithParkFactsAsync(snapshot.Db, new([.. page.Select(read => Decode(snapshot.Db, read))], snapshot.Now), RootSelfIssuer, token);
    }

    private Stored Decode(EngineDb db, PolledMessage read)
    {
        var row = WorkflowInbox.ToEngine(read.Message);
        if (RootPublicEventTicket.IsStored(row.InboxScope, row.Kind)) return Read(RootPublicEventTicket.Decode(row).ToMessage());
        if (read.Birth is not { } birth || new InstanceRef(row.Target).Partition != birth.Partition) throw RootShape();
        var root = new WorkerRoot(birth.Tenant, birth.Reference, birth.Actor, birth.Partition, birth.Fingerprint);
        var message = row.InboxScope != 0 ? DecodeRootInput(row, root.Reference, RootSelfIssuer, timed: true)
            : CreatorRows.Decode(row)
                with { FoundationRootBinding = (root.Actor, root.Tenant, root.Reference) };
        if (!root.Owns(message.InboxKey)) throw RootShape();
        return Read(message) with
        {
            RootCreator = row.InboxScope == 0 ? new StoredCreatorWitness(_creatorWitnessIssuer, root, message) : null,
            ReplyTenant = message.ReplyTo is null ? null : root.Tenant
        };

        Stored Read(Message message) => new(message, row.Seq, row.Seen, row.Attempts, row.Trial);
    }
}
