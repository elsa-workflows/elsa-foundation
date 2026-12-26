using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The node lease on the EF store (ownership-and-fencing.md, "The partition record" and "The node's heartbeat"):
/// the take's order and bounds, the node heartbeat, and the retake that writes the taker's record and may count deaths.
/// </summary>
public sealed partial class EfStore
{
    /// <summary>
    /// MUTATION, for NL-9: the take reads the owners' node records as a subquery of its update, after it has locked
    /// partition rows; under SQL Server's locking READ COMMITTED, and on MySQL, whose subquery in an update is a locking read.
    /// </summary>
    public bool NodeReadInUpdate { get; init; }

    /// <summary>MUTATION, for NL-9: the take's transaction runs at REPEATABLE READ, so its read of a node record holds until it ends.</summary>
    public bool RepeatableReadTake { get; init; }

    /// <summary>MUTATION: the PostgreSQL take locks every other owner's node record with FOR SHARE.</summary>
    public bool LockNodeRead { get; init; }

    private delegate Task<List<EngineDialect.TakenPartition>> Take(EngineDb db, MySqlSessionAbort? abort, CancellationToken token);

    /// <summary>
    /// Runs a take in one READ COMMITTED transaction. The lease limits how long it waits for a lock (MySQL counts in whole seconds)
    /// and each command (in whole seconds, at least one), which is also how long SQLite's provider retries a busy database. A take that
    /// failed because of others is transient: the caller takes again at its next round.
    /// </summary>
    private async Task<List<EngineDialect.TakenPartition>> TakeInTransactionAsync(TimeSpan lease, CancellationToken cancellationToken, Take take)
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
            await using var transaction = RepeatableReadTake && Database.IsServer
                ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token)      // MUTATION
                : await Database.BeginAsync(db, readOnly: false, token);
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
        catch (Exception error) when (error is not StoreException && Classify(error) is { Failure: Failure.Transient } transient) { throw transient; }
    }

    /// <summary>Undoes the limit of a take on a session that would keep it in the pool. A session that refuses is broken and leaves the pool.</summary>
    private sealed class LockWaitLimit(EngineDb db, string? reset) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (reset is null) return;
            try { await db.Database.ExecuteSqlRawAsync(reset); }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// The store's commit-step deadline under the node lease: when the monotonic time since the batch was sent has passed
    /// the lease (<see cref="CommitBatch.Lease"/>), the owner's guard has expired too, so the store rolls back instead of
    /// sending COMMIT and answers "not landed". This covers a client that pauses between the batch's answer and COMMIT.
    /// </summary>
    private bool PastCommitStep(long sent, CommitBatch batch) => System.Diagnostics.Stopwatch.GetElapsedTime(sent) > batch.Lease;

    // A caller that cancels must not wait for a driver that ignores it.
    private LeaseIoDeadline? ProtectCaller(CancellationToken cancellationToken) =>
        Database.IgnoresCancellation && cancellationToken.CanBeCanceled
            ? new(cancellationToken, Timeout.InfiniteTimeSpan, containCallbacks: true)
            : null;

    /// <summary>
    /// The format marker and steps 1 and 2 of a take, under one deadline of a third of the lease (the client's cancel;
    /// K4 qualifies the server side). 1: the owners of <paramref name="ids"/> other than this node, then their node records: two plain reads,
    /// neither a locking read nor a subquery of the update, so the read of a node record holds no partition row. A missing
    /// record counts as expired. 2: this node's own record (<c>SeenAt</c>, <c>LeaseUntil</c>), whatever the take gets.
    /// Returns the expired owners, which step 3 may take from.
    /// </summary>
    private async Task<List<string>> ReadAndRenewAsync(EngineDb db, string? ids, string node, TimeSpan lease, MySqlSessionAbort? abort, CancellationToken cancellationToken)
    {
        await using var deadline = new LeaseIoDeadline(cancellationToken, lease / 3, Database.IgnoresCancellation);
        using var ended = abort?.On(deadline.Token);
        try
        {
            deadline.CheckRenewalWindow();
            await Database.HoldFormatAsync(db, deadline.Token);
            var expired = new List<string>();
            if (ids is not null)
            {
                var owners = await db.Database.SqlQueryRaw<string>(Database.Sql($"""SELECT DISTINCT "Owner" AS "Value" FROM "elsa_engine_partition" WHERE "Id" IN ({ids}) AND "Owner" IS NOT NULL AND "Owner" <> {"{0}"}"""), node).ToListAsync(deadline.Token);
                if (owners.Count > 0)
                {
                    var slots = string.Join(", ", owners.Select((_, i) => $"{{{i}}}"));
                    // Under the PostgreSQL mutation, lock even an expired owner's row before testing its lease.
                    var ownerRows = $"""SELECT "Id", "LeaseUntil" FROM "elsa_engine_node" WHERE "Id" IN ({slots})""";
                    var sql = LockNodeRead && db.Database.IsNpgsql()
                        ? $"""WITH locked AS MATERIALIZED ({ownerRows} FOR SHARE) SELECT "Id" AS "Value" FROM locked WHERE "LeaseUntil" >= {Database.Clock}"""
                        : $"""SELECT "Id" AS "Value" FROM "elsa_engine_node" WHERE "Id" IN ({slots}) AND "LeaseUntil" >= {Database.Clock}""";
                    var live = await db.Database.SqlQueryRaw<string>(Database.Sql(sql), [.. owners]).ToListAsync(deadline.Token);
                    expired = [.. owners.Except(live, StringComparer.Ordinal)];
                }
            }
            deadline.CheckRenewalWindow();
            await Database.BeatAsync(db, node, lease, deadline.Token);
            deadline.CheckRenewalWindow();
            return expired;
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
                var lag = AdmissionPressure?.Brake.ToPublish(node);
                if (lag is { } changed)
                    await db.Nodes.Where(row => row.Id == node).ExecuteUpdateAsync(row => row.SetProperty(n => n.LagMs, changed), deadline.Token);
                deadline.CheckRenewalWindow();
                owned = await db.Partitions.AsNoTracking().Where(p => p.Owner == node).OrderBy(p => p.Id).Select(p => new OwnedEpoch(p.Id, p.Epoch)).ToListAsync(deadline.Token);
                deadline.CheckRenewalWindow();
                await transaction.CommitAsync(deadline.Token);
                if (lag is { } published) AdmissionPressure!.Brake.Published(node, published);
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
        await using var pinned = await BeginPinnedRootOperationAsync(read, cancellationToken);
        var cluster = await MembershipAsync(read, now, window, cancellationToken);
        await RefreshAdmissionPressureAsync(read, (node, owned, now), cancellationToken);
        return new NodeBeat(owned, now, cluster);
    }
}
