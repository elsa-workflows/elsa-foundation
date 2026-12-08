using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The root self-send statements PostgreSQL and SQLite share. Each engine supplies its clock, the relation that holds private
/// self content, its row locks, the header line split and the identifier collation, and writes and deletes id lists in its own
/// array form.
/// </summary>
internal abstract class CommonRootSelfStatements : RootSelfStatements
{
    /// <summary>The database clock in Unix milliseconds.</summary>
    private protected abstract string Clock { get; }

    /// <summary>The clause that holds a quoted body row <c>p</c> until the transaction ends, or empty.</summary>
    private protected abstract string LockBodies(bool lockRows);

    /// <summary>The clause that holds a terminal cleanup page until the transaction ends, or empty.</summary>
    private protected abstract string LockPage { get; }

    /// <summary>The first line of <c>cut</c>.</summary>
    private protected abstract string HeaderLine { get; }

    /// <summary>The ordinal collation of self identifiers.</summary>
    private protected abstract string Collation { get; }

    /// <summary>The predicate that <c>k."Id"</c> is in the id list parameter 2.</summary>
    private protected abstract string IdInList { get; }

    /// <summary>The id list parameter of <see cref="IdInList"/>.</summary>
    private protected abstract object IdList(string[] ids);

    internal override Task<long> ReadTimedJobClockAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>($"""
            SELECT {Clock} AS "Value" /* {TimedJobPublicationClockQuery} */
            """).SingleAsync(token);

    internal override Task<bool> IsDueAsync(KernelDb db, long deadline, CancellationToken token) =>
        db.Database.SqlQueryRaw<bool>($"""SELECT {Clock} >= {"{0}"} AS "Value" """, deadline).SingleAsync(token);

    internal override Task<List<TerminalSelfRow>> ReadTerminalSelfAsync(KernelDb db, string actor, int partition, string cursor,
        string end, bool includeImmediate, int pageSize, CancellationToken token)
    {
        var sql = $$"""
            WITH candidates AS MATERIALIZED (
                SELECT "Id", "Kind", "Due", substr("Payload", 1, {{RootSelfHeaderBytes + 1}}) AS cut
                FROM "Messages" WHERE "Target" = {0} AND "Partition" = {1} AND {{UnkeptRootSelf}} AND "Sender" = {0}
                    AND "Start" IS NULL AND "KeepUntil" IS NULL AND "ReplyTo" IS NULL AND "JobGeneration" = 0
                    AND ("Kind" = {3} OR {6} AND "Kind" = {2}) AND "Payload" IS NOT NULL
                    AND "Id" COLLATE {{Collation}} > {4} AND "Id" COLLATE {{Collation}} < {5}
                ORDER BY "Id" COLLATE {{Collation}} LIMIT {{pageSize}} {{LockPage}}
            )
            SELECT "Id", "Kind", "Due", {{HeaderLine}} AS "Header" FROM candidates ORDER BY "Id" COLLATE {{Collation}}
            """;
        return db.Database.SqlQuery<TerminalSelfRow>(FormattableStringFactory.Create(sql,
            actor, partition, RootSelfWire, RootSelfTimerWire, cursor, end, includeImmediate)).ToListAsync(token);
    }

    internal override Task<List<PriorTimer>> ReadDoneTimersAsync(KernelDb db, string actor, int partition, string[] ids,
        bool lockRows, CancellationToken token)
    {
        var sql = $$"""
            WITH selected AS MATERIALIZED (
                SELECT k."Id", k."Seq", {{KeptBytes(db)}} AS "Bytes",
                    (k."Kind" = '{{RootSelfTimerWire}}' AND k."Done" AND k."FoundationKeptBy" IS NULL) AS "Replaceable"
                FROM "Messages" k WHERE k."Target" = {0} AND k."Partition" = {1}
                    AND k."InboxScope" = {{RootSelfScope}} AND k."EventMatch" IS NULL AND {{IdInList}}
            ), quote AS MATERIALIZED (
                SELECT NOT EXISTS (SELECT 1 FROM selected WHERE NOT "Replaceable")
                    AND coalesce(sum("Bytes" + {{InMemoryStore.RestoreWaitAllowance}}), 0) <= {{InMemoryStore.MaxRestoreBytes}} AS "Fits"
                FROM selected
            ), bodies AS MATERIALIZED (
                SELECT k."Id", k."Seq", p."Kind", p."Payload", p."Sender", p."Start", p."Due", p."KeepUntil", p."ReplyTo", p."JobGeneration"
                FROM quote f CROSS JOIN selected k JOIN {{PrivateInbox}} p ON p."Id" = k."Id"
                    AND p."InboxScope" = {{RootSelfScope}} AND p."EventMatch" IS NULL
                    AND p."Target" = {0} AND p."Partition" = {1}
                WHERE f."Fits" {{LockBodies(lockRows)}}
            )
            SELECT f."Fits", p.* FROM quote f LEFT JOIN bodies p ON true ORDER BY p."Seq"
            """;
        return db.Database.SqlQuery<PriorTimer>(FormattableStringFactory.Create(sql, actor, partition, IdList(ids))).ToListAsync(token);
    }

