using Elsa.Actors.Metrics;
using Elsa.Actors.Persistence.EntityFrameworkCore.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;
using StoredNode = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.NodeEntity;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Ownership;

/// <summary>
/// Partition ownership on the EF store (ownership-and-fencing.md, "The partition record" and "The node's heartbeat"):
/// the take's order and bounds, the retake that writes the taker's record and may count deaths, the release, the node
/// heartbeat, the membership reads and the number of partitions. The commit that checks these epochs is <see cref="EfStore"/>'s.
/// </summary>
/// <param name="create">Opens the store.</param>
/// <param name="dialect">The database's dialect, found once for the whole store.</param>
/// <param name="admission">
/// The admission pressure of this host, or null on a store without it. A node heartbeat writes the lag that the pressure
/// wants published into the node's record, and then tells the pressure what it read.
/// </param>
internal sealed class EfActorOwnershipStore(Func<ActorDb> create, Lazy<EngineDialect> dialect, AdmissionPressureRefresh? admission) : IActorOwnershipStore
{
    private EngineDialect Database => dialect.Value;

    /// <summary>MUTATION, for NL-9: the take holds the other owners' node records that it reads until it ends.</summary>
    internal bool HoldsNodeRead { get; init; }

    public async ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        await TakeAsync([partition], node, lease, cancellationToken) is { Taken: [var one] } set ? new Lease(one.Epoch, one.Position, set.Now) : null;

