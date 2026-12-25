using Kernel.Foundation.Hosting;
using System.Runtime.CompilerServices;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The root journal reads for one engine (#6350 step 3): the journal page and the sequenced journal page. Each member reads
/// the page, its head and the clock in one snapshot and owns its engine's format checks, as the caller ran them before.
/// </summary>
internal abstract class RootJournalStatements
{
    internal static RootJournalStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootJournalStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootJournalStatements.Instance
        : throw new NotSupportedException("Root journal reads have no statements for this database engine.");

    /// <summary>
    /// Up to <paramref name="limit"/> journal rows of the tenant's root <paramref name="reference"/> from
    /// <paramref name="fromPosition"/> on, with the root's head and the database clock. No commit of the root needs to stand at
    /// that position: a watcher asks from the partition's head. The page then starts from the root's last commit before it.
    /// </summary>
    internal abstract Task<RootJournalPage> ReadPageAsync(KernelDb db, string tenant, string reference, long fromPosition,
        int limit, CancellationToken token);

    /// <summary>
    /// The sequenced journal page of the shared page query <paramref name="sql"/> with its <paramref name="arguments"/>: the
    /// engine fills in its clock. Null when the root is not found.
    /// </summary>
    internal abstract Task<ActorSequencedJournalPage?> ReadSequencedPageAsync(KernelDb db, string sql, object?[] arguments,
        long after, long? upper, int limit, CancellationToken token);

    /// <summary>Whether <paramref name="error"/> says a journal relation or column the read names does not exist.</summary>
    internal abstract bool IsUnreadableSchema(Exception error);

    /// <summary>
    /// Whether <paramref name="error"/> says the engine rejected the read while analysing it, as it may when the store's schema
    /// changed, so the store's version marker should be checked before the error is passed on.
    /// </summary>
    internal abstract bool IsRejectedSchema(Exception error);
}

/// <summary>The PostgreSQL journal pages: one statement each, with the store versions.</summary>
internal sealed class PostgresRootJournalStatements : RootJournalStatements
{
    internal static readonly PostgresRootJournalStatements Instance = new();

    private PostgresRootJournalStatements() { }

    internal override bool IsUnreadableSchema(Exception error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn };

    internal override bool IsRejectedSchema(Exception error) =>
        error is PostgresException postgres && postgres.SqlState.StartsWith("42", StringComparison.Ordinal) &&
        postgres.SqlState != PostgresErrorCodes.InsufficientPrivilege;

    internal override async Task<RootJournalPage> ReadPageAsync(KernelDb db, string tenant, string reference, long fromPosition,
        int limit, CancellationToken token)
    {
        var expected = db.RequiredFormat;
        var sampled = await db.Database.SqlQuery<JournalProjection>($"""
            WITH marker AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec"
                FROM "elsa_engine_store_version" WHERE "Id" = {StoreVersionEntity.MarkerId}
            ), root AS (
                SELECT b."Actor", b."Partition", i."Revision", p."Position" AS "HeadPosition",
                    CASE WHEN i."Status" = {(int)InstanceStatus.Cancelled} THEN i."TerminalRevision" END AS "CancellationRevision",
                    CASE WHEN i."Status" = {(int)InstanceStatus.Cancelled} THEN i."TerminalAt" END AS "CancellationAt"
                FROM "elsa_engine_root" b JOIN "elsa_engine_actor" i
                    ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."Reference" = b."Reference" AND i."Tenant" = b."Tenant"
                JOIN "elsa_engine_partition" p ON p."Id" = b."Partition"
                WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1 AND NOT i."Retired"
                    AND EXISTS (SELECT 1 FROM marker WHERE "StoreSchema" = {expected.StoreSchema}
                        AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
            ), page AS (
                SELECT j."Position", j."Revision", j."Entries"
                FROM root r CROSS JOIN LATERAL (
                    SELECT "Position", "Revision", "Entries" FROM "elsa_engine_journal"
                    WHERE "Partition" = r."Partition" AND "Actor" = r."Actor"
                        AND "LastSequence" >= coalesce((SELECT f."LastSequence" FROM "elsa_engine_journal" f
                                WHERE f."Partition" = r."Partition" AND f."Position" = {fromPosition} AND f."Actor" = r."Actor"),
                            CASE WHEN {fromPosition} > 0 THEN (SELECT f."LastSequence" FROM "elsa_engine_journal" f
                                WHERE f."Partition" = r."Partition" AND f."Actor" = r."Actor" AND f."Position" < {fromPosition}
                                ORDER BY f."LastSequence" DESC LIMIT 1) END, 0)
                        AND "Position" >= {fromPosition} AND "Revision" BETWEEN 1 AND r."Revision"
                    ORDER BY "LastSequence" LIMIT {limit}) j
            )
            SELECT floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf",
                page."Position", page."Revision", page."Entries", root."Revision" AS "HeadRevision",
                root."HeadPosition", root."CancellationRevision", root."CancellationAt",
                marker."StoreSchema", marker."MessageProtocol", marker."JournalCodec"
            FROM (VALUES (1)) stamp(id) LEFT JOIN root ON true LEFT JOIN page ON true LEFT JOIN marker ON true
            """).ToListAsync(token);
        var first = sampled[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec);
        return BuildRootJournalPage(sampled);
    }

    internal override async Task<ActorSequencedJournalPage?> ReadSequencedPageAsync(KernelDb db, string sql, object?[] arguments,
        long after, long? upper, int limit, CancellationToken token)
    {
        sql = sql
            .Replace("/* journal-clock */", "floor(extract(epoch from statement_timestamp()) * 1000)::bigint", StringComparison.Ordinal);
        var rows = await db.Database.SqlQuery<SequencedJournalRow>(
            FormattableStringFactory.Create(sql, arguments)).ToListAsync(token);
        var format = rows[0];
        RequireSnapshotFormat(db, format.StoreSchema, format.MessageProtocol, format.JournalCodec);
        return BuildSequencedJournalPage(rows, after, upper, limit, format.AsOf);
    }
}

/// <summary>The SQLite journal pages: one pinned WAL snapshot each whose clock is the page's time.</summary>
internal sealed class SqliteRootJournalStatements : RootJournalStatements
{
    internal static readonly SqliteRootJournalStatements Instance = new();

    private SqliteRootJournalStatements() { }

    internal override bool IsUnreadableSchema(Exception error) => false;

    internal override bool IsRejectedSchema(Exception error) => false;

    internal override Task<RootJournalPage> ReadPageAsync(KernelDb db, string tenant, string reference, long fromPosition,
        int limit, CancellationToken token) => ReadSqliteRootSnapshotAsync(db, async at =>
    {
        var rows = await db.Database.SqlQuery<JournalProjection>($"""
            /* sqlite-root-journal */
            WITH root AS MATERIALIZED (
                SELECT b."Partition", b."Actor", i."Revision", p."Position" AS "HeadPosition",
                    CASE WHEN i."Status" = {(int)InstanceStatus.Cancelled} THEN i."TerminalRevision" END AS "CancellationRevision",
                    CASE WHEN i."Status" = {(int)InstanceStatus.Cancelled} THEN i."TerminalAt" END AS "CancellationAt"
                FROM "elsa_engine_root" b JOIN "elsa_engine_actor" i
                    ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."Tenant" = b."Tenant" AND i."Reference" = b."Reference"
                JOIN "elsa_engine_partition" p ON p."Id" = b."Partition"
                WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1 AND NOT i."Retired"
            ), page AS (
                SELECT j."Position", j."Revision", j."Entries"
                FROM "elsa_engine_journal" j
                WHERE (j."Partition", j."Actor") = (SELECT "Partition", "Actor" FROM root)
                    AND j."LastSequence" >= coalesce((SELECT f."LastSequence" FROM "elsa_engine_journal" f
                            WHERE f."Position" = {fromPosition} AND (f."Partition", f."Actor") = (SELECT "Partition", "Actor" FROM root)),
                        CASE WHEN {fromPosition} > 0 THEN (SELECT f."LastSequence" FROM "elsa_engine_journal" f
                            WHERE (f."Partition", f."Actor") = (SELECT "Partition", "Actor" FROM root) AND +f."Position" < {fromPosition}
                            ORDER BY f."LastSequence" DESC LIMIT 1) END, 0)
                    AND j."Position" >= {fromPosition} AND j."Revision" BETWEEN 1 AND (SELECT "Revision" FROM root)
                ORDER BY j."LastSequence" LIMIT {limit}
            )
            SELECT {at} AS "AsOf", page."Position", page."Revision", page."Entries", root."Revision" AS "HeadRevision",
                root."HeadPosition", root."CancellationRevision", root."CancellationAt",
                NULL AS "StoreSchema", NULL AS "MessageProtocol", NULL AS "JournalCodec"
            FROM (SELECT 1) stamp LEFT JOIN root ON true LEFT JOIN page ON true
            """).ToListAsync(token);
        return BuildRootJournalPage(rows);
    }, token);

    internal override async Task<ActorSequencedJournalPage?> ReadSequencedPageAsync(KernelDb db, string sql, object?[] arguments,
        long after, long? upper, int limit, CancellationToken token)
    {
        sql = sql
            .Replace("/* journal-clock */", SqliteCommitDialect.MillisecondClock, StringComparison.Ordinal);
        // The admission policy, install stamp, actor head and page are pinned to one read snapshot.
        var sqliteQuery = FormattableStringFactory.Create(sql,
            arguments);
        return await ReadSqliteRootSnapshotAsync(db, async at =>
            BuildSequencedJournalPage(await db.Database.SqlQuery<SequencedJournalRow>(sqliteQuery).ToListAsync(token),
                after, upper, limit, at), token);
    }
}
