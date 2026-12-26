using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>PostgreSQL (Npgsql): one command of many statements is one round trip; identity assigns seq.</summary>
internal sealed class PostgreSqlCommitDialect() : ReturningDialect(EfStore.RootClockMilliseconds, "true", "false")
{
    public override int ValuesRows => 4;

    /// <summary>jsonb_array_elements: each element a row, its values cast to the model column's type; bytes from hexadecimal.</summary>
    protected override string SetSelect(string json, IReadOnlyList<SetColumn> columns) =>
        "SELECT (j->>0)::integer AS \"ord\"" + string.Concat(columns.Select((column, i) =>
            $", {(Bytes(column) ? $"decode(j->>{i + 1}, 'hex')" : $"(j->>{i + 1})::{Type(column)}")} AS \"v{column.Name}\""))
        + $" FROM jsonb_array_elements(CAST({json} AS jsonb)) AS j";

    private static string Type(SetColumn column) => column.Column.GetColumnType() is var type && Text(column) && type != "jsonb" ? "text" : type;

    public override string DeleteJoin(string table, string source, string on) => $"""DELETE FROM "{table}" AS t USING {source} WHERE {on}""";

    /// <summary>Rows that another transaction holds are left for the next call, so no node waits for another.</summary>
    public override string DeleteExpired(string table, string until, int count, string and = "") => $"""
        DELETE FROM "{table}" WHERE ctid = ANY(ARRAY(
            SELECT ctid FROM "{table}" {Expired(until, and)} ORDER BY "{until}" LIMIT {count} FOR UPDATE SKIP LOCKED))
        """;
}