    /// <summary>Takes the partitions that are free, that this node had already, or whose owner's lease has expired.</summary>
    public async ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        if (partitions.Count == 0) return new([], 0);
        var takenOver = 0;
        var owned = await TakeInTransactionAsync(lease, cancellationToken, async (db, abort, token) =>
        {
            var (now, takeable, expired) = await ReadAndRenewAsync(db, partitions, node, lease, abort, token);
            await using var engine = Database.Open(db);
            var taken = (await HoldPartitionsAsync(engine, takeable, token))
                .Where(row => row.Owner is null || row.Owner == node || expired.Contains(row.Owner)).ToList();
            if (taken.Count == 0) return new([], 0);
            foreach (var row in taken) (row.Died, row.Owner, row.Epoch) = (row.Owner is not null && row.Owner != node, node, row.Epoch + 1);
            await engine.SaveChangesAsync(token);
            var died = taken.Where(row => row.Died).Select(row => row.Id).ToArray();
            await CountDeathsAsync(engine, died, token);
            takenOver = died.Length;
            return new([.. taken.Select(row => new PartitionFence(row.Id, row.Epoch, row.Position))], now);
        });
        EngineMetrics.LeaseTakeovers.Add(takenOver);
        return owned;
    }

    /// <summary>
    /// Takes the partitions again that this node still has at the epochs of <paramref name="held"/>. With <paramref name="countDeaths"/>
    /// (#4837, pending partitions) it counts an attempt as a take from an expired owner does.
    /// The taker's node record is written also when nothing is retaken.
    /// </summary>
    public async ValueTask<OwnedLease> RetakeAsync(IReadOnlyCollection<PartitionFence> held, string node, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default)
    {
        var epochs = held.ToDictionary(fence => fence.Partition, fence => fence.Epoch);
        return await TakeInTransactionAsync(lease, cancellationToken, async (db, abort, token) =>
        {
            var (now, _, _) = await ReadAndRenewAsync(db, [], node, lease, abort, token);
            await using var engine = Database.Open(db);
            var taken = (await HoldPartitionsAsync(engine, epochs.Keys, token)).Where(row => row.Owner == node && row.Epoch == epochs[row.Id]).ToList();
            foreach (var row in taken) row.Epoch++;
            await engine.SaveChangesAsync(token);
            if (countDeaths) await CountDeathsAsync(engine, [.. taken.Select(row => row.Id)], token);
            return new([.. taken.Select(row => new PartitionFence(row.Id, row.Epoch, row.Position))], now);
        });
    }

    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) =>
        ReleaseAsync([new PartitionFence(partition, epoch, 0)], cancellationToken);

    /// <summary>Gives back the partitions that still have the epoch of <paramref name="owned"/>.</summary>
    public async ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default)
    {
        if (owned.Count == 0) return;
        await using var db = create();
        await using var transaction = await Database.BeginHoldingFormatAsync(db, readOnly: false, cancellationToken);
        await using var engine = Database.Open(db);
        var epochs = owned.ToLookup(fence => fence.Partition, fence => fence.Epoch);
        foreach (var row in await HoldPartitionsAsync(engine, [.. epochs.Select(group => group.Key)], cancellationToken))
            if (epochs[row.Id].Contains(row.Epoch)) row.Owner = null;
        await engine.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Every transaction locks partitions in the order of their ids, so that no two of them wait for each other. They are then saved one by one:
    // for one UPDATE of all of them, SQL Server can read the whole table and wait for the partitions of others.
    private async Task<List<StoredPartition>> HoldPartitionsAsync(DbContext engine, IReadOnlyCollection<int> ids, CancellationToken token) =>
        ids.Count == 0 ? [] : await Database.Hold<StoredPartition>(engine, $"""
            "Id" IN ({string.Join(", ", ids)}) ORDER BY "Id"
            """).ToListAsync(token);

    /// <summary>One more attempt for every unfinished message that the last owner of <paramref name="partitions"/>, which have a new epoch, had on trial.</summary>
    private static async Task CountDeathsAsync(DbContext engine, int[] partitions, CancellationToken token)
    {
        if (partitions.Length == 0) return;
        await engine.Set<StoredMessage>().Where(message => !message.Done && partitions.Contains(message.Partition) &&
                engine.Set<StoredPartition>().Any(partition => partition.Id == message.Partition && partition.Epoch - 1 == message.Trial))
            .ExecuteUpdateAsync(set => set.SetProperty(message => message.Attempts, message => message.Attempts + 1), token);
    }

    private delegate Task<OwnedLease> Take(ActorDb db, MySqlSessionAbort? abort, CancellationToken token);

    /// <summary>
    /// Runs a take in one READ COMMITTED transaction. The lease limits how long it waits for a lock (MySQL counts in whole seconds)
    /// and each command (in whole seconds, at least one), which is also how long SQLite's provider retries a busy database. A take that
    /// failed because of others is transient: the caller takes again at its next round.
    /// </summary>
    private async Task<OwnedLease> TakeInTransactionAsync(TimeSpan lease, CancellationToken cancellationToken, Take take)
    {
        await using var caller = ProtectCaller(cancellationToken);
        var token = caller?.Token ?? cancellationToken;
        using var abort = Database.IgnoresCancellation ? new MySqlSessionAbort(lease, token) : null;
        try
        {
            await using var lifetime = new MySqlSessionAbort.Context(create(), abort);
            var db = lifetime.Database;
            await using var cover = abort is null ? null : await abort.CoverAsync(db, token);
            db.Database.SetCommandTimeout(Math.Max(1, (int)lease.TotalSeconds));
            var transaction = await Database.BeginAsync(db, readOnly: false, token);
            await using var ending = new TakeEnding(transaction, abort);
            await using var limit = new LockWaitLimit(db, Database.ResetLockWait);       // ends before the transaction, on its open connection
            if (Database.LimitLockWait(lease) is { } statement) await db.Database.ExecuteSqlRawAsync(statement, token);
            var taken = await take(db, abort, token);
            if (abort?.TryCommit(lease) == false) throw new OperationCanceledException("The take outlasted the lease before COMMIT.");
            await transaction.CommitAsync(token);
            return taken;
        }
        catch (Exception error) when (caller is { CallerCancelled: true })
        {
            throw await caller.CallerExceptionAsync(error);
        }
        catch (Exception error) when (abort is { Aborted: true } && error is not StoreException)
        {
            throw abort.CommitSent
                ? new StoreException(Failure.Unknown, "The take's COMMIT outlasted the lease and its session was ended.", error)
                : new StoreException(Failure.Transient, "The take outlasted the lease and its session was ended.", error);
        }
        catch (Exception error) when (error is not StoreException && Database.ToStoreException(error) is { Failure: Failure.Transient } transient) { throw transient; }
    }

    /// <summary>
    /// Ends the transaction of a take. When the session is ended while the driver waits for its ROLLBACK, the driver throws, although
    /// the server rolls back all the same. That error must not replace the one that says why the take failed.
    /// </summary>
    private sealed class TakeEnding(IDbContextTransaction transaction, MySqlSessionAbort? abort) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await transaction.DisposeAsync(); }
            catch (Exception) when (abort is { Aborted: true }) { }
        }
    }

    /// <summary>Undoes the limit of a take on a session that would keep it in the pool. A session that refuses is broken and leaves the pool.</summary>
    private sealed class LockWaitLimit(ActorDb db, string? reset) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (reset is null) return;
            try { await db.Database.ExecuteSqlRawAsync(reset); }
            catch (Exception) { }
        }
    }

    // A caller that cancels must not wait for a driver that ignores it.
    private LeaseIoDeadline? ProtectCaller(CancellationToken cancellationToken) =>
        Database.IgnoresCancellation && cancellationToken.CanBeCanceled
            ? new(cancellationToken, Timeout.InfiniteTimeSpan, containCallbacks: true)
            : null;

    /// <summary>
    /// The first half of a take, under one deadline of a third of the lease. It reads the owners of <paramref name="partitions"/> and their
    /// leases, and then writes this node's own record, whatever the take gets. The reads lock nothing, so that they never keep a partition
    /// waiting behind a heartbeat. An owner without a record has expired.
    /// </summary>
    /// <returns>The time of the database, the partitions that the take can get, and the owners that have expired.</returns>
    private async Task<(long Now, List<int> Takeable, HashSet<string> Expired)> ReadAndRenewAsync(ActorDb db, IReadOnlyCollection<int> partitions, string node,
        TimeSpan lease, MySqlSessionAbort? abort, CancellationToken cancellationToken)
    {
        await using var deadline = new LeaseIoDeadline(cancellationToken, lease / 3, Database.IgnoresCancellation);
        using var ended = abort?.On(deadline.Token);
        try
        {
            deadline.CheckRenewalWindow();
            var now = (await Database.HoldFormatAsync(db, deadline.Token)).Now;
            var (takeable, expired) = (new List<int>(), new HashSet<string>(StringComparer.Ordinal));
            if (partitions.Count > 0)
            {
                await using var engine = Database.Open(db);
                var owners = await engine.Set<StoredPartition>().Where(row => partitions.Contains(row.Id))
                    .ToDictionaryAsync(row => row.Id, row => row.Owner, deadline.Token);
                expired = [.. owners.Values.OfType<string>().Where(owner => owner != node)];
                if (expired.Count > 0)
                {
                    var records = HoldsNodeRead
                        ? Database.HoldShared<StoredNode>(engine, $"\"Id\" IN ({string.Join(", ", expired.Select((_, at) => $"{{{at}}}"))})", [.. expired])
                        : engine.Set<StoredNode>().Where(row => expired.Contains(row.Id));
                    expired.ExceptWith((await records.AsNoTracking().ToListAsync(deadline.Token)).Where(row => row.LeaseUntil >= now).Select(row => row.Id));
                }
                takeable = [.. owners.Where(row => row.Value is null || row.Value == node || expired.Contains(row.Value)).Select(row => row.Key)];
            }
            deadline.CheckRenewalWindow();
            now = await Database.BeatAsync(db, node, lease, deadline.Token);
            deadline.CheckRenewalWindow();
            return (now, takeable, expired);
        }
        catch (Exception error) when (deadline.CallerCancelled)
        {
            throw await deadline.CallerExceptionAsync(error);
        }
        catch (Exception e) when (deadline.Expired && !cancellationToken.IsCancellationRequested)
        {
            throw new StoreException(Failure.Transient, "The take's format check, node reads and own record write outlasted a third of the lease.",
                await deadline.IncludeCallbackFailureAsync(e));
        }
    }

    /// <summary>
    /// The node heartbeat: the node record's write and the read of this node's partitions with their epochs, one
    /// transaction at READ COMMITTED under a timeout of a third of the lease. The membership reads run after it, outside,
    /// so a heartbeat never reads another node record while it holds its own.
    /// </summary>
    public async ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default)
    {
        await using var caller = ProtectCaller(cancellationToken);
        try { return await NodeHeartbeatCoreAsync(node, lease, window, caller?.Token ?? cancellationToken); }
        catch (Exception error) when (caller is { CallerCancelled: true })
        {
            throw await caller.CallerExceptionAsync(error);
        }
    }

    private async ValueTask<NodeBeat> NodeHeartbeatCoreAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken)
    {
        long now;
        List<OwnedEpoch> owned;
        await using (var deadline = new LeaseIoDeadline(cancellationToken, lease / 3, Database.IgnoresCancellation))
        {
            try
            {
                using var abort = Database.IgnoresCancellation ? new MySqlSessionAbort(Timeout.InfiniteTimeSpan, deadline.Token) : null;
                await using var lifetime = new MySqlSessionAbort.Context(create(), abort);
                var db = lifetime.Database;
                deadline.CheckRenewalWindow();
                await using var cover = abort is null ? null : await abort.CoverAsync(db, deadline.Token);
                await using var transaction = await Database.BeginAsync(db, readOnly: false, deadline.Token);
                // PostgreSQL limits the heartbeat on the server too (NL-10's bound rests on it).
                if (Database.LimitStatementTime(lease / 3) is { } limit) await db.Database.ExecuteSqlRawAsync(limit, deadline.Token);
                await Database.HoldFormatAsync(db, deadline.Token);
                deadline.CheckRenewalWindow();
                now = await Database.BeatAsync(db, node, lease, deadline.Token);
                var lag = admission?.Pressure.Brake.ToPublish(node);
                if (lag is { } changed)
                    await db.Nodes.Where(row => row.Id == node).ExecuteUpdateAsync(row => row.SetProperty(n => n.LagMs, changed), deadline.Token);
                deadline.CheckRenewalWindow();
                owned = await db.Partitions.AsNoTracking().Where(p => p.Owner == node).OrderBy(p => p.Id).Select(p => new OwnedEpoch(p.Id, p.Epoch)).ToListAsync(deadline.Token);
                deadline.CheckRenewalWindow();
                await transaction.CommitAsync(deadline.Token);
                if (lag is { } published) admission!.Pressure.Brake.Published(node, published);
                deadline.CheckRenewalWindow();
            }
            catch (Exception error) when (deadline.CallerCancelled)
            {
                throw await deadline.CallerExceptionAsync(error);
            }
            catch (Exception e) when (deadline.Expired && !cancellationToken.IsCancellationRequested)
            {
                throw new StoreException(Failure.Unknown, "The heartbeat outlasted a third of the lease.",
                    await deadline.IncludeCallbackFailureAsync(e));
            }
        }
        await using var read = create();
        await using var pinned = await Database.BeginHoldingFormatAsync(read, readOnly: true, cancellationToken);
        var cluster = await MembershipAsync(read, now, window, cancellationToken);
        if (admission is not null) await admission.RefreshAsync(read, (node, owned, now), cancellationToken);
        return new NodeBeat(owned, now, cluster);
    }

    public async ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var transaction = await Database.BeginHoldingFormatAsync(db, readOnly: false, cancellationToken);
        var now = await Database.BeatAsync(db, node, lease: null, cancellationToken);
        var membership = await MembershipAsync(db, now, window, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return membership;
    }

    // The membership reads: the nodes heard within the window, and the free partitions. Under the node lease a partition
    // is free when it has no owner, or its owner's node record is missing or expired.
    private async Task<ClusterView> MembershipAsync(ActorDb db, long now, TimeSpan window, CancellationToken cancellationToken)
    {
        var heard = await db.Nodes.Where(n => n.SeenAt >= now - (long)window.TotalMilliseconds).Select(n => n.Id).ToListAsync(cancellationToken);
        var free = await db.Partitions.Where(p => p.Owner == null || !db.Nodes.Any(n => n.Id == p.Owner && n.LeaseUntil >= now)).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(cancellationToken);
        return new ClusterView(heard, free, now);
    }

    public async ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = create();
        await using var pinned = await Database.BeginHoldingFormatAsync(db, readOnly: true, cancellationToken);
        return (await StoreIssuer.ReadAsync(db, cancellationToken)).PartitionCount;
    }
}
