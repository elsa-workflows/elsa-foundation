using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kernel.EntityFramework;

/// <summary>
/// The owned commit (round 5 B, COMMIT-SQL.md): the whole commit edge as the store's own statements, in one command per
/// round trip, through EF's connection and transaction. EF keeps the schema, the migrations and the cold paths. The
/// semantics are <see cref="EfStore.CommitOnceAsync"/>'s: the fence first (checked as its own round trip, or the first
/// statement of the batch), then every row of the batch with its affected-row count checked, then the set-based
/// deletes; subscriptions are idempotent statements, so FINDINGS 25.2's careful retry has no work here. Rows of one kind
/// are written as one multi-row statement (inserts of instances, journal rows and messages; deletes and marks of
/// messages by key), so a flush of n instances is a handful of statements, not 3n.
/// </summary>
public sealed partial class EfStore
{
    /// <summary>Which code writes the commit; null takes the engine's default: owned where the engine has a dialect.</summary>
    public CommitSql? CommitSql { get; init; }

    /// <summary>MUTATION, for the fence pins: the owned fence does not compare its matched rows with the rows it fenced.</summary>
    public bool FenceIgnoresCount { get; init; }

    /// <summary>MUTATION, for the lock-order case (K1): the k fence rows are locked in the batch's own order, not in ascending partition id.</summary>
    public bool UnorderedFenceLocks { get; init; }

    /// <summary>The store's own refusal of a mark, consume or done outside an owned batch's fenced set, after the transaction rolled back.</summary>
    private sealed class OutsideFencedSet(string message) : Exception(message);

    private CommitDialect? Dialect => field ??= ValuesRowsFor(PgCommitDialect.For(Engine, postgres));

    /// <summary>For measurement: row sets of up to this many rows are a VALUES list, larger ones JSON (CommitDialect.ValuesRows); null: the engine's default.</summary>
    internal int? ValuesRows { get; init; }

    private CommitDialect ValuesRowsFor(CommitDialect dialect)
    {
        if (ValuesRows is { } rows) dialect.ValuesRows = rows;
        return dialect;
    }

    /// <summary>True when this store writes its commits with its own SQL rather than EF's SaveChanges.</summary>
    public bool OwnedCommit => (CommitSql ?? (Dialect is null ? Kernel.EntityFramework.CommitSql.EntityFramework : Kernel.EntityFramework.CommitSql.Owned)) == Kernel.EntityFramework.CommitSql.Owned;

    private CommitDialect RequireDialect() => Dialect ?? throw new NotSupportedException("This engine has no owned commit dialect yet; use CommitSql.EntityFramework.");

    // The commit's own transaction, opened and pinned before the batch was prepared, so the preparation reads and the
    // commit share one pinned transaction.
    // Release ends the transaction if it is still open and gives its connection back. A commit that fails or does not
    // land calls it before the failure is handled, because that handling reads the fence on another connection.
    private sealed record PinnedCommit(DbTransaction Transaction, uint? Marker, Func<ValueTask> Release);

