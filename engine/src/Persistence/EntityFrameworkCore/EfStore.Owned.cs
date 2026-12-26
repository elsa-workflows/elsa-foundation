using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The commit: the store's own statements in one command per round trip, through EF's connection and transaction. The fence
/// comes first, then every row of the batch with its count checked, then the set-based deletes. Subscriptions are idempotent
/// statements, so there is nothing to retry. Rows of one kind are written as one statement, so a batch of n workflows is a
/// handful of statements, not 3n.
/// </summary>
public sealed partial class EfStore
{
    /// <summary>MUTATION, for the fence pins: the owned fence does not compare its matched rows with the rows it fenced.</summary>
    public bool FenceIgnoresCount { get; init; }

    /// <summary>MUTATION, for the lock-order case: the k fence rows are locked in the batch's own order, not in ascending partition id.</summary>
    public bool UnorderedFenceLocks { get; init; }

    /// <summary>The store's own refusal of a mark, consume or done outside an owned batch's fenced set, after the transaction rolled back.</summary>
    private sealed class OutsideFencedSet(string message) : Exception(message);

    // The commit's own transaction, opened and pinned before the batch was prepared, so the preparation reads and the
    // commit share one pinned transaction.
    // Release ends the transaction if it is still open and gives its connection back. A commit that fails or does not
    // land calls it before the failure is handled, because that handling reads the fence on another connection.
    private sealed record PinnedCommit(DbTransaction Transaction, Func<ValueTask> Release);

