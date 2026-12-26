using Elsa.Workflows.Engine.Actors;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Update;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NodeSignalEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.NodeSignalEntity;
using StoredNode = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.NodeEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public class EngineDb : DbContext
{
    internal EngineDb(DbContextOptions<EngineDb> options, RootPublicEventHost? publicEventHost = null) : base(options)
    {
        HostOptions = options;
        PublicEventHost = publicEventHost;
    }

    /// <summary>The options that the host made. EF gives every context a copy of its own.</summary>
    internal DbContextOptions<EngineDb> HostOptions { get; }

    internal RootPublicEventHost? PublicEventHost { get; }
    /// <summary>The root issuer's key, read for a commit that shares the transaction of the caller of its starts.</summary>
    internal byte[]? SharedInlineIssuerKey { get; set; }

    /// <summary>The database's time at which the open commit's fence held.</summary>
    internal long FencedAt { get; set; }

    internal List<RetiredReply>? RetiredReplies { get; set; }

    /// <summary>The partitions whose inbox the open transaction wrote where their owner cannot see it. Whoever commits
    /// tells those owners (<see cref="OwnerWake"/>); otherwise they find the rows at their next periodic poll.</summary>
    internal HashSet<int> InboxWrites { get; } = [];
    internal DbSet<StoreVersionEntity> StoreVersions => Set<StoreVersionEntity>();
    public DbSet<PartitionEntity> Partitions => Set<PartitionEntity>();
    public DbSet<NodeEntity> Nodes => Set<NodeEntity>();
    public DbSet<InstanceEntity> Instances => Set<InstanceEntity>();
    public DbSet<MessageEntity> Messages => Set<MessageEntity>();
    public DbSet<SubscriptionEntity> Subscriptions => Set<SubscriptionEntity>();
    public DbSet<JournalEntity> Journal => Set<JournalEntity>();

    // The EF migrations create the tables, from the model of EngineDbContext. This one says how the store's own statements and queries see them.
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<StoreVersionEntity>().ToTable(StoreVersionEntity.Table);
        model.Entity<PartitionEntity>(e =>
        {
            e.ToTable("elsa_engine_partition");
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Backlog);
        });
        model.Entity<NodeEntity>(e =>
        {
            e.ToTable("elsa_engine_node");
            e.Property(n => n.LagMs);
        });
        model.Entity<InstanceEntity>().ToTable("elsa_engine_actor");
        model.Entity<MessageEntity>().ToTable("elsa_engine_message").HasKey(m => new { m.Id, m.InboxScope });
        model.Entity<SubscriptionEntity>().ToTable("elsa_engine_subscription").HasKey(s => new { s.Key, s.Actor, s.Wait });
        model.Entity<JournalEntity>().ToTable("elsa_engine_journal").HasKey(j => new { j.Partition, j.Position });
    }
}

/// <summary>
/// The store of a host. A commit is the store's own SQL (EfStore.Owned.cs): the fence first, then every row with its count checked.
/// </summary>
/// <param name="create">Opens the store.</param>
/// <param name="fenceInBatch">Whether a commit sends its rows together with the fence, or waits until the fence holds.</param>
public sealed partial class EfStore(Func<EngineDb> create, bool fenceInBatch = true) : IWorkerStore, IDueBacklogStore, IOwnerPollLookups
{
    public Func<long>? FoundationClock => null;

    public bool PhysicalRetirementAvailable => true;
    public bool FenceInBatch => fenceInBatch;

    /// <summary>MUTATION, for the stress test only: the fence statement loses its epoch and position conditions.</summary>
    public bool Unfenced { get; init; }

    /// <summary>MUTATION: a definite error is reported as definite even when the fence in the batch did not match.</summary>
    public bool DefiniteBeatsFence { get; init; }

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