    private async Task<Committed> CommitOwnedAsync(CommitBatch batch, Dictionary<(string Key, string Instance, string Wait), bool> waits, long sentAt, QualifiedRootCheckpoint? root, CancellationToken cancellationToken, DbTransaction? borrowed = null,
        PinnedCommit? pinned = null, MySqlSessionAbort? abort = null)
    {
        var dialect = RequireDialect();
        await using var lifetime = new MySqlSessionAbort.Context(create(), abort);
        var db = lifetime.Database;
        // Borrowed: another store owns the transaction and commits it. Pinned: this store opened and pinned it for the
        // batch's preparation reads, and this commit continues in it and commits it.
        var joined = borrowed ?? pinned?.Transaction;
        if (joined is not null)
            db.Database.SetDbConnection(joined.Connection ?? throw new InvalidOperationException("The shared transaction has no connection."));
        if (root is not null) await CheckRootBeforeWriteAsync(root, db, cancellationToken);
        RequireOrdinaryJournals(db, batch, root);
        db.Database.AutoSavepointsEnabled = false;
        // An already-open connection can have a caller's active reader, which prevents unregistering a temporary function.
        var formatFunction = db.Database.IsSqlite() && !db.UsesSqliteShippedInstall &&
            db.RequiredFormat == StoreFormat.Current &&
            db.Database.GetDbConnection() is SqliteConnection { State: ConnectionState.Closed } connection
            ? SqliteOwnedFormat.NameFor(connection) : null;
        await using var cover = abort is null ? null : await abort.CoverAsync(db, cancellationToken);
        await using var transaction = joined is null
            ? await (Engine?.BeginAsync(db, cancellationToken) ?? db.Database.BeginTransactionAsync(cancellationToken))
            : await db.Database.UseTransactionAsync(joined, cancellationToken)
                ?? throw new InvalidOperationException("The actor store could not join the shared transaction.");
        if (formatFunction is null) await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        long? checkedMarkTime = null;
        uint? marker = null;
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
        else if (pinned is not null)
            marker = db.RootCommitMarker = pinned.Marker;
        else if (db.Database.IsNpgsql() && (db.UsesRootParkOpening || root is not null && db.UsesRootRetirement))
            marker = await PinRootNamespaceForCommitAsync(db, batch, cancellationToken, sharedInline: borrowed is not null);
        if (db.UsesRootScheduleInventory && root is RootCheckpoints qualifiedRoots) root = qualifiedRoots.BindRefusalSource(marker);
        (batch, root, var retentionRefusals) = await BindRetentionPoliciesAsync(db, batch, root, marker, cancellationToken);
        var publications = (root as RootCheckpoints)?.Publications;
        var keeping = db.UsesRootPublicEventStarts && root is RootCheckpoints
            ? batch.Turns.Where(turn => !turn.Unsubscribe).SelectMany(turn => turn.Subscribed)
                .DistinctBy(wait => (wait.Key, wait.Instance, wait.Wait))
                .Where(wait => wait.FoundationKeepsEvents && waits[(wait.Key, wait.Instance, wait.Wait)]).ToArray()
            : [];
        Func<FormattableString, FormattableString>? bindEventSource = null;
        if (postgres && (publications is { Count: > 0 } || keeping.Length != 0))
            bindEventSource = await PostgresRootAdmission.PinAuthoredEventSourceAsync(db, marker, cancellationToken);
        if (postgres && db.UsesRootLiveEventWaits && (waits.Count != 0 || publications is { Count: > 0 }))
        {
            var keys = waits.Keys.Select(wait => wait.Key);
            if (publications is { Count: > 0 }) keys = keys.Concat(publications.Select(publication => publication.Event.Key));
            await RootAdmissionStatements.For(db).LockKeysAsync(db, keys.Distinct(StringComparer.Ordinal).ToArray(), cancellationToken);
        }
        IReadOnlyList<SubscriptionRow> newKeeping = keeping.Length == 0 ? [] :
            await RootPublicEventLiveWaits.NewAsync(db, keeping, bindEventSource, cancellationToken);
        if (root is RootPublicationCheckpoint eventCheckpoint)
            await eventCheckpoint.PrepareAsync(db, marker, cancellationToken);
        var commands = new List<OwnedCommand>();
        var c = new OwnedCommand(dialect, db.Model) { HasFence = checkedMarkTime is null };
        if (formatFunction is not null) c.Statement(SqliteOwnedFormat.Check(formatFunction), Expect.Skip);
        var window = batch.Window;
        if (abort is not null) c.Statement("SET " + MySqlSessionAbort.IdleLimit(batch.Lease));       // in the fence's own round trip
        // The fence is the first write (E9: the partition rows are locked first, k of them in ascending partition id).
        // The checked mode sends other writes after the fence holds. The in-batch mode sends them with the fence.
        var fences = Fenced(batch);
        if (c.HasFence) dialect.Fence(c, fences, window, Unfenced, FenceIgnoresCount);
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
        int Home(string instance) => owned ? StoreBatchRules.AddressPartition(instance) ?? batch.Partition : batch.Partition;
        if (!FenceInBatch && c.HasFence) { commands.Add(c); c = new OwnedCommand(dialect, db.Model); }

        var exact = Engine is SqlServerEngine or MySqlEngine;      // keys carry IssuedWire
        var rows = new RowGroups(dialect, db.Model, exact)
        {
            KeepsTenantRuns = KeepsTenantRuns(db),
            SequencedJournal = db.UsesRootSequencedJournal ? WorkflowHistoryStatements.For(db) : null,
            Playback = db.UsesRootPlayback ? db.UsesRootPlaybackDescendants ? 2 : 1 : 0
        };

        // Every row goes to its group (RowGroups: the order, and one statement over one row set per group), written to the
        // command when the batch is gathered.
        // The key of a message row as MailKey spells it for this engine; a key with an event match is in a set of its own.
        var marked = false;
        void Keyed(RowGroups.Kind kind, InboxKey id, bool inSet = true)
        {
            var key = MailKey(id);
            marked |= inSet && owned;
            object?[] k = exact ? [key.Id, key.InboxScope, key.IssuedWire] : [key.Id, key.InboxScope];
            if (key.EventMatch is null) rows.Add(kind, k);
            else rows.AddMatched(kind, [.. k, key.EventMatch]);
        }

        foreach (var turn in batch.Turns)
        {
            var home = batch.PartitionOf(turn);
            if (turn.Delete && turn.Row is not { Retired: true })
                rows.Add(RowGroups.Kind.InstanceDelete, turn.Instance, turn.Expected!.Value);
            if (turn.Row is { } row)
            {
                var alias = turn.Instance != row.Id ? turn.Instance : null;     // a provider-equal spelling: both must name the stored row (AliasUpdateGuard)
                object?[] values = [row.Id, home, row.Model, row.Definition, row.Status, StoredState.Encode(row), row.Jobs, row.CustomHandles, row.Revision,
                    row.Parent, row.Fault, row.History, row.Suspended, row.Children, row.StateVersion, turn.Expected is null ? false : row.Retired, row.NextJobGeneration];
                if (turn.Expected is not { } expected)
                {
                    rows.Add(RowGroups.Kind.InstanceInsert, values);
                    if (alias is not null) rows.Add(RowGroups.Kind.AliasCheck, row.Id, alias);
                }
                else rows.Add(RowGroups.Kind.InstanceUpdate, [.. values, alias, expected]);
            }
            foreach (var key in turn.Consumed) Keyed(RowGroups.Kind.MessageConsume, key);
            foreach (var key in turn.Done) Keyed(RowGroups.Kind.MessageDone, key);
            foreach (var key in turn.Held ?? []) Keyed(RowGroups.Kind.MessageHeld, key, inSet: false);      // its turn ran: no longer on trial
            foreach (var message in turn.Sent)
            {
                var m = ToEntity(message, batch.HandsOver(message) && epochs.TryGetValue(message.Target.Partition, out var mine) ? mine : 0, 0);
                rows.Add(RowGroups.Kind.MessageInsert, [m.InboxScope, m.Id, m.Partition, m.Target, m.Kind, m.Payload, m.Sender, m.Start, m.Due, m.Seen, 0, 0L,
                    m.KeepUntil, false, m.ReplyTo, m.JobGeneration, m.EventMatch, .. exact ? [m.IssuedWire] : Array.Empty<object?>()]);
            }
            if (turn.Journal is not null)
            {
                var position = ++next[home];
                if (root?.WritesJournal(turn.Instance) != true)
                    rows.Add(RowGroups.Kind.JournalInsert, home, position, turn.Instance, turn.Delete ? -1 : root?.RevisionFor(turn.Instance) ?? turn.Row?.Revision ?? 0, turn.Journal,
                        rows.SequencedJournal is null ? 0L : SequencedJournalEntryCount(turn.Journal));
            }
            // Merge with round 3: the set-based deletes of a terminate and a delete, written last (E1, E9: nothing before the fence held).
            if (turn.Unsubscribe) rows.Add(RowGroups.Kind.UnsubscribeAll, turn.Instance);
            if (turn.Delete) rows.Add(RowGroups.Kind.JournalDelete, home, turn.Instance);
        }
        // FINDINGS 25.2 (M6): a wait that is there stays one wait; removing one that is not there changes nothing. Written once each, however often named.
        // Grouped, or in batch order where two spellings may name one row (CommitDialect.Waits).
        var inOrder = dialect.Waits == WaitOrder.Loop || dialect.Waits == WaitOrder.InOrderWhenMixed && waits.Values.Distinct().Count() > 1;
        foreach (var ((key, instance, wait), there) in waits)
            if (inOrder) rows.Add(RowGroups.Kind.Wait, there, key, instance, wait, Home(instance));
            else rows.Add(there ? RowGroups.Kind.Subscribe : RowGroups.Kind.Unsubscribe, key, instance, wait, Home(instance));
        foreach (var key in batch.Seen) Keyed(RowGroups.Kind.MessageSeen, key);
        foreach (var key in batch.Trial) Keyed(RowGroups.Kind.MessageTrial, key);
        rows.Flush(c, Bound, MarkEpoch);
        if (c.Text.Length > 0) commands.Add(c);

        var (now, seqs) = (checkedMarkTime ?? 0L, new List<long>());
        foreach (var command in commands)
        {
            Ran result;
            using (var sqliteFormat = formatFunction is not null && command.HasFence ? new SqliteOwnedFormat(db, formatFunction) : null)
                result = await RunAsync(db, dialect, command, cancellationToken, sqliteFormat);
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
        if (batch.ClearJobTrials.Count != 0 && !await ClearJobTrialsAsync(db, batch, cancellationToken))
            return new Committed(false, 0, []);
        if (root is not null && !await root.BindCheckpointAsync(db, cancellationToken)) return new Committed(false, 0, []);
        if (db.UsesRootWorkerAssignments && !await BindWorkerJobChangesAsync(db, root, batch.Turns, cancellationToken))
            return new Committed(false, 0, []);
        if (newKeeping.Count != 0)
            await RootPublicEventLiveWaits.CaptureAsync(db, newKeeping, now, bindEventSource, cancellationToken);
        if (publications is { Count: > 0 })
        {
            if (db.UsesRootPagedPublicEvents)
            {
                var bridgeTenant = db.UsesAuthoredStandaloneEvents
                    ? await RootAuthoredStandaloneEvents.ReadTenantAsync(db, bindEventSource, cancellationToken)
                    : null;
                var authorities = FoundationMetadataLimits.MaxTurnSends;
                long authorityBytes = FoundationMetadataLimits.MessageContentBytes;
                foreach (var publication in publications)
                {
                    var ticket = RootPublicEventTicket.Authored(publication.Event, publication.Ticket, now);
                    var staged = await RootEventStarts.StageMatchesAsync(db, publication.Event.FoundationTenant!, ticket, authorities,
                        authorityBytes, bindEventSource, cancellationToken);
                    authorities -= staged.Count;
                    authorityBytes -= staged.Bytes;
                    await ticket.EnqueueAsync(db, bindEventSource, cancellationToken);
                    if (bridgeTenant is not null)
                        await RootAuthoredStandaloneEvents.CaptureAsync(db, publication.Root, ticket, bridgeTenant, bindEventSource, cancellationToken);
                }
            }
            else
                await RootEventAdmission.PublishAuthoredAsync(db, publications.Select(publication => publication.Event).ToArray(),
                    now, bindEventSource, cancellationToken);
        }
        if (PastCommitStep(sentAt, batch) || abort?.TryCommit(batch.Lease) == false) return new Committed(false, 0, []);      // disposing the transaction rolls it back, or the caller that pinned it does
        if (borrowed is null) await transaction.CommitAsync(cancellationToken);
        return new Committed(true, now, seqs)
        {
            RetiredReplies = db.RetiredReplies ?? [], RetentionRefusals = retentionRefusals, InboxWrites = db.InboxWrites
        };
    }

    /// <summary>
    /// The fence alone, for k rows, as a transaction of its own: positions move where every
    /// (Id, Epoch, Position) is what the owner believes; one row that does not match refuses the whole statement. Returns
    /// database time, or null when refused. The probe <c>x fence</c> runs it; the Worker refactor to range ownership
    /// (PARTITIONS.md) is its consumer.
    /// </summary>
    public async ValueTask<long?> FenceAsync(IReadOnlyList<FenceRow> rows, CancellationToken cancellationToken = default)
    {
        var dialect = RequireDialect();
        await using var db = create();
        await using var transaction = await (Engine?.BeginAsync(db, cancellationToken) ?? db.Database.BeginTransactionAsync(cancellationToken));
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var c = new OwnedCommand(dialect, db.Model) { HasFence = true };
        dialect.Fence(c, rows.OrderBy(r => r.Id).ToArray(), null, Unfenced, FenceIgnoresCount);
        var result = await RunAsync(db, dialect, c, cancellationToken);
        if (!result.Landed) return null;
        await transaction.CommitAsync(cancellationToken);
        return result.Now;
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
    private async Task<bool> OutsideAsync(KernelDb db, CommitBatch batch, IEnumerable<int> fenced, CancellationToken cancellationToken)
    {
        var exact = Engine is SqlServerEngine or MySqlEngine;
        var keys = batch.Seen.Concat(batch.Trial).Concat(batch.Turns.SelectMany(t => t.Consumed.Concat(t.Done))).Select(k => MailKey(k)).ToList();
        foreach (var chunk in keys.Chunk(300))
        {
            var (match, values) = (new List<string>(), new List<object>());
            foreach (var key in chunk)
            {
                var at = values.Count;
                match.Add(exact ? $$"""("Id" = {{{at}}} AND "InboxScope" = {{{at + 1}}} AND "IssuedWire" = {{{at + 2}}})""" : $$"""("Id" = {{{at}}} AND "InboxScope" = {{{at + 1}}})""");
                values.AddRange(exact ? [key.Id, key.InboxScope, key.IssuedWire] : [key.Id, key.InboxScope]);
            }
            var sql = Q($"""SELECT {(Engine is SqlServerEngine ? "COUNT_BIG(*)" : "COUNT(*)")} AS "Value" FROM "Messages" WHERE "Partition" NOT IN ({string.Join(", ", fenced)}) AND ({string.Join(" OR ", match)})""");
            if ((await db.Database.SqlQueryRaw<long>(sql, [.. values]).ToListAsync(cancellationToken))[0] > 0) return true;
        }
        return false;
    }

    /// <summary>What one command said: landed, or not; and whether the fence had held when it did not (a later count failed).</summary>
    private readonly record struct Ran(bool Landed, bool FenceHeld, long Now, List<long> Seqs);

    /// <summary>Runs one command and reads its result sets in order. Not landed when a count did not match.</summary>
    private async Task<Ran> RunAsync(KernelDb db, CommitDialect dialect, OwnedCommand command, CancellationToken cancellationToken,
        SqliteOwnedFormat? sqliteFormat = null)
    {
        var (text, parameters) = command.Render(dialect.Prelude);
        var builder = db.GetService<IRelationalCommandBuilderFactory>().Create().Append(text);
        var values = new Dictionary<string, object?>();
        foreach (var (name, value, mapping) in parameters)
        {
            builder.AddParameter(name, name, mapping, value is null);
            values[name] = value;
        }
        var (now, seqs, landed, held) = (0L, new List<long>(), true, !command.HasFence);
        RelationalDataReader? reader = null;
        try
        {
            reader = await builder.Build().ExecuteReaderAsync(
                new RelationalCommandParameterObject(db.GetService<IRelationalConnection>(), values, null, db, db.GetService<IRelationalCommandDiagnosticsLogger>()), cancellationToken);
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
        catch (SqliteException) when (sqliteFormat?.Refusal is not null)
        {
            landed = false;
            throw sqliteFormat.Refusal;
        }
        catch (SqliteException error) when (sqliteFormat is not null && MissingVersionTable(error))
        {
            landed = false;
            throw new StoreFormatException("The kernel store version marker table is missing.", error);
        }
        catch (Exception e) when (dialect.NotLanded(e)) { (landed, held) = (false, dialect.FenceHeldAfter(e) ?? held); }
        finally
        {
            // Not landed: the rest of the batch is of no interest, and an error a later statement raised (E1: a stale owner's
            // key violation) must not turn "not landed" into a failure. The transaction is rolled back by its disposal.
            if (reader is not null)
                try { await reader.DisposeAsync(); }
                catch (System.Data.Common.DbException) when (!landed) { }
        }
        return new(landed, held, now, seqs);
    }

    private sealed class SqliteOwnedFormat : IDisposable
    {
        // Microsoft.Data.Sqlite keeps a registration entry even after removing a function, so one name is reused on every
        // connection. It is random once per process: a caller's own function on a borrowed connection cannot have it, and
        // the commit's text, which names it, stays the same from one commit to the next.
        private static readonly string ProcessName = $"kernel_require_owned_format_{Guid.NewGuid():N}";

        internal static string NameFor(SqliteConnection connection) => ProcessName;

        internal static string Check(string function) => $"""
            SELECT {function}(COUNT(*), MIN("StoreSchema"), MIN("MessageProtocol"), MIN("JournalCodec"))
            FROM "KernelStoreVersions" WHERE "Id" = {StoreVersionEntity.MarkerId}
            """;

        private readonly SqliteConnection connection;
        private readonly string function;
        internal Exception? Refusal { get; private set; }

        internal SqliteOwnedFormat(KernelDb db, string function)
        {
            this.function = function;
            connection = (SqliteConnection)db.Database.GetDbConnection();
            // The in-batch check aborts inside SQLite before the driver can step the fence or a later write.
            connection.CreateFunction<long, int?, int?, int?, int>(function, (count, schema, protocol, codec) =>
            {
                if (count > 1)
                {
                    Refusal = new InvalidOperationException("The kernel store contains more than one version marker.");
                    throw Refusal;
                }
                try { RequireSnapshotFormat(db, schema, protocol, codec, definitionStamp: null); }
                catch (StoreFormatException refusal)
                {
                    Refusal = refusal;
                    throw;
                }
                return 1;
            });
        }

        public void Dispose() => connection.CreateFunction<long, int?, int?, int?, int>(function, null);
    }

    // ---- K1: the set operations over an owned set of virtual partitions, each one statement (PARTITIONS.md) --------------

    /// <summary>Owned sets need the owned commit, which fences k rows; EF's SaveChanges path fences one partition per commit.</summary>
    public bool OwnedSetsAvailable => OwnedCommit;

    private sealed class SetRow
    {
        public int Id { get; set; }
        public string? Owner { get; set; }
        public long Epoch { get; set; }
        public long Position { get; set; }
        public long Now { get; set; }
        public bool Died { get; set; }
    }

    private const string Pid = "\"Partitions\".\"Id\"";
    private static string List(IEnumerable<int> ids) => string.Join(", ", ids);
    private static string EpochOf(IEnumerable<PartitionFence> fences, string column) =>
        $"CASE {column} {string.Join(" ", fences.Select(f => FormattableString.Invariant($"WHEN {f.Partition} THEN {f.Epoch}")))} END";

    /// <summary>
    /// PostgreSQL: a locking read in ascending id that the statement's update joins, so the k rows are locked in ascending
    /// partition id (LockRows above Sort); a plain UPDATE over an id list may visit them in heap order. SQL Server and MySQL
    /// read an IN list over the clustered key in ascending order; SQLite has one writer.
    /// </summary>
    private static string Locked(string ids) => $"""WITH l AS (SELECT "Id" FROM "Partitions" WHERE "Id" IN ({ids}) ORDER BY "Id" FOR UPDATE) """;

    /// <summary>A take of a set: one statement, each row decided as the one-partition take decides it; the death count as that take's.</summary>
    public async ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        await using var caller = ProtectMySqlCaller(cancellationToken);
        using var abort = EndTakeAfter(lease, caller?.Token ?? cancellationToken);
        try { return await TakeSetAsync(partitions, node, lease, abort, caller?.Token ?? cancellationToken); }
        catch (Exception error) when (caller is { CallerCancelled: true })
        {
            throw await caller.CallerExceptionAsync(error);
        }
        catch (Exception e) when (abort is { Aborted: true } && e is not StoreException) { throw EndedTake(abort, e); }
        catch (Exception e) when (TransientTake(e) is { } transient) { throw transient; }
    }

    private async ValueTask<OwnedLease> TakeSetAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, MySqlSessionAbort? abort, CancellationToken cancellationToken)
    {
        if (partitions.Count == 0) return new([], 0);
        var ids = List(partitions.Distinct().Order());
        await using var lifetime = new MySqlSessionAbort.Context(create(), abort);
        var db = lifetime.Database;
        await using var cover = abort is null ? null : await abort.CoverAsync(db, cancellationToken);
        var begun = await BeginNodeTakeAsync(db, lease, cancellationToken);
        await using var transaction = begun.Transaction;
        await using var reset = begun.Reset;       // disposed before the transaction, on its open connection
        // The node lease (K1b): the owners' node records read first, then this node's own written, then the rows below.
        var expired = await ReadAndRenewAsync(db, NodeReadInUpdate ? null : ids, node, lease, abort, cancellationToken);
        var take = """ "Owner" = {0}, "Epoch" = "Epoch" + 1""";
        var free = NodeReadInUpdate ? $"""("Owner" IS NULL OR "Owner" = {"{0}"} OR NOT EXISTS (SELECT 1 FROM "Nodes" n WHERE n."Id" = "Partitions"."Owner" AND n."LeaseUntil" >= {Now}))"""     // MUTATION
            : $"""("Owner" IS NULL OR "Owner" = {"{0}"}{(expired.Count == 0 ? "" : $" OR \"Owner\" IN ({string.Join(", ", expired.Select((_, i) => $"{{{i + 1}}}"))})")})""";
        object[] parameters = [node, .. expired];
        var died = """("Owner" IS NOT NULL AND "Owner" <> {0})""";
        var sql = Engine switch
        {
            SqlServerEngine => $"""UPDATE "Partitions" SET "Died" = CASE WHEN {died} THEN 1 ELSE 0 END,{take} OUTPUT inserted."Id", inserted."Owner", inserted."Epoch", inserted."Position", {Now} AS "Now", inserted."Died" WHERE "Id" IN ({ids}) AND {free}""",
            // No RETURNING: every row of the set this node owns after the update was taken by it, in this transaction.
            MySqlEngine => Q($"""UPDATE "Partitions" SET "Died" = {died},{take} WHERE "Id" IN ({ids}) AND {free}; SELECT "Id", "Owner", "Epoch", "Position", {Now} AS "Now", "Died" FROM "Partitions" WHERE "Id" IN ({ids}) AND "Owner" = {"{0}"}"""),
            _ when postgres => $"""{Locked(ids)}UPDATE "Partitions" SET "Died" = {died},{take} FROM l WHERE {Pid} = l."Id" AND {free} RETURNING {Pid}, "Owner", "Epoch", "Position", {Now} AS "Now", "Died" """,
            _ => $"""UPDATE "Partitions" SET "Died" = {died},{take} WHERE "Id" IN ({ids}) AND {free} RETURNING "Id", "Owner", "Epoch", "Position", {Now} AS "Now", "Died" """,
        };
        var rows = await db.Database.SqlQueryRaw<SetRow>(sql, parameters).ToListAsync(cancellationToken);
        // Taken from another owner, so its lease had expired: one more attempt for what it had on trial in that partition.
        var dead = rows.Where(row => row.Died).ToArray();
        if (dead.Length > 0)
        {
            // A restored SQLite host can take the full set at once. Use pairs to stay within the expression depth limit.
            var trials = db.Database.IsSqlite()
                ? $"""("Partition", "Trial") IN (VALUES {string.Join(", ", dead.Select(row => FormattableString.Invariant($"({row.Id}, {row.Epoch - 1})")))})"""
                : string.Join(" OR ", dead.Select(row => FormattableString.Invariant($"""("Partition" = {row.Id} AND "Trial" = {row.Epoch - 1})""")));
            await db.Database.ExecuteSqlRawAsync(Q($"""UPDATE "Messages" SET "Attempts" = "Attempts" + 1 WHERE "Done" = {False} AND ({trials})"""),
                cancellationToken);
        }
        if (abort?.TryCommit(lease) == false) throw new OperationCanceledException("The take outlasted the lease before COMMIT.");
        await transaction.CommitAsync(cancellationToken);
        return new([.. rows.OrderBy(r => r.Id).Select(r => new PartitionFence(r.Id, r.Epoch, r.Position))], rows.Count > 0 ? rows.Min(r => r.Now) : 0);
    }

    /// <summary>
    /// A take after a reset, only if this node still holds the row at <paramref name="epoch"/>: one conditional UPDATE on
    /// owner and epoch that bumps the epoch, renews the lease and keeps the position. No death: no attempt is counted.
    /// </summary>
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, CancellationToken cancellationToken = default) =>
        RetakeInTransactionAsync(partition, node, epoch, lease, countDeaths: false, cancellationToken);

