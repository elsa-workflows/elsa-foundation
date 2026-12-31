using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// SQL Server (SqlClient): one T-SQL batch per round trip. The server checks every count itself (IF @@ROWCOUNT &lt;&gt; n
/// THROW), so a stale owner's batch stops at the fence before it touches a message row (the partition row is the
/// first lock, as in the take), and the client reads only the fence's time and the seqs. Error 51010 is
/// the fence, 51011 a count; each is answered as "not landed". SQL Server
/// compiles and caches a plan per batch text, so the counts it compares with are parameters too.
/// </summary>
internal sealed class SqlServerCommitDialect : CommitDialect
{
    public const int FenceMissed = 51010, CountMismatch = 51011;

    // SQL Server compiles every text once, so its statements must not depend on the number of rows.
    public override int ValuesRows => 0;

    public override string Now => "DATEDIFF_BIG(millisecond, '1970-01-01', SYSUTCDATETIME())";
    public override string True => "1";
    public override string False => "0";
    /// <summary>XACT_ABORT: any error, THROW included, ends the batch and rolls the transaction back; the client never sends COMMIT after one.</summary>
    public override string Prelude => "SET NOCOUNT ON; SET XACT_ABORT ON; DECLARE @engine_locked int;\n";

    public override string Last(string select, string order) => $"(SELECT TOP (1) {select} ORDER BY {order} DESC)";

    // The queries limit their own depth, and the limit of SQL Server is lower.
    public override string InsertRecursive(string insert, string queries, string select) =>
        $"WITH {queries}\n{insert}\n{select}\nOPTION (MAXRECURSION 0)";

