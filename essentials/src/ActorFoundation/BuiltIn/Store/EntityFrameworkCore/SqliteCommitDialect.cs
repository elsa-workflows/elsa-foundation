using Microsoft.EntityFrameworkCore;
namespace Kernel.EntityFramework;

/// <summary>
/// SQLite (Microsoft.Data.Sqlite): no wire, one writer. One command of many statements is one call into the engine per
/// statement, but one command, where EF sent one command per row. RETURNING as on PostgreSQL. The store assigns seq
/// inside the insert, max + ord per row, so the sent messages get increasing seqs in send order.
/// </summary>
internal sealed class SqliteCommitDialect() : ReturningDialect(SqliteCommitDialect.MillisecondClock, "1", "0")
{
    internal const string MillisecondClock = "CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER)";

    /// <summary>Row ord of a message insert takes max(Seq) + ord: SQLite evaluates the uncorrelated subquery once per statement.</summary>
    public override string? Seq(string ordinal) => $"""(SELECT COALESCE(MAX("Seq"), 0) FROM "elsa_engine_message") + {ordinal}""";

    /// <summary>json_each: each element a row; bytes from hexadecimal.</summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT json_extract(j.value, '$[0]') AS \"ord\"" + string.Concat(columns.Select((column, i) =>
            $", {(Bytes(column) ? $"unhex(json_extract(j.value, '$[{i + 1}]'))" : $"json_extract(j.value, '$[{i + 1}]')")} AS \"v{column.Name}\""))
        + $" FROM json_each({json}) AS j";

    /// <summary>One writer: the fence rows need no lock statement.</summary>
    protected override void Lock(OwnedCommand c, IReadOnlyList<int> ids) { }

    /// <summary>SQLite names VALUES columns column1, column2, ...: the SELECT names them.</summary>
    protected override string ValuesSelect(IReadOnlyList<string> rows, IReadOnlyList<SetColumn> columns) =>
        $"SELECT column1 AS \"ord\"{string.Concat(columns.Select((column, i) => $", column{i + 2} AS \"v{column.Name}\""))} FROM (VALUES {string.Join(", ", rows.Select(row => "(" + row + ")"))}) WHERE column1 IS NOT NULL";

    /// <summary>
    /// No DELETE ... FROM on SQLite: the rows go by rowid, so the join drives from the set and seeks each row by its key.
    /// Instances has no rowid in the shipped schema (WITHOUT ROWID, EfStore.SqliteShippedDefinitions.cs) and goes by its key, Id.
    /// </summary>
    public override string DeleteJoin(string table, string source, string on)
    {
        var row = table == "elsa_engine_actor" ? "\"Id\"" : "rowid";
        return $"""DELETE FROM "{table}" WHERE {row} IN (SELECT t.{row} FROM {source} JOIN "{table}" AS t ON {on})""";
    }

    public override string DeleteExpired(string table, string until, int count, string and = "") => $"""
        DELETE FROM "{table}" WHERE rowid IN (SELECT rowid FROM "{table}" {Expired(until, and)} ORDER BY "{until}" LIMIT {count})
        """;

    public override void Fence(OwnedCommand c, IReadOnlyList<FenceRow> rows, CommitWindow? window, bool unfenced, bool ignoreCount = false)
    {
        if (window is not null) throw new NotSupportedException("Commit windows are PostgreSQL's.");
        base.Fence(c, rows, window, unfenced, ignoreCount);
    }
}