    /// <summary>The retake, counting a death on the previous epoch's unfinished trial messages when asked (#4837, a pending partition).</summary>
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default) =>
        RetakeInTransactionAsync(partition, node, epoch, lease, countDeaths, cancellationToken);

    /// <summary>A release of a set: one statement frees each row still at its epoch; the kept rows are not written.</summary>
    public async ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default)
    {
        if (owned.Count == 0) return;
        var ids = List(owned.Select(f => f.Partition).Distinct().Order());
        // SQLite caps the depth of an OR chain at 1,000. A VALUES set retains the fence pairs at the default 1,024 scopes.
        if (!postgres && Engine is null)
        {
            var pairs = string.Join(", ", owned.Select(f => FormattableString.Invariant($"({f.Partition}, {f.Epoch})")));
            await using var sqlite = create();
            await RequireSqliteOperationalFormatAsync(sqlite, cancellationToken);
            await sqlite.Database.ExecuteSqlRawAsync($"""UPDATE "Partitions" SET "Owner" = NULL WHERE ("Id", "Epoch") IN (VALUES {pairs})""", cancellationToken);
            return;
        }
        var mine = string.Join(" OR ", owned.Select(f => FormattableString.Invariant($"""({Pid} = {f.Partition} AND "Epoch" = {f.Epoch})""")));
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(postgres && Engine is null
            ? $"""{Locked(ids)}UPDATE "Partitions" SET "Owner" = NULL FROM l WHERE {Pid} = l."Id" AND ({mine})"""
            : Q($"""UPDATE "Partitions" SET "Owner" = NULL WHERE "Id" IN ({ids}) AND ({mine})"""), cancellationToken);
        if (pinned is not null) await pinned.CommitAsync(cancellationToken);
    }

    /// <summary>One query over an owned set: the one-partition poll with its predicate over the set, each row compared with its own partition's epoch.</summary>
    public async ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default)
    {
        StoreBatchRules.RequireDistinct(owned);
        if (owned.Count == 0) return new([], 0);
        if (_ordinaryRoots?.FixedPartition is not null)
        {
            var fence = owned.Single();
            return await PollAsync(fence.Partition, fence.Epoch, horizon, limit, cancellationToken);
        }
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        return await PollOwnedAsync(db, owned, horizon, limit, cancellationToken);
    }

    private async ValueTask<Polled> PollOwnedAsync(KernelDb db, IReadOnlyCollection<PartitionFence> owned,
        TimeSpan horizon, int limit, CancellationToken cancellationToken)
    {
        var poll = PollSql(db);
        var ordered = owned.OrderBy(f => f.Partition).ToArray();
        // The PostgreSQL set poll takes the owned partitions and their epochs as two array parameters (PostgresRootWorkerStatements.SetPoll),
        // so its text is the same for every owner; the other polls get the set written into their partition predicate.
        var set = PostgresSetPoll(db);
        if (!set)
        {
            var single = Q("""m."Partition" = {0} AND m."Seen" < {1}""");
            if (!poll.Contains(single, StringComparison.Ordinal)) throw new InvalidOperationException("The poll has no partition predicate where the set poll replaces it.");
            poll = poll.Replace(single, Q($"""m."Partition" IN ({List(ordered.Select(f => f.Partition))}) AND m."Seen" < {EpochOf(owned, "m.\"Partition\"")}"""), StringComparison.Ordinal);
        }
        object[] args = set ? [ordered.Select(f => f.Partition).ToArray(), ordered.Select(f => f.Epoch).ToArray()] : [];
        if (SamplesAuthoredCohortWithholding(db))
        {
            var (actors, revisions) = await ReadWithheldCohortsAsync(db, owned, limit, cancellationToken);
            args = RootCohortStatements.For(db).WithDecisions(args, actors, revisions);
        }
        var sql = set
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, poll, "{0}", "{1}", (long)horizon.TotalMilliseconds, limit, "{2}", "{3}")
            : string.Format(System.Globalization.CultureInfo.InvariantCulture, poll, 0, 0, (long)horizon.TotalMilliseconds, limit, "{0}", "{1}");
        if (_ordinaryRoots is { } root)
        {
            await UseGenericPollPlanAsync(db, cancellationToken);
            var result = ToGeneratedPoll(await db.Database.SqlQueryRaw<GeneratedPollRow>(sql, args).ToListAsync(cancellationToken), root, db);
            return await WithRootParkFactsAsync(db, result, cancellationToken);
        }
        return ToPolled(await db.Database.SqlQueryRaw<PollRow>(sql, args).ToListAsync(cancellationToken));
    }
}