    /// <summary>OPENJSON with an explicit schema: each column typed as the model column; bytes from hexadecimal (style 2).</summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT j.\"ord\"" + string.Concat(columns.Select(column => Bytes(column)
            ? $", CONVERT({column.Column.GetColumnType()}, j.\"v{column.Name}\", 2) AS \"v{column.Name}\""
            : $", j.\"v{column.Name}\""))
        + $" FROM OPENJSON({json}) WITH ({Schema(columns)}) AS j";

    /// <summary>The WITH schema of a row: ord, then each column; OPENJSON's text compares under the stored column's collation.</summary>
    private static string Schema(IReadOnlyList<SetColumn> columns) => "\"ord\" int '$[0]'" + string.Concat(columns.Select((column, i) =>
        $", \"v{column.Name}\" {(Bytes(column) || Text(column) && !column.Seeks ? "nvarchar(max)" : column.Column.GetColumnType())} '$[{i + 1}]'"));

    public override bool NotLanded(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner is Microsoft.Data.SqlClient.SqlException { Number: FenceMissed or CountMismatch }) return true;
        return false;
    }

    public override bool? FenceHeldAfter(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner is Microsoft.Data.SqlClient.SqlException { Number: FenceMissed or CountMismatch } sql) return sql.Number != FenceMissed;
        return null;
    }

    private static string Throw(int number, string what) => $"THROW {number}, '{what}', 1";

    /// <summary>
    /// An update lock on each row, in ascending Id, one seek at a time: the ids go to a table variable keyed by Id, and a
    /// server-side loop takes the next larger id and locks its row. The order is the loop's, whatever plan the optimizer
    /// picks for a join (an optimized nested loops join may reorder its outer rows). One id (the UnorderedFenceLocks
    /// mutation locks row by row in the batch's order) is one seek.
    /// </summary>
    protected override void Lock(OwnedCommand c, IReadOnlyList<int> ids)
    {
        if (ids.Count == 1)
        {
            c.Statement($"""SELECT @engine_locked = COUNT(*) FROM "elsa_engine_partition" WITH (UPDLOCK, ROWLOCK) WHERE "Id" = {Id(c, ids[0])}; IF @engine_locked <> 1 {Throw(FenceMissed, "engine fence: a partition row is missing")}""");
            return;
        }
        c.Statement($"""
            DECLARE @engine_ids TABLE ("Id" int PRIMARY KEY);
            INSERT INTO @engine_ids ("Id") SELECT l."vId" FROM {IdSet(c, "l", ids)};
            DECLARE @engine_id int = (SELECT MIN("Id") FROM @engine_ids);
            SET @engine_locked = 0;
            WHILE @engine_id IS NOT NULL
            BEGIN
                SELECT @engine_locked = @engine_locked + COUNT(*) FROM "elsa_engine_partition" WITH (UPDLOCK, ROWLOCK) WHERE "Id" = @engine_id;
                SET @engine_id = (SELECT MIN("Id") FROM @engine_ids WHERE "Id" > @engine_id);
            END;
            IF @engine_locked <> {Count(c, ids.Count)} {Throw(FenceMissed, "engine fence: a partition row is missing")}
            """);
    }

    public override void Fence(OwnedCommand c, IReadOnlyList<FenceRow> rows, bool unfenced, bool ignoreCount = false)
    {
        string matched;
        if (rows.Count == 1)
        {
            var r = rows[0];
            var held = unfenced ? "1 = 1" : $"\"Epoch\" = {Epoch(c, r.Epoch)} AND \"Position\" = {Position(c, r.Position)}";
            matched = $"""UPDATE "elsa_engine_partition" SET "Position" = {Position(c, r.NewPosition)}{Backlog(c, r)} WHERE "Id" = {Id(c, r.Id)} AND ({held})""";
        }
        else
        {
            // k rows: an update lock on each in ascending Id order first, then one UPDATE.
            LockRows(c, rows);
            matched = $"""UPDATE p SET "Position" = f."vNp"{Backlogs(rows, "p")} FROM {FenceSet(c, "f", rows)} INNER LOOP JOIN "elsa_engine_partition" AS p ON p."Id" = f."vId" WHERE {(unfenced ? "1 = 1" : "p.\"Epoch\" = f.\"vEpoch\" AND p.\"Position\" = f.\"vPos\"")}""";
        }
        // The fence's count is checked twice: by the server, which stops the batch, and by the client, which reads it back. The
        // FenceIgnoresCount mutation skips both, else the server's check alone would mask it.
        c.Statement(matched);
        c.Statement($"DECLARE @engine_fenced int = @@ROWCOUNT;" + (ignoreCount ? "" : $" IF @engine_fenced <> {Count(c, rows.Count)} {Throw(FenceMissed, "engine fence: the partition is no longer held by this owner at this position")}"));
        c.Statement($"""SELECT @engine_fenced AS "Matched", {Now} AS "Now" """, Expect.Fence, rows.Count);
    }

    public override void Checked(OwnedCommand c, string dml, int count) => c.Statement($"{dml}; IF @@ROWCOUNT <> {Count(c, count)} {Throw(CountMismatch, "engine commit: a row count did not match")}");
    public override void Free(OwnedCommand c, string dml) => c.Statement(dml);

    public override string UpdateJoin(string table, IReadOnlyList<(string Column, string Value)> set, string source, string on) =>
        $"UPDATE t SET {Assignments(set)} FROM {Seek(table, source, on)}";

    public override string DeleteJoin(string table, string source, string on) => $"DELETE t FROM {Seek(table, source, on)}";

    // While a table is small, SQL Server would read all of it, and wait for the rows that other commits have locked. It keeps that plan.
    private static string Seek(string table, string source, string on) => $"""{source} INNER LOOP JOIN "{table}" AS t WITH (FORCESEEK) ON {on}""";

    protected override string DeletePage(string table, string until, int count, string where)
    {
        // READPAST skips row locks, not page locks shared with live worker assignments.
        var hints = table == "elsa_engine_worker_assignment" ? "ROWLOCK, READPAST" : "READPAST";
        return $"""DELETE TOP ({count}) FROM "{table}" WITH ({hints}) {where}""";
    }

    /// <summary>
    /// INSERT ... SELECT ... ORDER BY (or a VALUES list) assigns identity values in send order; OUTPUT yields them, sorted
    /// ascending they are in send order. Messages has no trigger, so OUTPUT needs no INTO.
    /// </summary>
    public override void InsertMessages(OwnedCommand c, string columns, string rows, Func<string> keys, string key, int count)
    {
        c.Statement($"""INSERT INTO "elsa_engine_message" ({columns}) OUTPUT inserted."Seq" {rows}""", Expect.Seq, count);
        c.Statement($"IF @@ROWCOUNT <> {Count(c, count)} {Throw(CountMismatch, "engine commit: a message insert did not match")}");
    }

    /// <summary>SQL Server takes two keys for one that differ only in the spaces at their end.</summary>
    public override string SubscribeIfAbsent(string source) =>
        $"""INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") SELECT DISTINCT s."vKey", s."vActor", s."vWait", s."vPartition" FROM {source} WHERE NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" AS x WHERE x."Key" = s."vKey" AND x."Actor" = s."vActor" AND x."Wait" = s."vWait")""";

    public override async Task<(long Count, List<long> Values)> ReadAsync(System.Data.Common.DbDataReader reader, Expect kind, int count, CancellationToken cancellationToken)
    {
        var values = new List<long>();
        if (kind == Expect.Fence)
        {
            if (!await reader.ReadAsync(cancellationToken)) return (0, values);
            values.Add(reader.GetInt64(1));
            return (reader.GetInt32(0), values);
        }
        while (await reader.ReadAsync(cancellationToken)) values.Add(reader.GetInt64(0));
        values.Sort();
        return (values.Count, values);
    }
}