    /// <summary>The partition rows, written in one transaction when the database was created.</summary>
    public async ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        return await db.Partitions.CountAsync(cancellationToken);
    }

    public async ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        await TakeAsync([partition], node, lease, cancellationToken) is { Taken: [var one] } set ? new Lease(one.Epoch, one.Position, set.Now) : null;

    public async ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        var now = await Database.BeatAsync(db, node, lease: null, cancellationToken);
        var membership = await MembershipAsync(db, now, window, cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
        return membership;
    }

    // The membership reads: the nodes heard within the window, and the free partitions. Under the node lease a partition
    // is free when it has no owner, or its owner's node record is missing or expired.
    private async Task<ClusterView> MembershipAsync(EngineDb db, long now, TimeSpan window, CancellationToken cancellationToken)
    {
        var nodes = await db.Nodes.CountAsync(n => n.SeenAt >= now - (long)window.TotalMilliseconds, cancellationToken);
        var free = await db.Partitions.Where(p => p.Owner == null || !db.Nodes.Any(n => n.Id == p.Owner && n.LeaseUntil >= now)).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(cancellationToken);
        return new ClusterView(nodes, free, now);
    }

    public async ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(Database.Sql("""UPDATE "elsa_engine_partition" SET "Owner" = NULL WHERE "Id" = {0} AND "Epoch" = {1}"""), [partition, epoch], cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
    }

    public ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default)
    {
        var sentAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (batch.PublicationReservation is not null || batch.Turns.Any(turn => turn.FoundationPublicationSequence is not null && !turn.OpensPark))
            return CommitRootPublicationAsync(batch, sentAt, cancellationToken);
        return _owner is not null ? CommitWorkerRootAsync(batch, sentAt, cancellationToken)
            : CommitAsync(batch, null, sentAt, cancellationToken);
    }

    private async ValueTask<Committed> CommitAsync(CommitBatch batch, QualifiedRootCheckpoint? root, long sentAt, CancellationToken cancellationToken,
        PinnedCommit? pinned = null)
    {
        if (Database.IsServer && (batch.Seen.Concat(batch.Trial)
            .Concat(batch.Turns.SelectMany(turn => turn.Consumed.Concat(turn.Done).Concat(turn.Held ?? [])))
            .Any(key => key.Match is null && (key.Scope is InboxKey.FoundationOccurrenceScope or RootSelfScope or RootTimedJobScope)) ||
            batch.Turns.Any(turn => turn.Sent.Any(message => message.InboxKey is { Match: null } key &&
                (key.Scope == InboxKey.FoundationOccurrenceScope || root is null && (key.Scope is RootSelfScope or RootTimedJobScope))))))
            throw new StoreException(Failure.Definite, "Qualified inputs require their root checkpoint writer.");
        if (batch.Turns.Any(turn => turn.FoundationRootPublications is not null))
            throw new StoreException(Failure.Definite, "Generated-root event publication requires its qualified writer.");
        if (root is null && batch.Turns.Any(turn => turn.FoundationRootJobCompletion is not null || turn.FoundationParkedJob is not null))
            throw new StoreException(Failure.Definite, "Generated-root job completions require the qualified writer.");
        // The ordinary Done mark remains eligible for sweeping. It cannot preserve a Park's kept inputs.
        if (batch.Turns.Any(turn => turn.FoundationKept is not null || turn.FoundationRootParkInputs is not null))
            throw new StoreException(Failure.Definite, "This store does not support retaining Park inputs.");
        StoreBatchRules.Validate(batch, ownedSets: OwnedSetsAvailable, supportsDueBacklog: SupportsDueBacklog);
        CreationProtocol.RejectUnsupported(batch, physicalRetirement: true);
        CommitClockFacts.RejectUnsupported(batch);
        try { return await CommitAndReleaseAsync(batch, root, sentAt, pinned, cancellationToken); }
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
            // With the fence in the batch the rows are sent before the fence is checked, so an
            // owner that is behind collides with its successor's rows first and is told "duplicate key" (PK_elsa_engine_journal, or a
            // derived message id). A fence that did not match wins over every other error of the batch: a failure that
            // says the batch did not happen (definite, or a deadlock victim) is reported as such only while the fence
            // still holds, and is "not landed" otherwise. Epoch and position never return to old values, so a fence
            // that holds now held when the batch ran. An unknown outcome stays unknown: the batch may have landed and
            // moved the position itself.
            if (FenceInBatch && !DefiniteBeatsFence && failure.Failure is Failure.Definite or Failure.Transient &&
                !await HoldsAfterFailureAsync(batch, cancellationToken))
            {
                Interlocked.Increment(ref _keyViolationsAsFence);
                return new Committed(false, 0, []);
            }
            throw failure;
        }
    }

    // The handling of a commit that did not land reads the fence on another connection, so the locks must be gone by then.
    private async Task<Committed> CommitAndReleaseAsync(CommitBatch batch, QualifiedRootCheckpoint? root, long sentAt, PinnedCommit? pinned,
        CancellationToken cancellationToken)
    {
        var landed = false;
        try
        {
            var committed = await CommitOwnedAsync(batch, Waits(batch), sentAt, root, cancellationToken, pinned: pinned);
            landed = committed.Landed;
            return committed;
        }
        finally
        {
            if (!landed && pinned is not null) await pinned.Release();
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

    private async ValueTask CheckRootBeforeWriteAsync(QualifiedRootCheckpoint root, EngineDb db, CancellationToken cancellationToken)
    {
        try { await root.CheckBeforeWriteAsync(db, cancellationToken); }
        catch (Exception error) when (error is not OperationCanceledException &&
            Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
        {
            // Preflight runs before either writer can test the fence.
            throw new RootPreflightFailure(failure);
        }
    }

    private async Task LockFormatForCommitAsync(EngineDb db, CancellationToken cancellationToken, bool sharedInline = false)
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
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        var fenced = batch.Fenced;
        var ids = fenced.Select(f => f.Partition).ToList();
        var rows = await db.Partitions.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new PartitionFence(p.Id, p.Epoch, p.Position)).ToListAsync(cancellationToken);
        return fenced.All(rows.Contains);
    }

    public async ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return [];
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken, keepPlans: true);
        return await LoadWorkerRootsAsync(snapshot.Engine, ids, cancellationToken);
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
        await RequireStoreVersionsAsync(db, cancellationToken);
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
            await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
            var rows = await db.Database.ExecuteSqlRawAsync(Database.Sql(string.Join(";\n", statements)), cancellationToken);
            if (pinned is not null) await pinned.CommitAsync(cancellationToken);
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

    /// <summary>What a failure means: it did not happen and may be retried, it did not happen and never will, or nobody knows.</summary>
    private StoreException Classify(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is StoreException classified) return classified;
            if (Database.Classify(inner) is { } failure) return new StoreException(failure, inner.Message, e);
        }
        return new StoreException(Failure.Unknown, e.Message, e);
    }
}