    internal override Task<List<QuotedParkTimer>> ReadParkTimersAsync(KernelDb db, string actor, int partition, bool lockRows,
        CancellationToken token) =>
        db.Database.SqlQueryRaw<QuotedParkTimer>($"""
            WITH selected AS MATERIALIZED (
                SELECT k."Id", k."Seq", k."FoundationKeptBy" AS "KeptBy", {KeptBytes(db)} AS "Bytes"
                FROM "Messages" k WHERE "Target" = {"{0}"} AND "Partition" = {"{1}"} AND {ParkTimerRowPredicate}
                ORDER BY "Id" LIMIT {InMemoryStore.MaxRestoreWaits + 1}
            ), quote AS MATERIALIZED (
                SELECT count(*) <= {InMemoryStore.MaxRestoreWaits}
                    AND coalesce(sum("Bytes" + {InMemoryStore.RestoreWaitAllowance}), 0) <= {InMemoryStore.MaxRestoreBytes} AS "Fits"
                FROM selected
            ), bodies AS MATERIALIZED (
                SELECT q."Id", q."Seq", q."KeptBy", q."Bytes", p."Kind", p."Payload", p."Sender", p."Start", p."Due",
                    p."KeepUntil", p."ReplyTo", p."JobGeneration"
                FROM quote f CROSS JOIN selected q JOIN {PrivateInbox} p ON p."Id" = q."Id"
                    AND p."InboxScope" = {RootSelfScope} AND p."EventMatch" IS NULL
                    AND p."Target" = {"{0}"} AND p."Partition" = {"{1}"}
                WHERE f."Fits" {LockBodies(lockRows)}
            )
            SELECT f."Fits", p.* FROM quote f LEFT JOIN bodies p ON true ORDER BY p."Id"
            """, actor, partition).ToListAsync(token);
}

/// <summary>
/// The PostgreSQL root self-send statements: the shared text over the private inbox view with the wall clock and row locks, and
/// id lists as arrays. The issuer key is read in the pinned root namespace, which installs the private inbox where the store
/// format allows it.
/// </summary>
internal sealed class PostgresRootSelfStatements : CommonRootSelfStatements
{
    internal static readonly PostgresRootSelfStatements Instance = new();

