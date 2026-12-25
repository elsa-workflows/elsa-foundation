using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>The row sources of the journal and playback writers, for one engine.</summary>
internal abstract class JournalStatements
{
    internal static JournalStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresJournalStatements.Instance
        : db.Database.IsSqlite() ? SqliteJournalStatements.Instance
        : throw new NotSupportedException("The journal has no statements for this database engine.");

    /// <summary>A derived table <paramref name="alias"/> over the JSON array of row arrays in parameter {0}, its columns named.</summary>
    internal abstract string JsonRows(string alias, (string Name, string Type)[] columns);

    /// <summary>This engine's millisecond clock.</summary>
    internal abstract string Clock { get; }
}

internal sealed class PostgresJournalStatements : JournalStatements
{
    internal static readonly PostgresJournalStatements Instance = new();

    private PostgresJournalStatements() { }

    internal override string JsonRows(string alias, (string Name, string Type)[] columns) =>
        $"(SELECT {string.Join(", ", columns.Select((column, i) => $"(j.value ->> {i})::{column.Type} AS \"{column.Name}\""))} FROM json_array_elements({{0}}::json) AS j(value)) {alias}";

    internal override string Clock => RootClockMilliseconds;
}

internal sealed class SqliteJournalStatements : JournalStatements
{
    internal static readonly SqliteJournalStatements Instance = new();

    private SqliteJournalStatements() { }

    internal override string JsonRows(string alias, (string Name, string Type)[] columns) =>
        $"(SELECT {string.Join(", ", columns.Select((column, i) => $"json_extract(j.value, '$[{i}]') AS \"{column.Name}\""))} FROM json_each({{0}}) AS j) {alias}";

    internal override string Clock => SqliteCommitDialect.MillisecondClock;
}