    [CrossesPartitions(CrossPartitionWork.EventWait)]
    private async Task<Committed> CommitOwnedAsync(CommitBatch batch, Dictionary<(string Key, string Instance, string Wait), bool> waits, long sentAt,
        QualifiedRootCheckpoint? root, CancellationToken cancellationToken, DbTransaction? borrowed = null, PinnedCommit? pinned = null)
    {
        var dialect = Database.Commit;
        await using var db = create();
        // Borrowed: another store owns the transaction and commits it. Pinned: this store opened and pinned it for the
        // batch's preparation reads, and this commit continues in it and commits it.
        var joined = borrowed ?? pinned?.Transaction;
        if (joined is not null)
            db.Database.SetDbConnection(joined.Connection ?? throw new InvalidOperationException("The shared transaction has no connection."));
        if (root is not null) await CheckRootBeforeWriteAsync(root, db, cancellationToken);
        RequireOrdinaryJournals(batch, root);
        db.Database.AutoSavepointsEnabled = false;
        await using var transaction = joined is null
            ? await Database.BeginAsync(db, readOnly: false, cancellationToken)
            : await db.Database.UseTransactionAsync(joined, cancellationToken)
                ?? throw new InvalidOperationException("The actor store could not join the shared transaction.");
        if (borrowed is not null) Database.Borrow(db.Database.GetDbConnection());
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        long? checkedMarkTime = null;
        if (root is PostgresMarkPreparation marks)
        {
            // The ordered pin prepares the exact mark binding and can check an unchanged fence in checked mode.
            // Only the later fenced checkpoint binder writes Seen and Trial, in their own durable commit.
            try
            {
                var (checkpoints, fenceChecked, fenceTime) = await marks.PrepareAsync(db, cancellationToken);
                if (fenceChecked && fenceTime is null) return new Committed(false, 0, []);
                (root, checkedMarkTime) = (checkpoints, fenceTime);
            }
            catch (Exception error) { throw new RootMarkPreparationFailure(error); }
        }
        else if (pinned is null && Database.IsServer)
            await LockFormatForCommitAsync(db, cancellationToken, sharedInline: borrowed is not null);
        var publications = (root as RootCheckpoints)?.Publications;
        var keeping = root is RootCheckpoints
            ? batch.Turns.Where(turn => !turn.Unsubscribe).SelectMany(turn => turn.Subscribed)
                .DistinctBy(wait => (wait.Key, wait.Instance, wait.Wait))
                .Where(wait => wait.FoundationKeepsEvents && waits[(wait.Key, wait.Instance, wait.Wait)]).ToArray()
            : [];
        if (waits.Count != 0 || publications is { Count: > 0 })
        {
            var keys = waits.Keys.Select(wait => wait.Key);
            if (publications is { Count: > 0 }) keys = keys.Concat(publications.Select(publication => publication.Event.Key));
            await Database.LockKeysAsync(db, keys.Distinct(StringComparer.Ordinal).ToArray(), cancellationToken);
        }
        IReadOnlyList<SubscriptionRow> newKeeping = keeping.Length == 0 ? [] :
            await RootPublicEventLiveWaits.NewAsync(db, keeping, cancellationToken);
        if (root is RootPublicationCheckpoint eventCheckpoint)
            await eventCheckpoint.PrepareAsync(db, cancellationToken);
        var commands = new List<OwnedCommand>();
        var c = new OwnedCommand(dialect, db.Model) { HasFence = checkedMarkTime is null };
        // The fence is the first write (the partition rows are locked first, k of them in ascending partition id).
        // The checked mode sends other writes after the fence holds. The in-batch mode sends them with the fence.
        var fences = Fenced(batch);
        if (c.HasFence) dialect.Fence(c, fences, Unfenced, FenceIgnoresCount);
        // An owned batch, one fence or several: each turn writes its own partition's rows and journal, each mark takes the
        // epoch of its message's partition, and a mark, consume or done may touch only the fenced partitions' messages
        // (InboxKey does not name its partition, so the statements carry the bound and their counts check it).
        var owned = batch.Fences is not null;
        var (epochs, next) = (fences.ToDictionary(f => f.Id, f => f.Epoch), fences.ToDictionary(f => f.Id, f => f.Position));
        // A mark, consume or done in an owned set is bound to the fenced partitions; a mark takes its partition's epoch. Both
        // are row sets the statements of the command share.
        string Bound() => owned ? c.Shared("bound", () =>
            $""" AND t."Partition" IN ({dialect.PartitionSet(c, [.. epochs.Keys.Order()])})""") : "";
        string MarkEpoch() => c.Shared("epoch", () => epochs.Count == 1 ? c.P<MessageEntity>("Seen", batch.Epoch)
            : dialect.EpochOfPartition(c, [.. epochs]));
        if (!FenceInBatch && c.HasFence) { commands.Add(c); c = new OwnedCommand(dialect, db.Model); }

        var rows = new RowGroups(dialect, db.Model);

        // Every row goes to its group (RowGroups: the order, and one statement over one row set per group), written to the
        // command when the batch is gathered.
        // A key with an event match is in a set of its own.
        var marked = false;
        void Keyed(RowGroups.Kind kind, InboxKey id, bool inSet = true)
        {
            marked |= inSet && owned;
            if (id.Match is null) rows.Add(kind, id.Id, id.Scope);
            else rows.AddMatched(kind, id.Id, id.Scope, MatchBytes(id.Match));
        }

        foreach (var turn in batch.Turns)
        {
            var home = batch.PartitionOf(turn);
            if (turn.Delete && turn.Row is not { Retired: true })
                rows.Add(RowGroups.Kind.InstanceDelete, turn.Instance, turn.Expected!.Value);
            if (turn.Row is { } row)
            {
                object?[] values = [row.Id, home, row.Model, row.Definition, row.Status, StoredState.Encode(row), row.Jobs, row.CustomHandles, row.Revision,
                    row.Parent, row.Fault, row.History, row.Suspended, row.Children, row.StateVersion, turn.Expected is null ? false : row.Retired, row.NextJobGeneration];
                if (turn.Expected is not { } expected) rows.Add(RowGroups.Kind.InstanceInsert, values);
                else rows.Add(RowGroups.Kind.InstanceUpdate, [.. values, expected]);
            }
            foreach (var key in turn.Consumed) Keyed(RowGroups.Kind.MessageConsume, key);
            foreach (var key in turn.Done) Keyed(RowGroups.Kind.MessageDone, key);
            foreach (var key in turn.Held ?? []) Keyed(RowGroups.Kind.MessageHeld, key, inSet: false);      // its turn ran: no longer on trial
            foreach (var message in turn.Sent)
            {
                var m = ToEntity(message, batch.HandsOver(message) && epochs.TryGetValue(message.Target.Partition, out var mine) ? mine : 0);
                rows.Add(RowGroups.Kind.MessageInsert, [m.InboxScope, m.Id, m.Partition, m.Target, m.Kind, m.Payload, m.Sender, m.Start, m.Due, m.Seen, 0, 0L,
                    m.KeepUntil, false, m.ReplyTo, m.JobGeneration, m.EventMatch]);
            }
            if (turn.Journal is not null)
            {
                var position = ++next[home];
                if (root?.WritesJournal(turn.Instance) != true)
                    rows.Add(RowGroups.Kind.JournalInsert, home, position, turn.Instance, turn.Delete ? -1 : root?.RevisionFor(turn.Instance) ?? turn.Row?.Revision ?? 0, turn.Journal,
                        SequencedJournalEntryCount(turn.Journal), JournalBytes(turn.Journal));
            }
            // The set-based deletes of a terminate and a delete, written last (nothing before the fence held).
            if (turn.Unsubscribe) rows.Add(RowGroups.Kind.UnsubscribeAll, turn.Instance);
            if (turn.Delete) rows.Add(RowGroups.Kind.JournalDelete, home, turn.Instance);
        }
        // A wait that is there stays one wait; removing one that is not there changes nothing. Written once each, however often named.
        foreach (var ((key, instance, wait), there) in waits)
            rows.Add(there ? RowGroups.Kind.Subscribe : RowGroups.Kind.Unsubscribe, key, instance, wait,
                owned ? StoreBatchRules.AddressPartition(instance) ?? batch.Partition : batch.Partition);
        foreach (var key in batch.Seen) Keyed(RowGroups.Kind.MessageSeen, key);
        foreach (var key in batch.Trial) Keyed(RowGroups.Kind.MessageTrial, key);
        rows.Flush(c, Bound, MarkEpoch);
        if (c.Text.Length > 0) commands.Add(c);

        var (now, seqs) = (checkedMarkTime ?? 0L, new List<long>());
        foreach (var command in commands)
        {
            var result = await RunAsync(db, dialect, command, cancellationToken);
            if (!result.Landed)
            {
                // A count that did not match while every fence held, in an owned batch with bound keys: a key outside the
                // fenced set is refused as definite, as the in-memory store refuses it; anything else is "not landed".
                if (!result.FenceHeld || !marked) return new Committed(false, 0, []);     // disposing the transaction rolls it back, or the caller that pinned it does
                await transaction.RollbackAsync(cancellationToken);
                if (await OutsideAsync(db, batch, epochs.Keys, cancellationToken)) throw new OutsideFencedSet("a mark, consume or done names a message outside the batch's fenced partitions");
                return new Committed(false, 0, []);
            }
            if (command.HasFence) now = result.Now;
            seqs.AddRange(result.Seqs);
        }
        db.FencedAt = now;
        if (root is not null && !await root.BindCheckpointAsync(db, cancellationToken)) return new Committed(false, 0, []);
        if (!await BindWorkerJobChangesAsync(db, root, batch.Turns, cancellationToken))
            return new Committed(false, 0, []);
        if (newKeeping.Count != 0)
            await RootPublicEventLiveWaits.CaptureAsync(db, newKeeping, now, cancellationToken);
        if (publications is { Count: > 0 })
        {
            var bridgeTenant = await RootAuthoredStandaloneEvents.ReadTenantAsync(db, cancellationToken);
            await using var engine = Database.Open(db);
            var tickets = new List<StoredMessage>(publications.Count);
            var authorities = FoundationMetadataLimits.MaxTurnSends;
            long authorityBytes = FoundationMetadataLimits.MessageContentBytes;
            foreach (var publication in publications)
            {
                var ticket = RootPublicEventTicket.Authored(publication.Event, publication.Ticket, now);
                var staged = await RootEventStarts.StageMatchesAsync(engine, publication.Event.Tenant!, ticket, authorities,
                    authorityBytes, cancellationToken);
                authorities -= staged.Count;
                authorityBytes -= staged.Bytes;
                tickets.Add(ticket.NewMessage());
                if (publication.Root.Tenant == bridgeTenant) RootAuthoredStandaloneEvents.Capture(engine, publication.Root, ticket);
            }
            db.InboxWrites.UnionWith(tickets.Select(ticket => ticket.Partition));
            await Database.SaveMessagesAsync(engine, tickets, cancellationToken);
        }
        if (PastCommitStep(sentAt, batch)) return new Committed(false, 0, []);      // disposing the transaction rolls it back, or the caller that pinned it does
        if (borrowed is null) await transaction.CommitAsync(cancellationToken);
        return new Committed(true, now, seqs)
        {
            RetiredReplies = db.RetiredReplies ?? [], InboxWrites = db.InboxWrites
        };
    }