/// <summary>
/// The rows a commit has gathered, written when flushed in a fixed order (<see cref="Kind"/>: per table deletes, then
/// updates, then inserts, as EF's SaveChanges ordered them; Instances, then Messages, Journal and Subscriptions). The rows
/// of one kind are one statement over one row set (<see cref="CommitDialect.Set"/>), checked to affect as many rows as the
/// set has where the statement has a count, or, up to the dialect's small-set threshold, plain statements (<see cref="Plain"/>).
/// So a flush of n new instances is three statements, not 3n, the order of turns in the batch does not change the
/// statements, and above the threshold the text does not depend on how many rows each kind has.
/// </summary>
internal sealed class RowGroups(CommitDialect dialect, IModel model, bool exact)
{
    /// <summary>The engine's history statements on a Root store whose profile carries the sequenced journal: its journal rows get their ranges (EfStore.RootSequencedJournal.cs); null otherwise.</summary>
    public WorkflowHistoryStatements? SequencedJournal { get; init; }

    /// <summary>Whether the journal rows' Playback rows are written too (EfStore.RootHistoryWriter.cs): 0 no, 1 Playback, 2 Playback with descendant scopes.</summary>
    public int Playback { get; init; }

    /// <summary>Whether the store holds tenants' runs, which only their checkpoint writer changes (EfStore.KeepsTenantRuns).</summary>
    public bool KeepsTenantRuns { get; init; }

