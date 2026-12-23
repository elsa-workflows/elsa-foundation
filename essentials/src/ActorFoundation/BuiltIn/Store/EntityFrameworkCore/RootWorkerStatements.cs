using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of the root worker for one engine (#6350 step 3): resolving the roots a batch names, marking the
/// inputs a turn has seen, reading an ended root's terminal revision and settling its inputs, and reading a root's pending
/// creator, and the owner poll's and due backlog's engine fragments. A member owns one operation's statements, parameters and
/// result reading. The PostgreSQL ended-root settle is the one every engine takes for a root without children
/// (EfStore.RootWorker.cs).
/// </summary>
internal abstract class RootWorkerStatements
{
    internal static RootWorkerStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootWorkerStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootWorkerStatements.Instance
        : throw new NotSupportedException("The root worker has no statements for this database engine.");

    /// <summary>
    /// The first births of the roots with actor ids <paramref name="actors"/> or references <paramref name="references"/>, in
    /// <paramref name="partition"/> when it is set.
    /// </summary>
    internal abstract Task<List<WorkerRoot>> ReadRootsAsync(KernelDb db, int? partition, string[] actors, string[] references,
        CancellationToken token);

    /// <summary>
    /// Marks the root's pending inputs <paramref name="ids"/> in <paramref name="scope"/> seen at <paramref name="epoch"/>, and
    /// with <paramref name="trial"/> as tried. A pinned PostgreSQL <paramref name="source"/> anchors the write to that physical
    /// inbox. Returns how many it marked.
    /// </summary>
    internal abstract Task<int> MarkAsync(KernelDb db, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        PostgresRootAdmission.PinnedMarkSource? source, CancellationToken token);

    /// <summary>
    /// The terminal revision of the exact unretired root when it has ended under its state family, held until the transaction
    /// ends where the engine locks rows.
    /// </summary>
    internal abstract Task<List<long>> ReadTerminalAsync(KernelDb db, WorkerRoot root, CancellationToken token);

    /// <summary>The first births of the roots that the pairs of <paramref name="tenants"/> and <paramref name="references"/> name.</summary>
    internal abstract Task<List<WorkerRoot>> BindRootsAsync(KernelDb db, string[] tenants, string[] references, CancellationToken token);

    /// <summary>
    /// The first birth of each of <paramref name="actors"/> with its unretired checkpoint, in request order, in
    /// <paramref name="partition"/> when it is set.
    /// </summary>
    internal abstract Task<List<WorkerRootLoad>> LoadRootsAsync(KernelDb db, int? partition, string[] actors, CancellationToken token);

    /// <summary>
    /// The messages a self-issuing worker turn reads its inputs from: the private root inbox where the engine has one, otherwise
    /// the inbox table.
    /// </summary>
    internal abstract IQueryable<MessageEntity> TurnInputs(KernelDb db);

    /// <summary>
    /// Reads the pending creator of the root <paramref name="reference"/> for a worker turn that holds no pinned scope.
    /// </summary>
    internal abstract Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>
    /// Settles an ended root's inputs where the store carries child workflows, and drains its child cascade.
    /// </summary>
    internal abstract Task<bool> SettleEndedRootWithChildrenAsync(KernelDb db, TerminalRootInputs inputs, long terminalRevision, CancellationToken token);

    /// <summary>
    /// The nodes whose lease is live at the statement's start, which admission pressure divides its budget by. One on an
    /// engine without a node table.
    /// </summary>
    internal abstract Task<int> CountLiveNodesAsync(KernelDb db, CancellationToken token);

    /// <summary>The poll's database time in milliseconds, taken at the statement's start where the engine can.</summary>
    internal abstract string PollClock { get; }

    /// <summary>
    /// The database time in whole milliseconds, taken at the statement's start where the engine can: the due backlog's cutoff,
    /// and the poll's clock on a store that compares it with whole-millisecond times.
    /// </summary>
    internal abstract string StatementClock { get; }

    /// <summary>The poll's birth row table identity column, a creator witness's anchor where the engine has one.</summary>
    internal abstract string BirthTableOid { get; }

    /// <summary>
    /// The poll over an owned partition set, with the partitions and their epochs in parameters {0} and {1}, the horizon in {2}
    /// and the page limit in {3}: <paramref name="columns"/> of <paramref name="messages"/> filtered by <paramref name="inputs"/>,
    /// at <paramref name="clock"/>, read back as <paramref name="pageColumns"/>.
    /// </summary>
    internal abstract string SetPoll(string clock, string messages, string inputs, string columns, string pageColumns);

    /// <summary>
    /// The poll's flag that a self-issued event row keeps its payload apart, for a store without ordinary roots. An engine
    /// that cannot split payloads returns its false literal.
    /// </summary>
    internal abstract string SplitEventPayload { get; }

    /// <summary>The poll's split event payload flag for a store with ordinary roots: the engine's false literal.</summary>
    internal abstract string NoSplitEventPayload { get; }

    /// <summary>A predicate that <c>p."Id"</c> is one of the partition ids in the parameter <paramref name="ids"/>.</summary>
    internal abstract string PartitionIn(string ids);

    /// <summary>The parameter value of the partition ids <paramref name="ids"/> that <see cref="PartitionIn"/> reads.</summary>
    internal abstract object PartitionIds(int[] ids);
}

/// <summary>The PostgreSQL root worker statements: array parameters, the pinned inbox anchor and a share lock.</summary>
internal sealed partial class PostgresRootWorkerStatements : RootWorkerStatements
{
    internal static readonly PostgresRootWorkerStatements Instance = new();

    private PostgresRootWorkerStatements() { }

    internal override Task<List<WorkerRoot>> ReadRootsAsync(KernelDb db, int? partition, string[] actors, string[] references,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRoot>($"""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "FoundationRootBirths"
            WHERE ({partition}::integer IS NULL OR "Partition" = {partition}) AND "Creation" = 1 AND ("Actor" = ANY({actors}) OR "Reference" = ANY({references}))
            """).ToListAsync(token);

    internal override Task<int> MarkAsync(KernelDb db, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        PostgresRootAdmission.PinnedMarkSource? source, CancellationToken token)
    {
        FormattableString mark = $"""
            UPDATE "Messages" SET "Seen" = {epoch}, "Trial" = CASE WHEN {trial} THEN {epoch} ELSE "Trial" END
            WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {scope}
                AND "Id" = ANY({ids}) AND "EventMatch" IS NULL AND NOT "Done"
            """;
        if (source is { } pinned)
        {
            // A name can resolve to a replacement schema even with the original relations locked.
            // The actual writes must use the inbox anchored to the pinned physical source.
            var guarded = mark.Format + "\n" + """
                AND tableoid::bigint = {7} AND EXISTS (
                    SELECT 1 FROM "KernelStoreVersions" v JOIN pg_catalog.pg_class c ON c.oid = v.tableoid
                    WHERE v."Id" = {8} AND c.oid::bigint = {9} AND c.relnamespace::bigint = {10}
                        AND c.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
                )
                """;
            mark = FormattableStringFactory.Create(guarded,
                [.. mark.GetArguments(), (long)pinned.Messages, StoreVersionEntity.MarkerId, (long)pinned.Marker, (long)pinned.Namespace]);
        }
        return db.Database.ExecuteSqlInterpolatedAsync(mark, token);
    }

    // The terminal revision of the exact unretired root, share-locked until the transaction ends: Finished, or a status
    // that its state family ends under the family's prefix. S5b-3b: in a parked-operator set a protected Delete ends a
    // parked root Faulted under a terminal mark, so a Faulted root with its terminal mark has ended there too.
    internal override Task<List<long>> ReadTerminalAsync(KernelDb db, WorkerRoot root, CancellationToken token)
    {
        var family = db.RootStateFamily;
        var endsFaulted = family.EndsFaulted || db.UsesRootParkedOperators && db.UsesRootRetirement;
        return db.Database.SqlQuery<long>($"""
            SELECT i."FoundationTerminalRevision" AS "Value" FROM "Instances" i
            JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
            WHERE b."Tenant" = {root.Tenant} AND b."Reference" = {root.Reference} AND b."Actor" = {root.Actor}
                AND b."Creation" = 1 AND i."Partition" = {root.Partition} AND NOT i."Retired"
                AND (i."Status" = {(int)InstanceStatus.Finished} OR
                    ({family.EndsCancelled} AND i."Status" = {(int)InstanceStatus.Cancelled}
                        AND starts_with(i."State", {family.Prefix})) OR
                    ({endsFaulted} AND i."Status" = {(int)InstanceStatus.Faulted}
                        AND starts_with(i."State", {family.Prefix})))
                AND i."FoundationTerminalAt" IS NOT NULL AND i."FoundationTerminalRevision" = i."Revision" FOR SHARE OF i
            """).ToListAsync(token);
    }

    internal override Task<List<WorkerRoot>> BindRootsAsync(KernelDb db, string[] tenants, string[] references,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRoot>($"""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "FoundationRootBirths"
            WHERE ("Tenant", "Reference") IN (SELECT * FROM unnest({tenants}::text[], {references}::text[])) AND "Creation" = 1
            """).ToListAsync(token);

    // Pending and retired actors retain a birth but have no loadable checkpoint. An unknown birth is a malformed worker lookup.
    // Seek the checkpoint using the Instances primary-key collation, then require the exact ordinal birth address.
    internal override Task<List<WorkerRootLoad>> LoadRootsAsync(KernelDb db, int? partition, string[] actors,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRootLoad>(WithPhysicalRootColumns(db, $"""
            SELECT b."Tenant", b."Reference", b."Actor", b."Partition", b."Fingerprint",
                i."Id", b."Creation", i."State", /*root-wire*/ AS "Wire", i."StateVersion", i."Revision",
                i."FoundationHeader" AS "Header", i."History", i."Status", i."Suspended",
                i."FoundationTerminalRevision" AS "TerminalRevision", i."FoundationTerminalAt" AS "TerminalAt",
                /*root-read-clock*/ AS "AsOf", i."Jobs", i."NextJobGeneration", i."Fault", /*root-park-at*/ AS "ParkAt",
                i."Parent", i."Children"
            FROM unnest({actors}::text[]) WITH ORDINALITY AS request(actor, ordinal)
            JOIN "FoundationRootBirths" b ON b."Actor" = request.actor AND b."Creation" = 1
            LEFT JOIN "Instances" i ON i."Id" = b."Actor" COLLATE pg_catalog."default"
                AND i."Id" COLLATE pg_catalog."C" = b."Actor" AND i."Partition" = b."Partition"
                AND i."FoundationReference" = b."Reference" AND i."FoundationTenant" = b."Tenant" AND NOT i."Retired"
            WHERE ({partition}::integer IS NULL OR b."Partition" = {partition})
            ORDER BY request.ordinal
            """)).ToListAsync(token);

    internal override IQueryable<MessageEntity> TurnInputs(KernelDb db) =>
        db.Messages.FromSqlRaw("""SELECT * FROM "FoundationRootMessages" """);

    internal override async Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token)
    {
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return await PostgresRootAdmission.ReadPendingCreatorAsync(db, tenant, reference, token);
    }

    internal override Task<bool> SettleEndedRootWithChildrenAsync(KernelDb db, TerminalRootInputs inputs, long terminalRevision, CancellationToken token) =>
        inputs.SettleAsync(db, terminalRevision, token);

    internal override Task<int> CountLiveNodesAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<int>("""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "Nodes"
            WHERE "LeaseUntil" >= floor(extract(epoch from statement_timestamp()) * 1000)::bigint
            """).SingleAsync(token);

    // The poll's clock on PostgreSQL: the statement's start, which the planner may evaluate while it plans. Under the
    // volatile clock_timestamp() it cannot, and takes a third of the not-done rows as due: the estimate then grows with
    // every waiting timer, and past jit_above_cost each poll is JIT-compiled (#6485), while it reads only due rows. The
    // worker takes the poll's time as a lower bound of the database's (Observe), which the statement's start is.
    internal override string PollClock => "(extract(epoch from statement_timestamp()) * 1000)::bigint";

    // A statement-stable cutoff lets PostgreSQL seek on Due as well as Partition.
    internal override string StatementClock => "floor(extract(epoch from statement_timestamp()) * 1000)::bigint";

    internal override string BirthTableOid => """, b.tableoid::bigint AS "BirthTableOid" """;

    internal override string PartitionIn(string ids) => $"""p."Id" = ANY({ids})""";

    internal override object PartitionIds(int[] ids) => ids;
}

/// <summary>The SQLite root worker statements: JSON list parameters and the shipped terminal read without a lock.</summary>
internal sealed class SqliteRootWorkerStatements : RootWorkerStatements
{
    internal static readonly SqliteRootWorkerStatements Instance = new();

    private SqliteRootWorkerStatements() { }

    internal override Task<List<WorkerRoot>> ReadRootsAsync(KernelDb db, int? partition, string[] actors, string[] references,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRoot>($"""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "FoundationRootBirths"
            WHERE ({partition} IS NULL OR "Partition" = {partition}) AND "Creation" = 1
                AND ("Actor" IN (SELECT value FROM json_each({Json.Write(actors)}))
                    OR "Reference" IN (SELECT value FROM json_each({Json.Write(references)})))
            """).ToListAsync(token);

    internal override Task<int> MarkAsync(KernelDb db, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        PostgresRootAdmission.PinnedMarkSource? source, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Seen" = {epoch}, "Trial" = CASE WHEN {trial} THEN {epoch} ELSE "Trial" END
            WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {scope}
                AND "Id" IN (SELECT value FROM json_each({Json.Write(ids)})) AND "EventMatch" IS NULL AND NOT "Done"
            """, token);

    internal override Task<List<long>> ReadTerminalAsync(KernelDb db, WorkerRoot root, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT i."Revision" AS "Value" FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
            WHERE b."Tenant" = {root.Tenant} AND b."Reference" = {root.Reference} AND b."Actor" = {root.Actor}
                AND b."Creation" = 1 AND i."Partition" = {root.Partition} AND NOT i."Retired"
                AND (i."Status" = {(int)InstanceStatus.Finished} OR
                    (({db.RootStateFamily.EndsFaulted} AND i."Status" = {(int)InstanceStatus.Faulted} OR
                        {db.RootStateFamily.EndsCancelled} AND i."Status" = {(int)InstanceStatus.Cancelled})
                        AND instr(i."State", {db.RootStateFamily.Prefix}) = 1 AND i."FoundationParkAt" IS NULL))
                AND i."FoundationTerminalAt" IS NOT NULL
                AND i."FoundationTerminalRevision" = i."Revision"
            """).ToListAsync(token);

    // BindWorkerRootsAsync refuses every store but PostgreSQL before it reads.
    internal override Task<List<WorkerRoot>> BindRootsAsync(KernelDb db, string[] tenants, string[] references,
        CancellationToken token) =>
        throw new NotSupportedException("The worker root bind requires PostgreSQL.");

    // The SQLite runtime loads its worker roots through LoadSqliteWorkerRootsAsync.
    internal override Task<List<WorkerRootLoad>> LoadRootsAsync(KernelDb db, int? partition, string[] actors,
        CancellationToken token) =>
        throw new NotSupportedException("The pinned worker root load requires PostgreSQL.");

    internal override IQueryable<MessageEntity> TurnInputs(KernelDb db) => db.Messages;

    internal override Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        ReadSqlitePendingCreatorAsync(db, tenant, reference, token);

    internal override async Task<bool> SettleEndedRootWithChildrenAsync(KernelDb db, TerminalRootInputs inputs,
        long terminalRevision, CancellationToken token) =>
        await SettleSqliteRootInputsAsync(db, inputs.Root.Reference, new(inputs.Root.Actor, 1), inputs.Keys,
            inputs.HeldOperator is null ? null : [inputs.HeldOperator], false, token, issue: inputs.Issue, ended: inputs.Root) &&
            await DrainRootChildCascadeAsync(db, inputs.Root, inputs.Keys, inputs.ChildReference, inputs.ChildHandle, terminalRevision, token);

    // The SQLite runtime runs one node.
    internal override Task<int> CountLiveNodesAsync(KernelDb db, CancellationToken token) => Task.FromResult(1);

    internal override string PollClock => SqliteCommitDialect.MillisecondClock;

    internal override string StatementClock => SqliteCommitDialect.MillisecondClock;

    internal override string BirthTableOid => """, NULL AS "BirthTableOid" """;

    internal override string SetPoll(string clock, string messages, string inputs, string columns, string pageColumns) =>
        throw new NotSupportedException("The set poll requires PostgreSQL.");

    // SQLite has no private body column, so no split event payload.
    internal override string SplitEventPayload => "0";

    internal override string NoSplitEventPayload => "0";

    internal override string PartitionIn(string ids) => $"""p."Id" IN (SELECT value FROM json_each({ids}))""";

    internal override object PartitionIds(int[] ids) => Json.Write(ids);
}