    /// <summary>
    /// The fence rows of a batch, in ascending partition id (the lock order), each moving by its own partition's journal
    /// rows. One for a positional batch; k for an owned set. UnorderedFenceLocks keeps the order the batch lists them in.
    /// </summary>
    private FenceRow[] Fenced(CommitBatch batch)
    {
        var moves = batch.Turns.Where(t => t.Journal is not null).GroupBy(batch.PartitionOf).ToDictionary(g => g.Key, g => g.Count());
        var order = UnorderedFenceLocks && batch.Fences is { } listed ? listed : batch.Fenced;
        return [.. order.Select(f => new FenceRow(f.Partition, f.Epoch, f.Position, f.Position + moves.GetValueOrDefault(f.Partition))
        {
            Backlog = batch.DueBacklog?.TryGetValue(f.Partition, out var estimate) == true ? estimate : null
        })];
    }

    /// <summary>After a refused owned batch: whether one of its bound keys names a message row outside the fenced partitions (rows never change partition).</summary>
    private async Task<bool> OutsideAsync(EngineDb db, CommitBatch batch, IEnumerable<int> fenced, CancellationToken cancellationToken)
    {
        var keys = batch.Seen.Concat(batch.Trial).Concat(batch.Turns.SelectMany(t => t.Consumed.Concat(t.Done))).ToList();
        foreach (var chunk in keys.Chunk(300))
        {
            var match = string.Join(" OR ", chunk.Select((_, at) => $$"""("Id" = {{{2 * at}}} AND "InboxScope" = {{{2 * at + 1}}})"""));
            var outside = Database.Sql($"""SELECT "Partition" AS "Value" FROM "elsa_engine_message" WHERE "Partition" NOT IN ({string.Join(", ", fenced)}) AND ({match})""");
            if ((await db.Database.SqlQueryRaw<int>(outside, [.. chunk.SelectMany(key => new object[] { key.Id, key.Scope })]).ToListAsync(cancellationToken)).Count > 0) return true;
        }
        return false;
    }