    /// <summary>The journal insert, up to its column list.</summary>
    public const string Journal = """INSERT INTO "Journal" ("Partition", "Position", "Instance", "Revision", "Entries")""";

    /// <summary>The order statements are written in.</summary>
    public enum Kind { InstanceDelete, InstanceUpdate, InstanceInsert, AliasCheck, MessageConsume, MessageDone, MessageHeld, MessageSeen, MessageTrial, MessageInsert, JournalInsert, Subscribe, Unsubscribe, Wait, UnsubscribeAll, JournalDelete }

    private static readonly string[] InstanceColumns = ["Id", "Partition", "Model", "Definition", "Status", "State", "Jobs", "CustomHandles", "Revision", "Parent", "Fault", "History", "Suspended", "Children", "StateVersion", "Retired", "NextJobGeneration"];
    private static readonly string[] MessageColumns = ["InboxScope", "Id", "Partition", "Target", "Kind", "Payload", "Sender", "Start", "Due", "Seen", "Attempts", "Trial", "KeepUntil", "Done", "ReplyTo", "JobGeneration", "EventMatch"];

    // Matched: keys of event deliveries (EventMatch is not null), a set of their own, so each set's predicate is fixed.
    private readonly SortedDictionary<(Kind Kind, bool Matched), List<object?[]>> _rows = [];

