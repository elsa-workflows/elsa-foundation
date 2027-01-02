using Microsoft.EntityFrameworkCore;
namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// MySQL 8 (Connector/NET): one command of many statements is one round trip; every statement is followed by a SELECT
/// that reports its matched rows (ROW_COUNT with CLIENT_FOUND_ROWS, Connector/NET's default), so the client reads one
/// result set per statement (Connector/NET's reader steps over the statements that return none). No RETURNING: the sent
/// messages' seqs are read back by key after their insert. Backticks. A row set is read with JSON_TABLE, and joined
/// first (STRAIGHT_JOIN), so each of its rows is sought by key.
/// </summary>
internal sealed class MySqlCommitDialect : CommitDialect
{
    // Connector/NET sends the complete command as text, including escaped parameter values.
    // Budget all row groups together. One large row travels alone, without the JSON_TABLE wrapper.
    internal const int PacketBudget = 4 * 1024 * 1024;

    internal static long EstimateRowBytes(object?[] row)
    {
        long bytes = 0;
        foreach (var value in row)
        {
            // A UTF-16 unit can become a six-character JSON escape with the backslash escaped again
            // by the driver. Binary columns use hex. Include delimiters, ordinals and scalar literals.
            bytes += value switch
            {
                string text => 7L * text.Length + 16,
                byte[] data => 2L * data.Length + 16,
                _ => 32
            };
        }
        return bytes;
    }

    /// <summary>Keep input order and send an oversized row alone, using the same budget for playback and ordinary writes.</summary>
    internal static IEnumerable<List<T>> Batches<T>(IEnumerable<T> rows, Func<T, object?[]> values)
    {
        List<T> batch = [];
        long used = 0;
        foreach (var row in rows)
        {
            var size = EstimateRowBytes(values(row));
            if (used != 0 && used + size > PacketBudget)
            {
                yield return batch;
                batch = [];
                used = 0;
            }
            batch.Add(row);
            used += size;
        }
        if (batch.Count > 0) yield return batch;
    }

    public override int ValuesRows => 8;

    public override string Now => "CAST(UNIX_TIMESTAMP(SYSDATE(3)) * 1000 AS SIGNED)";
    public override string Quote(string sql) => sql.Replace('"', '`');
    public override string True => "1";
    public override string False => "0";

    // The queries limit their own depth, and the limit of MySQL is lower.
    public override string InsertRecursive(string insert, string queries, string select) =>
        base.InsertRecursive(insert.Replace("INSERT INTO", "INSERT /*+ SET_VAR(cte_max_recursion_depth = 4294967295) */ INTO"), queries, select);