    /// <summary>What one command said: landed, or not; and whether the fence had held when it did not (a later count failed).</summary>
    private readonly record struct Ran(bool Landed, bool FenceHeld, long Now, List<long> Seqs);

    /// <summary>Runs one command and reads its result sets in order. Not landed when a count did not match.</summary>
    private async Task<Ran> RunAsync(EngineDb db, CommitDialect dialect, OwnedCommand command, CancellationToken cancellationToken)
    {
        var (relational, parameters) = command.Build(db);
        var (now, seqs, landed, held) = (0L, new List<long>(), true, !command.HasFence);
        RelationalDataReader? reader = null;
        try
        {
            reader = await relational.ExecuteReaderAsync(parameters, cancellationToken);
            var data = reader.DbDataReader;
            var first = true;
            foreach (var (kind, count) in command.Results)
            {
                if (!first && !await data.NextResultAsync(cancellationToken)) throw new StoreException(Failure.Unknown, "the owned commit returned fewer result sets than it has statements");
                first = false;
                var (rows, got) = await dialect.ReadAsync(data, kind, count, cancellationToken);
                if (kind == Expect.Fence) now = got.Count > 0 ? got[0] : 0;
                if (rows != count && (kind != Expect.Fence || !FenceIgnoresCount) && kind != Expect.Skip) { landed = false; break; }      // a count that did not match: not landed, whatever the later statements say
                held |= kind == Expect.Fence;
                if (kind == Expect.Seq) seqs.AddRange(got);
            }
            if (landed) while (await data.NextResultAsync(cancellationToken)) { }
        }
        catch (Exception e) when (dialect.NotLanded(e)) { (landed, held) = (false, dialect.FenceHeldAfter(e) ?? held); }
        finally
        {
            // Not landed: the rest of the batch is of no interest, and an error a later statement raised (a stale owner's
            // key violation) must not turn "not landed" into a failure. The transaction is rolled back by its disposal.
            if (reader is not null)
                try { await reader.DisposeAsync(); }
                catch (System.Data.Common.DbException) when (!landed) { }
        }
        return new(landed, held, now, seqs);
    }

    // ---- the set operations over an owned set of virtual partitions, each one statement --------------

    public bool OwnedSetsAvailable => true;

    private static string List(IEnumerable<int> ids) => string.Join(", ", ids);