    private PostgresRootSelfStatements() { }

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, Func<KernelDb> create, CancellationToken token)
    {
        SelfInstallation install;
        await using (var pinned = await BeginPinnedRootOperationAsync(db, token))
        {
            if (pinned is null) await RequireStoreVersionsAsync(db, token);
            install = await ReadPostgresRootSelfInstallationAsync(db, token);
        }
        if (!install.Installed)
        {
            if (db.RequiredFormat == StoreFormat.RootShipped || db.UsesRootAuthoredEvents || db.UsesRootDirectTestRuns)
                throw new StoreFormatException("The shipped store requires its installed private inbox view and insert trigger.");
            await new PostgresRootAdmission(create, TimeSpan.Zero).InstallAsync(token);
        }
        return install.Key;
    }

    private protected override string Clock => RootClockMilliseconds;
    internal override string PrivateInbox => PostgresPrivateInboxView;
    private protected override string LockBodies(bool lockRows) => lockRows ? "FOR UPDATE OF p" : "";
    private protected override string LockPage => "FOR UPDATE";
    private protected override string HeaderLine => """split_part(cut, chr(10), 1)""";
    private protected override string Collation => "\"C\"";
    private protected override string IdInList => """ k."Id" = ANY({2}) """;
    private protected override object IdList(string[] ids) => ids;

    internal override Task<List<MessageEntity>> ReadTimedInputsAsync(KernelDb db, CreationAddress actor, string[] ids,
        CancellationToken token)
    {
        var home = new InstanceRef(actor.Id).Partition;
        return db.Messages.FromSqlInterpolated($"""
            SELECT * FROM "Messages" WHERE "Target" = {actor.Id} AND "Partition" = {home}
                AND "InboxScope" = {RootTimedJobScope} AND "Id" = ANY({ids}) AND NOT "Done"
            ORDER BY "Seq" FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
    }

    internal override Task<int> DeleteTimedInputsAsync(KernelDb db, CreationAddress actor, string[] ids, CancellationToken token)
    {
        var home = new InstanceRef(actor.Id).Partition;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Target" = {actor.Id} AND "Partition" = {home}
                AND "InboxScope" = {RootTimedJobScope} AND "Id" = ANY({ids}) AND NOT "Done"
            """, token);
    }

    internal override Task<int> DeleteSelfAsync(KernelDb db, string actor, int partition, IReadOnlyList<string> ids,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {RootSelfScope} AND "EventMatch" IS NULL AND "FoundationKeptBy" IS NULL
                AND "Id" = ANY({ids.ToArray()})
            """, token);

    internal override Task<int> DeleteDoneTimersAsync(KernelDb db, string actor, int partition, string[] ids,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {RootSelfScope} AND "Done" AND "FoundationKeptBy" IS NULL AND "EventMatch" IS NULL
                AND "Id" = ANY({ids})
            """, token);

    internal override Task<int> InsertRearmsAsync(KernelDb db, string actor, int partition, string[] ids, Message[] wires,
        long priorSequence, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("Id", "InboxScope", "Partition", "Target", "Kind", "Payload", "Sender", "Due",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration")
            SELECT input.id, {RootSelfScope}, {partition}, {actor}, {RootSelfTimerWire}, input.payload, {actor}, input.due,
                false, 0, 0, 0, 0
            FROM unnest({ids}::text[], {wires.Select(wire => wire.Payload!).ToArray()}::text[],
                {wires.Select(wire => wire.Due!.Value).ToArray()}::bigint[]) WITH ORDINALITY AS input(id, payload, due, ordinal)
            ORDER BY input.ordinal
            """, token);
}

/// <summary>
/// The SQLite root self-send statements: the shared text over the inbox table with the SQLite clock, the write transaction
/// holding the rows, id lists as JSON arrays, and the next inbox sequences written explicitly.
/// </summary>
internal sealed class SqliteRootSelfStatements : CommonRootSelfStatements
{
    internal static readonly SqliteRootSelfStatements Instance = new();

    private SqliteRootSelfStatements() { }

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, Func<KernelDb> create, CancellationToken token)
    {
        await RequireSqliteOperationalFormatAsync(db, token);
        return await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
    }

    private protected override string Clock => SqliteCommitDialect.MillisecondClock;
    internal override string PrivateInbox => "\"Messages\"";
    private protected override string LockBodies(bool lockRows) => "";
    private protected override string LockPage => "";
    private protected override string HeaderLine => """substr(cut, 1, instr(cut || char(10), char(10)) - 1)""";
    private protected override string Collation => "BINARY";
    private protected override string IdInList => """ k."Id" IN (SELECT value FROM json_each({2})) """;
    private protected override object IdList(string[] ids) => Json.Write(ids);

    private static IQueryable<MessageEntity> PendingTimedInputs(KernelDb db, CreationAddress actor, string[] ids)
    {
        var home = new InstanceRef(actor.Id).Partition;
        return db.Messages.Where(message => message.Target == actor.Id && message.Partition == home &&
            message.InboxScope == RootTimedJobScope && !message.Done && ids.Contains(message.Id));
    }

    internal override Task<List<MessageEntity>> ReadTimedInputsAsync(KernelDb db, CreationAddress actor, string[] ids,
        CancellationToken token) =>
        PendingTimedInputs(db, actor, ids).AsNoTracking().OrderBy(message => message.Seq).ToListAsync(token);

    internal override Task<int> DeleteTimedInputsAsync(KernelDb db, CreationAddress actor, string[] ids, CancellationToken token) =>
        PendingTimedInputs(db, actor, ids).ExecuteDeleteAsync(token);

    internal override Task<int> DeleteSelfAsync(KernelDb db, string actor, int partition, IReadOnlyList<string> ids,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {RootSelfScope} AND "EventMatch" IS NULL AND "FoundationKeptBy" IS NULL
                AND "Id" IN (SELECT value FROM json_each({Json.Write(ids)}))
            """, token);

    internal override Task<int> DeleteDoneTimersAsync(KernelDb db, string actor, int partition, string[] ids,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {RootSelfScope} AND "Done" AND "FoundationKeptBy" IS NULL AND "EventMatch" IS NULL
                AND "Id" IN (SELECT value FROM json_each({Json.Write(ids)}))
            """, token);

    // Include the removed sequence in the floor, even when deletion removed the former high-water row.
    internal override Task<int> InsertRearmsAsync(KernelDb db, string actor, int partition, string[] ids, Message[] wires,
        long priorSequence, CancellationToken token)
    {
        var rows = Json.Write(wires.Select(wire => new { wire.Id, wire.Payload, wire.Due }).ToArray());
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH inputs AS MATERIALIZED (SELECT key, value FROM json_each({rows})),
                boundary AS MATERIALIZED (
                    SELECT max({priorSequence}, coalesce((SELECT MAX("Seq") FROM "Messages"), 0)) AS seq)
            INSERT INTO "Messages" ("Id", "InboxScope", "Partition", "Target", "Kind", "Payload", "Sender", "Due",
                "Seq", "Done", "Seen", "Attempts", "Trial", "JobGeneration")
            SELECT json_extract(inputs.value, '$.Id'), {RootSelfScope}, {partition}, {actor}, {RootSelfTimerWire},
                json_extract(inputs.value, '$.Payload'), {actor}, json_extract(inputs.value, '$.Due'),
                boundary.seq + inputs.key + 1, 0, 0, 0, 0, 0
            FROM inputs CROSS JOIN boundary WHERE boundary.seq <= {long.MaxValue - wires.Length}
            ORDER BY inputs.key
            """, token);
    }
}
