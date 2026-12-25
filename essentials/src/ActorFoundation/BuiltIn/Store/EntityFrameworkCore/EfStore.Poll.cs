using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        PollAsync([new(partition, epoch, 0)], horizon, limit, cancellationToken);

    public async ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default)
    {
        StoreBatchRules.RequireDistinct(owned);
        if (owned.Count == 0) return new([], 0);
        if (_ordinaryRoots is not { } roots) return await PollPlainAsync(owned, horizon, limit, cancellationToken);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken, keepPlans: true);
        return await PollAsync(snapshot, roots, owned, horizon, limit, cancellationToken);
    }

    bool IOwnerPollLookups.CanPollLookups => postgres && _ordinaryRoots is { Discover: true };

    async ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> IOwnerPollLookups.PollLookupsAsync(
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups,
        CancellationToken token)
    {
        StoreBatchRules.RequireDistinct(fences);
        if (fences.Count == 0) return (new([], 0), null);
        var roots = _ordinaryRoots!;
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token, keepPlans: true);
        var poll = await PollAsync(snapshot, roots, fences, horizon, limit, token);
        var ids = selectLookups(poll);
        if (ids.Length is 0 or > IOwnerPollLookups.MaximumActors) return (poll, null);
        try
        {
            return (poll, ActorLookup.Ordinal(ids, await LoadPinnedPostgresWorkerRootsAsync(snapshot.Db, roots, ids, token)));
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A speculative lookup cannot discard the inbox page or decide a malformed lookup. The normal
            // load still runs if the worker needs it, under its usual error and retry handling.
            return (poll, null);
        }
    }

    private async Task<Polled> PollAsync(StoreSnapshot snapshot, WorkerRoots roots, IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit,
        CancellationToken token)
    {
        if (owned.Any(fence => !roots.Includes(fence.Partition))) throw new InvalidOperationException("The root belongs to another partition.");
        var page = await new InboxPoll(snapshot, checked(snapshot.Now + (long)horizon.TotalMilliseconds), limit)
            .ReadAsync([.. owned.Select(fence => fence.Partition)], roots.Discover ? null : roots.Actors, token);
        // Another worker can have taken a partition over. Its messages are harmless here, because this owner can't commit anything for it.
        return await ParkReader.WithParkFactsAsync(snapshot.Db, new([.. page.Select(read => Decode(snapshot.Db, read))], snapshot.Now), RootSelfIssuer, token);
    }

    private Stored Decode(KernelDb db, PolledMessage read)
    {
        var row = WorkflowInbox.ToKernel(read.Message);
        if (RootPublicEventTicket.IsStored(row.InboxScope, row.Kind)) return Read(RootPublicEventTicket.Decode(row).ToMessage());
        if (read.Birth is not { } birth || new InstanceRef(row.Target).Partition != birth.Partition) throw RootShape();
        var root = new WorkerRoot(birth.Tenant, birth.Reference, birth.Actor, birth.Partition, birth.Fingerprint);
        var message = row.InboxScope != 0 ? DecodeRootInput(db, row, root.Reference, RootSelfIssuer, timed: true)
            : (db.Database.IsSqlite() ? DecodeSqliteCreator(row, true) : PostgresRootAdmission.DecodeCreator(row, true))
                with { FoundationRootBinding = (root.Actor, root.Tenant, root.Reference) };
        if (!root.Owns(message.InboxKey)) throw RootShape();
        return Read(message) with
        {
            RootCreator = row.InboxScope == 0 ? new StoredCreatorWitness(_creatorWitnessIssuer, root, message) : null,
            ReplyTenant = message.ReplyTo is null ? null : root.Tenant
        };

        Stored Read(Message message) => new(message, row.Seq, row.Seen, row.Attempts, row.Trial);
    }

    // A store without workflows, which the tests of the actors use.
    private async Task<Polled> PollPlainAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken token)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        var single = Q("""m."Partition" = {0} AND m."Seen" < {1}""");
        var poll = Engine?.Poll ?? $"""
            SELECT t.now AS "Now", m."Id", NULL AS "IssuedWire", m."InboxScope", m."EventMatch", m."Seq", m."Target", m."Kind", m."Payload", m."Sender",
                m."Start", m."Due", m."Seen", m."Attempts", m."Trial", m."KeepUntil", m."ReplyTo", m."JobGeneration"
            FROM (SELECT {Now} AS now) t
            LEFT JOIN "elsa_engine_message" m ON {single} AND m."Done" = {False} AND m."Due" <= t.now + {"{2}"}
            ORDER BY m."Seq" LIMIT {"{3}"}
            """;
        if (!poll.Contains(single, StringComparison.Ordinal)) throw new InvalidOperationException("The poll has no partition predicate where the set poll replaces it.");
        poll = poll.Replace(single, Q($"""m."Partition" IN ({List(owned.Select(f => f.Partition).Order())}) AND m."Seen" < {EpochOf(owned, "m.\"Partition\"")}"""), StringComparison.Ordinal);
        var rows = await db.Database.SqlQueryRaw<PollRow>(string.Format(System.Globalization.CultureInfo.InvariantCulture, poll, 0, 0, (long)horizon.TotalMilliseconds, limit)).ToListAsync(token);
        return new([.. rows.Where(row => row.Id is not null).Select(DecodePlain)], rows[0].Now);
    }

    private Stored DecodePlain(PollRow row)
    {
        var key = new InboxKey(row.Id!, row.InboxScope!.Value, row.EventMatch is null ? null : System.Text.Encoding.UTF8.GetString(row.EventMatch));
        if (Engine is null) key = IssuedMailKey.FromTextKey(key);
        else if (row.IssuedWire is { Length: > 0 } wire) key = key with { Id = IssuedMailKey.Decode(wire) };
        if (OperatorEnvelope.IsOccurrence(key) || key.Match is null &&
            (PostgresRootAdmission.IsStoredCreator(row.Start) || PostgresRootAdmission.IsStoredDirect(row.Start) ||
                OperatorEnvelope.IsStored(row.Start) || IsStoredRootChildNotice(row.Start) || IsStoredRootChildInput(row.Start) || row.Start == RootChildCascadeWire ||
                key.Scope is RootSelfScope or RootTimedJobScope))
            throw new StoreException(Failure.Definite, "Messages for workflows require an owner that runs workflows.");
        return new(new Message(key.Id, new InstanceRef(row.Target!), row.Kind!, row.Payload, row.Sender, row.Start is null ? null : Json.Read<StartSpec>(row.Start),
            row.Due == 0 ? null : row.Due, row.KeepUntil, row.ReplyTo) { JobGeneration = row.JobGeneration!.Value }.WithInboxScope(key.Scope, key.Match),
            row.Seq!.Value, row.Seen!.Value, row.Attempts!.Value, row.Trial!.Value);
    }

    private sealed class PollRow
    {
        public long? JobGeneration { get; set; }
        public long? InboxScope { get; set; }
        public byte[]? IssuedWire { get; set; }
        public byte[]? EventMatch { get; set; }
        public long Now { get; set; }
        public string? Id { get; set; }
        public long? Seq { get; set; }
        public string? Target { get; set; }
        public string? Kind { get; set; }
        public string? Payload { get; set; }
        public string? Sender { get; set; }
        public string? Start { get; set; }
        public long? Due { get; set; }
        public long? Seen { get; set; }
        public int? Attempts { get; set; }
        public long? Trial { get; set; }
        public long? KeepUntil { get; set; }
        public string? ReplyTo { get; set; }
    }
}
