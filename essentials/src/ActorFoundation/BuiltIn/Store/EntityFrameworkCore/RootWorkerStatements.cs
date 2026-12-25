using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// What an owner reads and marks in one database: the workflows that a batch names, the messages that a turn has seen, the message that starts a
/// workflow, and the number of live nodes.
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
    /// with <paramref name="trial"/> as tried. Returns how many it marked.
    /// </summary>
    internal abstract Task<int> MarkAsync(KernelDb db, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        CancellationToken token);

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
    /// The nodes whose lease is live at the statement's start, which admission pressure divides its budget by. One on an
    /// engine without a node table.
    /// </summary>
    internal abstract Task<int> CountLiveNodesAsync(KernelDb db, CancellationToken token);
}

/// <summary>The PostgreSQL root worker statements: array parameters.</summary>
internal sealed class PostgresRootWorkerStatements : RootWorkerStatements
{
    internal static readonly PostgresRootWorkerStatements Instance = new();

    private PostgresRootWorkerStatements() { }

    internal override Task<List<WorkerRoot>> ReadRootsAsync(KernelDb db, int? partition, string[] actors, string[] references,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRoot>($"""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "elsa_engine_root"
            WHERE ({partition}::integer IS NULL OR "Partition" = {partition}) AND "Creation" = 1 AND ("Actor" = ANY({actors}) OR "Reference" = ANY({references}))
            """).ToListAsync(token);

    internal override Task<int> MarkAsync(KernelDb db, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" SET "Seen" = {epoch}, "Trial" = CASE WHEN {trial} THEN {epoch} ELSE "Trial" END
            WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {scope}
                AND "Id" = ANY({ids}) AND "EventMatch" IS NULL AND NOT "Done"
            """, token);

    internal override Task<List<WorkerRoot>> BindRootsAsync(KernelDb db, string[] tenants, string[] references,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRoot>($"""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "elsa_engine_root"
            WHERE ("Tenant", "Reference") IN (SELECT * FROM unnest({tenants}::text[], {references}::text[])) AND "Creation" = 1
            """).ToListAsync(token);

    // Pending and retired actors retain a birth but have no loadable checkpoint. An actor whose last rows are deleted returns nothing.
    // Seek the checkpoint using the Instances primary-key collation, then require the exact ordinal birth address.
    internal override Task<List<WorkerRootLoad>> LoadRootsAsync(KernelDb db, int? partition, string[] actors,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRootLoad>(WithPhysicalRootColumns(db, $"""
            SELECT b."Tenant", b."Reference", b."Actor", b."Partition", b."Fingerprint",
                i."Id", b."Creation", i."State", /*root-wire*/ AS "Wire", i."StateVersion", i."Revision",
                i."Header", i."History", i."Status", i."Suspended",
                i."TerminalRevision", i."TerminalAt",
                /*root-read-clock*/ AS "AsOf", i."Jobs", i."NextJobGeneration", i."Fault", /*root-park-at*/ AS "ParkAt",
                i."Parent", i."Children"
            FROM unnest({actors}::text[]) WITH ORDINALITY AS request(actor, ordinal)
            JOIN "elsa_engine_root" b ON b."Actor" = request.actor AND b."Creation" = 1
            LEFT JOIN "elsa_engine_actor" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                AND i."Reference" = b."Reference" AND i."Tenant" = b."Tenant" AND NOT i."Retired"
            WHERE ({partition}::integer IS NULL OR b."Partition" = {partition})
            ORDER BY request.ordinal
            """)).ToListAsync(token);

    internal override IQueryable<MessageEntity> TurnInputs(KernelDb db) =>
        db.Messages;

    internal override async Task<Message?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token)
    {
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return await PostgresRootAdmission.ReadPendingCreatorAsync(db, tenant, reference, token);
    }

    internal override Task<int> CountLiveNodesAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<int>("""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_node"
            WHERE "LeaseUntil" >= floor(extract(epoch from statement_timestamp()) * 1000)::bigint
            """).SingleAsync(token);
}

/// <summary>The SQLite root worker statements: JSON list parameters.</summary>
internal sealed class SqliteRootWorkerStatements : RootWorkerStatements
{
    internal static readonly SqliteRootWorkerStatements Instance = new();

    private SqliteRootWorkerStatements() { }

    internal override Task<List<WorkerRoot>> ReadRootsAsync(KernelDb db, int? partition, string[] actors, string[] references,
        CancellationToken token) =>
        db.Database.SqlQuery<WorkerRoot>($"""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "elsa_engine_root"
            WHERE ({partition} IS NULL OR "Partition" = {partition}) AND "Creation" = 1
                AND ("Actor" IN (SELECT value FROM json_each({Json.Write(actors)}))
                    OR "Reference" IN (SELECT value FROM json_each({Json.Write(references)})))
            """).ToListAsync(token);

    internal override Task<int> MarkAsync(KernelDb db, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" SET "Seen" = {epoch}, "Trial" = CASE WHEN {trial} THEN {epoch} ELSE "Trial" END
            WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {scope}
                AND "Id" IN (SELECT value FROM json_each({Json.Write(ids)})) AND "EventMatch" IS NULL AND NOT "Done"
            """, token);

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

    // The SQLite runtime runs one node.
    internal override Task<int> CountLiveNodesAsync(KernelDb db, CancellationToken token) => Task.FromResult(1);
}
