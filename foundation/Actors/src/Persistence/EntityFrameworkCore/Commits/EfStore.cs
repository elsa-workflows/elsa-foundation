using Elsa.Actors.Persistence.EntityFrameworkCore.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Ownership;
using Microsoft.EntityFrameworkCore;
using NodeSignalEntity = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.NodeSignalEntity;
using StoredNode = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.NodeEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// The store of a host. A commit is the store's own SQL (EfStore.Owned.cs): the fence first, then every row with its count checked.
/// </summary>
/// <param name="create">Opens the store.</param>
internal sealed partial class EfStore(Func<ActorDb> create, JournalProjection? projection = null) : IWorkerStore, IDueBacklogStore, IOwnerPollLookups
{
    public Func<long>? FoundationClock => null;

    public bool PhysicalRetirementAvailable => true;

    /// <summary>MUTATION, for the stress test only: the fence statement loses its epoch and position conditions.</summary>
    internal bool Unfenced { get; init; }

    /// <summary>MUTATION: a definite error is reported as definite even when the fence did not match.</summary>
    internal bool DefiniteBeatsFence { get; init; }

    /// <summary>MUTATION, for NL-9: the take holds the other owners' node records that it reads until it ends.</summary>
    internal bool HoldsNodeRead { get; init; }

    /// <summary>How often the store turned a key violation into "the fence matched nothing". For the stress test's report.</summary>
    public int KeyViolationsAsFence => _keyViolationsAsFence;
    private int _keyViolationsAsFence;

    private readonly Lazy<EngineDialect> _database = new(() =>
    {
        using var db = create();
        return EngineDialect.For(db);
    }, LazyThreadSafetyMode.PublicationOnly);

    private EngineDialect Database => _database.Value;

    internal const string RootClockMilliseconds = "floor(extract(epoch from clock_timestamp()) * 1000)::bigint";

    internal RootAdmissionPressure? AdmissionPressure
    {
        get => _admission?.Pressure;
        init => _admission = value is null ? null : new AdmissionPressureRefresh(create, value);
    }

    private readonly AdmissionPressureRefresh? _admission;

    internal Task PrimeAdmissionPressureAsync(CancellationToken cancellationToken) => _admission?.PrimeAsync(cancellationToken) ?? Task.CompletedTask;

    // Made at each use, not in the constructor: the mutation and the admission pressure are set after it has run. A part keeps only its arguments.
    private EfActorOwnershipStore Ownership => new(create, _database, _admission) { HoldsNodeRead = HoldsNodeRead };

    private bool SupportsDueBacklog => _owner is not null;

    // Made at each use: an owner is bound after the constructor has run.
    private EfDueBacklogStore DueBacklogReads => new(create, _database, SupportsDueBacklog);

    bool IDueBacklogStore.MeasuresDueBacklog => SupportsDueBacklog;

    ValueTask<int> IDueBacklogStore.ReadPublishedDueBacklogAsync(int partition, CancellationToken cancellationToken) =>
        DueBacklogReads.ReadPublishedDueBacklogAsync(partition, cancellationToken);

    ValueTask<int> IDueBacklogStore.CountDueBacklogAsync(int partition, int cap, CancellationToken cancellationToken) =>
        DueBacklogReads.CountDueBacklogAsync(partition, cap, cancellationToken);

    ValueTask<IReadOnlyList<DueBacklogSample>> IDueBacklogStore.SampleDueBacklogAsync(IReadOnlyList<DueBacklogRead> reads, int cap,
        CancellationToken cancellationToken) => DueBacklogReads.SampleDueBacklogAsync(reads, cap, cancellationToken);

    // Made at each use: the issuer is set when an owner is prepared, after the constructor has run.
    private EfWorkerReads WorkerReads => new(create, RootSelfIssuer);

    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        PollAsync([new(partition, epoch, 0)], horizon, limit, cancellationToken);

    public ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        WorkerReads.PollAsync(owned, horizon, limit, cancellationToken);