    /// <summary>
    /// JSON_TABLE: each column typed as the model column, bytes from hexadecimal. A JSON_TABLE text column has an implicit
    /// collation, which a key column of another collation refuses to compare with (1267); JSON_UNQUOTE(JSON_QUOTE(...))
    /// makes it coercible, as a parameter was, so it compares under the stored column's collation and still seeks its key.
    /// </summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT j.\"ord\"" + string.Concat(columns.Select(column => Bytes(column)
            ? $", UNHEX(j.\"v{column.Name}\") AS \"v{column.Name}\""
            : Text(column) ? $", JSON_UNQUOTE(JSON_QUOTE(j.\"v{column.Name}\")) AS \"v{column.Name}\"" : $", j.\"v{column.Name}\""))
        + $" FROM JSON_TABLE({json}, '$[*]' COLUMNS (\"ord\" INT PATH '$[0]'" + string.Concat(columns.Select((column, i) =>
            $", \"v{column.Name}\" {(Bytes(column) || Text(column) ? "LONGTEXT" : column.Column.GetColumnType())} PATH '$[{i + 1}]'")) + ")) AS j";

    /// <summary>VALUES ROW(...) rows; text made coercible as in <see cref="SetSelect"/>, so a key compares under its column's collation.</summary>
    protected override string ValuesSelect(IReadOnlyList<string> rows, IReadOnlyList<SetColumn> columns) =>
        "SELECT v.\"ord\"" + string.Concat(columns.Select(column => Text(column)
            ? $", JSON_UNQUOTE(JSON_QUOTE(v.\"v{column.Name}\")) AS \"v{column.Name}\"" : $", v.\"v{column.Name}\""))
        + $" FROM (VALUES {string.Join(", ", rows.Select(row => "ROW(" + row + ")"))}) AS v(\"ord\"{string.Concat(columns.Select(column => $", \"v{column.Name}\""))}) WHERE v.\"ord\" IS NOT NULL";

    public override void Fence(OwnedCommand c, IReadOnlyList<FenceRow> rows, bool unfenced, bool ignoreCount = false)
    {
        if (rows.Count == 1)
        {
            var r = rows[0];
            var held = unfenced ? "1 = 1" : $"\"Epoch\" = {Epoch(c, r.Epoch)} AND \"Position\" = {Position(c, r.Position)}";
            c.Statement($"""UPDATE "elsa_engine_partition" SET "Position" = {Position(c, r.NewPosition)}{Backlog(c, r)} WHERE "Id" = {Id(c, r.Id)} AND ({held})""");
        }
        else
        {
            // k rows: locked in ascending Id order first, then one UPDATE joined with the row set.
            LockRows(c, rows);
            c.Statement($"""UPDATE {FenceSet(c, "f", rows)} STRAIGHT_JOIN "elsa_engine_partition" AS p ON p."Id" = f."vId" SET p."Position" = f."vNp"{Backlogs(rows, "p")} WHERE {(unfenced ? "1 = 1" : "p.\"Epoch\" = f.\"vEpoch\" AND p.\"Position\" = f.\"vPos\"")}""");
        }
        c.Statement($"""SELECT ROW_COUNT() AS "Matched", {Now} AS "Now" """, Expect.Fence, rows.Count);
    }

    public override void Checked(OwnedCommand c, string dml, int count) { c.Statement(dml); c.Statement("SELECT ROW_COUNT()", Expect.Count, count); }
    public override void Free(OwnedCommand c, string dml) { c.Statement(dml); c.Statement("SELECT 0", Expect.Skip); }

    public override string UpdateJoin(string table, IReadOnlyList<(string Column, string Value)> set, string source, string on) =>
        $"""UPDATE {source} STRAIGHT_JOIN "{table}" AS t ON {on} SET {Assignments(set, "t.")}""";

    public override string DeleteJoin(string table, string source, string on) => $"""DELETE t FROM {source} STRAIGHT_JOIN "{table}" AS t ON {on}""";

    protected override string DeletePage(string table, string until, int count, string where) =>
        $"""DELETE FROM "{table}" {where} ORDER BY "{until}" LIMIT {count}""";

    // Materialize the clock once. An inline SYSDATE scans the tenant's open assignments before the first receipt.
    // Take the unlocked keys first so the delete only visits the rows this page holds.
    public override string DeleteWorkerReceipts(int count) => $$"""
        DELETE job FROM (
            SELECT "Tenant", "Partition", "Actor", "Creation", "Generation"
            FROM (SELECT {{Now}} AS cutoff LIMIT 1) AS clock CROSS JOIN "elsa_engine_worker_assignment"
            WHERE "Tenant" = {0} AND "ReceiptUntil" <= clock.cutoff
            ORDER BY "ReceiptUntil" LIMIT {{count}} FOR UPDATE SKIP LOCKED) AS due
        STRAIGHT_JOIN "elsa_engine_worker_assignment" AS job USING ("Tenant", "Partition", "Actor", "Creation", "Generation")
        """;

    /// <summary>
    /// INSERT ... SELECT ... ORDER BY (or a VALUES list) inserts the rows in send order, each taking the next AUTO_INCREMENT value, so seq
    /// order is send order (with innodb_autoinc_lock_mode 2 the values of one statement need not be consecutive, so
    /// LAST_INSERT_ID cannot name them). The seqs are read back through a set of the messages' keys only.
    /// </summary>
    public override void InsertMessages(OwnedCommand c, string columns, string rows, Func<string> keys, string key, int count)
    {
        c.Statement($"""INSERT INTO "elsa_engine_message" ({columns}) {rows}""");
        c.Statement($"""SELECT t."Seq" FROM {keys()} STRAIGHT_JOIN "elsa_engine_message" AS t ON {key} ORDER BY t."Seq" """, Expect.Seq, count);
    }

    /// <summary>InnoDB seeks the rows in the row set's order (STRAIGHT_JOIN): the rows are locked in ascending Id.</summary>
    protected override void Lock(OwnedCommand c, IReadOnlyList<int> ids) =>
        c.Statement($"""SELECT COUNT(*) FROM {IdSet(c, "l", ids)} STRAIGHT_JOIN "elsa_engine_partition" AS p ON p."Id" = l."vId" FOR UPDATE OF p""", Expect.Count, ids.Count);

    // Not INSERT IGNORE: IGNORE also turns a value too long into a warning and cuts it.
    public override string SubscribeIfAbsent(string source) =>
        $"""INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") SELECT s."vKey", s."vActor", s."vWait", s."vPartition" FROM {source} ON DUPLICATE KEY UPDATE "Key" = "elsa_engine_subscription"."Key" """;

    public override async Task<(long Count, List<long> Values)> ReadAsync(System.Data.Common.DbDataReader reader, Expect kind, int count, CancellationToken cancellationToken)
    {
        var values = new List<long>();
        if (kind == Expect.Seq)
        {
            while (await reader.ReadAsync(cancellationToken)) values.Add(Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
            return (values.Count, values);
        }
        if (!await reader.ReadAsync(cancellationToken)) return (0, values);
        var first = Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
        if (kind == Expect.Fence) values.Add(Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture));
        return (first, values);
    }
}