    private List<object?[]> Of(Kind kind, bool matched) => _rows.TryGetValue((kind, matched), out var rows) ? rows : _rows[(kind, matched)] = [];

    /// <summary>A row of <paramref name="kind"/>, its values in the order of the kind's columns.</summary>
    public void Add(Kind kind, params object?[] row) => Of(kind, false).Add(row);

    /// <summary>A key of a delete or mark of a message that is an event delivery: its EventMatch is the last value.</summary>
    public void AddMatched(Kind kind, params object?[] row) => Of(kind, true).Add(row);

    private SetColumn C<TEntity>(string column, string? name = null) =>
        new(name ?? column, model.FindEntityType(typeof(TEntity))!.FindProperty(column)!);

    private SetColumn[] Of<TEntity>(IEnumerable<string> columns) => [.. columns.Select(column => C<TEntity>(column))];

    private static string Names(IEnumerable<SetColumn> columns) => string.Join(", ", columns.Select(c => $"\"{c.Name}\""));
    private static string Refs(IEnumerable<SetColumn> columns) => string.Join(", ", columns.Select(c => c.Ref("s")));

    /// <summary>
    /// The stored row an update may replace, as part of its WHERE: a retired run stays retired, only an ended run retires and
    /// it keeps its status, and a live run's job counter never moves backwards. A refused row is a count that does not match.
    /// <see cref="EfStore.Replaces"/> is the same rule for a commit that EF writes.
    /// </summary>
    private string Allowed(string stored, string retired, string status, string counter) =>
        $"""{stored}"Retired" <> {dialect.True}{NoTenant(stored)} AND ({retired} = {dialect.True} AND {stored}"Status" <> {(int)InstanceStatus.Running} AND {stored}"Status" = {status} OR {retired} <> {dialect.True} AND ({stored}"NextJobGeneration" IS NULL OR {stored}"NextJobGeneration" <= {counter}))""";

    private string NoTenant(string stored) => KeepsTenantRuns ? $""" AND {stored}"FoundationReference" IS NULL""" : "";