    bool IOwnerPollLookups.CanPollLookups => _owner is not null;

    ValueTask<(Polled Poll, IReadOnlyList<InstanceRow>? Rows)> IOwnerPollLookups.PollLookupsAsync(
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups,
        CancellationToken token) =>
        WorkerReads.PollLookupsAsync(fences, horizon, limit, selectLookups, token);

    public ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        WorkerReads.LoadAsync(ids, cancellationToken);

    public ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        Ownership.TakeAsync(partition, node, lease, cancellationToken);

    public ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        Ownership.TakeAsync(partitions, node, lease, cancellationToken);

    public ValueTask<OwnedLease> RetakeAsync(IReadOnlyCollection<PartitionFence> held, string node, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default) =>
        Ownership.RetakeAsync(held, node, lease, countDeaths, cancellationToken);

    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) =>
        Ownership.ReleaseAsync(partition, epoch, cancellationToken);

    public ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default) =>
        Ownership.ReleaseAsync(owned, cancellationToken);

    public ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default) =>
        Ownership.NodeHeartbeatAsync(node, lease, window, cancellationToken);

    public ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default) =>
        Ownership.HeartbeatAsync(node, window, cancellationToken);

    public ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default) => Ownership.PartitionCountAsync(cancellationToken);

    public ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default)
    {
        var sentAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (batch.PublicationReservation is not null || batch.Turns.Any(turn => turn.Command is DeliverPublishedEvent or FailPublishedEvent))
            return CommitRootPublicationAsync(batch, sentAt, cancellationToken);
        return _owner is not null ? CommitWorkerRootAsync(batch, sentAt, cancellationToken)
            : CommitAsync(batch, null, sentAt, cancellationToken);
    }

    private async ValueTask<Committed> CommitAsync(CommitBatch batch, QualifiedRootCheckpoint? root, long sentAt, CancellationToken cancellationToken)
    {
        if (batch.Seen.Concat(batch.Trial)
            .Concat(batch.Turns.SelectMany(turn => turn.Consumed.Concat(turn.Done).Concat(turn.Held ?? [])))
            .Any(key => key.Match is null && (key.Scope is InboxKey.OccurrenceScope or SelfRows.Scope or JobRows.Scope)) ||
            batch.Turns.Any(turn => turn.Sent.Any(message => message.InboxKey is { Match: null } key &&
                (key.Scope == InboxKey.OccurrenceScope || root is null && (key.Scope is SelfRows.Scope or JobRows.Scope)))))
            throw new StoreException(Failure.Definite, "Qualified inputs require their root checkpoint writer.");
        if (batch.Turns.Any(turn => turn.FoundationRootPublications is not null))
            throw new StoreException(Failure.Definite, "Generated-root event publication requires its qualified writer.");
        if (root is null && batch.Turns.Any(turn => turn.Command is TimeOutJob))
            throw new StoreException(Failure.Definite, "Generated-root job timeouts require the qualified writer.");
        // The ordinary Done mark remains eligible for sweeping. It cannot preserve a Park's kept inputs.
        if (batch.Turns.Any(turn => turn.FoundationKept is not null || turn.Command is ParkActor { Inputs.Count: > 0 }))
            throw new StoreException(Failure.Definite, "This store does not support retaining Park inputs.");
        StoreBatchRules.Validate(batch, ownedSets: OwnedSetsAvailable, supportsDueBacklog: SupportsDueBacklog);
        CreationProtocol.RejectUnsupported(batch, physicalRetirement: true);
        CommitClockFacts.RejectUnsupported(batch);
        try { return await CommitOwnedAsync(batch, Waits(batch), sentAt, root, cancellationToken); }
        catch (RootPreflightFailure error)
        {
            return await HoldsAfterFailureAsync(batch, cancellationToken) ? throw error.StoreFailure : new Committed(false, 0, []);
        }
        catch (RootMarkPreparationFailure error)
        {
            var cause = error.InnerException!;
            if (cause is not (OperationCanceledException or NotSupportedException) &&
                Classify(cause) is { Failure: Failure.Definite or Failure.Transient } failure)
            {
                if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new Committed(false, 0, []);
                if (!ReferenceEquals(cause, failure)) throw failure;
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
            throw;
        }
        catch (OutsideFencedSet outside)
        {
            throw new StoreException(Failure.Definite, outside.Message);      // every fence held; the transaction was rolled back
        }
        catch (Exception e)
        {
            var failure = Classify(e);
            // The rows are sent together with the fence, before it is checked, so an
            // owner that is behind collides with its successor's rows first and is told "duplicate key" (PK_elsa_engine_journal, or a
            // derived message id). A fence that did not match wins over every other error of the batch: a failure that
            // says the batch did not happen (definite, or a deadlock victim) is reported as such only while the fence
            // still holds, and is "not landed" otherwise. Epoch and position never return to old values, so a fence
            // that holds now held when the batch ran. An unknown outcome stays unknown: the batch may have landed and
            // moved the position itself.
            if (!DefiniteBeatsFence && failure.Failure is Failure.Definite or Failure.Transient &&
                !await HoldsAfterFailureAsync(batch, cancellationToken))
            {
                Interlocked.Increment(ref _keyViolationsAsFence);
                return new Committed(false, 0, []);
            }
            throw failure;
        }
    }

    /// <summary>
    /// What the batch leaves of each subscription it names, in the order the in-memory store applies them (a turn's
    /// subscribes, then its unsubscribes): true when it is to be there. So each is written once, however often it is named.
    /// </summary>
    private static Dictionary<(string Key, string Instance, string Wait), bool> Waits(CommitBatch batch)
    {
        var waits = new Dictionary<(string, string, string), bool>();
        foreach (var turn in batch.Turns)
        {
            foreach (var s in turn.Subscribed) waits[(s.Key, s.Instance, s.Wait)] = true;
            foreach (var s in turn.Unsubscribed) waits[(s.Key, s.Instance, s.Wait)] = false;
        }
        return waits;
    }

    private sealed class RootPreflightFailure(StoreException failure) : Exception(failure.Message, failure)
    {
        internal StoreException StoreFailure { get; } = failure;
    }

    private sealed class RootMarkPreparationFailure(Exception cause) : Exception(cause.Message, cause);

    private async ValueTask CheckRootBeforeWriteAsync(QualifiedRootCheckpoint root, ActorDb db, CancellationToken cancellationToken)
    {
        try { await root.CheckBeforeWriteAsync(db, cancellationToken); }
        catch (Exception error) when (error is not OperationCanceledException &&
            Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
        {
            // Preflight runs before either writer can test the fence.
            throw new RootPreflightFailure(failure);
        }
    }

    private async Task LockFormatForCommitAsync(ActorDb db, CancellationToken cancellationToken, bool sharedInline = false)
    {
        try
        {
            var store = await Database.HoldFormatAsync(db, cancellationToken);
            if (sharedInline) db.SharedInlineIssuerKey = (store.Issuer ?? throw StoreIssuer.Missing()).Key;
        }
        catch (Exception error) when (error is not OperationCanceledException &&
            Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
        {
            throw new RootPreflightFailure(failure);
        }
    }

    private async Task<bool> HoldsAfterFailureAsync(CommitBatch batch, CancellationToken cancellationToken)
    {
        try { return await HoldsAsync(batch, cancellationToken); }
        catch (Exception check) { throw new StoreException(Failure.Unknown, "the fence could not be read after a failed commit: " + check.Message, check); }
    }

    /// <summary>Whether every fence of the batch still holds: one read over its k rows.</summary>
    private async Task<bool> HoldsAsync(CommitBatch batch, CancellationToken cancellationToken)
    {
        await using var db = create();
        await using var pinned = await Database.BeginHoldingFormatAsync(db, readOnly: true, cancellationToken);
        var fenced = batch.Fenced;
        var ids = fenced.Select(f => f.Partition).ToList();
        var rows = await db.Partitions.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new PartitionFence(p.Id, p.Epoch, p.Position)).ToListAsync(cancellationToken);
        return fenced.All(rows.Contains);
    }

    /// <summary>
    /// The checkpoint writer alone changes a workflow of a tenant. An ordinary journal entry needs the row write that proves its revision.
    /// </summary>
    private static void RequireOrdinaryJournals(CommitBatch batch, QualifiedRootCheckpoint? root)
    {
        if (root is null && batch.Turns.Any(turn => turn is { Journal: not null, Row: null, Delete: false }))
            throw new StoreException(Failure.Definite, "A journal entry requires the checkpoint write at its revision.");
    }

    // Workflows send messages and events through RootAdmission. These members of the interface do it for actors without a tenant.
    public ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default) => throw NoTenant();
    public ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) => throw NoTenant();

    private static NotSupportedException NoTenant() => new("This store keeps messages and events for workflows of a tenant only.");

    public async ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await StoreFormat.RequireStoredAsync(db, cancellationToken);
        var rows = await db.Journal.AsNoTracking().Where(j => j.Partition == partition && j.Position > after).OrderBy(j => j.Position).Take(take).ToListAsync(cancellationToken);
        return rows.Select(j => new JournalRow(j.Partition, j.Position, j.Actor, j.Revision, j.Entries)).ToList();
    }

    public async ValueTask<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        var consumed = $""" AND "Done" = {Database.Commit.True}""";
        var removed = await DeleteAsync(Delete("elsa_engine_message", "KeepUntil", consumed + """ AND "KeptBy" IS NULL"""),
            Delete("elsa_engine_start_receipt", "Until"), Delete("elsa_engine_direct_receipt", "Until"), Delete("elsa_engine_operator_receipt", "Until"));
        return removed + await DeleteRetiredRowsAsync();

        // A node that has gone never reads what others told it.
        Task<int> DeleteRetiredRowsAsync() => StoreTransaction.RunAsync(create, async (store, ct) =>
        {
            var rows = await new RetiredRowSweep(store.Db, store.Engine).DeleteAsync(ExpiredRowSweep.Batch, ct);
            if (store.Dialect.HasNodeSignals) rows += await store.Engine.Set<NodeSignalEntity>()
                .Where(signal => !store.Engine.Set<StoredNode>().Any(node => node.Id == signal.Node && node.LeaseUntil > store.Now))
                .ExecuteDeleteAsync(ct);
            return rows;
        }, cancellationToken);

        async Task<int> DeleteAsync(params string[] statements)
        {
            await using var transaction = await Database.BeginHoldingFormatAsync(db, readOnly: false, cancellationToken);
            var rows = await db.Database.ExecuteSqlRawAsync(Database.Sql(string.Join(";\n", statements)), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return rows;
        }

        string Delete(string table, string until, string and = "") => Database.Commit.DeleteExpired(table, until, ExpiredRowSweep.Batch, and);
    }

    internal static byte[]? MatchBytes(string? match) => match is null ? null : System.Text.Encoding.UTF8.GetBytes(match);

    private static MessageEntity ToEntity(Message m, long seen)
    {
        var entity = new MessageEntity { Id = m.InboxKey.Id, InboxScope = m.InboxKey.Scope, EventMatch = MatchBytes(m.InboxKey.Match) };
        entity.Seen = seen;
        entity.Partition = m.Target.Partition;
        entity.Target = m.Target.Id;
        entity.Kind = m.Kind;
        entity.Payload = m.Payload;
        entity.JobGeneration = m.JobGeneration;
        entity.Sender = m.Sender;
        entity.Start = m.Start is null ? null : Json.Write(m.Start);
        entity.Due = m.Due ?? 0;
        entity.KeepUntil = m.KeepUntil;
        entity.ReplyTo = m.ReplyTo;
        return entity;
    }

    private StoreException Classify(Exception e) => e as StoreException ?? Database.ToStoreException(e);
}
