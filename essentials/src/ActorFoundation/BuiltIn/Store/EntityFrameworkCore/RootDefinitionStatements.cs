using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The engine-chosen fragments of the installed root definitions for one engine (#6350 step 3): pieces of the first root
/// checkpoint guards (EfStore.RootCheckpointGuards.cs), of the parked operator guards and the refusal count that shares
/// them (EfStore.RootParkedOperators.cs), and the collation of the terminal self index (EfStore.RootSelfTerminal.cs).
/// Trigger and index definitions and the queries that reuse a fragment call the same member, so the installed text stays
/// the same. A member owns one fragment's text.
/// </summary>
internal abstract class RootDefinitionStatements
{
    internal static RootDefinitionStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootDefinitionStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootDefinitionStatements.Instance
        : throw new NotSupportedException("The root definitions have no statements for this database engine.");

    /// <summary>Whether a parked operator checkpoint checks the arrival footprint without the composed Park recovery.</summary>
    internal abstract bool AlwaysChecksArrivalFootprint { get; }

    /// <summary>The extra row checks of a recovered checkpoint, or empty where the engine's guard needs none.</summary>
    internal abstract string RecoverFootprintRows { get; }

    /// <summary>The journal guard's condition for a recovered entry that names no parked checkpoint, or empty.</summary>
    internal abstract string InvalidRecoveredJournal(KernelDb db);

    /// <summary>The fields a refused Park protection entry carries, for the operation <paramref name="operation"/>.</summary>
    internal abstract string RefusalFields(string operation);

    /// <summary>Whether the outcome entry of the journal row <paramref name="journal"/> decodes as one JSON object.</summary>
    internal abstract string ValidOutcomeJson(string journal);

    /// <summary>The kept-row scope of a parked Terminate checkpoint, with its trailing AND, or empty.</summary>
    internal abstract string TerminateKeptScope(KernelDb db);

    /// <summary>The fields a clearing-stopped entry carries.</summary>
    internal abstract string ClearingStoppedEntry { get; }

    /// <summary>The check that an open clearing keeps its kind, or empty.</summary>
    internal abstract string ClearingKindUnchanged { get; }

    /// <summary>The collation of the terminal self index's message id.</summary>
    internal abstract string TerminalSelfCollation { get; }
}

/// <summary>The PostgreSQL root definition fragments.</summary>
internal sealed class PostgresRootDefinitionStatements : RootDefinitionStatements
{
    internal static readonly PostgresRootDefinitionStatements Instance = new();

    private PostgresRootDefinitionStatements() { }

    internal override bool AlwaysChecksArrivalFootprint => false;

    internal override string RecoverFootprintRows => "";

    internal override string InvalidRecoveredJournal(KernelDb db) => "";

    internal override string RefusalFields(string operation) => $$"""
                r."Entries"::jsonb = pg_catalog.jsonb_build_object('Outcome', 'refused', 'Operation', {{operation}}::text, 'Reason', 'unavailable')
                """;

    internal override string ValidOutcomeJson(string journal) =>
        $"""{journal}."Entries" IS JSON OBJECT WITH UNIQUE KEYS AND pg_catalog.pg_input_is_valid({journal}."Entries", 'jsonb')""";

    internal override string TerminateKeptScope(KernelDb db) => db.UsesRootChildren
        ? $"{EfStore.PostgresKeptParkInput(db, "k")} AND " : """k."InboxScope" = -4 AND """;

    internal override string ClearingStoppedEntry => """
                j."Entries"::jsonb = pg_catalog.jsonb_build_object('Outcome', 'clearing-stopped',
                    'Operation', OLD."FoundationParkClearing", 'Reason', 'unavailable', 'Cleared', OLD."FoundationParkCleared")
                """;

    internal override string ClearingKindUnchanged =>
        """ AND NEW."FoundationParkClearingKind" IS NOT DISTINCT FROM OLD."FoundationParkClearingKind" """;

    internal override string TerminalSelfCollation => "\"C\"";
}

/// <summary>The SQLite shipped root definition fragments.</summary>
internal sealed class SqliteRootDefinitionStatements : RootDefinitionStatements
{
    internal static readonly SqliteRootDefinitionStatements Instance = new();

    private SqliteRootDefinitionStatements() { }

    internal override bool AlwaysChecksArrivalFootprint => true;

    internal override string RecoverFootprintRows => """

                AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire"
                AND NEW."FoundationTerminalRevision" IS NULL AND NEW."FoundationTerminalAt" IS NULL
                AND NEW."FoundationParkClearing" IS NULL AND NEW."FoundationParkClearingKind" IS NULL AND NEW."FoundationParkCleared" IS NULL
                AND ROW(NEW."Children", NEW."Parent", NEW."Model", NEW."Definition", NEW."CustomHandles")
                    IS NOT DISTINCT FROM ROW(OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."CustomHandles")
                """;

    internal override string InvalidRecoveredJournal(KernelDb db) => """
            OR (NEW."Entries" LIKE '{{"Outcome":"recovered",%' AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Instance"
                AND i."FoundationReference" IS NOT NULL AND NOT ((i."Status" = 2 AND NOT i."Retired" AND NOT i."Suspended"
                    AND i."Partition" = NEW."Partition" AND NEW."Revision" = i."Revision" + 1
                    AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkRevision" > 0 /*park-recover-footprint*/) IS TRUE)))
            """.Replace("/*park-recover-footprint*/", EfStore.RootRecoverFootprint(db, "i", journaling: true), StringComparison.Ordinal);

    internal override string RefusalFields(string operation) => $$"""
                json_type(r."Entries", '$.Operation') = 'text'
                    AND json_extract(r."Entries", '$.Operation') = {{operation}}
                    AND json_extract(r."Entries", '$.Reason') = 'unavailable'
                    AND json_remove(r."Entries", '$.Outcome', '$.Operation', '$.Reason') = json_object()
                """;

    internal override string ValidOutcomeJson(string journal) => $"""json_valid({journal}."Entries")""";

    internal override string TerminateKeptScope(KernelDb db) => "";

    internal override string ClearingStoppedEntry => """
                json_type(j."Entries", '$.Operation') = 'text'
                    AND json_extract(j."Entries", '$.Operation') = OLD."FoundationParkClearing"
                    AND json_extract(j."Entries", '$.Reason') = 'unavailable'
                    AND json_type(j."Entries", '$.Cleared') = 'integer'
                    AND json_extract(j."Entries", '$.Cleared') = OLD."FoundationParkCleared"
                    AND json_remove(j."Entries", '$.Outcome', '$.Operation', '$.Reason', '$.Cleared') = json_object()
                """;

    internal override string ClearingKindUnchanged => "";

    internal override string TerminalSelfCollation => "BINARY";
}
