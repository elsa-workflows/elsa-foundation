using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The engine-chosen fragments of the root definitions for one engine (#6350 step 3): the refusal count of a parked operator
/// (EfStore.RootParkedOperators.cs) and the collation of the terminal self index (EfStore.RootSelfTerminal.cs).
/// Index definitions and the queries that reuse a fragment call the same member, so the installed text stays the same.
/// A member owns one fragment's text.
/// </summary>
internal abstract class RootDefinitionStatements
{
    internal static RootDefinitionStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootDefinitionStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootDefinitionStatements.Instance
        : throw new NotSupportedException("The root definitions have no statements for this database engine.");

    /// <summary>The fields a refused Park protection entry carries, for the operation <paramref name="operation"/>.</summary>
    internal abstract string RefusalFields(string operation);

    /// <summary>Whether the outcome entry of the journal row <paramref name="journal"/> decodes as one JSON object.</summary>
    internal abstract string ValidOutcomeJson(string journal);

    /// <summary>The collation of the terminal self index's message id.</summary>
    internal abstract string TerminalSelfCollation { get; }
}

/// <summary>The PostgreSQL root definition fragments.</summary>
internal sealed class PostgresRootDefinitionStatements : RootDefinitionStatements
{
    internal static readonly PostgresRootDefinitionStatements Instance = new();

    private PostgresRootDefinitionStatements() { }

    internal override string RefusalFields(string operation) => $$"""
                r."Entries"::jsonb = pg_catalog.jsonb_build_object('Outcome', 'refused', 'Operation', {{operation}}::text, 'Reason', 'unavailable')
                """;

    internal override string ValidOutcomeJson(string journal) =>
        $"""{journal}."Entries" IS JSON OBJECT WITH UNIQUE KEYS AND pg_catalog.pg_input_is_valid({journal}."Entries", 'jsonb')""";

    internal override string TerminalSelfCollation => "\"C\"";
}

/// <summary>The SQLite shipped root definition fragments.</summary>
internal sealed class SqliteRootDefinitionStatements : RootDefinitionStatements
{
    internal static readonly SqliteRootDefinitionStatements Instance = new();

    private SqliteRootDefinitionStatements() { }

    internal override string RefusalFields(string operation) => $$"""
                json_type(r."Entries", '$.Operation') = 'text'
                    AND json_extract(r."Entries", '$.Operation') = {{operation}}
                    AND json_extract(r."Entries", '$.Reason') = 'unavailable'
                    AND json_remove(r."Entries", '$.Outcome', '$.Operation', '$.Reason') = json_object()
                """;

    internal override string ValidOutcomeJson(string journal) => $"""json_valid({journal}."Entries")""";

    internal override string TerminalSelfCollation => "BINARY";
}