    /// <summary>A take of a set: one statement, each row decided as the one-partition take decides it; the death count as that take's.</summary>
    public async ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        if (partitions.Count == 0) return new([], 0);
        var taken = await TakeInTransactionAsync(lease, cancellationToken, async (db, abort, token) =>
        {
            var ids = List(partitions.Distinct().Order());
            // The node lease: the owners' node records read first, then this node's own written, then the rows below.
            var expired = await ReadAndRenewAsync(db, NodeReadInUpdate ? null : ids, node, lease, abort, token);
            var free = NodeReadInUpdate ? $"""NOT EXISTS (SELECT 1 FROM "elsa_engine_node" n WHERE n."Id" = "elsa_engine_partition"."Owner" AND n."LeaseUntil" >= {Database.Clock})"""     // MUTATION
                : expired.Count == 0 ? "1 = 0" : $"\"Owner\" IN ({string.Join(", ", expired.Select((_, i) => $"{{{i + 1}}}"))})";
            // MySQL assigns from left to right, so the old owner is read before it is replaced.
            var rows = await TakePartitionsAsync(db, ids, $$""" "Died" = {{Database.HadOtherOwner}}, "Owner" = {0}, "Epoch" = "Epoch" + 1""",
                $$"""("Owner" IS NULL OR "Owner" = {0} OR {{free}})""", [node, .. expired], token);
            // Taken from another owner, so its lease had expired.
            await CountDeathsAsync(db, rows.Where(row => row.Died), token);
            return rows;
        });
        return new([.. taken.OrderBy(row => row.Id).Select(row => new PartitionFence(row.Id, row.Epoch, row.Position))], taken.Count > 0 ? taken.Min(row => row.Now) : 0);
    }

    /// <summary>
    /// A take after a reset, only if this node still holds the row at <paramref name="epoch"/>: one conditional UPDATE on
    /// owner and epoch that bumps the epoch, renews the lease and keeps the position. No death: no attempt is counted.
    /// </summary>
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, CancellationToken cancellationToken = default) =>
        RetakeAsync(partition, node, epoch, lease, countDeaths: false, cancellationToken);

    /// <summary>
    /// The retake in one transaction: under the node lease the taker's record is written first, also when the retake is
    /// refused; with <paramref name="countDeaths"/> (#4837, a pending partition) a successful retake adds one attempt to
    /// every unfinished message on trial at the previous epoch, as a take from an expired owner does.
    /// </summary>
    public async ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default)
    {
        var taken = await TakeInTransactionAsync(lease, cancellationToken, async (db, abort, token) =>
        {
            await ReadAndRenewAsync(db, null, node, lease, abort, token);
            var rows = await TakePartitionsAsync(db, List([partition]), """ "Epoch" = "Epoch" + 1""", """ "Owner" = {0} AND "Epoch" = {1}""", [node, epoch], token);
            if (countDeaths) await CountDeathsAsync(db, rows, token);
            return rows;
        });
        return taken is [var row] ? new Lease(row.Epoch, row.Position, row.Now) : null;
    }

    private Task<List<EngineDialect.TakenPartition>> TakePartitionsAsync(EngineDb db, string ids, string set, string where, object[] values, CancellationToken token) =>
        db.Database.SqlQueryRaw<EngineDialect.TakenPartition>(Database.Sql(Database.TakePartitions(ids, set, where)), values).ToListAsync(token);

    /// <summary>One more attempt for every unfinished message that the last owner of <paramref name="taken"/> had on trial.</summary>
    private async Task CountDeathsAsync(EngineDb db, IEnumerable<EngineDialect.TakenPartition> taken, CancellationToken token)
    {
        var trials = taken.Select(row => (row.Id, row.Epoch - 1)).ToArray();
        if (trials.Length == 0) return;
        await db.Database.ExecuteSqlRawAsync(Database.Sql($"""
            UPDATE "elsa_engine_message" SET "Attempts" = "Attempts" + 1
            WHERE "Done" = {Database.Commit.False} AND ({Database.IsOneOf("\"Partition\"", "\"Trial\"", trials)})
            """), token);
    }

    /// <summary>A release of a set: one statement frees each row still at its epoch; the kept rows are not written.</summary>
    public async ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default)
    {
        if (owned.Count == 0) return;
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(Database.Sql(Database.UpdatePartitions(List(owned.Select(fence => fence.Partition).Distinct().Order()),
            """ "Owner" = NULL""", Database.IsOneOf("\"elsa_engine_partition\".\"Id\"", "\"Epoch\"", owned.Select(fence => (fence.Partition, fence.Epoch))))), cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
    }
}