    /// <summary>Writes everything gathered to <paramref name="c"/>; <paramref name="bound"/> and <paramref name="epoch"/> are an owned set's bound and a mark's epoch.</summary>
    public void Flush(OwnedCommand c, Func<string> bound, Func<string> epoch)
    {
        foreach (var ((kind, matched), rows) in _rows)
        {
            if (Plain(c, kind, matched, rows, bound, epoch)) continue;
            string Source(SetColumn[] columns) => dialect.Set(c, "s", columns, rows);
            // An insert's rows: up to the dialect's VALUES rows a plain VALUES list of exactly the rows, which a database plans
            // and runs for less than a SELECT from a derived table; above it a SELECT from the row set. In send order either way;
            // extra is the store-assigned seq of a row's place (SQLite).
            string InsertRows(SetColumn[] columns, bool ordered, Func<string, string?>? extra = null) => rows.Count <= dialect.ValuesRows
                ? "VALUES " + string.Join(", ", rows.Select((row, r) => "(" + string.Join(", ", columns.Select((column, i) => c.P(column.Column, row[i])))
                    + (extra is null ? "" : ", " + extra((r + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))) + ")"))
                : $"SELECT {Refs(columns)}{(extra is null ? "" : ", " + extra("s.\"ord\""))} FROM {Source(columns)}{(ordered ? " ORDER BY s.\"ord\"" : "")}";
            switch (kind)
            {
                case Kind.InstanceDelete:
                    dialect.Checked(c, dialect.DeleteJoin("Instances", Source([C<InstanceEntity>("Id"), C<InstanceEntity>("Revision")]),
                        $"""t."Id" = s."vId" AND t."Revision" = s."vRevision"{NoTenant("t.")} """), rows.Count);
                    break;
                case Kind.InstanceUpdate:
                {
                    var columns = Of<InstanceEntity>(InstanceColumns);
                    var source = Source([.. columns, C<InstanceEntity>("Id", "Actor"), C<InstanceEntity>("Revision", "Expected")]);
                    dialect.Checked(c, dialect.UpdateJoin("Instances", [.. columns.Skip(1).Select(column => (column.Name, column.Ref("s")))], source,
                        $"""t."Id" = s."vId" AND (s."vActor" IS NULL OR t."Id" = s."vActor") AND t."Revision" = s."vExpected" AND {Allowed("t.", "s.\"vRetired\"", "s.\"vStatus\"", "s.\"vNextJobGeneration\"")}"""), rows.Count);
                    break;
                }
                case Kind.InstanceInsert:
                {
                    var columns = Of<InstanceEntity>(InstanceColumns);
                    dialect.Checked(c, $"""INSERT INTO "Instances" ({Names(columns)}) {InsertRows(columns, ordered: false)}""", rows.Count);
                    break;
                }
                case Kind.AliasCheck:
                    dialect.AliasCheck(c, Source([C<InstanceEntity>("Id", "Row"), C<InstanceEntity>("Id", "Actor")]), rows.Count);
                    break;
                case Kind.MessageInsert:
                {
                    var columns = Of<MessageEntity>(exact ? [.. MessageColumns, "IssuedWire"] : MessageColumns);
                    var seq = dialect.Seq("s.\"ord\"") is not null;
                    var keys = Of<MessageEntity>(exact ? ["Id", "InboxScope", "IssuedWire"] : ["Id", "InboxScope"]);
                    var at = keys.Select(key => Array.FindIndex(columns, column => column.Name == key.Name)).ToArray();
                    dialect.InsertMessages(c, Names(columns) + (seq ? ", \"Seq\"" : ""), InsertRows(columns, ordered: true, seq ? dialect.Seq : null),
                        () => dialect.Set(c, "s", keys, [.. rows.Select(row => at.Select(i => row[i]).ToArray())]), Key("t"), rows.Count);
                    break;
                }
                case Kind.JournalInsert:
                {
                    var columns = Of<JournalEntity>(["Partition", "Position", "Instance", "Revision", "Entries"]);
                    // In send order: a journal row of an actor follows its earlier ones.
                    dialect.Checked(c, $"{Journal} {InsertRows(columns, ordered: true)}", rows.Count);
                    // Then their sequenced journal ranges, from the entry counts the host counted (row value 5).
                    if (SequencedJournal is { } statements)
                    {
                        SetColumn[] ranges = [C<JournalEntity>("Partition"), C<JournalEntity>("Position"), C<JournalEntity>("Revision", "Count")];
                        dialect.Free(c, statements.JournalRanges(dialect.Set(c, "r", ranges, [.. rows.Select(row => new[] { row[0], row[1], row[5] })])));
                        if (Playback > 0) WritePlayback(c, rows, statements);
                    }
                    break;
                }
                case Kind.Subscribe:
                    dialect.Free(c, dialect.SubscribeIfAbsent(Source(Of<SubscriptionEntity>(["Key", "Instance", "Wait", "Partition"]))));
                    break;
                case Kind.Unsubscribe:
                    dialect.Free(c, dialect.DeleteJoin("Subscriptions", Source(Of<SubscriptionEntity>(["Key", "Instance", "Wait", "Partition"])),
                        """t."Key" = s."vKey" AND t."Instance" = s."vInstance" AND t."Wait" = s."vWait" AND t."Partition" = s."vPartition" """));
                    break;
                case Kind.Wait:
                {
                    // Waits in batch order (CommitDialect.Waits): a server-side loop, or one statement per wait.
                    var columns = Of<SubscriptionEntity>(["Key", "Instance", "Wait", "Partition"]);
                    if (dialect.Waits == WaitOrder.Loop) dialect.WaitLoop(c, [C<MessageEntity>("Done", "There"), .. columns], rows);
                    else
                        foreach (var row in rows)
                        {
                            var one = dialect.Set(c, "s", columns, [row[1..]]);
                            dialect.Free(c, (bool)row[0]! ? dialect.SubscribeIfAbsent(one) : dialect.DeleteJoin("Subscriptions", one,
                                """t."Key" = s."vKey" AND t."Instance" = s."vInstance" AND t."Wait" = s."vWait" AND t."Partition" = s."vPartition" """));
                        }
                    break;
                }
                case Kind.UnsubscribeAll:
                    dialect.Free(c, dialect.DeleteJoin("Subscriptions", Source([C<SubscriptionEntity>("Instance")]), """t."Instance" = s."vInstance" """));
                    break;
                case Kind.JournalDelete:
                    dialect.Free(c, dialect.DeleteJoin("Journal", Source([C<JournalEntity>("Partition"), C<JournalEntity>("Instance")]),
                        """t."Partition" = s."vPartition" AND t."Instance" = s."vInstance" AND t."Revision" > 0"""));
                    break;
                default:
                {
                    // A delete or mark of messages by key: not done, and an event delivery's match where the key has one.
                    var keys = Of<MessageEntity>(exact ? ["Id", "InboxScope", "IssuedWire"] : ["Id", "InboxScope"]);
                    var source = Source(matched ? [.. keys, C<MessageEntity>("EventMatch")] : keys);
                    var on = $"{Key("t")} AND t.\"Done\" = {dialect.False} AND " + (matched ? """t."EventMatch" = s."vEventMatch" """ : """t."EventMatch" IS NULL""")
                        + (kind == Kind.MessageHeld ? "" : bound());
                    dialect.Checked(c, kind switch
                    {
                        Kind.MessageConsume => dialect.DeleteJoin("Messages", source, on),
                        Kind.MessageDone => dialect.UpdateJoin("Messages", [("Done", dialect.True)], source, on),
                        Kind.MessageHeld => dialect.UpdateJoin("Messages", [("Trial", "0")], source, on),
                        Kind.MessageSeen => dialect.UpdateJoin("Messages", [("Seen", epoch())], source, on),
                        _ => dialect.UpdateJoin("Messages", [("Seen", epoch()), ("Trial", epoch())], source, on),
                    }, rows.Count);
                    break;
                }
            }
        }
        _rows.Clear();
    }

    /// <summary>
    /// Up to the dialect's VALUES rows (<see cref="CommitDialect.ValuesRows"/>), a kind's rows are written as plain statements
    /// over parameters, as before row sets: one per row where a row is checked on its own (an instance update or delete) and
    /// the waits in batch order; otherwise one statement with a list of exactly the rows (inserts, message keys, subscribes
    /// and deletes of waits, journal deletes). PostgreSQL and MySQL parse, plan and run these for less than a
    /// join with a derived table; their text depends on the row count only up to the threshold. False: write a row set.
    /// </summary>
    private bool Plain(OwnedCommand c, Kind kind, bool matched, List<object?[]> rows, Func<string> bound, Func<string> epoch)
    {
        if (!dialect.PlainSmallSets || rows.Count > dialect.ValuesRows) return false;
        string P(SetColumn column, object? value) => c.P(column.Column, value);
        string Tuple(SetColumn[] columns, object?[] row, int from = 0) => "(" + string.Join(", ", columns.Select((column, i) => P(column, row[from + i]))) + ")";
        var waitColumns = Of<SubscriptionEntity>(["Key", "Instance", "Wait", "Partition"]);
        string Subscribe(IEnumerable<object?[]> waits, int from) => dialect.SubscribeRows(string.Join(", ", waits.Select(row => Tuple(waitColumns, row, from))));
        string Unsubscribe(IEnumerable<object?[]> waits, int from) =>
            $"""DELETE FROM "Subscriptions" WHERE ("Key", "Instance", "Wait", "Partition") IN {dialect.TupleList(waits.Select(row => Tuple(waitColumns, row, from)))}""";
        switch (kind)
        {
            case Kind.InstanceDelete:
                foreach (var row in rows)
                    dialect.Checked(c, $"""DELETE FROM "Instances" WHERE "Id" = {P(C<InstanceEntity>("Id"), row[0])} AND "Revision" = {P(C<InstanceEntity>("Revision"), row[1])}{NoTenant("")}""", 1);
                return true;
            case Kind.InstanceUpdate:
            {
                var columns = Of<InstanceEntity>(InstanceColumns);
                foreach (var row in rows)
                {
                    var set = string.Join(", ", columns.Skip(1).Select((column, i) => $"\"{column.Name}\" = {P(column, row[i + 1])}"));
                    var alias = P(columns[0], row[columns.Length]);       // a provider-equal spelling (AliasUpdateGuard), or null; one text either way
                    var actor = $" AND ({alias} IS NULL OR \"Id\" = {alias})";
                    string Value(string name) { var i = Array.IndexOf(InstanceColumns, name); return P(columns[i], row[i]); }
                    dialect.Checked(c, $"""UPDATE "Instances" SET {set} WHERE "Id" = {P(columns[0], row[0])}{actor} AND "Revision" = {P(C<InstanceEntity>("Revision"), row[columns.Length + 1])} AND {Allowed("", Value("Retired"), Value("Status"), Value("NextJobGeneration"))}""", 1);
                }
                return true;
            }
            case Kind.InstanceInsert or Kind.MessageInsert or Kind.JournalInsert or Kind.AliasCheck:
                return false;       // the insert's VALUES list (InsertRows) or the alias check's set
            case Kind.Subscribe:
                dialect.Free(c, Subscribe(rows, 0));
                return true;
            case Kind.Unsubscribe:
                dialect.Free(c, Unsubscribe(rows, 0));
                return true;
            case Kind.Wait:
                if (dialect.Waits == WaitOrder.Loop) return false;
                foreach (var row in rows) dialect.Free(c, (bool)row[0]! ? Subscribe([row], 1) : Unsubscribe([row], 1));
                return true;
            case Kind.UnsubscribeAll:
                dialect.Free(c, $"""DELETE FROM "Subscriptions" WHERE "Instance" IN ({string.Join(", ", rows.Select(row => P(C<SubscriptionEntity>("Instance"), row[0])))})""");
                return true;
            case Kind.JournalDelete:
            {
                SetColumn[] columns = [C<JournalEntity>("Partition"), C<JournalEntity>("Instance")];
                dialect.Free(c, $"""DELETE FROM "Journal" WHERE ("Partition", "Instance") IN {dialect.TupleList(rows.Select(row => Tuple(columns, row)))} AND "Revision" > 0""");
                return true;
            }
            default:
            {
                // A delete or mark of messages by key, as in RowGroups' set form: not done, the event delivery's match or none.
                var keys = Of<MessageEntity>(exact ? ["Id", "InboxScope", "IssuedWire"] : ["Id", "InboxScope"]);
                var where = kind == Kind.MessageHeld ? "" : bound();
                string Action() => kind switch
                {
                    Kind.MessageConsume => "DELETE FROM \"Messages\" AS t",
                    Kind.MessageDone => $"UPDATE \"Messages\" AS t SET \"Done\" = {dialect.True}",
                    Kind.MessageHeld => "UPDATE \"Messages\" AS t SET \"Trial\" = 0",
                    Kind.MessageSeen => $"UPDATE \"Messages\" AS t SET \"Seen\" = {epoch()}",
                    _ => $"UPDATE \"Messages\" AS t SET \"Seen\" = {epoch()}, \"Trial\" = {epoch()}",
                };
                // One statement for the kind's keys, checked to touch as many rows as it names, as the row set is: a key named
                // twice falls short of its count. An event delivery's key carries its match in the tuple.
                SetColumn[] tuple = matched ? [.. keys, C<MessageEntity>("EventMatch")] : keys;
                dialect.Checked(c, $"""{Action()} WHERE t."Done" = {dialect.False}{(matched ? "" : " AND t.\"EventMatch\" IS NULL")} AND ({string.Join(", ", tuple.Select(key => $"t.\"{key.Name}\""))}) IN {dialect.TupleList(rows.Select(row => Tuple(tuple, row)))}{where}""", rows.Count);
                return true;
            }
        }
    }

    /// <summary>The Playback rows of the journal rows just appended, classified in the host (EfStore.RootHistoryWriter.cs).</summary>
    private void WritePlayback(OwnedCommand c, List<object?[]> journal, WorkflowHistoryStatements statements)
    {
        var classified = journal.Select(row => statements.ClassifyPlayback((int)row[0]!, (long)row[1]!, (string)row[4]!)).ToArray();
        var candidates = classified.SelectMany(row => row.Candidates).ToArray();
        if (candidates.Length != 0)
        {
            SetColumn[] columns = [C<JournalEntity>("Partition"), C<JournalEntity>("Position"), C<JournalEntity>("Partition", "Slot"),
                C<JournalEntity>("Instance", "Activity"), C<JournalEntity>("Entries", "Observation"), C<JournalEntity>("Instance", "Parent")];
            object?[][] values = [.. candidates.Select(row => new object?[] { row.Partition, row.Position, row.Slot, row.Activity, row.Observation, row.Parent })];
            var source = dialect.Set(c, "f", columns, values);
            dialect.Free(c, EfStore.PlaybackRows(source, bounded: Playback == 2));
            if (Playback == 2) dialect.Free(c, EfStore.PlaybackScopeRowsFromWriter(source));
        }
        var invalid = classified.Where(row => row.Invalid is not null).Select(row => row.Invalid!).ToArray();
        if (invalid.Length != 0)
            dialect.Free(c, EfStore.PlaybackInvalidMarks(dialect.Set(c, "i",
                [C<JournalEntity>("Partition"), C<JournalEntity>("Position"), C<JournalEntity>("Partition", "Slot")],
                [.. invalid.Select(row => new object?[] { row.Partition, row.Position, row.Slot })])));
    }

    /// <summary>A message row <paramref name="alias"/> matched with its set row s by key.</summary>
    private string Key(string alias) => $"{alias}.\"Id\" = s.\"vId\" AND {alias}.\"InboxScope\" = s.\"vInboxScope\""
        + (exact ? $" AND {alias}.\"IssuedWire\" = s.\"vIssuedWire\"" : "");
}
