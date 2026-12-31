using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>PostgreSQL (Npgsql): one command of many statements is one round trip; identity assigns seq.</summary>
internal sealed class PostgreSqlCommitDialect() : ReturningDialect(EfStore.RootClockMilliseconds, "true", "false")
{
    public override int ValuesRows => 4;

    // A commit finds every row by key.
    public override string Prelude => PostgreSqlDialect.SeekWithKeptPlans;

    // PostgreSQL takes every row set for a hundred rows, for which reading a whole table can seem cheaper. OFFSET 0 makes it look up each row.
    public override string JoinByKey(string table, string alias, string key) =>
        $"CROSS JOIN LATERAL (SELECT * FROM \"{table}\" {alias} WHERE {key} OFFSET 0) {alias}";

    /// <summary>jsonb_array_elements: each element a row, its values cast to the model column's type; bytes from hexadecimal.</summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT (j->>0)::integer AS \"ord\"" + string.Concat(columns.Select((column, i) =>
            $", {(Bytes(column) ? $"decode(j->>{i + 1}, 'hex')" : $"(j->>{i + 1})::{Type(column)}")} AS \"v{column.Name}\""))
        + $" FROM jsonb_array_elements(CAST({json} AS jsonb)) AS j";

    private static string Type(SetColumn column) => column.Column.GetColumnType() is var type && Text(column) && type != "jsonb" ? "text" : type;

    public override string DeleteJoin(string table, string source, string on) => $"""DELETE FROM "{table}" AS t USING {source} WHERE {on}""";

    /// <summary>Rows that another transaction holds are left for the next call, so no node waits for another.</summary>
    protected override string DeletePage(string table, string until, int count, string where) => $"""
        DELETE FROM "{table}" WHERE ctid = ANY(ARRAY(
            SELECT ctid FROM "{table}" {where} ORDER BY "{until}" LIMIT {count} FOR UPDATE SKIP LOCKED))
        """;
}
